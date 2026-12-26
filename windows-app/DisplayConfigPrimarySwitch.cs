using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NexaRemote.App;

// Makes the NexaDesk virtual monitor the active Windows primary display for the
// duration of a host session without ever disabling a physical display. It
// first tries DisplayConfig with every display kept active, then the legacy
// staged ChangeDisplaySettingsEx path (which works on adapters where a supplied
// DisplayConfig containing the GPU path is rejected). If neither path can make
// the virtual monitor primary while keeping the physical displays lit, the
// session keeps the physical primary instead. Whatever path succeeds, the
// original physical layout is restored explicitly when the session ends, and
// the driver unplug is the crash fallback that returns Windows to the stored
// physical layout.
internal sealed unsafe class DisplayConfigPrimarySwitch
{
    private const uint QdcOnlyActivePaths = 0x2;
    private const uint QdcDatabaseCurrent = 0x4;
    private const uint QdcVirtualModeAware = 0x10;

    private const uint SdcUseSuppliedDisplayConfig = 0x20;
    private const uint SdcApply = 0x80;
    private const uint SdcAllowChanges = 0x400;
    private const uint SdcVirtualModeAware = 0x8000;
    private const uint SdcTopologyInternal = 0x1;
    private const uint SdcTopologyClone = 0x2;
    private const uint SdcTopologyExtend = 0x4;
    private const uint SdcTopologyExternal = 0x8;
    private const uint SdcUseDatabaseCurrent =
        SdcTopologyInternal | SdcTopologyClone | SdcTopologyExtend | SdcTopologyExternal;

    private const uint PathActive = 0x1;
    private const uint PathSupportVirtualMode = 0x8;
    private const int ModeInfoTypeSource = 1;
    private const int ModeInfoTypeTarget = 2;
    private const int ModeInfoTypeDesktopImage = 3;
    private const int DeviceInfoGetSourceName = 1;
    private const int DeviceInfoGetAdapterName = 4;
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 31;
    private const int QueueTimeoutMs = 7000;

    private const int EnumCurrentSettings = -1;
    private const uint DmPosition = 0x20;
    private const uint DmPelsWidth = 0x80000;
    private const uint DmPelsHeight = 0x100000;
    private const uint DmDisplayFrequency = 0x400000;
    private const uint CdsUpdateRegistry = 0x1;
    private const uint CdsSetPrimary = 0x10;
    private const uint CdsNoReset = 0x10000000;

    private enum LayoutMechanism
    {
        None,
        DisplayConfig,
        Legacy,
    }

    private DisplayConfigSnapshot? saved;
    private LegacyLayout? legacyLayout;
    private LayoutMechanism mechanism;
    private bool applied;
    private bool restorePending;
    private Rectangle originalPrimaryBounds;
    private Rectangle physicalPrimaryBounds;

    private DisplayConfigPrimarySwitch(DisplayConfigSnapshot saved, Rectangle originalPrimaryBounds)
    {
        this.saved = saved;
        this.originalPrimaryBounds = originalPrimaryBounds;
    }

    public static DisplayConfigPrimarySwitch? TryApply(VirtualDisplayLease lease)
    {
        try
        {
            if (!TryGetDevicePathPrefix(out var devicePrefix))
            {
                return null;
            }

            if (!TryWaitForVirtualPath(devicePrefix, out var snapshot, out var virtualIndex))
            {
                return null;
            }

            if (!TryDescribePath(snapshot.Paths[virtualIndex], snapshot, out var virtualLayout))
            {
                return null;
            }

            // Windows sometimes assigns the virtual monitor a different mode
            // than the lease requested (for example 1600x900 instead of
            // 1920x1080). The virtual display is still usable at whatever mode
            // Windows reports, so only require a valid non-empty size instead
            // of rejecting the layout switch.
            _ = lease;
            var virtualSource = snapshot.Modes[virtualLayout.SourceIndex].Source;
            if (virtualSource.Width == 0 || virtualSource.Height == 0)
            {
                return null;
            }

            var originalPrimary = FindPrimaryBounds(snapshot);
            var layoutSwitch = new DisplayConfigPrimarySwitch(snapshot, originalPrimary);
            if (TryBuildLegacyLayout(snapshot, virtualIndex, out var legacy) && legacy is not null)
            {
                layoutSwitch.legacyLayout = legacy;
                layoutSwitch.physicalPrimaryBounds = legacy.PhysicalPrimaryBounds;
            }

            if (layoutSwitch.Activate(virtualIndex, virtualLayout))
            {
                return layoutSwitch;
            }

            // Activate already restored the desktop if it changed anything.
            layoutSwitch.Restore();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
            // Layout switching is optional: keep the previous extended-display
            // capture path if the DisplayConfig API is unavailable or fails.
        }

        return null;
    }

    public void Restore()
    {
        if (!applied && !restorePending)
        {
            return;
        }

        try
        {
            if (mechanism == LayoutMechanism.Legacy)
            {
                applied = false;
                if (TryApplyLegacyRestore() && WaitForPhysicalPrimary(2500))
                {
                    mechanism = LayoutMechanism.None;
                    restorePending = false;
                    return;
                }

                // The legacy switch wrote the virtual-primary layout to the
                // stored configuration, so SDC_USE_DATABASE_CURRENT would bring
                // that layout back. Leave the pending restore for after the
                // lease unplug, when Windows normalizes the remaining physical
                // display to the origin.
                restorePending = true;
                return;
            }

            applied = false;
            if (RestoreToDatabase())
            {
                mechanism = LayoutMechanism.None;
                restorePending = false;
                return;
            }

            if (TryApplySavedConfiguration())
            {
                mechanism = LayoutMechanism.None;
                restorePending = false;
                return;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
        }

        // Disposing the virtual-display lease unplugs the monitor; Windows then
        // falls back to the saved layout. RestoreAfterUnplug retries explicitly.
        restorePending = true;
    }

    // Called after the virtual-display lease has been released and the driver
    // unplugged the monitor. By this point Windows may already have fallen back
    // to the stored layout; this retry covers slow or failed restores.
    public bool RestoreAfterUnplug()
    {
        if (!restorePending)
        {
            return true;
        }

        try
        {
            if (ApplyDatabaseCurrent() == ErrorSuccess && WaitForPhysicalPrimary(2500))
            {
                restorePending = false;
                mechanism = LayoutMechanism.None;
                return true;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
        }

        return false;
    }

    private bool Activate(int virtualIndex, PathLayout virtualLayout)
    {
        var snapshot = saved!;
        if (!TryDescribePath(snapshot.Paths[virtualIndex], snapshot, out virtualLayout))
        {
            return false;
        }

        // 1. DisplayConfig with every active display kept paired with the
        //    virtual primary. Some GPU drivers reject supplied configurations
        //    that include a physical GPU path; when accepted this path changes
        //    nothing permanently.
        if (snapshot.Paths.Length > 1 &&
            TryMakePrimaryWithOtherDisplays(snapshot, virtualIndex, virtualLayout, out var keepWidth, out var keepHeight, out var changed))
        {
            if (changed && WaitForPrimary(keepWidth, keepHeight, snapshot.Paths.Length, 2500))
            {
                mechanism = LayoutMechanism.DisplayConfig;
                applied = true;
                restorePending = false;
                return true;
            }

            if (changed)
            {
                ApplyDatabaseCurrent();
                WaitForOriginalLayout(1500);
            }
        }

        // 2. Legacy staged ChangeDisplaySettingsEx switch: keeps the physical
        //    monitor active while the virtual monitor becomes primary.
        if (TryApplyLegacyPrimary(out var legacyWidth, out var legacyHeight))
        {
            if (WaitForPrimary(legacyWidth, legacyHeight, legacyLayout!.Entries.Length, 3000))
            {
                mechanism = LayoutMechanism.Legacy;
                applied = true;
                restorePending = false;
                return true;
            }

            UndoLegacyAttempt();
        }

        // 3. Never isolate the virtual display: disabling the physical outputs
        //    turns the Host's monitor off/black. If neither non-disruptive
        //    mechanism could promote the virtual monitor, keep the original
        //    physical layout and let the session capture the physical primary.
        ApplyDatabaseCurrent();
        WaitForOriginalLayout(1500);
        return false;
    }

    private static bool TryMakePrimaryWithOtherDisplays(
        DisplayConfigSnapshot snapshot,
        int virtualIndex,
        PathLayout virtualLayout,
        out int width,
        out int height,
        out bool changed)
    {
        width = (int)snapshot.Modes[virtualLayout.SourceIndex].Source.Width;
        height = (int)snapshot.Modes[virtualLayout.SourceIndex].Source.Height;
        changed = false;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var layouts = new PathLayout[snapshot.Paths.Length];
        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            if (!TryDescribePath(snapshot.Paths[i], snapshot, out layouts[i]))
            {
                return false;
            }
        }

        var minOtherX = int.MaxValue;
        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            if (i == virtualIndex)
            {
                continue;
            }

            var other = snapshot.Modes[layouts[i].SourceIndex].Source;
            minOtherX = Math.Min(minOtherX, other.Position.X);
        }

        var modes = (MODE_INFO[])snapshot.Modes.Clone();
        var shiftX = minOtherX == int.MaxValue ? 0 : Math.Max(0, width - minOtherX);
        var shiftedSources = new HashSet<int>();
        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            if (i == virtualIndex)
            {
                continue;
            }

            var sourceIndex = layouts[i].SourceIndex;
            if (sourceIndex == virtualLayout.SourceIndex || !shiftedSources.Add(sourceIndex))
            {
                continue;
            }

            var source = modes[sourceIndex].Source;
            source.Position.X += shiftX;
            modes[sourceIndex].Source = source;
        }

        var virtualSource = modes[virtualLayout.SourceIndex].Source;
        virtualSource.Position.X = 0;
        virtualSource.Position.Y = 0;
        modes[virtualLayout.SourceIndex].Source = virtualSource;

        var anyPacked = false;
        foreach (var layout in layouts)
        {
            anyPacked |= layout.Packed;
        }

        var applied = TrySetSupplied(
            snapshot.Paths,
            modes,
            virtualAware: anyPacked,
            allowChanges: true);
        if (!applied)
        {
            return false;
        }

        changed = true;
        return true;
    }

    private bool RestoreToDatabase()
    {
        if (ApplyDatabaseCurrent() != ErrorSuccess)
        {
            return false;
        }

        return WaitForOriginalLayout(2500);
    }

    private bool TryApplySavedConfiguration()
    {
        var snapshot = saved;
        if (snapshot is null)
        {
            return false;
        }

        var anyPacked = false;
        foreach (var path in snapshot.Paths)
        {
            anyPacked |= PathUsesPackedIndices(path, snapshot.Modes.Length, snapshot.QueryUsedVirtualModeAware);
        }

        if (TrySetSupplied(snapshot.Paths, snapshot.Modes, anyPacked, allowChanges: true) ||
            TrySetSupplied(snapshot.Paths, snapshot.Modes, anyPacked, allowChanges: false))
        {
            WaitForOriginalLayout(2500);
            return true;
        }

        return false;
    }

    private static int ApplyDatabaseCurrent()
    {
        // SDC_APPLY | SDC_USE_DATABASE_CURRENT restores the last saved layout for
        // the currently connected displays without writing anything new.
        return SetDisplayConfig(0, null, 0, null, SdcApply | SdcUseDatabaseCurrent);
    }

    private bool WaitForOriginalLayout(int timeoutMs)
    {
        if (originalPrimaryBounds.Width <= 0 || originalPrimaryBounds.Height <= 0)
        {
            Thread.Sleep(250);
            return true;
        }

        return WaitForLayout(originalPrimaryBounds, expectedScreenCount: 0, timeoutMs);
    }

    private bool WaitForPhysicalPrimary(int timeoutMs)
    {
        var target = physicalPrimaryBounds.Width > 0 && physicalPrimaryBounds.Height > 0
            ? physicalPrimaryBounds
            : originalPrimaryBounds;
        if (target.Width <= 0 || target.Height <= 0)
        {
            Thread.Sleep(250);
            return true;
        }

        var expectedScreens = mechanism == LayoutMechanism.Legacy && legacyLayout is not null
            ? legacyLayout.PhysicalCount
            : 0;
        return WaitForLayout(target, expectedScreens, timeoutMs);
    }

    private static bool WaitForLayout(Rectangle primaryBounds, int expectedScreenCount, int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            var primary = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
            if (primary == primaryBounds &&
                (expectedScreenCount <= 0 || Screen.AllScreens.Length == expectedScreenCount))
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }

    private static bool WaitForPrimary(int width, int height, int expectedScreenCount, int timeoutMs)
    {
        return WaitForLayout(new Rectangle(0, 0, width, height), expectedScreenCount, timeoutMs);
    }

    private static bool TrySetSupplied(
        PATH_INFO[] paths,
        MODE_INFO[] modes,
        bool virtualAware,
        bool allowChanges)
    {
        uint flags = SdcUseSuppliedDisplayConfig | SdcApply | (virtualAware ? SdcVirtualModeAware : 0u);
        if (allowChanges)
        {
            flags |= SdcAllowChanges;
        }

        return TrySetSuppliedRaw(paths, modes, flags);
    }

    private static bool TrySetSuppliedRaw(PATH_INFO[] paths, MODE_INFO[] modes, uint flags)
    {
        fixed (PATH_INFO* pathPointer = paths)
        fixed (MODE_INFO* modePointer = modes)
        {
            return SetDisplayConfig((uint)paths.Length, pathPointer, (uint)modes.Length, modePointer, flags) == ErrorSuccess;
        }
    }

    private static bool TryGetDevicePathPrefix(out string prefix)
    {
        prefix = string.Empty;
        if (!NexaDeskVirtualDisplay.TryFindInterfacePath(out var interfacePath))
        {
            return false;
        }

        // Interface path: \\?\ROOT#DISPLAY#0001#{d78d11da-...}
        // Adapter path:    \\?\ROOT#DISPLAY#0001#{5b45201d-...}
        var marker = interfacePath.LastIndexOf('#');
        if (marker < 3)
        {
            return false;
        }

        prefix = interfacePath[..(marker + 1)];
        return prefix.Length > 0;
    }

    private static bool TryWaitForVirtualPath(
        string devicePrefix,
        out DisplayConfigSnapshot snapshot,
        out int virtualIndex)
    {
        snapshot = null!;
        virtualIndex = -1;
        DisplayConfigSnapshot? candidate = null;
        var candidateIndex = -1;
        int candidateX = 0, candidateY = 0;
        uint candidateWidth = 0, candidateHeight = 0;
        DisplayConfigSnapshot? singlePath = null;
        var singlePathIndex = -1;

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < QueueTimeoutMs)
        {
            if (TryQueryActive(true, out var active) || TryQueryActive(false, out active))
            {
                var index = FindVirtualPath(active, devicePrefix);
                if (index >= 0)
                {
                    var source = TryDescribePath(active.Paths[index], active, out var layout)
                        ? active.Modes[layout.SourceIndex].Source
                        : default;
                    if (active.Paths.Length >= 2)
                    {
                        // Windows reports the monitor arriving in a brief
                        // intermediate topology before the saved layout is
                        // applied. Require two matching polls before treating
                        // the snapshot as settled; otherwise the paired
                        // DisplayConfig query could miss the physical path.
                        if (candidate is not null &&
                            candidate.Paths.Length == active.Paths.Length &&
                            candidateX == source.Position.X &&
                            candidateY == source.Position.Y &&
                            candidateWidth == source.Width &&
                            candidateHeight == source.Height)
                        {
                            snapshot = active;
                            virtualIndex = index;
                            return true;
                        }

                        candidate = active;
                        candidateIndex = index;
                        candidateX = source.Position.X;
                        candidateY = source.Position.Y;
                        candidateWidth = source.Width;
                        candidateHeight = source.Height;
                    }
                    else if (singlePath is null)
                    {
                        // Remember a virtual-only topology as a last resort;
                        // keep polling for the physical display to arrive.
                        singlePath = active;
                        singlePathIndex = index;
                    }
                }
            }

            Thread.Sleep(250);
        }

        if (candidate is not null)
        {
            snapshot = candidate;
            virtualIndex = candidateIndex;
            return true;
        }

        if (singlePath is not null)
        {
            snapshot = singlePath;
            virtualIndex = singlePathIndex;
            return true;
        }

        if (TryQueryDatabase(true, out var database) || TryQueryDatabase(false, out database))
        {
            var index = FindVirtualPath(database, devicePrefix);
            if (index >= 0)
            {
                snapshot = database;
                virtualIndex = index;
                return true;
            }
        }

        return false;
    }

    private static int FindVirtualPath(DisplayConfigSnapshot snapshot, string devicePrefix)
    {
        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            var adapterPath = GetAdapterDevicePath(snapshot.Paths[i]);
            if (adapterPath.Length > 0 &&
                adapterPath.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string GetAdapterDevicePath(in PATH_INFO path)
    {
        var info = new ADAPTER_NAME
        {
            Header = new DEVICE_INFO_HEADER
            {
                Type = DeviceInfoGetAdapterName,
                Size = (uint)sizeof(ADAPTER_NAME),
                AdapterId = path.TargetInfo.AdapterId,
                Id = path.TargetInfo.Id,
            },
        };
        if (DisplayConfigGetDeviceInfo(&info) != ErrorSuccess)
        {
            return string.Empty;
        }

        return ReadFixedString(info.AdapterDevicePath, 128);
    }

    private static string GetSourceGdiDeviceName(in PATH_INFO path)
    {
        var info = new SOURCE_DEVICE_NAME
        {
            Header = new DEVICE_INFO_HEADER
            {
                Type = DeviceInfoGetSourceName,
                Size = (uint)sizeof(SOURCE_DEVICE_NAME),
                AdapterId = path.SourceInfo.AdapterId,
                Id = path.SourceInfo.Id,
            },
        };
        if (DisplayConfigGetDeviceInfoSource(&info) != ErrorSuccess)
        {
            return string.Empty;
        }

        return ReadFixedString(info.ViewGdiDeviceName, 32);
    }

    // Indirect display outputs (the NexaDesk IDD virtual monitor and similar
    // drivers) deliver Desktop Duplication frames with the mouse cursor
    // already composited into the image and report placeholder pointer
    // metadata. Physical outputs exclude the cursor, so the capture layer has
    // to draw it itself only for those.
    internal static bool IsIndirectOutput(string gdiDeviceName)
    {
        if (string.IsNullOrEmpty(gdiDeviceName))
        {
            return false;
        }

        if (!TryQuery(QdcOnlyActivePaths, false, out var snapshot))
        {
            return false;
        }

        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            var name = GetSourceGdiDeviceName(snapshot.Paths[i]);
            if (!string.Equals(name, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var technology = snapshot.Paths[i].TargetInfo.OutputTechnology;
            return technology == 16 || technology == 17;
        }

        return false;
    }

    private static string ReadFixedString(char* value, int maximumLength)
    {
        var length = 0;
        while (length < maximumLength && value[length] != '\0')
        {
            length++;
        }

        return new string(value, 0, length);
    }

    private static Rectangle FindPrimaryBounds(DisplayConfigSnapshot snapshot)
    {
        foreach (var path in snapshot.Paths)
        {
            if (!TryDescribePath(path, snapshot, out var layout))
            {
                continue;
            }

            var source = snapshot.Modes[layout.SourceIndex].Source;
            if (source.Position.X == 0 && source.Position.Y == 0 && source.Width > 0 && source.Height > 0)
            {
                return new Rectangle(0, 0, (int)source.Width, (int)source.Height);
            }
        }

        return Rectangle.Empty;
    }

    private static bool TryBuildLegacyLayout(DisplayConfigSnapshot snapshot, int virtualPathIndex, out LegacyLayout? layout)
    {
        layout = null;
        if (snapshot.Paths.Length < 2)
        {
            return false;
        }

        var entries = new List<LegacyEntry>(snapshot.Paths.Length);
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < snapshot.Paths.Length; i++)
        {
            var deviceName = GetSourceGdiDeviceName(snapshot.Paths[i]);
            if (deviceName.Length == 0 || !seenDevices.Add(deviceName))
            {
                return false;
            }

            var mode = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
            if (!EnumDisplaySettingsExW(deviceName, EnumCurrentSettings, ref mode, 0) ||
                mode.dmPelsWidth == 0 ||
                mode.dmPelsHeight == 0)
            {
                return false;
            }

            entries.Add(new LegacyEntry
            {
                DeviceName = deviceName,
                Mode = mode,
                Width = (int)mode.dmPelsWidth,
                Height = (int)mode.dmPelsHeight,
                X = mode.dmPositionX,
                Y = mode.dmPositionY,
                IsVirtual = i == virtualPathIndex,
            });
        }

        var virtualIndex = -1;
        var physicalPrimaryIndex = -1;
        var physicalCount = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.IsVirtual)
            {
                virtualIndex = i;
                continue;
            }

            physicalCount++;
            if (physicalPrimaryIndex < 0 ||
                entry.X < entries[physicalPrimaryIndex].X ||
                (entry.X == entries[physicalPrimaryIndex].X && entry.Y < entries[physicalPrimaryIndex].Y))
            {
                physicalPrimaryIndex = i;
            }
        }

        if (virtualIndex < 0 || physicalPrimaryIndex < 0 || physicalCount == 0)
        {
            return false;
        }

        // A physical display already at the origin is the desktop primary
        // Windows restores; prefer it over a merely leftmost physical display.
        // This lets a session recover after a crash left the saved layout
        // anchored on the virtual monitor.
        for (var i = 0; i < entries.Count; i++)
        {
            if (!entries[i].IsVirtual && entries[i].X == 0 && entries[i].Y == 0)
            {
                physicalPrimaryIndex = i;
                break;
            }
        }

        var physicalPrimary = entries[physicalPrimaryIndex];
        layout = new LegacyLayout
        {
            Entries = entries.ToArray(),
            VirtualIndex = virtualIndex,
            PhysicalPrimaryIndex = physicalPrimaryIndex,
            PhysicalCount = physicalCount,
            PhysicalPrimaryBounds = new Rectangle(0, 0, physicalPrimary.Width, physicalPrimary.Height),
        };
        return true;
    }

    private bool TryApplyLegacyPrimary(out int width, out int height)
    {
        width = 0;
        height = 0;
        var layout = legacyLayout;
        if (layout is null)
        {
            return false;
        }

        var virtualEntry = layout.Entries[layout.VirtualIndex];
        var physicalPrimary = layout.Entries[layout.PhysicalPrimaryIndex];
        width = virtualEntry.Width;
        height = virtualEntry.Height;

        var failed = false;
        // Primary first (virtual at the origin with CDS_SET_PRIMARY), then every
        // other display shifted right of it. Settings stay staged with NORESET
        // until the final ChangeDisplaySettingsEx call applies the topology.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < layout.Entries.Length; i++)
            {
                var isPrimary = i == layout.VirtualIndex;
                if ((pass == 0) != isPrimary)
                {
                    continue;
                }

                var entry = layout.Entries[i];
                var mode = entry.Mode;
                if (isPrimary)
                {
                    mode.dmPositionX = 0;
                    mode.dmPositionY = 0;
                }
                else
                {
                    mode.dmPositionX = entry.X - physicalPrimary.X + width;
                    mode.dmPositionY = entry.Y - physicalPrimary.Y;
                }

                mode.dmFields = DmPosition | DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
                var flags = CdsUpdateRegistry | CdsNoReset | (isPrimary ? CdsSetPrimary : 0u);
                if (ChangeDisplaySettingsExW(entry.DeviceName, ref mode, IntPtr.Zero, flags, IntPtr.Zero) != ErrorSuccess)
                {
                    failed = true;
                }
            }
        }

        var applyResult = ChangeDisplaySettingsExApply(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        return !failed && applyResult == ErrorSuccess;
    }

    private bool TryApplyLegacyRestore()
    {
        var layout = legacyLayout;
        if (layout is null)
        {
            return false;
        }

        var physicalPrimary = layout.Entries[layout.PhysicalPrimaryIndex];
        var rightEdge = 0;
        for (var i = 0; i < layout.Entries.Length; i++)
        {
            var entry = layout.Entries[i];
            if (entry.IsVirtual)
            {
                continue;
            }

            var x = entry.X - physicalPrimary.X;
            rightEdge = Math.Max(rightEdge, x + entry.Width);
        }

        var failed = false;
        // Physical primary back to the origin first, then every other physical
        // display at its saved offset, then the virtual monitor extended to the
        // right of the physical desktop.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < layout.Entries.Length; i++)
            {
                var isPhysicalPrimary = i == layout.PhysicalPrimaryIndex;
                if ((pass == 0) != isPhysicalPrimary)
                {
                    continue;
                }

                var entry = layout.Entries[i];
                var mode = entry.Mode;
                if (entry.IsVirtual)
                {
                    mode.dmPositionX = rightEdge;
                    mode.dmPositionY = 0;
                }
                else
                {
                    mode.dmPositionX = entry.X - physicalPrimary.X;
                    mode.dmPositionY = entry.Y - physicalPrimary.Y;
                }

                mode.dmFields = DmPosition | DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
                var flags = CdsUpdateRegistry | CdsNoReset | (isPhysicalPrimary ? CdsSetPrimary : 0u);
                if (ChangeDisplaySettingsExW(entry.DeviceName, ref mode, IntPtr.Zero, flags, IntPtr.Zero) != ErrorSuccess)
                {
                    failed = true;
                }
            }
        }

        var applyResult = ChangeDisplaySettingsExApply(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        return !failed && applyResult == ErrorSuccess;
    }

    private void UndoLegacyAttempt()
    {
        // A partially staged legacy switch may have written the stored layout.
        // Put the physical primary back if possible, then fall back to the
        // database layout.
        if (TryApplyLegacyRestore())
        {
            WaitForLayout(
                legacyLayout!.PhysicalPrimaryBounds,
                legacyLayout.PhysicalCount,
                1200);
            return;
        }

        ApplyDatabaseCurrent();
        WaitForOriginalLayout(1200);
    }

    private static bool TryDescribePath(in PATH_INFO path, DisplayConfigSnapshot snapshot, out PathLayout layout)
    {
        var packed = PathUsesPackedIndices(path, snapshot.Modes.Length, snapshot.QueryUsedVirtualModeAware);
        var sourceIndex = packed ? (int)((path.SourceInfo.ModeInfoIdx >> 16) & 0xFFFF) : (int)path.SourceInfo.ModeInfoIdx;
        var targetIndex = packed ? (int)((path.TargetInfo.ModeInfoIdx >> 16) & 0xFFFF) : (int)path.TargetInfo.ModeInfoIdx;
        var desktopIndex = -1;
        if (packed && (path.Flags & PathSupportVirtualMode) != 0)
        {
            var rawDesktop = (int)(path.TargetInfo.ModeInfoIdx & 0xFFFF);
            if (rawDesktop != 0xFFFF)
            {
                desktopIndex = rawDesktop;
            }
        }

        if (sourceIndex < 0 || sourceIndex >= snapshot.Modes.Length ||
            targetIndex < 0 || targetIndex >= snapshot.Modes.Length ||
            snapshot.Modes[sourceIndex].InfoType != ModeInfoTypeSource ||
            snapshot.Modes[targetIndex].InfoType != ModeInfoTypeTarget)
        {
            layout = default;
            return false;
        }

        if (desktopIndex >= snapshot.Modes.Length)
        {
            desktopIndex = -1;
        }

        layout = new PathLayout(sourceIndex, targetIndex, desktopIndex, packed);
        return true;
    }

    private static bool PathUsesPackedIndices(in PATH_INFO path, int modeCount, bool queryUsedVirtualModeAware)
    {
        if (!queryUsedVirtualModeAware)
        {
            return false;
        }

        if ((path.Flags & PathSupportVirtualMode) != 0)
        {
            return true;
        }

        // Windows 11 packs indices for every path returned by a
        // QDC_VIRTUAL_MODE_AWARE query, even paths without the virtual-mode
        // flag. Older documentation describes plain indices for those paths, so
        // detect the format from the raw values instead of assuming.
        var plain = path.SourceInfo.ModeInfoIdx <= 0xFFFEu &&
                    path.TargetInfo.ModeInfoIdx <= 0xFFFEu &&
                    path.SourceInfo.ModeInfoIdx < (uint)modeCount &&
                    path.TargetInfo.ModeInfoIdx < (uint)modeCount;
        return !plain;
    }

    private static bool TryQueryActive(bool virtualModeAware, out DisplayConfigSnapshot snapshot)
    {
        var flags = QdcOnlyActivePaths | (virtualModeAware ? QdcVirtualModeAware : 0u);
        return TryQuery(flags, virtualModeAware, out snapshot);
    }

    private static bool TryQueryDatabase(bool virtualModeAware, out DisplayConfigSnapshot snapshot)
    {
        var flags = QdcDatabaseCurrent | (virtualModeAware ? QdcVirtualModeAware : 0u);
        return TryQuery(flags, virtualModeAware, out snapshot);
    }

    private static bool TryQuery(uint flags, bool virtualModeAware, out DisplayConfigSnapshot snapshot)
    {
        snapshot = null!;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var sizeResult = GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (sizeResult != ErrorSuccess || pathCount == 0)
            {
                return false;
            }

            // Windows 11 can report ERROR_INVALID_PARAMETER when the buffers
            // match the reported size exactly, so leave a small margin.
            var paths = new PATH_INFO[pathCount + 8];
            var modes = new MODE_INFO[modeCount + 16];
            var actualPaths = (uint)paths.Length;
            var actualModes = (uint)modes.Length;
            uint topologyId = 0;
            int result;
            fixed (PATH_INFO* pathPointer = paths)
            fixed (MODE_INFO* modePointer = modes)
            {
                uint* topologyPointer = (flags & QdcDatabaseCurrent) != 0 ? &topologyId : null;
                result = QueryDisplayConfig(
                    flags,
                    ref actualPaths,
                    pathPointer,
                    ref actualModes,
                    modePointer,
                    topologyPointer);
            }

            if (result == ErrorSuccess)
            {
                if (actualPaths == 0 || actualPaths > paths.Length || actualModes > modes.Length)
                {
                    return false;
                }

                Array.Resize(ref paths, (int)actualPaths);
                Array.Resize(ref modes, (int)actualModes);
                snapshot = new DisplayConfigSnapshot(paths, modes, virtualModeAware);
                return true;
            }

            if (result != ErrorInsufficientBuffer)
            {
                return false;
            }
        }

        return false;
    }

    private readonly record struct PathLayout(int SourceIndex, int TargetIndex, int DesktopIndex, bool Packed);

    private sealed class DisplayConfigSnapshot
    {
        public DisplayConfigSnapshot(PATH_INFO[] paths, MODE_INFO[] modes, bool queryUsedVirtualModeAware)
        {
            Paths = paths;
            Modes = modes;
            QueryUsedVirtualModeAware = queryUsedVirtualModeAware;
        }

        public PATH_INFO[] Paths { get; }

        public MODE_INFO[] Modes { get; }

        public bool QueryUsedVirtualModeAware { get; }
    }

    private sealed class LegacyEntry
    {
        public string DeviceName = string.Empty;
        public DEVMODEW Mode;
        public int Width;
        public int Height;
        public int X;
        public int Y;
        public bool IsVirtual;
    }

    private sealed class LegacyLayout
    {
        public LegacyEntry[] Entries = [];
        public int VirtualIndex;
        public int PhysicalPrimaryIndex;
        public int PhysicalCount;
        public Rectangle PhysicalPrimaryBounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECTL
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct REGION2D
    {
        public uint Cx;
        public uint Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VIDEO_SIGNAL_INFO
    {
        public ulong PixelRate;
        public RATIONAL HSyncFreq;
        public RATIONAL VSyncFreq;
        public REGION2D ActiveSize;
        public REGION2D TotalSize;
        public uint VideoStandard;
        public int ScanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TARGET_MODE
    {
        public VIDEO_SIGNAL_INFO Info;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOURCE_MODE
    {
        public uint Width;
        public uint Height;
        public uint PixelFormat;
        public POINTL Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DESKTOP_IMAGE_INFO
    {
        public POINTL PathSourceSize;
        public RECTL DesktopImageRegion;
        public RECTL DesktopImageClip;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct MODE_INFO
    {
        [FieldOffset(0)]
        public int InfoType;

        [FieldOffset(4)]
        public uint Id;

        [FieldOffset(8)]
        public LUID AdapterId;

        [FieldOffset(16)]
        public TARGET_MODE Target;

        [FieldOffset(16)]
        public SOURCE_MODE Source;

        [FieldOffset(16)]
        public DESKTOP_IMAGE_INFO Desktop;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PATH_SOURCE_INFO
    {
        public LUID AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PATH_TARGET_INFO
    {
        public LUID AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public int OutputTechnology;
        public int Rotation;
        public int Scaling;
        public RATIONAL RefreshRate;
        public int ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PATH_INFO
    {
        public PATH_SOURCE_INFO SourceInfo;
        public PATH_TARGET_INFO TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_INFO_HEADER
    {
        public int Type;
        public uint Size;
        public LUID AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ADAPTER_NAME
    {
        public DEVICE_INFO_HEADER Header;
        public fixed char AdapterDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOURCE_DEVICE_NAME
    {
        public DEVICE_INFO_HEADER Header;
        public fixed char ViewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVMODEW
    {
        public fixed char dmDeviceName[32];
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        public fixed char dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        PATH_INFO* pathArray,
        ref uint numModeInfoArrayElements,
        MODE_INFO* modeInfoArray,
        uint* currentTopologyId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        PATH_INFO* pathArray,
        uint numModeInfoArrayElements,
        MODE_INFO* modeInfoArray,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetDeviceInfo(ADAPTER_NAME* info);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetDeviceInfoSource(SOURCE_DEVICE_NAME* info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsExW(string? deviceName, int modeNum, ref DEVMODEW devMode, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ChangeDisplaySettingsExW")]
    private static extern int ChangeDisplaySettingsExW(string? deviceName, ref DEVMODEW devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ChangeDisplaySettingsExW")]
    private static extern int ChangeDisplaySettingsExApply(string? deviceName, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr lParam);
}
