namespace NexaRemote.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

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

        Application.Run(new HomeForm(preferences));
    }
}
