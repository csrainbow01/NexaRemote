using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Let menus reuse Control.DefaultFont. Resolving SystemFonts.MenuFont
        // through GDI+ can block for many seconds on a cold font cache.
        AppContext.SetSwitch("System.Windows.Forms.ApplyParentFontToMenus", true);

        ApplicationConfiguration.Initialize();
        AppFonts.Initialize();
        Application.SetDefaultFont(AppFonts.Create(9f));

        AppPreferences preferences;
        try
        {
            preferences = AppPreferences.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(
                $"Could not load settings. The application will exit without changing them.\n\n{ex.Message}",
                "Settings error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        try
        {
            AppPreferences.SetKeepComputerAwake(preferences.KeepComputerAwake);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            MessageBox.Show(
                $"Could not apply the keep-awake setting.\n\n{ex.Message}",
                "Settings warning",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        using var splash = new SplashForm();
        splash.Show();
        splash.Refresh();
        splash.PumpUntil();
        var form = new HomeForm(preferences);
        splash.Close();
        Application.Run(form);
    }
}
