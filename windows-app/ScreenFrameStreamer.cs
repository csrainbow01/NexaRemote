using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NexaRemote.App;

internal static class ScreenFrameStreamer
{
    private const int MaximumWidth = 1280;
    private const int FrameIntervalMs = 83;
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private const int CursorShowing = 0x0001;
    private const int DiNormal = 0x0003;
    private const int SmCxCursor = 13;
    private const int SmCyCursor = 14;

    public static async Task StreamAsync(
        HostShareConnection connection,
        HostScreenShareForm notice,
        CancellationToken cancellationToken)
    {
        var bounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException("Layar utama Windows tidak ditemukan.");
        var scale = Math.Min(1d, MaximumWidth / (double)bounds.Width);
        var width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var encoder = ImageCodecInfo.GetImageEncoders()
            .First(value => value.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 50L);

        var statusWindowStarted = Environment.TickCount64;
        var framesInWindow = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var frameStarted = Environment.TickCount64;
            using var payload = await Task.Run(
                () => CaptureFrame(bounds, width, height, scale, encoder, parameters),
                cancellationToken);
            if (payload.Length > MaximumFrameBytes)
            {
                throw new InvalidOperationException("Frame layar melebihi batas ukuran yang diizinkan.");
            }

            await connection.SendFrameAsync(
                payload.GetBuffer().AsMemory(0, (int)payload.Length),
                cancellationToken);

            framesInWindow++;
            var now = Environment.TickCount64;
            if (now - statusWindowStarted >= 1000)
            {
                var actualFps = framesInWindow * 1000d / (now - statusWindowStarted);
                notice.SetStatus(
                    $"Berbagi aktif · {width} × {height} · ±{Math.Max(1, (int)Math.Round(actualFps))} fps");
                framesInWindow = 0;
                statusWindowStarted = now;
            }

            var elapsed = Environment.TickCount64 - frameStarted;
            var delay = FrameIntervalMs - elapsed;
            if (delay > 0)
            {
                await Task.Delay((int)delay, cancellationToken);
            }
        }
    }

    private static MemoryStream CaptureFrame(
        Rectangle bounds,
        int width,
        int height,
        double scale,
        ImageCodecInfo encoder,
        EncoderParameters parameters)
    {
        using var frame = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.CopyFromScreen(
                bounds.Location,
                Point.Empty,
                bounds.Size,
                CopyPixelOperation.SourceCopy);
            DrawCursor(graphics, bounds, scale);
        }

        var payload = new MemoryStream();
        try
        {
            frame.Save(payload, encoder, parameters);
            payload.Position = 0;
            return payload;
        }
        catch
        {
            payload.Dispose();
            throw;
        }
    }

    private static void DrawCursor(Graphics graphics, Rectangle screenBounds, double scale)
    {
        var cursorInfo = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref cursorInfo) ||
            (cursorInfo.flags & CursorShowing) == 0 ||
            cursorInfo.hCursor == IntPtr.Zero)
        {
            return;
        }

        var cursorWidth = GetSystemMetrics(SmCxCursor);
        var cursorHeight = GetSystemMetrics(SmCyCursor);
        if (cursorWidth <= 0)
        {
            cursorWidth = 32;
        }
        if (cursorHeight <= 0)
        {
            cursorHeight = 32;
        }

        var x = (int)Math.Round((cursorInfo.ptScreenPos.X - screenBounds.X) * scale);
        var y = (int)Math.Round((cursorInfo.ptScreenPos.Y - screenBounds.Y) * scale);
        if (GetIconInfo(cursorInfo.hCursor, out var iconInfo))
        {
            try
            {
                x -= (int)Math.Round(iconInfo.xHotspot * scale);
                y -= (int)Math.Round(iconInfo.yHotspot * scale);
            }
            finally
            {
                if (iconInfo.hbmColor != IntPtr.Zero)
                {
                    DeleteObject(iconInfo.hbmColor);
                }
                if (iconInfo.hbmMask != IntPtr.Zero)
                {
                    DeleteObject(iconInfo.hbmMask);
                }
            }
        }

        var hdc = graphics.GetHdc();
        try
        {
            DrawIconEx(
                hdc,
                x,
                y,
                cursorInfo.hCursor,
                Math.Max(1, (int)Math.Round(cursorWidth * scale)),
                Math.Max(1, (int)Math.Round(cursorHeight * scale)),
                0,
                IntPtr.Zero,
                DiNormal);
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO cursorInfo);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr icon, out ICONINFO iconInfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
