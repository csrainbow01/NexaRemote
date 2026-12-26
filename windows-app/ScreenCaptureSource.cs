using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NexaRemote.App;

// Captures the primary display at the streamed resolution. DXGI Desktop
// Duplication is tried first; if it is unavailable or fails at runtime the
// source falls back to GDI CopyFromScreen and retries DXGI every few seconds.
internal sealed class ScreenCaptureSource : IDisposable
{
    private const int CursorShowing = 0x0001;
    private const int DiNormal = 0x0003;
    private const int SmCxCursor = 13;
    private const int SmCyCursor = 14;
    private const int DxgiRetryIntervalMs = 5000;

    private readonly Rectangle sourceBounds;
    private readonly ScreenFrameScaler scaler;
    private Bitmap? source;
    private Graphics? sourceGraphics;
    private Bitmap? target;
    private Graphics? targetGraphics;
    private DxgiScreenCapture? dxgi;
    private long nextDxgiRetryMs;
    private bool disposed;

    public ScreenCaptureSource(int maximumWidth = 1280)
    {
        sourceBounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException("Layar utama Windows tidak ditemukan.");
        if (sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
        {
            throw new InvalidOperationException("Ukuran layar utama tidak valid.");
        }

        var scale = Math.Min(1d, maximumWidth / (double)sourceBounds.Width);
        var width = Math.Max(2, (int)Math.Round(sourceBounds.Width * scale));
        var height = Math.Max(2, (int)Math.Round(sourceBounds.Height * scale));
        width &= ~1;
        height &= ~1;
        Width = width;
        Height = height;
        scaler = new ScreenFrameScaler(sourceBounds.Width, sourceBounds.Height, width, height);
    }

    public int Width { get; }

    public int Height { get; }

    public double Scale => Width / (double)sourceBounds.Width;

    public string CapturePath => dxgi is not null ? "DXGI" : "GDI";

    // Initializes the capture backend ahead of the streaming loop so one-time
    // device/duplication setup is not measured as a per-frame capture cost.
    public void WarmUp()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureDxgi();
    }

    public Bitmap Capture()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureTarget();
        if (EnsureDxgi())
        {
            try
            {
                dxgi!.CaptureBitmap(target!);
                if (!dxgi.CursorBaked)
                {
                    DrawCursor(targetGraphics!);
                }

                return target!;
            }
            catch (Exception ex) when (IsRecoverableCaptureError(ex))
            {
                DropDxgi();
            }
        }

        return CaptureGdi();
    }

    public void CaptureNv12(byte[] destination)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length < Width * Height * 3 / 2)
        {
            throw new ArgumentException("The NV12 destination buffer is too small.", nameof(destination));
        }

        if (EnsureDxgi())
        {
            try
            {
                unsafe
                {
                    fixed (byte* pointer = destination)
                    {
                        dxgi!.CaptureNv12((IntPtr)pointer);
                    }
                }

                return;
            }
            catch (Exception ex) when (IsRecoverableCaptureError(ex))
            {
                DropDxgi();
            }
        }

        var frame = CaptureGdi();
        var bits = frame.LockBits(
            new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppRgb);
        try
        {
            unsafe
            {
                fixed (byte* pointer = destination)
                {
                    Nv12Converter.BgraToNv12(
                        bits.Scan0,
                        bits.Stride,
                        frame.Width,
                        frame.Height,
                        (IntPtr)pointer);
                }
            }
        }
        finally
        {
            frame.UnlockBits(bits);
        }
    }

    private bool EnsureDxgi()
    {
        if (dxgi is not null)
        {
            return true;
        }

        var now = Environment.TickCount64;
        if (now < nextDxgiRetryMs)
        {
            return false;
        }

        var created = DxgiScreenCapture.TryCreate(sourceBounds, Width, Height, scaler);
        if (created is null)
        {
            nextDxgiRetryMs = now + DxgiRetryIntervalMs;
            return false;
        }

        dxgi = created;
        return true;
    }

    private void DropDxgi()
    {
        dxgi?.Dispose();
        dxgi = null;
        nextDxgiRetryMs = Environment.TickCount64 + DxgiRetryIntervalMs;
    }

    private void EnsureTarget()
    {
        if (target is not null)
        {
            return;
        }

        target = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        targetGraphics = Graphics.FromImage(target);
        targetGraphics.CompositingMode = CompositingMode.SourceCopy;
        targetGraphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        targetGraphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        targetGraphics.SmoothingMode = SmoothingMode.None;
    }

    private void EnsureSource()
    {
        if (source is not null)
        {
            return;
        }

        source = new Bitmap(sourceBounds.Width, sourceBounds.Height, PixelFormat.Format32bppRgb);
        sourceGraphics = Graphics.FromImage(source);
    }

    private Bitmap CaptureGdi()
    {
        EnsureTarget();
        EnsureSource();
        sourceGraphics!.CopyFromScreen(
            sourceBounds.Location,
            Point.Empty,
            sourceBounds.Size,
            CopyPixelOperation.SourceCopy);
        targetGraphics!.DrawImage(
            source!,
            new Rectangle(0, 0, Width, Height),
            0,
            0,
            source!.Width,
            source.Height,
            GraphicsUnit.Pixel);
        DrawCursor(targetGraphics);
        return target!;
    }

    private static bool IsRecoverableCaptureError(Exception exception) =>
        exception is not OutOfMemoryException and not StackOverflowException;

    private void DrawCursor(Graphics graphics)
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

        var scale = Scale;
        var x = (int)Math.Round((cursorInfo.ptScreenPos.X - sourceBounds.X) * scale);
        var y = (int)Math.Round((cursorInfo.ptScreenPos.Y - sourceBounds.Y) * scale);
        if (x < -cursorWidth || y < -cursorHeight || x > Width || y > Height)
        {
            return;
        }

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

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        dxgi?.Dispose();
        dxgi = null;
        targetGraphics?.Dispose();
        target?.Dispose();
        sourceGraphics?.Dispose();
        source?.Dispose();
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
        int cyHeight,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
