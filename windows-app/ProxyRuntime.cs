using System.Net;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal static class ProxyRuntime
{
    public static void Apply(AppPreferences preferences) =>
        RemoteNetworking.Current = FromPreferences(preferences);

    public static RemoteProxyOptions FromPreferences(AppPreferences preferences) =>
        new()
        {
            Mode = preferences.ProxyMode switch
            {
                "System Proxy" => RemoteProxyMode.System,
                "Manual" => RemoteProxyMode.Manual,
                _ => RemoteProxyMode.None,
            },
            Protocol = string.Equals(
                preferences.ProxyProtocol,
                "SOCKS5",
                StringComparison.OrdinalIgnoreCase)
                ? RemoteProxyProtocol.Socks5
                : RemoteProxyProtocol.Http,
            Host = preferences.ProxyAddress.Trim(),
            Port = int.TryParse(preferences.ProxyPort, out var port) ? port : 0,
            Username = preferences.ProxyUsername,
            Password = preferences.ProxyPassword,
        };

    public static async Task<bool> TestAsync(
        RemoteProxyOptions options,
        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        if (!options.IsManualValid)
        {
            return false;
        }

        try
        {
            using var handler = RemoteNetworking.CreateHttpHandler(options);
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(6),
            };
            var target = new Uri(new Uri(serverUrl, UriKind.Absolute), "/");
            using var response = await client.GetAsync(
                target,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            return response.StatusCode != HttpStatusCode.ProxyAuthenticationRequired;
        }
        catch (Exception ex) when (
            ex is HttpRequestException or
            TaskCanceledException or
            OperationCanceledException or
            InvalidOperationException or
            NotSupportedException or
            FormatException)
        {
            return false;
        }
    }
}
