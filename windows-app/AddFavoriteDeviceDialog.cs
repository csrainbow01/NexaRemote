using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class AddFavoriteDeviceDialog : Form
{
    private static readonly Color TitleColor = Color.FromArgb(24, 25, 25);
    private static readonly Color CardBorder = Color.FromArgb(229, 231, 235);
    private static readonly Color FooterBorder = Color.FromArgb(236, 238, 241);
    private static readonly Color InputBorder = Color.FromArgb(209, 213, 219);
    private static readonly Color HintText = Color.FromArgb(156, 163, 175);
    private static readonly Color ErrorText = Color.FromArgb(220, 38, 38);
    private readonly IReadOnlyList<FavoriteDevice> favorites;
    private readonly FavoriteDevice? editing;
    private readonly TextBox deviceIdBox;
    private readonly TextBox codeBox;
    private readonly TextBox nameBox;
    private readonly FavoriteInputField deviceIdField;
    private readonly FavoriteInputField codeField;
    private readonly FavoriteInputField nameField;
    private readonly Label errorLabel;
    private readonly FlatButton addButton;

    private AddFavoriteDeviceDialog(
        IReadOnlyList<FavoriteDevice> favorites,
        FavoriteDevice? editing)
    {
        this.favorites = favorites;
        this.editing = editing;

        Text = editing is null ? "Add Favorite Device" : "Edit Favorite Device";
        AccessibleName = Text;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(506, 434);
        BackColor = Color.White;
        DoubleBuffered = true;
        Font = AppTheme.Font(9.5f);
        KeyPreview = true;

        var title = AppTheme.Label(
            Text,
            13.5f,
            TitleColor,
            FontStyle.Regular,
            autoSize: false);
        title.Location = new Point(27, 20);
        title.Size = new Size(420, 30);
        title.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(title);

        deviceIdField = new FavoriteInputField("Please enter Device ID", digitsOnly: true)
        {
            Location = new Point(267, 26),
        };
        deviceIdBox = deviceIdField.Box;
        deviceIdBox.AccessibleName = "Partner's Device ID";
        deviceIdBox.MaxLength = 9;
        Controls.Add(CreateFieldCard("Partner's Device ID", deviceIdField, 83));

        codeField = new FavoriteInputField("Enter Verification Code", upperCase: true)
        {
            Location = new Point(267, 26),
        };
        codeBox = codeField.Box;
        codeBox.AccessibleName = "Verification Code";
        codeBox.MaxLength = 8;
        Controls.Add(CreateFieldCard("Verification Code (Optional)", codeField, 172));

        nameField = new FavoriteInputField("Please enter name")
        {
            Location = new Point(267, 26),
        };
        nameBox = nameField.Box;
        nameBox.AccessibleName = "Note Name";
        nameBox.MaxLength = 60;
        Controls.Add(CreateFieldCard("Note Name (Optional)", nameField, 262));

        errorLabel = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.2f),
            ForeColor = ErrorText,
            Location = new Point(27, 348),
            Size = new Size(452, 17),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(errorLabel);

        addButton = new FlatButton
        {
            AccessibleName = editing is null ? "Add" : "Save",
            CornerRadius = 4,
            DisabledBackColor = Color.FromArgb(209, 213, 219),
            DisabledForeColor = Color.FromArgb(249, 250, 251),
            Enabled = false,
            Font = AppTheme.Font(9.7f),
            Location = new Point(25, 383),
            OverrideBackColor = Color.FromArgb(59, 130, 246),
            Size = new Size(220, 28),
            Style = FlatButtonStyle.Primary,
            Text = editing is null ? "Add" : "Save",
        };
        addButton.Click += (_, _) => Commit();
        Controls.Add(addButton);

        var cancel = new FlatButton
        {
            AccessibleName = "Cancel",
            CornerRadius = 4,
            DialogResult = DialogResult.Cancel,
            Font = AppTheme.Font(9.7f),
            Location = new Point(263, 383),
            Size = new Size(220, 28),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        Controls.Add(cancel);

        if (editing is not null)
        {
            deviceIdBox.Text = editing.NormalizedDeviceId;
            codeBox.Text = editing.VerificationCode;
            nameBox.Text = editing.NoteName;
        }

        deviceIdBox.TextChanged += (_, _) => UpdateValidation();
        codeBox.TextChanged += (_, _) => UpdateValidation();
        nameBox.TextChanged += (_, _) => UpdateValidation();

        AcceptButton = addButton;
        CancelButton = cancel;
        Shown += (_, _) =>
        {
            deviceIdBox.Focus();
            deviceIdBox.SelectionStart = deviceIdBox.TextLength;
        };
        UpdateValidation();
    }

    public FavoriteDevice? Result { get; private set; }

    public static FavoriteDevice? Prompt(
        IWin32Window? owner,
        IReadOnlyList<FavoriteDevice> favorites,
        FavoriteDevice? editing = null)
    {
        var ownerForm = owner as Form ?? Form.ActiveForm;
        if (ownerForm is null)
        {
            return null;
        }

        using var dialog = new AddFavoriteDeviceDialog(favorites, editing);
        using var scrim = new ModalScrim(ownerForm);
        scrim.Show(ownerForm);
        try
        {
            return dialog.ShowDialog(ownerForm) == DialogResult.OK
                ? dialog.Result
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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var header = new Pen(FooterBorder);
        eventArgs.Graphics.DrawLine(header, 0, 69, Width, 69);
        using var footer = new Pen(FooterBorder);
        eventArgs.Graphics.DrawLine(footer, 0, 371, Width, 371);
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

    private RoundedPanel CreateFieldCard(string labelText, FavoriteInputField field, int top)
    {
        var card = new RoundedPanel
        {
            BackColor = Color.White,
            BorderColor = CardBorder,
            BorderThickness = 1,
            CornerRadius = 4,
            Location = new Point(21, top),
            Padding = Padding.Empty,
            Size = new Size(464, 78),
        };

        var label = AppTheme.Label(labelText, 9.5f, AppTheme.HomeText);
        label.BackColor = Color.Transparent;
        label.AutoSize = false;
        label.Location = new Point(20, 0);
        label.Size = new Size(226, 78);
        label.TextAlign = ContentAlignment.MiddleLeft;
        card.Controls.Add(label);
        card.Controls.Add(field);

        field.Left = 267;
        field.Top = 26;
        return card;
    }

    private void UpdateValidation()
    {
        var digits = new string(deviceIdBox.Text.Where(char.IsDigit).ToArray());
        addButton.Enabled = digits.Length == 9;
        if (!string.IsNullOrEmpty(errorLabel.Text))
        {
            errorLabel.Text = string.Empty;
        }

        deviceIdField.Invalidate();
        codeField.Invalidate();
        nameField.Invalidate();
    }

    private void Commit()
    {
        var digits = new string(deviceIdBox.Text.Where(char.IsDigit).ToArray());
        if (digits.Length != 9)
        {
            return;
        }

        var duplicate = favorites.Any(favorite =>
            !ReferenceEquals(favorite, editing) &&
            string.Equals(favorite.NormalizedDeviceId, digits, StringComparison.Ordinal));
        if (duplicate)
        {
            errorLabel.Text =
                "This device is already in favorites and cannot be added again.";
            return;
        }

        Result = new FavoriteDevice
        {
            DeviceId = digits,
            VerificationCode = codeBox.Text.Trim().ToUpperInvariant(),
            NoteName = nameBox.Text.Trim(),
            AddedAtUnixMs = editing?.AddedAtUnixMs
                ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class FavoriteInputField : Panel
{
    private static readonly Color BorderColor = Color.FromArgb(209, 213, 219);
    private static readonly Color HintColor = Color.FromArgb(156, 163, 175);
    private readonly Label clearLabel;
    private readonly bool digitsOnly;
    private bool focused;

    public FavoriteInputField(
        string placeholder,
        bool digitsOnly = false,
        bool upperCase = false)
    {
        this.digitsOnly = digitsOnly;
        BackColor = Color.White;
        DoubleBuffered = true;
        Size = new Size(171, 27);

        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            CharacterCasing = upperCase ? CharacterCasing.Upper : CharacterCasing.Normal,
            Font = AppTheme.Font(9.2f),
            Location = new Point(8, 4),
            PlaceholderText = placeholder,
            Size = new Size(134, 19),
        };
        Controls.Add(Box);

        clearLabel = new Label
        {
            AccessibleName = "Clear field",
            AutoSize = false,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            Font = AppTheme.Font(8.6f),
            ForeColor = HintColor,
            Location = new Point(146, 4),
            Size = new Size(17, 19),
            Text = "\u2715",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
        };
        clearLabel.Click += (_, _) =>
        {
            Box.Clear();
            Box.Focus();
        };
        Controls.Add(clearLabel);

        Box.TextChanged += (_, _) =>
        {
            if (digitsOnly)
            {
                var digits = new string(Box.Text.Where(char.IsDigit).ToArray());
                if (!string.Equals(digits, Box.Text, StringComparison.Ordinal))
                {
                    var selection = Math.Min(digits.Length, Box.SelectionStart);
                    Box.Text = digits;
                    Box.SelectionStart = selection;
                }
            }

            clearLabel.Visible = Box.TextLength > 0;
            Invalidate();
        };
        Box.GotFocus += (_, _) =>
        {
            focused = true;
            Invalidate();
        };
        Box.LostFocus += (_, _) =>
        {
            focused = false;
            Invalidate();
        };
        Box.KeyPress += (_, eventArgs) =>
        {
            if (digitsOnly &&
                !char.IsControl(eventArgs.KeyChar) &&
                !char.IsDigit(eventArgs.KeyChar))
            {
                eventArgs.Handled = true;
            }
        };

        Resize += (_, _) =>
        {
            Box.Width = Math.Max(30, Width - 37);
            clearLabel.Left = Width - 25;
            Invalidate();
        };
    }

    public TextBox Box { get; }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
            2.5f);
        using var fill = new SolidBrush(Color.White);
        using var pen = new Pen(BorderColor);
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
        if (focused)
        {
            using var accent = new Pen(AppTheme.Accent, 2f);
            graphics.DrawLine(
                accent,
                2f,
                Height - 1.5f,
                Width - 2f,
                Height - 1.5f);
        }
    }
}
