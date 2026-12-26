using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace NexaRemote.App;

internal sealed class AppPreferences
{
    private static readonly string PreferencesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexaRemote",
        "settings.json");

    public bool StartWithWindows { get; set; }

    public bool KeepComputerAwake { get; set; }

    public bool VirtualDisplayEnabled { get; set; } = true;

    public string DownloadDirectory { get; set; } = GetDefaultDownloadDirectory();

    public bool MinimizeToTray { get; set; } = true;

    public bool AutomaticUpdateChecks { get; set; } = true;

    public bool ShowFileDropOverlay { get; set; } = true;

    public bool RemoteSupportClipboardDetection { get; set; } = true;

    public bool ShareAnonymousUsage { get; set; } = true;

    public bool EnablePenTablet { get; set; }

    public bool AllowSameAccountAccess { get; set; } = true;

    public bool AllowRemoteSupport { get; set; } = true;

    public string VerificationMethod { get; set; } = "Verification code";

    public string CodeMode { get; set; } = "Temporary Code Only";

    public string CustomCode { get; set; } = string.Empty;

    public List<FavoriteDevice> FavoriteDevices { get; set; } = [];

    public bool AllowFileTransferDuringRemoteSupport { get; set; } = true;

    public List<string> ControllerShortcuts { get; set; } = [];

    public Dictionary<string, string> FunctionShortcuts { get; set; } = [];

    public string ProxyMode { get; set; } = "No Proxy";

    public string ProxyProtocol { get; set; } = "HTTP";

    public string ProxyAddress { get; set; } = string.Empty;

    public string ProxyPort { get; set; } = string.Empty;

    public string ProxyUsername { get; set; } = string.Empty;

    public string ProxyPassword { get; set; } = string.Empty;

    public List<string> MoreToolsOrder { get; set; } = [];

    public static AppPreferences CreateDefault()
    {
        var preferences = new AppPreferences();
        preferences.MoreToolsOrder = MoreToolsCatalog.NormalizeOrder(null);
        return preferences;
    }

    public static AppPreferences Load()
    {
        if (!File.Exists(PreferencesPath))
        {
            return CreateDefault();
        }

        var json = File.ReadAllText(PreferencesPath);
        var preferences = JsonSerializer.Deserialize<AppPreferences>(json)
            ?? throw new InvalidDataException("Settings file did not contain preferences.");
        if (string.IsNullOrWhiteSpace(preferences.DownloadDirectory))
        {
            preferences.DownloadDirectory = GetDefaultDownloadDirectory();
        }

        preferences.FavoriteDevices ??= [];
        preferences.ControllerShortcuts ??= [];
        preferences.FunctionShortcuts ??= [];
        preferences.ProxyMode = NormalizeProxyMode(preferences.ProxyMode);
        preferences.ProxyProtocol = NormalizeProxyProtocol(preferences.ProxyProtocol);
        preferences.ProxyAddress = (preferences.ProxyAddress ?? string.Empty).Trim();
        preferences.ProxyPort = (preferences.ProxyPort ?? string.Empty).Trim();
        preferences.ProxyUsername = preferences.ProxyUsername ?? string.Empty;
        preferences.ProxyPassword = preferences.ProxyPassword ?? string.Empty;
        preferences.MoreToolsOrder = MoreToolsCatalog.NormalizeOrder(preferences.MoreToolsOrder);

        return preferences;
    }

    public AppPreferences Clone() => new()
    {
        StartWithWindows = StartWithWindows,
        KeepComputerAwake = KeepComputerAwake,
        VirtualDisplayEnabled = VirtualDisplayEnabled,
        DownloadDirectory = DownloadDirectory,
        MinimizeToTray = MinimizeToTray,
        AutomaticUpdateChecks = AutomaticUpdateChecks,
        ShowFileDropOverlay = ShowFileDropOverlay,
        RemoteSupportClipboardDetection = RemoteSupportClipboardDetection,
        ShareAnonymousUsage = ShareAnonymousUsage,
        EnablePenTablet = EnablePenTablet,
        AllowSameAccountAccess = AllowSameAccountAccess,
        AllowRemoteSupport = AllowRemoteSupport,
        VerificationMethod = VerificationMethod,
        CodeMode = CodeMode,
        CustomCode = CustomCode,
        FavoriteDevices = FavoriteDevices.Select(favorite => favorite.Clone()).ToList(),
        AllowFileTransferDuringRemoteSupport = AllowFileTransferDuringRemoteSupport,
        ControllerShortcuts = [.. ControllerShortcuts],
        FunctionShortcuts = new Dictionary<string, string>(FunctionShortcuts),
        ProxyMode = ProxyMode,
        ProxyProtocol = ProxyProtocol,
        ProxyAddress = ProxyAddress,
        ProxyPort = ProxyPort,
        ProxyUsername = ProxyUsername,
        ProxyPassword = ProxyPassword,
        MoreToolsOrder = [.. MoreToolsOrder],
    };

    private static string NormalizeProxyMode(string? value) =>
        value is "System Proxy" or "Manual" ? value : "No Proxy";

    private static string NormalizeProxyProtocol(string? value) =>
        string.Equals(value, "SOCKS5", StringComparison.OrdinalIgnoreCase)
            ? "SOCKS5"
            : "HTTP";

    public static AppPreferences LoadOrDefault()
    {
        try
        {
            return Load();
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return CreateDefault();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
        File.WriteAllText(
            PreferencesPath,
            JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var runKey = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            writable: true);
        if (runKey is null)
        {
            throw new InvalidOperationException("Could not open the current-user startup settings.");
        }

        if (enabled)
        {
            runKey.SetValue("NexaRemote", $"\"{Application.ExecutablePath}\"");
        }
        else
        {
            runKey.DeleteValue("NexaRemote", throwOnMissingValue: false);
        }
    }

    public static void SetKeepComputerAwake(bool enabled)
    {
        const uint continuous = 0x80000000;
        const uint systemRequired = 0x00000001;
        var state = SetThreadExecutionState(continuous | (enabled ? systemRequired : 0));
        if (state == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint executionState);

    private static string GetDefaultDownloadDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "NexaDesk");
}
