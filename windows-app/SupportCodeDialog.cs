namespace NexaRemote.App;

internal sealed class SupportCodeDialog : Form
{
    private readonly FlatButton connectButton;

    public SupportCodeDialog()
    {
        Text = "NexaDesk";
        AccessibleName = "Enter verification code";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(420, 212);
        BackColor = Color.White;
        DoubleBuffered = true;
        Font = AppTheme.Font(9.5f);

        var card = new RoundedPanel
        {
            BackColor = Color.White,
            BorderColor = Color.FromArgb(229, 231, 235),
            BorderThickness = 1,
            CornerRadius = 9,
            Dock = DockStyle.Fill,
            Padding = Padding.Empty,
        };
        Controls.Add(card);

        var heading = AppTheme.Label(
            "Enter Verification Code",
            13f,
            AppTheme.HomeText,
            FontStyle.Bold,
            autoSize: false);
        heading.Location = new Point(24, 18);
        heading.Size = new Size(372, 28);
        heading.TextAlign = ContentAlignment.MiddleLeft;
        card.Controls.Add(heading);

        var description = AppTheme.Label(
            "Enter the 8-character code shown on the partner's device.",
            9.4f,
            Color.FromArgb(75, 85, 99),
            autoSize: false);
        description.Location = new Point(24, 50);
        description.Size = new Size(372, 34);
        card.Controls.Add(description);

        var field = new RoundedPanel
        {
            BackColor = Color.White,
            BorderColor = Color.FromArgb(209, 213, 219),
            BorderThickness = 1,
            CornerRadius = 4,
            Location = new Point(24, 92),
            Padding = new Padding(12, 8, 12, 0),
            Size = new Size(372, 38),
        };
        codeBox = new TextBox
        {
            AccessibleName = "Verification code",
            BorderStyle = BorderStyle.None,
            CharacterCasing = CharacterCasing.Upper,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(14f, FontStyle.Bold),
            MaxLength = 8,
            PlaceholderText = "8-character code",
            TextAlign = HorizontalAlignment.Center,
        };
        field.Controls.Add(codeBox);
        card.Controls.Add(field);

        var cancel = new FlatButton
        {
            CornerRadius = 4,
            DialogResult = DialogResult.Cancel,
            Font = AppTheme.Font(9.7f),
            Location = new Point(215, 150),
            Size = new Size(181, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        card.Controls.Add(cancel);

        connectButton = new FlatButton
        {
            CornerRadius = 4,
            Enabled = false,
            Font = AppTheme.Font(9.7f),
            Location = new Point(24, 150),
            Size = new Size(181, 34),
            Style = FlatButtonStyle.Primary,
            Text = "Connect",
        };
        connectButton.Click += (_, _) =>
        {
            if (Code.Length == 8)
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        card.Controls.Add(connectButton);

        void UpdateConnect()
        {
            connectButton.Enabled = Code.Length == 8;
            field.BorderColor = codeBox.Focused
                ? AppTheme.Accent
                : Color.FromArgb(209, 213, 219);
            field.Invalidate();
        }

        codeBox.TextChanged += (_, _) => UpdateConnect();
        codeBox.GotFocus += (_, _) => UpdateConnect();
        codeBox.LostFocus += (_, _) => UpdateConnect();
        codeBox.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter && connectButton.Enabled)
            {
                eventArgs.SuppressKeyPress = true;
                DialogResult = DialogResult.OK;
                Close();
            }
        };

        AcceptButton = connectButton;
        CancelButton = cancel;
        Shown += (_, _) => codeBox.Focus();
    }

    public string Code => codeBox.Text.Trim().ToUpperInvariant();

    private TextBox codeBox = null!;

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
}
