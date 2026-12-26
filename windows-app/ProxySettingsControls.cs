using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class ProxyManualPanel : Panel
{
    private static readonly Color LabelColor = Color.FromArgb(31, 41, 55);
    private static readonly Color HintColor = Color.FromArgb(156, 163, 175);
    private static readonly string[] ProtocolOptions = ["HTTP", "SOCKS5"];
    private readonly SettingsSelect protocol;
    private readonly ProxyInputField address;
    private readonly ProxyInputField port;
    private readonly ProxyInputField username;
    private readonly ProxyInputField password;
    private readonly FlatButton testButton;
    private readonly FlatButton enableButton;
    private readonly BusySpinner spinner;
    private bool busy;
    private bool suppress;

    public ProxyManualPanel()
    {
        BackColor = Color.White;
        Size = new Size(598, 340);
        Font = AppTheme.Font(9.2f);

        AddLabel("Protocol", 24);
        AddLabel("Proxy Address", 76);
        AddLabel("Port", 128);
        AddLabel("Username", 180);
        AddLabel("Password", 232);

        protocol = new SettingsSelect(
            ProtocolOptions,
            0,
            menuItemHeight: 26,
            menuItemWidth: 168,
            menuFontSize: 9.2f)
        {
            AccessibleName = "Proxy protocol",
            Font = AppTheme.Font(9.2f),
            Location = new Point(174, 24),
            Size = new Size(178, 31),
            TextInset = 13,
        };
        protocol.SelectedIndexChanged += (_, _) => UpdateButtons();
        Controls.Add(protocol);

        address = new ProxyInputField("Enter IP or domain", accessibleName: "Proxy address")
        {
            AccessibleName = "Proxy address",
            Location = new Point(174, 76),
        };
        port = new ProxyInputField(
            "Enter port",
            digitsOnly: true,
            maximumLength: 5,
            accessibleName: "Proxy port")
        {
            AccessibleName = "Proxy port",
            Location = new Point(174, 128),
        };
        username = new ProxyInputField("Optional", accessibleName: "Proxy username")
        {
            AccessibleName = "Proxy username",
            Location = new Point(174, 180),
        };
        password = new ProxyInputField(
            "Optional",
            isPassword: true,
            accessibleName: "Proxy password")
        {
            AccessibleName = "Proxy password",
            Location = new Point(174, 232),
        };
        foreach (var field in new[] { address, port, username, password })
        {
            field.ValueChanged += (_, _) => UpdateButtons();
            Controls.Add(field);
        }

        testButton = new FlatButton
        {
            AccessibleName = "Test proxy",
            CornerRadius = 7,
            Enabled = false,
            Font = AppTheme.Font(9.2f),
            Location = new Point(176, 284),
            ShowFocusRing = false,
            Size = new Size(88, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Test",
        };
        testButton.Click += (_, _) => TestRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(testButton);

        enableButton = new FlatButton
        {
            AccessibleName = "Enable proxy",
            CornerRadius = 7,
            DisabledBackColor = Color.FromArgb(243, 244, 246),
            DisabledForeColor = HintColor,
            Enabled = false,
            Font = AppTheme.Font(9.2f),
            Location = new Point(272, 284),
            ShowFocusRing = false,
            Size = new Size(88, 32),
            Style = FlatButtonStyle.Primary,
            Text = "Enable",
        };
        enableButton.Click += (_, _) => EnableRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(enableButton);

        spinner = new BusySpinner
        {
            Active = false,
            Location = new Point(212, 292),
            Size = new Size(16, 16),
            SpinnerColor = Color.FromArgb(107, 114, 128),
            Visible = false,
        };
        Controls.Add(spinner);
        spinner.BringToFront();
    }

    public event EventHandler? TestRequested;

    public event EventHandler? EnableRequested;

    public string Protocol => ProtocolOptions[protocol.SelectedIndex];

    public string Address => address.Value.Trim();

    public string Port => port.Value.Trim();

    public string Username => username.Value.Trim();

    public string Password => password.Value;

    public bool IsValid => IsValidAddress(Address) && IsValidPort(Port);

    public void SetValues(
        string protocolValue,
        string addressValue,
        string portValue,
        string usernameValue,
        string passwordValue)
    {
        suppress = true;
        try
        {
            protocol.SelectedIndex = string.Equals(
                protocolValue,
                "SOCKS5",
                StringComparison.OrdinalIgnoreCase)
                ? 1
                : 0;
            address.Value = addressValue;
            port.Value = portValue;
            username.Value = usernameValue;
            password.Value = passwordValue;
        }
        finally
        {
            suppress = false;
        }

        UpdateButtons();
    }

    public void SetBusy(bool value)
    {
        busy = value;
        protocol.Enabled = !value;
        address.Locked = value;
        port.Locked = value;
        username.Locked = value;
        password.Locked = value;
        testButton.Text = value ? string.Empty : "Test";
        spinner.Active = value;
        spinner.Visible = value;
        if (value)
        {
            spinner.BringToFront();
        }

        UpdateButtons();
    }

    private void AddLabel(string text, int top)
    {
        var label = new Label
        {
            AutoSize = false,
            BackColor = Color.White,
            Font = AppTheme.Font(9.4f),
            ForeColor = LabelColor,
            Location = new Point(65, top),
            Size = new Size(96, 31),
            Text = text,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(label);
    }

    private void UpdateButtons()
    {
        if (suppress)
        {
            return;
        }

        var enabled = !busy && IsValid;
        testButton.Enabled = enabled;
        enableButton.Enabled = enabled;
        testButton.Invalidate();
        enableButton.Invalidate();
    }

    private static bool IsValidAddress(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Uri.CheckHostName(value) != UriHostNameType.Unknown;

    private static bool IsValidPort(string value) =>
        int.TryParse(value, out var port) && port is > 0 and <= 65535;
}

internal sealed class ProxyInputField : Panel
{
    private static readonly Color BorderColor = Color.FromArgb(209, 213, 219);
    private static readonly Color HoverBorderColor = Color.FromArgb(156, 163, 175);
    private static readonly Color DisabledBack = Color.FromArgb(249, 250, 251);
    private static readonly Color HintColor = Color.FromArgb(156, 163, 175);
    private readonly TextBox box;
    private readonly Label clearButton;
    private readonly ProxyEyeButton? eyeButton;
    private readonly bool digitsOnly;
    private bool focused;
    private bool hovering;
    private bool locked;

    public ProxyInputField(
        string placeholder,
        bool isPassword = false,
        bool digitsOnly = false,
        int maximumLength = 0,
        string? accessibleName = null)
    {
        this.digitsOnly = digitsOnly;
        BackColor = Color.White;
        DoubleBuffered = true;
        Size = new Size(178, 31);

        box = new TextBox
        {
            AccessibleName = accessibleName ?? placeholder,
            BackColor = Color.White,
            BorderStyle = BorderStyle.None,
            Font = AppTheme.Font(9.2f),
            Location = new Point(13, 6),
            MaxLength = maximumLength,
            PlaceholderText = placeholder,
            Size = new Size(125, 19),
            UseSystemPasswordChar = isPassword,
        };
        Controls.Add(box);

        clearButton = new Label
        {
            AccessibleName = "Clear",
            AutoSize = false,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            Font = AppTheme.Font(8.2f),
            ForeColor = HintColor,
            Location = new Point(Width - 22, 6),
            Size = new Size(18, 19),
            Text = "\u2715",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
        };
        clearButton.Click += (_, _) =>
        {
            if (locked)
            {
                return;
            }

            box.Clear();
            box.Focus();
        };
        Controls.Add(clearButton);

        if (isPassword)
        {
            eyeButton = new ProxyEyeButton
            {
                Location = new Point(Width - 32, 3),
                Size = new Size(25, 25),
            };
            eyeButton.Click += (_, _) =>
            {
                if (locked)
                {
                    return;
                }

                box.UseSystemPasswordChar = !box.UseSystemPasswordChar;
                eyeButton.Revealed = !box.UseSystemPasswordChar;
                box.Focus();
            };
            Controls.Add(eyeButton);
        }

        box.TextChanged += (_, _) =>
        {
            if (digitsOnly)
            {
                var digits = new string(box.Text.Where(char.IsDigit).ToArray());
                if (!string.Equals(digits, box.Text, StringComparison.Ordinal))
                {
                    var selection = Math.Min(digits.Length, box.SelectionStart);
                    box.Text = digits;
                    box.SelectionStart = selection;
                }
            }

            clearButton.Visible = !isPassword && box.TextLength > 0;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        };
        box.GotFocus += (_, _) =>
        {
            focused = true;
            Invalidate();
        };
        box.LostFocus += (_, _) =>
        {
            focused = false;
            Invalidate();
        };
        box.KeyPress += (_, eventArgs) =>
        {
            if (digitsOnly &&
                !char.IsControl(eventArgs.KeyChar) &&
                !char.IsDigit(eventArgs.KeyChar))
            {
                eventArgs.Handled = true;
            }
        };
        Resize += (_, _) => LayoutChildren();
    }

    public event EventHandler? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => box.Text;
        set => box.Text = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Locked
    {
        get => locked;
        set
        {
            locked = value;
            box.ReadOnly = value;
            box.BackColor = Color.White;
            box.ForeColor = value ? HintColor : Color.FromArgb(31, 41, 55);
            box.TabStop = !value;
            clearButton.Enabled = !value;
            if (eyeButton is not null)
            {
                eyeButton.Enabled = !value;
            }

            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
            5f);
        using var fill = new SolidBrush(Enabled ? Color.White : DisabledBack);
        using var pen = new Pen(
            focused ? Color.FromArgb(58, 123, 252) : hovering ? HoverBorderColor : BorderColor);
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
    }

    private void LayoutChildren()
    {
        box.Width = Math.Max(30, Width - (eyeButton is null ? 53 : 49));
        clearButton.Left = Width - 22;
        if (eyeButton is not null)
        {
            eyeButton.Left = Width - 32;
        }
    }
}

internal sealed class ProxyEyeButton : Control
{
    private static readonly Color Stroke = Color.FromArgb(107, 114, 128);
    private bool revealed;

    public ProxyEyeButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Revealed
    {
        get => revealed;
        set
        {
            revealed = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Stroke, 1.35f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        var center = new PointF(Width / 2f, Height / 2f);
        using var eye = new GraphicsPath();
        eye.AddBezier(
            center.X - 7f,
            center.Y,
            center.X - 4f,
            center.Y - 4.2f,
            center.X + 4f,
            center.Y - 4.2f,
            center.X + 7f,
            center.Y);
        eye.AddBezier(
            center.X + 7f,
            center.Y,
            center.X + 4f,
            center.Y + 4.2f,
            center.X - 4f,
            center.Y + 4.2f,
            center.X - 7f,
            center.Y);
        graphics.DrawPath(pen, eye);
        graphics.DrawEllipse(pen, center.X - 1.8f, center.Y - 1.8f, 3.6f, 3.6f);
        if (!revealed)
        {
            graphics.DrawLine(
                pen,
                center.X - 6.5f,
                center.Y + 5.5f,
                center.X + 6.5f,
                center.Y - 5.5f);
        }
    }
}
