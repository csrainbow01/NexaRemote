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

    public string DownloadDirectory { get; set; } = GetDefaultDownloadDirectory();

    public bool MinimizeToTray { get; set; } = true;

    public bool AutomaticUpdateChecks { get; set; } = true;

    public static AppPreferences CreateDefault() => new();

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

        return preferences;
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
            "NexaRemote");
}
