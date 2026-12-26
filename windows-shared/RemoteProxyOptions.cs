using System.Net;
using System.Net.WebSockets;

namespace NexaRemote.Windows.Shared;

public enum RemoteProxyMode
{
    None,
    System,
    Manual,
}

public enum RemoteProxyProtocol
{
    Http,
    Socks5,
}

/// <summary>
/// Transport proxy configuration shared by the desktop apps. The App project
/// maps the user's saved preferences onto this type, while the host and
/// controller keep using the Windows defaults.
/// </summary>
public sealed class RemoteProxyOptions
{
    public RemoteProxyMode Mode { get; init; } = RemoteProxyMode.None;

    public RemoteProxyProtocol Protocol { get; init; } = RemoteProxyProtocol.Http;

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; }

    public string Username { get; init; } = string.Empty;

    public string Password { get; init; } = string.Empty;

    public bool IsManualValid =>
        Mode == RemoteProxyMode.Manual &&
        !string.IsNullOrWhiteSpace(Host) &&
        Uri.CheckHostName(Host) != UriHostNameType.Unknown &&
        Port is > 0 and <= 65535;

    public bool TryCreateWebProxy(out IWebProxy? proxy)
    {
        proxy = null;
        if (Mode != RemoteProxyMode.Manual)
        {
            return true;
        }

        if (!IsManualValid)
        {
            return false;
        }

        var scheme = Protocol == RemoteProxyProtocol.Socks5 ? "socks5" : "http";
        if (!Uri.TryCreate($"{scheme}://{Host}:{Port}", UriKind.Absolute, out var address))
        {
            return false;
        }

        var webProxy = new WebProxy(address)
        {
            BypassProxyOnLocal = false,
        };
        if (!string.IsNullOrWhiteSpace(Username))
        {
            webProxy.Credentials = new NetworkCredential(Username, Password);
        }

        proxy = webProxy;
        return true;
    }
}

public static class RemoteNetworking
{
    private static RemoteProxyOptions current = new();

    public static RemoteProxyOptions Current
    {
        get => current;
        set => current = value ?? new RemoteProxyOptions();
    }

    public static HttpClientHandler CreateHttpHandler(bool allowAutoRedirect = true) =>
        CreateHttpHandler(Current, allowAutoRedirect);

    public static HttpClientHandler CreateHttpHandler(
        RemoteProxyOptions options,
        bool allowAutoRedirect = true)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
        };

        switch (options.Mode)
        {
            case RemoteProxyMode.System:
                handler.UseProxy = true;
                handler.Proxy = null;
                break;
            case RemoteProxyMode.Manual when options.TryCreateWebProxy(out var proxy):
                handler.UseProxy = true;
                handler.Proxy = proxy;
                break;
            default:
                handler.UseProxy = false;
                handler.Proxy = null;
                break;
        }

        return handler;
    }

    public static void Configure(ClientWebSocketOptions options) =>
        Configure(options, Current);

    public static void Configure(ClientWebSocketOptions options, RemoteProxyOptions proxy)
    {
        if (proxy.Mode == RemoteProxyMode.System)
        {
            options.Proxy = null;
            return;
        }

        if (proxy.Mode == RemoteProxyMode.Manual && proxy.TryCreateWebProxy(out var webProxy))
        {
            options.Proxy = webProxy;
            return;
        }

        // The default for ClientWebSocket is the system proxy. An empty
        // WebProxy resolves every destination directly, which gives us the
        // explicit "No Proxy" behaviour.
        options.Proxy = new WebProxy();
    }
}
