using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Mail;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class EmailCodeLoginDialog : Form
{
    private static readonly Color MutedText = Color.FromArgb(107, 114, 128);
    private static readonly Color BodyText = Color.FromArgb(75, 85, 99);
    private static readonly Color ErrorText = Color.FromArgb(185, 28, 28);
    private static readonly Color LinkBlue = Color.FromArgb(37, 99, 235);
    private static readonly Color DisabledLink = Color.FromArgb(154, 160, 171);
    private static readonly Color GradientTop = Color.FromArgb(228, 241, 255);
    private static readonly Color GradientMid = Color.FromArgb(240, 247, 255);
    private static readonly Color CardBorder = Color.FromArgb(217, 229, 245);

    private readonly UnderlineField emailField = new("you@example.com");
    private readonly UnderlineCodeRow codeRow = new();
    private readonly LinkLabel sendCode;
    private readonly FlatButton continueButton;
    private readonly LinkLabel otherLogin;
    private readonly LinkLabel terms;
    private readonly Label status;
    private readonly Label heading;
    private readonly PictureBox logo;
    private readonly Label wordmark;
    private readonly DialogCloseButton closeButton;
    private readonly System.Windows.Forms.Timer resendTimer;
    private readonly int logoGroupWidth;
    private RemoteApiClient? api;
    private bool busy;
    private bool countdownActive;
    private int secondsRemaining;

    public EmailCodeLoginDialog()
    {
        Text = "NexaDesk";
        AccessibleName = "NexaDesk email sign in";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(680, 480);
        BackColor = Color.White;
        DoubleBuffered = true;
        KeyPreview = true;
        Font = AppTheme.Font(9.5f);

        logo = new PictureBox
        {
            BackColor = Color.Transparent,
            Size = new Size(44, 44),
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        try
        {
            using var stream = typeof(EmailCodeLoginDialog).Assembly.GetManifestResourceStream(
                "NexaRemote.App.Assets.splash-icon.png");
            if (stream is not null)
            {
                using var image = Image.FromStream(stream);
                logo.Image = new Bitmap(image);
            }
        }
        catch (ArgumentException)
        {
        }

        Controls.Add(logo);

        wordmark = AppTheme.Label(
            "NexaDesk",
            22f,
            AppTheme.HomeText,
            FontStyle.Bold,
            autoSize: false);
        wordmark.BackColor = Color.Transparent;
        wordmark.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(wordmark);

        var textWidth = TextRenderer.MeasureText("NexaDesk", wordmark.Font).Width;
        wordmark.Width = textWidth;
        logoGroupWidth = logo.Width + 10 + textWidth;

        heading = AppTheme.Label(
            "Get started",
            11.5f,
            AppTheme.HomeText,
            FontStyle.Bold,
            autoSize: false);
        heading.BackColor = Color.Transparent;
        heading.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(heading);

        emailField.BackColor = Color.Transparent;
        Controls.Add(emailField);
        codeRow.BackColor = Color.Transparent;
        Controls.Add(codeRow);

        sendCode = new LinkLabel
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            DisabledLinkColor = DisabledLink,
            Enabled = false,
            Font = AppTheme.Font(10.2f),
            LinkBehavior = LinkBehavior.NeverUnderline,
            LinkColor = LinkBlue,
            Text = "Send code",
            TextAlign = ContentAlignment.MiddleRight,
            VisitedLinkColor = LinkBlue,
        };
        sendCode.LinkClicked += async (_, _) => await SendCodeAsync();
        codeRow.Controls.Add(sendCode);

        status = AppTheme.Label(string.Empty, 8.3f, MutedText, autoSize: false);
        status.BackColor = Color.Transparent;
        status.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(status);

        continueButton = new FlatButton
        {
            CornerRadius = 5,
            DisabledBackColor = Color.FromArgb(196, 196, 196),
            DisabledForeColor = Color.White,
            Enabled = false,
            Font = AppTheme.Font(10.5f),
            Size = new Size(278, 34),
            Style = FlatButtonStyle.Primary,
            Text = "Continue",
        };
        continueButton.Click += async (_, _) => await ContinueAsync();
        Controls.Add(continueButton);

        otherLogin = new LinkLabel
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(10.5f),
            LinkBehavior = LinkBehavior.NeverUnderline,
            LinkColor = MutedText,
            Text = "Other Login Methods   \u203A",
            VisitedLinkColor = MutedText,
        };
        otherLogin.LinkClicked += (_, _) =>
        {
            DialogResult = DialogResult.Retry;
            Close();
        };
        Controls.Add(otherLogin);

        terms = new LinkLabel
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.5f),
            ForeColor = BodyText,
            LinkBehavior = LinkBehavior.AlwaysUnderline,
            LinkColor = LinkBlue,
            Text = "By continuing, you agree to our Terms of Service and Privacy Policy.",
            TextAlign = ContentAlignment.MiddleCenter,
            VisitedLinkColor = LinkBlue,
        };
        AddLink(terms, "Terms of Service", 0, "terms.html");
        AddLink(terms, "Privacy Policy", 0, "privacy.html");
        Controls.Add(terms);

        closeButton = new DialogCloseButton
        {
            AccessibleName = "Close",
            Size = new Size(30, 30),
        };
        closeButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };
        Controls.Add(closeButton);

        resendTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        resendTimer.Tick += (_, _) =>
        {
            secondsRemaining--;
            if (secondsRemaining <= 0)
            {
                resendTimer.Stop();
                countdownActive = false;
                sendCode.Text = "Send code";
                UpdateInteractionState();
                return;
            }

            sendCode.Text = $"Resend in {secondsRemaining}s";
        };

        emailField.Box.TextChanged += (_, _) => UpdateInteractionState();
        codeRow.Box.TextChanged += (_, _) => UpdateInteractionState();
        AcceptButton = continueButton;
        FormClosed += (_, _) => resendTimer.Stop();
        Shown += (_, _) =>
        {
            emailField.Box.Focus();
            emailField.Box.SelectionStart = emailField.Box.TextLength;
        };
        UpdateInteractionState();
        LayoutDialog();
    }

    public string SignedInEmail { get; private set; } = string.Empty;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public RemoteApiClient? AuthenticatedApi { get; set; }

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
        LayoutDialog();
    }

    protected override void OnPaintBackground(PaintEventArgs eventArgs)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
        using var path = AppTheme.RoundedRect(bounds, 12);
        using var brush = new LinearGradientBrush(
            bounds,
            GradientTop,
            Color.White,
            LinearGradientMode.Vertical)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = new[] { GradientTop, GradientMid, Color.White, Color.White },
                Positions = new[] { 0f, 0.20f, 0.60f, 1f },
            },
        };
        graphics.FillPath(brush, path);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
            12);
        using var pen = new Pen(CardBorder);
        eventArgs.Graphics.DrawPath(pen, path);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }

        return base.ProcessCmdKey(ref message, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            resendTimer.Dispose();
            api?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void LayoutDialog()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        if (logo is null ||
            wordmark is null ||
            heading is null ||
            emailField is null ||
            codeRow is null ||
            sendCode is null ||
            status is null ||
            continueButton is null ||
            otherLogin is null ||
            terms is null ||
            closeButton is null)
        {
            return;
        }

        using (var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),
            12))
        {
            var previous = Region;
            Region = new Region(path);
            previous?.Dispose();
        }

        var center = ClientSize.Width / 2;
        const int contentWidth = 278;
        var left = center - contentWidth / 2;
        var logoLeft = center - logoGroupWidth / 2;

        logo.Bounds = new Rectangle(logoLeft, 70, 44, 44);
        wordmark.Bounds = new Rectangle(logoLeft + 54, 70, logoGroupWidth - 54, 44);
        heading.Bounds = new Rectangle(left, 174, contentWidth, 26);
        emailField.Bounds = new Rectangle(left, 211, contentWidth, 30);
        codeRow.Bounds = new Rectangle(left, 260, contentWidth, 30);
        sendCode.Bounds = new Rectangle(165, 0, 105, 29);
        status.Bounds = new Rectangle(left - 24, 294, contentWidth + 48, 18);
        continueButton.Bounds = new Rectangle(left, 336, contentWidth, 34);
        otherLogin.Location = new Point(center - otherLogin.Width / 2, 388);
        terms.Location = new Point(center - terms.Width / 2, 437);
        closeButton.Location = new Point(ClientSize.Width - 39, 9);

        emailField.Box.BackColor = Color.FromArgb(248, 251, 255);
        codeRow.Box.BackColor = Color.FromArgb(252, 253, 255);
    }

    private void UpdateInteractionState()
    {
        var validEmail = TryGetEmail(out _);
        var codeLength = codeRow.Box.Text.Trim().Length;
        continueButton.Enabled = !busy && validEmail && codeLength == 6;
        sendCode.Enabled = !busy && validEmail && !countdownActive;
        if (busy)
        {
            return;
        }

        if (!status.ForeColor.Equals(ErrorText))
        {
            status.Text = countdownActive
                ? "Verification code sent. Check your inbox."
                : string.Empty;
        }
    }

    private async Task SendCodeAsync()
    {
        if (busy || countdownActive)
        {
            return;
        }

        if (!TryGetEmail(out var email))
        {
            SetStatus("Enter a valid email address.", error: true);
            emailField.Box.Focus();
            return;
        }

        busy = true;
        SetStatus("Sending verification code…", error: false);
        UpdateInteractionState();
        try
        {
            api ??= new RemoteApiClient();
            var result = await api.SendEmailLoginCodeAsync(email);
            if (IsDisposed)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.DevelopmentCode))
            {
                codeRow.Box.Text = result.DevelopmentCode;
            }

            SetStatus("Verification code sent. Check your inbox.", error: false);
            countdownActive = true;
            secondsRemaining = 30;
            sendCode.Text = $"Resend in {secondsRemaining}s";
            resendTimer.Start();
            codeRow.Box.Focus();
            codeRow.Box.SelectionStart = codeRow.Box.TextLength;
        }
        catch (RemoteApiException ex)
        {
            SetStatus(ex.Message, error: true);
        }
        catch (HttpRequestException)
        {
            SetStatus("Cannot reach the NexaDesk server.", error: true);
        }
        catch (TaskCanceledException)
        {
            SetStatus("The request timed out. Try again.", error: true);
        }
        finally
        {
            busy = false;
            UpdateInteractionState();
        }
    }

    private async Task ContinueAsync()
    {
        if (busy)
        {
            return;
        }

        if (!TryGetEmail(out var email))
        {
            SetStatus("Enter a valid email address.", error: true);
            emailField.Box.Focus();
            return;
        }

        var code = codeRow.Box.Text.Trim();
        if (code.Length != 6)
        {
            SetStatus("Enter the 6-digit verification code.", error: true);
            codeRow.Box.Focus();
            return;
        }

        busy = true;
        SetStatus("Verifying code…", error: false);
        UpdateInteractionState();
        try
        {
            api ??= new RemoteApiClient();
            var signedInEmail = await api.LoginWithEmailCodeAsync(email, code);
            if (IsDisposed)
            {
                return;
            }

            SignedInEmail = signedInEmail;
            AuthenticatedApi = api;
            api = null;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (RemoteApiException ex)
        {
            SetStatus(ex.Message, error: true);
        }
        catch (HttpRequestException)
        {
            SetStatus("Cannot reach the NexaDesk server.", error: true);
        }
        catch (TaskCanceledException)
        {
            SetStatus("The request timed out. Try again.", error: true);
        }
        finally
        {
            busy = false;
            UpdateInteractionState();
        }
    }

    private bool TryGetEmail(out string email)
    {
        email = emailField.Box.Text.Trim();
        return email.Length <= 254 &&
            MailAddress.TryCreate(email, out var address) &&
            string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase);
    }

    private void SetStatus(string text, bool error)
    {
        status.Text = text;
        status.ForeColor = error ? ErrorText : MutedText;
    }

    private static void AddLink(LinkLabel label, string text, int start, string target)
    {
        var index = label.Text.IndexOf(text, start, StringComparison.Ordinal);
        if (index < 0)
        {
            return;
        }

        label.Links.Add(index, text.Length, target);
        label.LinkClicked += (_, eventArgs) =>
        {
            if (eventArgs.Link?.LinkData is not string path)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(
                    $"https://nexa-remote.cslink.web.id/{path}")
                {
                    UseShellExecute = true,
                });
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        };
    }
}

internal sealed class UnderlineField : Panel
{
    private readonly Color normalLine = Color.FromArgb(209, 213, 219);

    public UnderlineField(string placeholder)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;

        Box = new PlaceholderTextBox
        {
            BackColor = Color.FromArgb(248, 251, 255),
            BorderStyle = BorderStyle.None,
            Font = AppTheme.Font(10.2f),
            ForeColor = AppTheme.HomeText,
            Location = new Point(0, 2),
            MaxLength = 254,
            Placeholder = placeholder,
        };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
        Height = 30;
        Box.Width = Math.Max(20, Width - 2);
    }

    public PlaceholderTextBox Box { get; }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        if (Box is null)
        {
            return;
        }

        Box.Width = Math.Max(20, Width - 2);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        using var brush = new SolidBrush(Box.Focused ? AppTheme.HomeAccent : normalLine);
        eventArgs.Graphics.FillRectangle(brush, 0, Height - 1, Width, 1);
    }
}

internal sealed class UnderlineCodeRow : Panel
{
    private readonly Color normalLine = Color.FromArgb(209, 213, 219);

    public UnderlineCodeRow()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;

        Box = new PlaceholderTextBox
        {
            BackColor = Color.FromArgb(252, 253, 255),
            BorderStyle = BorderStyle.None,
            Font = AppTheme.Font(10.2f),
            ForeColor = AppTheme.HomeText,
            Location = new Point(0, 2),
            MaxLength = 6,
            Placeholder = "Verification code",
            Width = 150,
        };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
        Height = 30;
    }

    public PlaceholderTextBox Box { get; }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        using var line = new SolidBrush(Box.Focused ? AppTheme.HomeAccent : normalLine);
        eventArgs.Graphics.FillRectangle(line, 0, Height - 1, Width, 1);
        using var divider = new SolidBrush(Color.FromArgb(229, 231, 235));
        eventArgs.Graphics.FillRectangle(divider, 159, 3, 1, Height - 8);
    }
}

internal sealed class PlaceholderTextBox : TextBox
{
    private const int PaintMessage = 0x000F;

    private string placeholder = string.Empty;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Placeholder
    {
        get => placeholder;
        set
        {
            placeholder = value ?? string.Empty;
            Invalidate();
        }
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg != PaintMessage ||
            placeholder.Length == 0 ||
            TextLength != 0 ||
            ClientRectangle.Width <= 0)
        {
            return;
        }

        using var graphics = Graphics.FromHwnd(Handle);
        var bounds = ClientRectangle;
        bounds.Offset(1, 0);
        TextRenderer.DrawText(
            graphics,
            placeholder,
            Font,
            bounds,
            Color.FromArgb(156, 163, 175),
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine);
    }

    protected override void OnTextChanged(EventArgs eventArgs)
    {
        base.OnTextChanged(eventArgs);
        Invalidate();
    }
}

internal sealed class DialogCloseButton : Control
{
    private bool hovering;

    public DialogCloseButton()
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
        if (hovering)
        {
            using var hover = new SolidBrush(Color.FromArgb(232, 240, 250));
            graphics.FillEllipse(hover, 0, 0, Width - 1, Height - 1);
        }

        using var pen = new Pen(Color.FromArgb(33, 34, 38), 1.3f);
        var inset = 10;
        graphics.DrawLine(pen, inset, inset, Width - inset - 1, Height - inset - 1);
        graphics.DrawLine(pen, Width - inset - 1, inset, inset, Height - inset - 1);
    }
}
