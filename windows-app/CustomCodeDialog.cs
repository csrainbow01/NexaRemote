using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class CustomCodeDialog : Form
{
    private static readonly Color TitleColor = Color.FromArgb(17, 24, 39);
    private static readonly Color FieldBorder = Color.FromArgb(209, 213, 219);
    private static readonly Color HintBack = Color.FromArgb(243, 244, 246);
    private static readonly Color HintText = Color.FromArgb(156, 163, 175);
    private static readonly Color HintActiveBack = Color.FromArgb(234, 242, 255);
    private static readonly Color HintActiveText = Color.FromArgb(58, 123, 252);
    private readonly TextBox codeBox;
    private readonly Panel field;
    private readonly Label clearButton;
    private readonly CodeHintChip lengthChip;
    private readonly CodeHintChip numbersChip;
    private readonly CodeHintChip lettersChip;
    private readonly FlatButton saveButton;
    private bool fieldFocused;

    private CustomCodeDialog(string dialogTitle)
    {
        Text = dialogTitle;
        AccessibleName = dialogTitle;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(446, 224);
        BackColor = Color.White;
        DoubleBuffered = true;
        Font = AppTheme.Font(9.5f);
        KeyPreview = true;

        var title = AppTheme.Label(
            dialogTitle,
            13.5f,
            TitleColor,
            FontStyle.Bold,
            autoSize: false);
        title.Location = new Point(24, 19);
        title.Size = new Size(398, 26);
        title.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(title);

        field = new Panel
        {
            BackColor = Color.White,
            Location = new Point(24, 52),
            Size = new Size(398, 38),
        };
        field.Paint += (_, eventArgs) => DrawField(eventArgs.Graphics);
        Controls.Add(field);

        codeBox = new TextBox
        {
            AccessibleName = "Custom code",
            BorderStyle = BorderStyle.None,
            Font = AppTheme.Font(10.5f),
            Location = new Point(12, 8),
            MaxLength = 16,
            Size = new Size(350, 22),
        };
        field.Controls.Add(codeBox);

        clearButton = new Label
        {
            AccessibleName = "Clear custom code",
            AutoSize = false,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            Font = AppTheme.Font(9f),
            ForeColor = Color.FromArgb(156, 163, 175),
            Location = new Point(366, 8),
            Size = new Size(22, 22),
            Text = "\u2715",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
        };
        clearButton.Click += (_, _) =>
        {
            codeBox.Clear();
            codeBox.Focus();
        };
        field.Controls.Add(clearButton);

        lengthChip = new CodeHintChip("8-16 characters");
        numbersChip = new CodeHintChip("Numbers");
        lettersChip = new CodeHintChip("Letters");
        Controls.Add(lengthChip);
        Controls.Add(numbersChip);
        Controls.Add(lettersChip);

        saveButton = new FlatButton
        {
            AccessibleName = "Save custom code",
            CornerRadius = 4,
            DisabledBackColor = HintBack,
            DisabledForeColor = HintText,
            Enabled = false,
            Font = AppTheme.Font(9.6f),
            Location = new Point(24, 170),
            Size = new Size(195, 32),
            Style = FlatButtonStyle.Primary,
            Text = "Save",
        };
        saveButton.Click += (_, _) =>
        {
            if (saveButton.Enabled)
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        Controls.Add(saveButton);

        var cancel = new FlatButton
        {
            AccessibleName = "Cancel",
            CornerRadius = 4,
            DialogResult = DialogResult.Cancel,
            Font = AppTheme.Font(9.6f),
            Location = new Point(227, 170),
            Size = new Size(195, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        Controls.Add(cancel);

        void UpdateValidation()
        {
            var sanitized = new string(
                codeBox.Text.Where(char.IsLetterOrDigit).Take(16).ToArray());
            if (!string.Equals(sanitized, codeBox.Text, StringComparison.Ordinal))
            {
                codeBox.Text = sanitized;
                codeBox.SelectionStart = sanitized.Length;
            }

            var text = codeBox.Text;
            var lengthValid = text.Length is >= 8 and <= 16;
            var numbersValid = text.Any(char.IsDigit);
            var lettersValid = text.Any(char.IsLetter);
            saveButton.Enabled = lengthValid && numbersValid && lettersValid;
            lengthChip.SetActive(lengthValid);
            numbersChip.SetActive(numbersValid);
            lettersChip.SetActive(lettersValid);
            clearButton.Visible = text.Length > 0;
        }

        codeBox.TextChanged += (_, _) => UpdateValidation();
        codeBox.GotFocus += (_, _) =>
        {
            fieldFocused = true;
            field.Invalidate();
        };
        codeBox.LostFocus += (_, _) =>
        {
            fieldFocused = false;
            field.Invalidate();
        };
        codeBox.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter && saveButton.Enabled)
            {
                eventArgs.SuppressKeyPress = true;
                DialogResult = DialogResult.OK;
                Close();
            }
        };

        AcceptButton = saveButton;
        CancelButton = cancel;
        Shown += (_, _) => codeBox.Focus();

        LayoutChips();
    }

    public string CustomCode => codeBox.Text.Trim();

    public static string? Prompt(
        IWin32Window? owner,
        string dialogTitle = "Set Custom Code")
    {
        var ownerForm = owner as Form ?? Form.ActiveForm;
        if (ownerForm is null)
        {
            return null;
        }

        using var dialog = new CustomCodeDialog(dialogTitle);
        using var scrim = new ModalScrim(ownerForm);
        scrim.Show(ownerForm);
        try
        {
            return dialog.ShowDialog(ownerForm) == DialogResult.OK
                ? dialog.CustomCode
                : null;
        }
        finally
        {
            if (scrim.Visible)
            {
                scrim.Close();
            }
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ClassStyle |= 0x00020000;
            return parameters;
        }
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width, Height),
            9);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    private void DrawField(Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, field.Width - 1f, field.Height - 1f),
            3f);
        using var fill = new SolidBrush(Color.White);
        using var pen = new Pen(FieldBorder, 1f);
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
        if (fieldFocused)
        {
            using var accent = new Pen(AppTheme.Accent, 2f);
            graphics.DrawLine(
                accent,
                2f,
                field.Height - 1.5f,
                field.Width - 2f,
                field.Height - 1.5f);
        }
    }

    private void LayoutChips()
    {
        var left = 24;
        var top = 98;
        var gap = 6;
        foreach (var chip in new[] { lengthChip, numbersChip, lettersChip })
        {
            chip.Location = new Point(left, top);
            left = chip.Right + gap;
        }
    }
}

internal sealed class CodeHintChip : RoundedPanel
{
    private readonly Label label;

    public CodeHintChip(string text)
    {
        BackColor = Color.FromArgb(243, 244, 246);
        BorderThickness = 0;
        CornerRadius = 4;
        Padding = Padding.Empty;
        Size = new Size(TextRenderer.MeasureText(text, AppTheme.Font(8.1f)).Width + 16, 22);
        label = AppTheme.Label(text, 8.1f, Color.FromArgb(156, 163, 175));
        label.AutoSize = false;
        label.BackColor = Color.Transparent;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(label);
    }

    public void SetActive(bool active)
    {
        BackColor = active
            ? Color.FromArgb(234, 242, 255)
            : Color.FromArgb(243, 244, 246);
        label.ForeColor = active
            ? Color.FromArgb(58, 123, 252)
            : Color.FromArgb(156, 163, 175);
        Invalidate();
    }
}

internal sealed class ModalScrim : Form
{
    public ModalScrim(Form owner)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Opacity = 0.32;
        Owner = owner;
        Bounds = owner.Bounds;
    }
}
