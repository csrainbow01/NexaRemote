using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal readonly record struct ShortcutDialogResult(string? Chord, bool Delete);

internal sealed class KeyboardShortcutDialog : Form
{
    private static readonly Color TitleColor = Color.FromArgb(24, 25, 25);
    private static readonly Color DescriptionColor = Color.FromArgb(75, 85, 99);
    private static readonly Color HintColor = Color.FromArgb(156, 163, 175);
    private static readonly Color BorderColor = Color.FromArgb(229, 231, 235);
    private static readonly Color ErrorColor = Color.FromArgb(220, 38, 38);
    private static readonly Color FooterColor = Color.FromArgb(236, 238, 241);

    private enum DialogMode
    {
        AddController,
        EditController,
        EditFunction,
    }

    private readonly DialogMode mode;
    private readonly ShortcutChord initialChord;
    private readonly ShortcutChord defaultChord;
    private readonly IReadOnlyList<ShortcutChord> usedChords;
    private readonly ShortcutCapturePanel capturePanel;
    private readonly Label errorLabel;
    private readonly FlatButton primaryButton;
    private readonly FlatButton middleButton;
    private readonly FlatButton cancelButton;

    private KeyboardShortcutDialog(
        DialogMode mode,
        string title,
        ShortcutChord initialChord,
        ShortcutChord defaultChord,
        IReadOnlyList<ShortcutChord> usedChords)
    {
        this.mode = mode;
        this.initialChord = initialChord;
        this.defaultChord = defaultChord;
        this.usedChords = usedChords;

        Text = title;
        AccessibleName = title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(470, 278);
        BackColor = Color.White;
        DoubleBuffered = true;
        Font = AppTheme.Font(9.5f);
        KeyPreview = true;

        var heading = AppTheme.Label(
            title,
            13.5f,
            TitleColor,
            FontStyle.Regular,
            autoSize: false);
        heading.Location = new Point(27, 18);
        heading.Size = new Size(416, 30);
        heading.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(heading);

        var description = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(9.3f),
            ForeColor = DescriptionColor,
            Location = new Point(27, 49),
            Size = new Size(416, 20),
            Text = "Press a key to set the shortcut. Press Backspace to clear.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(description);

        errorLabel = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.6f),
            ForeColor = ErrorColor,
            Location = new Point(27, 184),
            Size = new Size(416, 18),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(errorLabel);

        capturePanel = new ShortcutCapturePanel
        {
            AccessibleName = "Shortcut",
            Location = new Point(21, 78),
            Size = new Size(428, 100),
        };
        capturePanel.ChordChanged += (_, _) =>
        {
            errorLabel.Text = string.Empty;
            UpdateButtons();
        };
        Controls.Add(capturePanel);

        var isAdd = mode == DialogMode.AddController;
        primaryButton = new FlatButton
        {
            AccessibleName = isAdd ? "Create" : "Save",
            CornerRadius = 4,
            DisabledBackColor = Color.FromArgb(209, 213, 219),
            DisabledForeColor = Color.FromArgb(249, 250, 251),
            Enabled = false,
            Font = AppTheme.Font(9.7f),
            OverrideBackColor = Color.FromArgb(59, 130, 246),
            Style = FlatButtonStyle.Primary,
            Text = isAdd ? "Create" : "Save",
        };
        primaryButton.Click += (_, _) => CommitPrimary();
        Controls.Add(primaryButton);

        middleButton = new FlatButton
        {
            AccessibleName = mode == DialogMode.EditController ? "Delete" : "Reset",
            CornerRadius = 4,
            Font = AppTheme.Font(9.7f),
            Style = FlatButtonStyle.Secondary,
            Text = mode == DialogMode.EditController ? "Delete" : "Reset",
            Visible = !isAdd,
        };
        middleButton.Click += (_, _) => CommitMiddle();
        Controls.Add(middleButton);

        cancelButton = new FlatButton
        {
            AccessibleName = "Cancel",
            CornerRadius = 4,
            DialogResult = DialogResult.Cancel,
            Font = AppTheme.Font(9.7f),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        Controls.Add(cancelButton);

        if (isAdd)
        {
            primaryButton.SetBounds(21, 228, 208, 30);
            cancelButton.SetBounds(241, 228, 208, 30);
        }
        else
        {
            primaryButton.SetBounds(21, 228, 136, 30);
            middleButton.SetBounds(167, 228, 136, 30);
            cancelButton.SetBounds(313, 228, 136, 30);
        }

        capturePanel.SetChord(initialChord);
        AcceptButton = primaryButton;
        CancelButton = cancelButton;
        Shown += (_, _) => capturePanel.Focus();
        UpdateButtons();
    }

    public string? ResultChord { get; private set; }

    public bool DeleteRequested { get; private set; }

    public static ShortcutDialogResult? PromptAddController(
        IWin32Window? owner,
        IReadOnlyList<ShortcutChord> usedChords) =>
        ShowPrompt(
            owner,
            new KeyboardShortcutDialog(
                DialogMode.AddController,
                "Add Controller Shortcut",
                ShortcutChord.Empty,
                ShortcutChord.Empty,
                usedChords));

    public static ShortcutDialogResult? PromptEditController(
        IWin32Window? owner,
        ShortcutChord initialChord,
        IReadOnlyList<ShortcutChord> usedChords) =>
        ShowPrompt(
            owner,
            new KeyboardShortcutDialog(
                DialogMode.EditController,
                "Edit Controller Shortcut",
                initialChord,
                ShortcutChord.Empty,
                usedChords));

    public static ShortcutDialogResult? PromptFunction(
        IWin32Window? owner,
        string title,
        ShortcutChord initialChord,
        ShortcutChord defaultChord,
        IReadOnlyList<ShortcutChord> usedChords) =>
        ShowPrompt(
            owner,
            new KeyboardShortcutDialog(
                DialogMode.EditFunction,
                title,
                initialChord,
                defaultChord,
                usedChords));

    private static ShortcutDialogResult? ShowPrompt(
        IWin32Window? owner,
        KeyboardShortcutDialog dialog)
    {
        var ownerForm = owner as Form ?? Form.ActiveForm;
        if (ownerForm is null)
        {
            dialog.Dispose();
            return null;
        }

        using (dialog)
        using (var scrim = new ModalScrim(ownerForm))
        {
            scrim.Show(ownerForm);
            try
            {
                if (dialog.ShowDialog(ownerForm) != DialogResult.OK)
                {
                    return null;
                }

                return new ShortcutDialogResult(dialog.ResultChord, dialog.DeleteRequested);
            }
            finally
            {
                if (scrim.Visible)
                {
                    scrim.Close();
                }
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            return;
        }

        if (eventArgs.KeyCode == Keys.Back)
        {
            capturePanel.SetChord(ShortcutChord.Empty);
            errorLabel.Text = string.Empty;
            UpdateButtons();
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            return;
        }

        if (ShortcutChord.IsModifierKey(eventArgs.KeyCode))
        {
            return;
        }

        var chord = ShortcutChord.FromKeyEvent(eventArgs.KeyCode, eventArgs.Modifiers);
        if (chord.IsEmpty)
        {
            return;
        }

        if (!ShortcutChord.IsAssignable(chord, out var error))
        {
            capturePanel.SetChord(chord);
            errorLabel.Text = error;
        }
        else if (usedChords.Any(candidate => candidate == chord))
        {
            capturePanel.SetChord(chord);
            errorLabel.Text = "Shortcut Conflict";
        }
        else
        {
            capturePanel.SetChord(chord);
            errorLabel.Text = string.Empty;
        }

        UpdateButtons();
        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        using var footer = new Pen(FooterColor);
        eventArgs.Graphics.DrawLine(footer, 0, 210, Width, 210);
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

    private void CommitPrimary()
    {
        if (!primaryButton.Enabled)
        {
            return;
        }

        ResultChord = capturePanel.Chord.Format();
        DialogResult = DialogResult.OK;
        Close();
    }

    private void CommitMiddle()
    {
        if (mode == DialogMode.EditController)
        {
            DeleteRequested = true;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        var restored = mode == DialogMode.EditFunction
            ? defaultChord
            : ShortcutChord.Empty;
        capturePanel.SetChord(restored);
        errorLabel.Text = string.Empty;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var chord = capturePanel.Chord;
        var hasChord = !chord.IsEmpty;
        var changed = chord != initialChord;
        var hasError = !string.IsNullOrEmpty(errorLabel.Text);

        primaryButton.Enabled = mode == DialogMode.EditFunction
            ? changed && !hasError
            : hasChord && changed && !hasError;
        if (mode == DialogMode.EditFunction && !changed)
        {
            primaryButton.Enabled = false;
        }

        middleButton.Enabled = mode == DialogMode.EditController
            ? true
            : mode == DialogMode.EditFunction
                ? chord != defaultChord
                : hasChord;
    }

    internal sealed class ShortcutCapturePanel : Control
    {
        private const int ChipHeight = 46;
        private const int ChipPadding = 32;
        private const int ChipMinWidth = 52;
        private const int ChipGap = 20;
        private const float ChipRadius = 6f;
        private readonly Font placeholderFont = AppTheme.Font(9.4f);
        private readonly Font chipFont = AppTheme.Font(12f);
        private ShortcutChord chord;

        public ShortcutCapturePanel()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint,
                true);
            BackColor = Color.White;
        }

        public event EventHandler? ChordChanged;

        public ShortcutChord Chord => chord;

        public void SetChord(ShortcutChord value)
        {
            if (chord == value)
            {
                return;
            }

            chord = value;
            Invalidate();
            ChordChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs eventArgs)
        {
            var graphics = eventArgs.Graphics;
            graphics.Clear(Color.White);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = AppTheme.RoundedRect(
                       new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                       4f))
            using (var border = new Pen(BorderColor))
            {
                graphics.DrawPath(border, path);
            }

            var keycaps = chord.Keycaps();
            if (keycaps.Count == 0)
            {
                TextRenderer.DrawText(
                    graphics,
                    "Press a key to set shortcut",
                    placeholderFont,
                    new Rectangle(0, 0, Width, Height),
                    HintColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                return;
            }

            var totalWidth = ShortcutChipPainter.TotalWidth(
                keycaps,
                chipFont,
                ChipGap,
                ChipPadding,
                ChipMinWidth);
            var x = Math.Max(8, (Width - totalWidth) / 2);
            var y = (Height - ChipHeight) / 2;
            foreach (var keycap in keycaps)
            {
                ShortcutChipPainter.Draw(
                    graphics,
                    chipFont,
                    keycap,
                    x,
                    y,
                    ChipHeight,
                    ChipPadding,
                    ChipMinWidth,
                    ChipRadius);
                x += ShortcutChipPainter.Measure(
                        keycap,
                        chipFont,
                        ChipPadding,
                        ChipMinWidth) +
                    ChipGap;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                placeholderFont.Dispose();
                chipFont.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
