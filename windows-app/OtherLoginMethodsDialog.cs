using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal enum OtherLoginChoice
{
    None,
    Google,
    Email,
    GitHub,
}

internal sealed class OtherLoginMethodsDialog : Form
{
    private static readonly Color MutedText = Color.FromArgb(107, 114, 128);
    private static readonly Color LinkBlue = Color.FromArgb(37, 99, 235);
    private static readonly Color GradientTop = Color.FromArgb(228, 241, 255);
    private static readonly Color GradientMid = Color.FromArgb(240, 247, 255);
    private static readonly Color CardBorder = Color.FromArgb(217, 229, 245);

    private readonly GetStartedIllustration illustration;
    private readonly Label bulletOne;
    private readonly Label bulletTwo;
    private readonly ProviderButton googleButton;
    private readonly ProviderButton emailButton;
    private readonly ProviderButton githubButton;
    private readonly LinkLabel terms;
    private readonly ConsentCheckBox consent;
    private readonly DialogCloseButton closeButton;

    public OtherLoginMethodsDialog(bool shareAnonymousUsage)
    {
        Text = "NexaDesk";
        AccessibleName = "NexaDesk other sign-in methods";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(680, 480);
        BackColor = Color.White;
        DoubleBuffered = true;
        KeyPreview = true;
        Font = AppTheme.Font(9.5f);

        illustration = new GetStartedIllustration
        {
            BackColor = Color.Transparent,
            Size = new Size(400, 250),
        };
        Controls.Add(illustration);

        bulletOne = CreateBullet("•  Access devices anywhere with one account. No codes needed.");
        Controls.Add(bulletOne);
        bulletTwo = CreateBullet("•  Fast and secure file transfer across platforms.");
        Controls.Add(bulletTwo);

        googleButton = new ProviderButton(SignInProvider.Google, "Google")
        {
            Size = new Size(150, 40),
        };
        googleButton.Click += (_, _) => Choose(OtherLoginChoice.Google);
        Controls.Add(googleButton);

        emailButton = new ProviderButton(SignInProvider.Email, "Email")
        {
            Size = new Size(150, 40),
        };
        emailButton.Click += (_, _) => Choose(OtherLoginChoice.Email);
        Controls.Add(emailButton);

        githubButton = new ProviderButton(SignInProvider.GitHub, "GitHub")
        {
            Size = new Size(150, 40),
        };
        githubButton.Click += (_, _) => Choose(OtherLoginChoice.GitHub);
        Controls.Add(githubButton);

        terms = new LinkLabel
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.5f),
            ForeColor = MutedText,
            LinkBehavior = LinkBehavior.AlwaysUnderline,
            LinkColor = LinkBlue,
            Text = "By continuing, you agree to our Terms of Service and Privacy Policy.",
            TextAlign = ContentAlignment.MiddleCenter,
            VisitedLinkColor = LinkBlue,
        };
        AddLink(terms, "Terms of Service", "terms.html");
        AddLink(terms, "Privacy Policy", "privacy.html");
        Controls.Add(terms);

        consent = new ConsentCheckBox
        {
            Checked = shareAnonymousUsage,
            LineOne = "Help improve NexaDesk. Share anonymous data on the apps used during remote",
            LineTwoPrefix = "sessions. You can change this in Settings at any time. ",
            LinkText = "Learn more",
            Size = new Size(500, 38),
        };
        consent.LearnMoreClicked += (_, _) => OpenSitePage("privacy.html");
        Controls.Add(consent);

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

        Shown += (_, _) => ActiveControl = null;
        LayoutDialog();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public OtherLoginChoice Choice { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShareAnonymousUsage => consent.Checked;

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

    private void LayoutDialog()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        if (illustration is null ||
            bulletOne is null ||
            bulletTwo is null ||
            googleButton is null ||
            emailButton is null ||
            githubButton is null ||
            terms is null ||
            consent is null ||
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
        illustration.Bounds = new Rectangle(center - 200, 8, 400, 250);
        bulletOne.Bounds = new Rectangle(center - 225, 266, 450, 20);
        bulletTwo.Bounds = new Rectangle(center - 225, 288, 450, 20);
        googleButton.Location = new Point(center - 235, 314);
        emailButton.Location = new Point(center - 75, 314);
        githubButton.Location = new Point(center + 85, 314);
        terms.Bounds = new Rectangle(center - 235, 370, 470, 20);
        consent.Location = new Point(center - 250, 398);
        closeButton.Location = new Point(ClientSize.Width - 39, 9);
    }

    private static Label CreateBullet(string text)
    {
        var label = AppTheme.Label(text, 9.4f, MutedText, autoSize: false);
        label.BackColor = Color.Transparent;
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    private void Choose(OtherLoginChoice choice)
    {
        Choice = choice;
        DialogResult = DialogResult.OK;
        Close();
    }

    private static void AddLink(LinkLabel label, string text, string target)
    {
        var index = label.Text.IndexOf(text, StringComparison.Ordinal);
        if (index < 0)
        {
            return;
        }

        label.Links.Add(index, text.Length, target);
        label.LinkClicked += (_, eventArgs) =>
        {
            if (eventArgs.Link?.LinkData is string path)
            {
                OpenSitePage(path);
            }
        };
    }

    private static void OpenSitePage(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                $"https://nexa-remote.cslink.web.id/{path}")
            {
                UseShellExecute = true,
            });
        }
        catch (Win32Exception)
        {
        }
    }
}
