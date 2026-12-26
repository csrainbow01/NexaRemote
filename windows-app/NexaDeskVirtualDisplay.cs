using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexaRemote.App;

internal static class NexaDeskVirtualDisplay
{
    // Must match GUID_DEVINTERFACE_NEXADESK_IDD in drivers/NexaDeskIdd/NexaDeskIddIoctl.h.
    private static readonly Guid InterfaceGuid = new("d78d11da-2901-4014-acc2-71e67824235b");
    private const uint CmGetDeviceInterfaceListPresent = 0;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint IoctlPing = 0x00232000;
    private const uint IoctlSetMode = 0x00232004;
    private const uint IoctlUnplug = 0x00232008;
    private const int InvalidHandleValue = -1;

    internal const int MinDimension = 320;
    internal const int MaxDimension = 3840;
    internal const int MinRefreshHz = 30;
    internal const int MaxRefreshHz = 120;

    public static bool IsDriverInstalled
    {
        get
        {
            try
            {
                return TryFindInterfacePath(out _);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    public static VirtualDisplayLease? TryStartForSession()
    {
        try
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            return VirtualDisplayLease.TryStart(
                ClampDimension(bounds.Width),
                ClampDimension(bounds.Height),
                60);
        }
        catch (Exception)
        {
            // The adapter is optional: a driver/runtime failure must never stop a session.
            return null;
        }
    }

    internal static int ClampDimension(int value)
    {
        var clamped = Math.Clamp(value, MinDimension, MaxDimension);
        return clamped & ~1;
    }

    internal static bool TryFindInterfacePath(out string path)
    {
        path = string.Empty;
        var guid = InterfaceGuid;
        var sizeResult = CM_Get_Device_Interface_List_SizeW(
            out var length,
            ref guid,
            null,
            CmGetDeviceInterfaceListPresent);
        if (sizeResult != 0 || length <= 1 || length > 4096)
        {
            return false;
        }

        var buffer = new char[length];
        var listResult = CM_Get_Device_Interface_ListW(
            ref guid,
            null,
            buffer,
            length,
            CmGetDeviceInterfaceListPresent);
        if (listResult != 0 || buffer[0] == '\0')
        {
            return false;
        }

        var terminator = Array.IndexOf(buffer, '\0');
        path = new string(buffer, 0, terminator >= 0 ? terminator : buffer.Length);
        return path.Length > 0;
    }

    internal static SafeFileHandle? TryOpenInterface()
    {
        if (!TryFindInterfacePath(out var path))
        {
            return null;
        }

        var rawHandle = CreateFileW(
            path,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);
        if (rawHandle == IntPtr.Zero || rawHandle.ToInt64() == InvalidHandleValue)
        {
            return null;
        }

        return new SafeFileHandle(rawHandle, ownsHandle: true);
    }

    internal static bool TryQueryStatus(SafeFileHandle handle, out VirtualDisplayStatus status)
    {
        status = default;
        if (!DeviceIoControlNoInput(
                handle,
                IoctlPing,
                IntPtr.Zero,
                0,
                out status,
                Marshal.SizeOf<VirtualDisplayStatus>(),
                out _,
                IntPtr.Zero))
        {
            return false;
        }

        return true;
    }

    internal static bool TrySetMode(
        SafeFileHandle handle,
        int width,
        int height,
        int refreshHz,
        uint flags,
        out VirtualDisplayStatus status,
        out int error)
    {
        var request = new VirtualDisplayModeRequest
        {
            Width = (uint)width,
            Height = (uint)height,
            RefreshHz = (uint)refreshHz,
            Flags = flags,
        };
        if (!DeviceIoControlWithInput(
                handle,
                IoctlSetMode,
                ref request,
                Marshal.SizeOf<VirtualDisplayModeRequest>(),
                out status,
                Marshal.SizeOf<VirtualDisplayStatus>(),
                out _,
                IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return false;
        }

        error = 0;
        return true;
    }

    internal static bool TryUnplug(SafeFileHandle handle, out VirtualDisplayStatus status, out int error)
    {
        if (!DeviceIoControlNoInput(
                handle,
                IoctlUnplug,
                IntPtr.Zero,
                0,
                out status,
                Marshal.SizeOf<VirtualDisplayStatus>(),
                out _,
                IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return false;
        }

        error = 0;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VirtualDisplayModeRequest
    {
        public uint Width;
        public uint Height;
        public uint RefreshHz;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VirtualDisplayStatus
    {
        public uint Version;
        public uint Plugged;
        public uint Width;
        public uint Height;
        public uint RefreshHz;
        public uint ConnectorIndex;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(
        out uint length,
        ref Guid interfaceClassGuid,
        string? deviceId,
        uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(
        ref Guid interfaceClassGuid,
        string? deviceId,
        [Out] char[] buffer,
        uint bufferLength,
        uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControlWithInput(
        SafeFileHandle device,
        uint ioControlCode,
        ref VirtualDisplayModeRequest inputBuffer,
        int inputBufferSize,
        out VirtualDisplayStatus outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControlNoInput(
        SafeFileHandle device,
        uint ioControlCode,
        IntPtr inputBuffer,
        int inputBufferSize,
        out VirtualDisplayStatus outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);
}

internal sealed class VirtualDisplayLease : IDisposable
{
    private SafeFileHandle? handle;

    private VirtualDisplayLease(SafeFileHandle handle, int width, int height, int refreshHz)
    {
        this.handle = handle;
        Width = width;
        Height = height;
        RefreshHz = refreshHz;
    }

    public int Width { get; }

    public int Height { get; }

    public int RefreshHz { get; }

    public static VirtualDisplayLease? TryStart(int width, int height, int refreshHz)
    {
        var handle = NexaDeskVirtualDisplay.TryOpenInterface();
        if (handle is null)
        {
            return null;
        }

        try
        {
            // flags = 0 binds the monitor to this file handle. If NexaDesk exits
            // unexpectedly, the driver's EvtFileCleanup automatically unplugs it.
            if (!NexaDeskVirtualDisplay.TrySetMode(
                    handle,
                    NexaDeskVirtualDisplay.ClampDimension(width),
                    NexaDeskVirtualDisplay.ClampDimension(height),
                    Math.Clamp(refreshHz, NexaDeskVirtualDisplay.MinRefreshHz, NexaDeskVirtualDisplay.MaxRefreshHz),
                    0,
                    out var status,
                    out _) ||
                status.Plugged == 0)
            {
                handle.Dispose();
                return null;
            }

            return new VirtualDisplayLease(
                handle,
                (int)status.Width,
                (int)status.Height,
                (int)status.RefreshHz);
        }
        catch (Exception ex) when (ex is Win32Exception or ObjectDisposedException)
        {
            handle.Dispose();
            return null;
        }
    }

    public void Dispose()
    {
        var leaseHandle = Interlocked.Exchange(ref handle, null);
        if (leaseHandle is null)
        {
            return;
        }

        try
        {
            if (!leaseHandle.IsInvalid && !leaseHandle.IsClosed)
            {
                NexaDeskVirtualDisplay.TryUnplug(leaseHandle, out _, out _);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or ObjectDisposedException)
        {
        }
        finally
        {
            leaseHandle.Dispose();
        }
    }
}
