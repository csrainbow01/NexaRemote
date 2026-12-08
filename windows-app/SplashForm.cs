using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class SplashForm : Form
{
    private readonly Image? icon;
    private readonly Image? wordmark;
    private float progress;

    public SplashForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        BackColor = AppTheme.Sidebar;
        ClientSize = new Size(430, 220);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        Text = "Nexa Remote";
        TopMost = true;

        icon = LoadImage("NexaRemote.App.Assets.splash-icon.png");
        wordmark = LoadImage("NexaRemote.App.Assets.splash-wordmark.png");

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
        using (var background = new LinearGradientBrush(
                   ClientRectangle,
                   Color.FromArgb(12, 24, 43),
                   Color.FromArgb(23, 76, 128),
                   42f))
        {
            graphics.FillRectangle(background, ClientRectangle);
        }

        if (icon is not null)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var iconPath = AppTheme.RoundedRect(
                new RectangleF(32, 62, 92, 92),
                22);
            var state = graphics.Save();
            graphics.SetClip(iconPath);
            graphics.DrawImage(icon, new Rectangle(32, 62, 92, 92));
            graphics.Restore(state);
        }

        if (wordmark is not null)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(wordmark, new Rectangle(142, 70, 252, 92));
        }

        var track = new Rectangle(32, 182, ClientSize.Width - 64, 4);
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
            icon?.Dispose();
            wordmark?.Dispose();
        }

        base.Dispose(disposing);
    }
}
