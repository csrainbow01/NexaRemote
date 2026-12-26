using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class SplashForm : Form
{
    private readonly Image? logo;
    private float progress;

    public SplashForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(19, 30, 48);
        ClientSize = new Size(520, 400);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        Text = "NexaDesk";
        TopMost = true;

        logo = LoadImage("NexaRemote.App.Assets.splash-logo.png");

        Paint += PaintSplash;
        Resize += (_, _) => UpdateRegion();
        UpdateRegion();
    }

    private static Image? LoadImage(string resourceName)
    {
        try
        {
            using var stream = typeof(SplashForm).Assembly.GetManifestResourceStream(resourceName);
            return stream is null ? null : Image.FromStream(stream);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return null;
        }
    }

    public void PumpUntil(int minimumMilliseconds = 300)
    {
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < minimumMilliseconds)
        {
            var cycle = (Environment.TickCount64 - started) % 1400 / 1400f;
            progress = 0.06f + cycle * 0.88f;
            Invalidate();
            Update();
            Application.DoEvents();
            Thread.Sleep(16);
        }

        progress = 1f;
        Invalidate();
        Update();
        Application.DoEvents();
    }

    private void PaintSplash(object? sender, PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        if (logo is not null)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(logo, new Rectangle(110, 24, 300, 295));
        }
        else
        {
            using var fallbackFont = new Font("Segoe UI", 22f, FontStyle.Bold);
            TextRenderer.DrawText(
                graphics,
                "NexaDesk",
                fallbackFont,
                new Rectangle(0, 90, ClientSize.Width, 60),
                Color.FromArgb(244, 248, 255),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        var track = new Rectangle(48, 348, ClientSize.Width - 96, 4);
        using (var trackBrush = new SolidBrush(Color.FromArgb(52, 74, 104)))
        {
            graphics.FillRectangle(trackBrush, track);
        }

        var filledWidth = Math.Max(8, (int)(track.Width * Math.Clamp(progress, 0f, 1f)));
        using var fillBrush = new SolidBrush(Color.FromArgb(45, 212, 191));
        graphics.FillRectangle(fillBrush, new Rectangle(track.X, track.Y, filledWidth, track.Height));
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width, Height),
            18);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            logo?.Dispose();
        }

        base.Dispose(disposing);
    }
}
