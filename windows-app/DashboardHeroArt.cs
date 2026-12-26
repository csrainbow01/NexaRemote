using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace NexaRemote.App;

internal sealed class DashboardHeroArt : Control
{
    private readonly Image? brandMark;

    public DashboardHeroArt()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        brandMark = LoadBrandMark();
    }

    private static Image? LoadBrandMark()
    {
        try
        {
            using var stream = typeof(DashboardHeroArt).Assembly.GetManifestResourceStream(
                "NexaRemote.App.Assets.splash-icon.png");
            if (stream is null)
            {
                return null;
            }

            using var source = new Bitmap(stream);
            var mark = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            for (var y = 0; y < source.Height; y++)
            {
                for (var x = 0; x < source.Width; x++)
                {
                    var pixel = source.GetPixel(x, y);
                    var brightness = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    var alpha = brightness <= 50
                        ? 0
                        : Math.Min(255, (brightness - 48) * 3);
                    mark.SetPixel(x, y, Color.FromArgb(alpha, pixel.R, pixel.G, pixel.B));
                }
            }

            return mark;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return null;
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? Color.White);
        if (Width <= 1 || Height <= 1)
        {
            return;
        }

        var bounds = new RectangleF(0, 0, Width, Height);
        using var heroPath = TopRoundedRect(bounds, 8);
        var previousClip = graphics.Clip;
        graphics.SetClip(heroPath, CombineMode.Intersect);
        using (var background = new LinearGradientBrush(
            new RectangleF(-30, -60, Width + 60, Height + 120),
            Color.FromArgb(4, 5, 10),
            Color.FromArgb(10, 9, 26),
            12f))
        {
            graphics.FillPath(background, heroPath);
        }

        DrawGlow(
            graphics,
            new RectangleF(Width * 0.49f, -Height * 0.62f, Width * 0.78f, Height * 1.40f),
            Color.FromArgb(56, 37, 99, 235));
        DrawGlow(
            graphics,
            new RectangleF(Width * 0.22f, Height * 0.40f, Width * 0.76f, Height * 0.98f),
            Color.FromArgb(58, 109, 40, 217));
        DrawGlow(
            graphics,
            new RectangleF(-Width * 0.24f, Height * 0.02f, Width * 0.66f, Height * 0.92f),
            Color.FromArgb(26, 14, 165, 233));

        DrawSweep(
            graphics,
            new PointF(-30, Height * 0.92f),
            new PointF(Width * 0.18f, Height * 0.92f),
            new PointF(Width * 0.49f, -Height * 0.12f),
            new PointF(Width * 0.78f, -Height * 0.30f),
            Color.FromArgb(30, 139, 92, 246),
            1.1f);
        DrawSweep(
            graphics,
            new PointF(-10, Height * 0.34f),
            new PointF(Width * 0.30f, Height * 0.05f),
            new PointF(Width * 0.54f, Height * 0.98f),
            new PointF(Width * 0.81f, Height * 1.18f),
            Color.FromArgb(24, 96, 165, 250),
            1f);
        DrawSweep(
            graphics,
            new PointF(Width * 0.31f, -20),
            new PointF(Width * 0.44f, Height * 0.36f),
            new PointF(Width * 0.56f, Height * 0.84f),
            new PointF(Width * 0.74f, Height * 1.16f),
            Color.FromArgb(18, 196, 181, 253),
            0.9f);

        DrawRibbon(
            graphics,
            new PointF(-24, Height * 1.05f),
            new PointF(Width * 0.34f, Height * 1.00f),
            new PointF(Width * 0.68f, Height * 0.22f),
            new PointF(Width + 28, -Height * 0.20f));

        var stars = new (float X, float Y, float Size, int Alpha)[]
        {
            (0.10f, 0.22f, 1.1f, 82),
            (0.17f, 0.68f, 1.3f, 68),
            (0.23f, 0.41f, 0.9f, 76),
            (0.30f, 0.14f, 0.8f, 92),
            (0.43f, 0.82f, 1.0f, 62),
            (0.62f, 0.11f, 1.0f, 74),
            (0.71f, 0.76f, 0.9f, 60),
            (0.82f, 0.25f, 1.2f, 68),
            (0.89f, 0.47f, 0.9f, 62),
            (0.94f, 0.70f, 1.0f, 70),
        };
        foreach (var star in stars)
        {
            using var brush = new SolidBrush(Color.FromArgb(star.Alpha, 226, 232, 255));
            graphics.FillEllipse(
                brush,
                Width * star.X,
                Height * star.Y,
                star.Size,
                star.Size);
        }

        DrawGlow(
            graphics,
            new RectangleF(Width / 2f - 106, 54, 212, 128),
            Color.FromArgb(30, 191, 219, 254));
        if (brandMark is not null)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(
                brandMark,
                new Rectangle(Width / 2 - 29, 99, 58, 58));
        }
        else
        {
            using var fallbackFont = AppTheme.IconFont(32f);
            TextRenderer.DrawText(
                graphics,
                "\uE7F4",
                fallbackFont,
                new Rectangle(0, 99, Width, 58),
                Color.FromArgb(196, 181, 253),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }

        TextRenderer.DrawText(
            graphics,
            "N E X A D E S K",
            AppTheme.Font(4.1f, FontStyle.Bold),
            new Rectangle(0, 156, Width, 14),
            Color.FromArgb(150, 203, 213, 225),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);

        graphics.Clip = previousClip;
    }

    private static void DrawRibbon(
        Graphics graphics,
        PointF start,
        PointF controlOne,
        PointF controlTwo,
        PointF end)
    {
        using var path = new GraphicsPath();
        path.AddBezier(start, controlOne, controlTwo, end);
        using var gradient = new LinearGradientBrush(
            new PointF(start.X, start.Y + 4),
            new PointF(end.X, end.Y),
            Color.FromArgb(216, 124, 58, 237),
            Color.FromArgb(238, 59, 130, 246));
        gradient.InterpolationColors = new ColorBlend
        {
            Colors =
            [
                Color.FromArgb(210, 124, 58, 237),
                Color.FromArgb(236, 59, 130, 246),
                Color.FromArgb(226, 103, 232, 249),
            ],
            Positions = [0f, 0.62f, 1f],
        };
        using var halo = new Pen(Color.FromArgb(22, 96, 165, 250), 7f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawPath(halo, path);
        using var core = new Pen(gradient, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawPath(core, path);

        using var echoPath = new GraphicsPath();
        echoPath.AddBezier(
            new PointF(start.X + 7, start.Y + 6),
            new PointF(controlOne.X + 7, controlOne.Y + 6),
            new PointF(controlTwo.X + 6, controlTwo.Y + 7),
            new PointF(end.X + 5, end.Y + 8));
        using var echo = new Pen(Color.FromArgb(72, 147, 197, 253), 1f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawPath(echo, echoPath);
    }

    private static void DrawSweep(
        Graphics graphics,
        PointF start,
        PointF controlOne,
        PointF controlTwo,
        PointF end,
        Color color,
        float thickness)
    {
        using var path = new GraphicsPath();
        path.AddBezier(start, controlOne, controlTwo, end);
        using var pen = new Pen(color, thickness)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawPath(pen, path);
    }

    private static void DrawGlow(Graphics graphics, RectangleF bounds, Color centerColor)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(bounds);
        var surround = new Color[path.PointCount];
        for (var index = 0; index < surround.Length; index++)
        {
            surround[index] = Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B);
        }

        using var brush = new PathGradientBrush(path)
        {
            CenterColor = centerColor,
            SurroundColors = surround,
        };
        graphics.FillPath(brush, path);
    }

    private static GraphicsPath TopRoundedRect(RectangleF bounds, float radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddLine(bounds.Left + radius, bounds.Top, bounds.Right - radius, bounds.Top);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddLine(bounds.Right, bounds.Bottom, bounds.Left, bounds.Bottom);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            brandMark?.Dispose();
        }

        base.Dispose(disposing);
    }
}
