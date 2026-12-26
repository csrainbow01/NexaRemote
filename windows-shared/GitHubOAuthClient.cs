using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NexaRemote.Windows.Shared;

public static class GitHubOAuthClient
{
    public static async Task<string> SignInAsync(
        string clientId,
        RemoteApiClient apiClient,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException("GitHub OAuth Client ID belum dikonfigurasi.");
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var redirectUri = $"http://127.0.0.1:{port}/";
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorizationUrl = new Uri(
            "https://github.com/login/oauth/authorize" +
            $"?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            "&response_type=code" +
            "&scope=" + Uri.EscapeDataString("read:user user:email") +
            $"&state={Uri.EscapeDataString(state)}" +
            "&code_challenge_method=S256" +
            $"&code_challenge={Uri.EscapeDataString(challenge)}");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var browser = Process.Start(new ProcessStartInfo(authorizationUrl.ToString())
            {
                UseShellExecute = true,
            });
            if (browser is null)
            {
                throw new InvalidOperationException("Browser default tidak dapat dibuka.");
            }
            browser.Dispose();

            var code = await ReadAuthorizationCodeAsync(
                listener,
                state,
                timeout.Token);
            return await apiClient.ExchangeGitHubCodeAsync(
                code,
                verifier,
                redirectUri,
                timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Login GitHub tidak selesai dalam 3 menit.");
        }
        catch (SocketException ex)
        {
            throw new HttpRequestException($"Callback login lokal gagal: {ex.Message}", ex);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Browser default tidak dapat dibuka: {ex.Message}", ex);
        }
    }

    private static async Task<string> ReadAuthorizationCodeAsync(
        TcpListener listener,
        string expectedState,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(
                stream,
                Encoding.ASCII,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024,
                leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(cancellationToken);
            if (requestLine is null)
            {
                await WriteResponseAsync(stream, "Permintaan login tidak valid.", "400 Bad Request", cancellationToken);
                continue;
            }

            var requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (requestParts.Length != 3 ||
                !string.Equals(requestParts[0], "GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, "Permintaan login tidak valid.", "400 Bad Request", cancellationToken);
                continue;
            }

            var callbackUri = new Uri(new Uri("http://127.0.0.1/"), requestParts[1]);
            var query = ParseQuery(callbackUri.Query);
            if (!string.Equals(callbackUri.AbsolutePath, "/", StringComparison.Ordinal))
            {
                await WriteResponseAsync(stream, "Alamat callback tidak valid.", "400 Bad Request", cancellationToken);
                continue;
            }

            var receivedState = query.GetValueOrDefault("state");
            if (receivedState is null ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(receivedState),
                    Encoding.UTF8.GetBytes(expectedState)))
            {
                await WriteResponseAsync(stream, "State login tidak cocok.", "400 Bad Request", cancellationToken);
                continue;
            }

            if (query.TryGetValue("error", out var error))
            {
                await WriteResponseAsync(stream, "Login GitHub dibatalkan. Kembali ke NexaDesk.", "200 OK", cancellationToken);
                throw new InvalidOperationException($"GitHub menolak login: {error}");
            }

            if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            {
                await WriteResponseAsync(stream, "GitHub tidak mengirim kode login.", "400 Bad Request", cancellationToken);
                continue;
            }

            await WriteResponseAsync(
                stream,
                "Otorisasi GitHub diterima. Kembali ke NexaDesk untuk menyelesaikan login.",
                "200 OK",
                cancellationToken,
                redirectToSite: true);
            return code;
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var key = separator < 0 ? part : part[..separator];
            var value = separator < 0 ? "" : part[(separator + 1)..];
            values[WebUtility.UrlDecode(key)] = WebUtility.UrlDecode(value);
        }
        return values;
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        string message,
        string status,
        CancellationToken cancellationToken,
        bool redirectToSite = false)
    {
        var redirect = redirectToSite
            ? "<meta http-equiv=\"refresh\" content=\"2;url=https://nexa-remote.cslink.web.id/\">"
            : string.Empty;
        var link = redirectToSite
            ? "<p><a href=\"https://nexa-remote.cslink.web.id/\">Open the NexaDesk website</a></p>"
            : string.Empty;
        var body = Encoding.UTF8.GetBytes(
            $"<!doctype html><html><meta charset=\"utf-8\"><title>NexaDesk</title>{redirect}<body>{message}{link}</body></html>");
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
