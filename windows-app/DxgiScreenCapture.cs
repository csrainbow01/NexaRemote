using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace NexaRemote.App;

// Desktop Duplication capture path. DXGI hands over the composed desktop as a
// GPU texture that is copied into one reusable staging texture and then scaled
// and converted straight into NV12 by ScreenFrameScaler. This replaces the GDI
// CopyFromScreen readback that limited streaming to roughly 12 fps on 1080p
// hosts. Physical outputs exclude the mouse cursor from duplicated frames, so
// the cursor is composited into the NV12 frame for those outputs only; indirect
// (virtual) outputs already contain it.
internal sealed unsafe class DxgiScreenCapture : IDisposable
{
    private const int FirstFrameTimeoutMs = 500;
    private const int DrainLimit = 4;
    private const int MaxCursorPatchSize = 1024;
    private const int CursorShowing = 0x0001;
    private const int DiNormal = 0x0003;
    private const int SmCxCursor = 13;
    private const int SmCyCursor = 14;

    private readonly IDXGIFactory4 factory = null!;
    private readonly IDXGIAdapter1 adapter = null!;
    private readonly IDXGIOutput output = null!;
    private readonly IDXGIOutput1 output1 = null!;
    private readonly ID3D11Device device = null!;
    private readonly ID3D11DeviceContext context = null!;
    private readonly IDXGIOutputDuplication duplication = null!;
    private readonly ID3D11Texture2D staging = null!;
    private readonly ScreenFrameScaler scaler;
    private readonly Rectangle sourceBounds;
    private readonly int targetWidth;
    private readonly int targetHeight;
    private readonly double scale;
    private IntPtr mappedPointer;
    private int mappedRowPitch;
    private bool stagingMapped;
    private IntPtr cursorDib;
    private IntPtr cursorDc;
    private IntPtr cursorBits;
    private IntPtr cursorPreviousBitmap;
    private int cursorDibWidth;
    private int cursorDibHeight;
    private bool disposed;

    private DxgiScreenCapture(Rectangle sourceBounds, int targetWidth, int targetHeight, ScreenFrameScaler scaler)
    {
        this.sourceBounds = sourceBounds;
        this.targetWidth = targetWidth;
        this.targetHeight = targetHeight;
        this.scaler = scaler;
        scale = targetWidth / (double)sourceBounds.Width;

        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory4>();
            FindOutput(factory, sourceBounds, out adapter, out output, out output1);

            var levels = new[]
            {
                FeatureLevel.Level_11_0,
                FeatureLevel.Level_10_1,
                FeatureLevel.Level_10_0,
            };
            D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                levels,
                out var createdDevice).CheckError();
            device = createdDevice ?? throw new InvalidOperationException("DXGI device creation returned no device.");
            context = device.ImmediateContext;
            duplication = output1.DuplicateOutput(device);

            var description = output.Description;
            var rect = description.DesktopCoordinates;
            var sourceWidth = rect.Right - rect.Left;
            var sourceHeight = rect.Bottom - rect.Top;
            if (sourceWidth != sourceBounds.Width || sourceHeight != sourceBounds.Height)
            {
                throw new InvalidOperationException("DXGI output bounds do not match the primary screen.");
            }

            staging = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)sourceWidth,
                Height = (uint)sourceHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
            });

            CursorBaked = DisplayConfigPrimarySwitch.IsIndirectOutput(description.DeviceName);

            if (!AcquireNewFrames(FirstFrameTimeoutMs))
            {
                throw new TimeoutException("DXGI did not deliver a desktop frame in time.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool CursorBaked { get; }

    public static DxgiScreenCapture? TryCreate(
        Rectangle sourceBounds,
        int targetWidth,
        int targetHeight,
        ScreenFrameScaler scaler)
    {
        try
        {
            return new DxgiScreenCapture(sourceBounds, targetWidth, targetHeight, scaler);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public void CaptureNv12(IntPtr destination)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        AcquireNewFrames(0);
        scaler.ScaleToNv12(mappedPointer, mappedRowPitch, destination);
        if (!CursorBaked)
        {
            DrawCursorNv12(destination);
        }
    }

    public void CaptureBitmap(Bitmap target)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (target.Width != targetWidth || target.Height != targetHeight)
        {
            throw new ArgumentException("Bitmap size does not match the capture size.", nameof(target));
        }

        AcquireNewFrames(0);
        var bits = target.LockBits(
            new Rectangle(0, 0, target.Width, target.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppRgb);
        try
        {
            scaler.ScaleBgra(mappedPointer, mappedRowPitch, bits.Scan0, bits.Stride);
        }
        finally
        {
            target.UnlockBits(bits);
        }
    }

    private static void FindOutput(
        IDXGIFactory4 factory,
        Rectangle sourceBounds,
        out IDXGIAdapter1 bestAdapter,
        out IDXGIOutput bestOutput,
        out IDXGIOutput1 bestOutput1)
    {
        var primaryDeviceName = Screen.PrimaryScreen?.DeviceName ?? string.Empty;
        IDXGIAdapter1? selectedAdapter = null;
        IDXGIOutput? selectedOutput = null;
        IDXGIOutput1? selectedOutput1 = null;
        var bestRank = 0;

        for (uint adapterIndex = 0; ; adapterIndex++)
        {
            if (factory.EnumAdapters1(adapterIndex, out var candidateAdapter).Failure)
            {
                break;
            }

            var adapterKept = false;
            for (uint outputIndex = 0; ; outputIndex++)
            {
                if (candidateAdapter.EnumOutputs(outputIndex, out var candidateOutput).Failure)
                {
                    break;
                }

                var description = candidateOutput.Description;
                var rect = description.DesktopCoordinates;
                var bounds = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                var nameMatch = primaryDeviceName.Length > 0 &&
                    string.Equals(description.DeviceName, primaryDeviceName, StringComparison.OrdinalIgnoreCase);
                // Prefer the output Windows names as the primary display; fall
                // back to the matching desktop rectangle when names differ.
                var rank = nameMatch ? 2 : description.AttachedToDesktop && bounds == sourceBounds ? 1 : 0;
                if (rank == 0 || rank <= bestRank)
                {
                    candidateOutput.Dispose();
                    continue;
                }

                var candidateOutput1 = candidateOutput.QueryInterface<IDXGIOutput1>();
                selectedOutput1?.Dispose();
                selectedOutput?.Dispose();
                selectedAdapter?.Dispose();
                selectedAdapter = candidateAdapter;
                selectedOutput = candidateOutput;
                selectedOutput1 = candidateOutput1;
                bestRank = rank;
                adapterKept = true;
                if (rank == 2)
                {
                    break;
                }
            }

            if (!adapterKept)
            {
                candidateAdapter.Dispose();
            }

            if (bestRank == 2)
            {
                break;
            }
        }

        if (selectedAdapter is null || selectedOutput is null || selectedOutput1 is null)
        {
            selectedOutput1?.Dispose();
            selectedOutput?.Dispose();
            selectedAdapter?.Dispose();
            throw new InvalidOperationException("No DXGI output matches the primary display.");
        }

        bestAdapter = selectedAdapter;
        bestOutput = selectedOutput;
        bestOutput1 = selectedOutput1;
    }

    private bool AcquireNewFrames(int timeoutMs)
    {
        var captured = false;
        for (var attempt = 0; attempt < DrainLimit; attempt++)
        {
            var waitMs = attempt == 0 ? Math.Max(0, timeoutMs) : 0;
            var result = duplication.AcquireNextFrame((uint)waitMs, out _, out var resource);
            if (result.Failure)
            {
                if (result == Vortice.DXGI.ResultCode.WaitTimeout)
                {
                    break;
                }

                result.CheckError();
            }

            try
            {
                UnmapStaging();
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                context.CopyResource(staging, texture);
                captured = true;
            }
            finally
            {
                resource.Dispose();
                duplication.ReleaseFrame();
            }
        }

        if (captured)
        {
            MapStaging();
        }

        return captured;
    }

    private void MapStaging()
    {
        var mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        mappedPointer = mapped.DataPointer;
        mappedRowPitch = (int)mapped.RowPitch;
        stagingMapped = true;
    }

    private void UnmapStaging()
    {
        if (!stagingMapped)
        {
            return;
        }

        context.Unmap(staging, 0);
        stagingMapped = false;
        mappedPointer = IntPtr.Zero;
        mappedRowPitch = 0;
    }

    private void DrawCursorNv12(IntPtr destination)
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

        var x = (int)Math.Round((cursorInfo.ptScreenPos.X - sourceBounds.X) * scale);
        var y = (int)Math.Round((cursorInfo.ptScreenPos.Y - sourceBounds.Y) * scale);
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

        var drawWidth = Math.Max(1, (int)Math.Round(cursorWidth * scale));
        var drawHeight = Math.Max(1, (int)Math.Round(cursorHeight * scale));
        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = Math.Min(targetWidth, x + drawWidth);
        var bottom = Math.Min(targetHeight, y + drawHeight);
        if (left >= right || top >= bottom)
        {
            return;
        }

        // NV12 chroma is addressed in 2x2 cells, so the composited patch is
        // expanded to even bounds before it is scaled and written back.
        var x0 = left & ~1;
        var y0 = top & ~1;
        var x1 = Math.Min(targetWidth, (right + 1) & ~1);
        var y1 = Math.Min(targetHeight, (bottom + 1) & ~1);
        var patchWidth = x1 - x0;
        var patchHeight = y1 - y0;
        if (patchWidth <= 0 ||
            patchHeight <= 0 ||
            patchWidth > MaxCursorPatchSize ||
            patchHeight > MaxCursorPatchSize)
        {
            return;
        }

        if (!EnsureCursorSurface(patchWidth, patchHeight))
        {
            return;
        }

        scaler.ScaleBgraRegion(mappedPointer, mappedRowPitch, cursorBits, patchWidth * 4, x0, y0, x1, y1);
        if (!DrawIconEx(
                cursorDc,
                left - x0,
                top - y0,
                cursorInfo.hCursor,
                drawWidth,
                drawHeight,
                0,
                IntPtr.Zero,
                DiNormal))
        {
            return;
        }

        GdiFlush();
        ConvertPatchToNv12(cursorBits, patchWidth, patchHeight, destination, x0, y0);
    }

    private void ConvertPatchToNv12(
        IntPtr patchBgra,
        int patchWidth,
        int patchHeight,
        IntPtr destinationNv12,
        int offsetX,
        int offsetY)
    {
        var source = (byte*)patchBgra;
        var destination = (byte*)destinationNv12;
        var uvPlane = destination + (long)targetWidth * targetHeight;
        for (var row = 0; row < patchHeight; row++)
        {
            var sourceRow = source + (long)row * patchWidth * 4;
            var destinationY = offsetY + row;
            var yRow = destination + (long)destinationY * targetWidth + offsetX;
            for (var x = 0; x < patchWidth; x++)
            {
                var offset = x * 4;
                int b = sourceRow[offset];
                int g = sourceRow[offset + 1];
                int r = sourceRow[offset + 2];
                yRow[x] = (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
            }

            // Same chroma placement as Nv12Converter: only even rows carry a
            // UV row, averaged over each horizontally adjacent pixel pair.
            // offsetX/offsetY are even so pairs line up with the NV12 grid.
            if ((destinationY & 1) != 0)
            {
                continue;
            }

            var uvRow = uvPlane + (long)(destinationY >> 1) * targetWidth + offsetX;
            for (var x = 0; x < patchWidth; x += 2)
            {
                var offset = x * 4;
                int b = (sourceRow[offset] + sourceRow[offset + 4]) >> 1;
                int g = (sourceRow[offset + 1] + sourceRow[offset + 5]) >> 1;
                int r = (sourceRow[offset + 2] + sourceRow[offset + 6]) >> 1;
                uvRow[x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                uvRow[x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
            }
        }
    }

    private bool EnsureCursorSurface(int width, int height)
    {
        if (cursorDib != IntPtr.Zero && cursorDibWidth == width && cursorDibHeight == height)
        {
            return true;
        }

        ReleaseCursorSurface();
        cursorDc = CreateCompatibleDC(IntPtr.Zero);
        if (cursorDc == IntPtr.Zero)
        {
            return false;
        }

        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            },
        };
        var dib = CreateDIBSection(cursorDc, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            DeleteDC(cursorDc);
            cursorDc = IntPtr.Zero;
            return false;
        }

        cursorPreviousBitmap = SelectObject(cursorDc, dib);
        cursorDib = dib;
        cursorBits = bits;
        cursorDibWidth = width;
        cursorDibHeight = height;
        return true;
    }

    private void ReleaseCursorSurface()
    {
        if (cursorDc != IntPtr.Zero && cursorPreviousBitmap != IntPtr.Zero)
        {
            SelectObject(cursorDc, cursorPreviousBitmap);
        }
        if (cursorDib != IntPtr.Zero)
        {
            DeleteObject(cursorDib);
        }
        if (cursorDc != IntPtr.Zero)
        {
            DeleteDC(cursorDc);
        }

        cursorDib = IntPtr.Zero;
        cursorDc = IntPtr.Zero;
        cursorBits = IntPtr.Zero;
        cursorPreviousBitmap = IntPtr.Zero;
        cursorDibWidth = 0;
        cursorDibHeight = 0;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        ReleaseCursorSurface();
        if (stagingMapped && context is not null)
        {
            context.Unmap(staging, 0);
            stagingMapped = false;
            mappedPointer = IntPtr.Zero;
            mappedRowPitch = 0;
        }

        staging?.Dispose();
        duplication?.Dispose();
        context?.Dispose();
        device?.Dispose();
        output1?.Dispose();
        output?.Dispose();
        adapter?.Dispose();
        factory?.Dispose();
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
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
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr handle);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);
}
