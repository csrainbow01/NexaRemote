using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace NexaRemote.Windows.Shared;

public sealed record DirectEndpointCandidate(string Host, int Port);

public sealed record DirectEndpointInfo(
    IReadOnlyList<DirectEndpointCandidate> Candidates,
    string CertificateFingerprint,
    string Key);

/// <summary>
/// Host-side direct listener for one session. The listener is advertised through
/// the relay server, accepts only a Controller that presents the session's
/// random key, and pins an ephemeral self-signed TLS certificate. The relay
/// server remains the fallback when a direct path cannot be established.
/// </summary>
public sealed class DirectSessionHost : IDisposable
{
    private const int MaximumHeaderBytes = 8 * 1024;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DataHandshakeTimeout = TimeSpan.FromSeconds(5);
    private static readonly ConditionalWeakTable<WebSocket, DataHandshakeMarker> DataHandshakeSockets = new();

    private readonly TcpListener listener;
    private readonly X509Certificate2 certificate;
    private readonly CancellationTokenSource acceptStop = new();
    private readonly Task acceptLoop;
    private readonly object gate = new();
    private readonly PathState screenState = new();
    private readonly PathState dataState = new();
    private int disposed;

    public DirectSessionHost(bool loopbackOnly = false)
    {
        X509Certificate2? generated = null;
        try
        {
            using var keyAlgorithm = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest(
                "CN=NexaDesk Direct",
                keyAlgorithm,
                HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(
                    certificateAuthority: false,
                    hasPathLengthConstraint: false,
                    pathLengthConstraint: 0,
                    critical: true));
            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    new OidCollection
                    {
                        new("1.3.6.1.5.5.7.3.1"),
                    },
                    critical: false));
            generated = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddHours(24));
            // Schannel cannot use the ephemeral CNG key created by
            // CreateSelfSigned directly as a server credential. Re-importing
            // the PFX with UserKeySet gives SslStream a usable private key.
            var pfx = generated.Export(X509ContentType.Pfx);
            certificate = X509CertificateLoader.LoadPkcs12(
                pfx,
                password: null,
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            generated?.Dispose();
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        Key = CreateKey();

        listener = new TcpListener(IPAddress.Any, 0);
        listener.Start(16);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        EndpointInfo = new DirectEndpointInfo(
            BuildCandidates(port, loopbackOnly),
            fingerprint,
            Key);
        acceptLoop = Task.Run(() => AcceptLoopAsync(acceptStop.Token));
    }

    public DirectEndpointInfo EndpointInfo { get; }

    public string Key { get; }

    public static async Task<DirectSessionHost?> TryOpenAsync(
        RemoteApiClient api,
        Guid sessionId,
        DeviceIdentity identity,
        bool loopbackOnly,
        CancellationToken cancellationToken = default)
    {
        DirectSessionHost? host = null;
        try
        {
            host = new DirectSessionHost(loopbackOnly);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            await api.RegisterDirectEndpointAsync(
                sessionId,
                identity,
                host.EndpointInfo,
                timeout.Token).ConfigureAwait(false);
            return host;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            host?.Dispose();
            throw;
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                OperationCanceledException or SocketException or CryptographicException)
        {
            host?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Waits for the Controller's direct screen connection and completes the
    /// small "direct-ready" handshake. Returns null when direct transport was
    /// disabled or the handshake failed; the caller then falls back to relay.
    /// </summary>
    public async Task<WebSocket?> WaitForScreenAsync(CancellationToken cancellationToken)
    {
        var socket = await WaitForPathAsync("screen", wait: null, cancellationToken).ConfigureAwait(false);
        return await CompleteReadyHandshakeAsync(socket, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for the Controller's direct file/clipboard connection. When both
    /// peers advertised the data-channel handshake protocol during the HTTP
    /// upgrade, completes the same "direct-ready" handshake as the screen path
    /// so the transport choice stays unambiguous near the Host's wait deadline.
    /// Older peers that did not advertise the protocol keep the original
    /// handshake-less data path. Returns null when direct transport was
    /// disabled or the handshake failed so the caller falls back to relay.
    /// </summary>
    public async Task<WebSocket?> WaitForDataAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        var socket = await WaitForPathAsync("data", wait, cancellationToken).ConfigureAwait(false);
        if (socket is null || !DataHandshakeSockets.TryGetValue(socket, out _))
        {
            return socket;
        }

        return await CompleteReadyHandshakeAsync(
            socket,
            cancellationToken,
            DataHandshakeTimeout).ConfigureAwait(false);
    }

    private static async Task<WebSocket?> CompleteReadyHandshakeAsync(
        WebSocket? socket,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (socket is null)
        {
            return null;
        }

        using var handshakeTimeout = timeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (handshakeTimeout is not null)
        {
            handshakeTimeout.CancelAfter(timeout!.Value);
        }

        try
        {
            await DirectWebSocketProtocol.SendReadyAndWaitForConfirmAsync(
                socket,
                handshakeTimeout?.Token ?? cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch (Exception ex) when (
            ex is WebSocketException or IOException or OperationCanceledException or
                ObjectDisposedException or JsonException)
        {
            CloseQuietly(socket);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public WebSocket? DisablePathAndTake(string path)
    {
        var state = GetPathState(path);
        return DisablePathAndTake(state);
    }

    public void DisableAll()
    {
        var screen = DisablePathAndTake(screenState);
        var data = DisablePathAndTake(dataState);
        CloseQuietly(screen);
        CloseQuietly(data);
    }

    private WebSocket? DisablePathAndTake(PathState state)
    {
        TaskCompletionSource? signal;
        WebSocket? pending;
        lock (gate)
        {
            state.Disabled = true;
            pending = state.Pending;
            state.Pending = null;
            signal = state.Signal;
            state.Signal = null;
        }

        signal?.TrySetResult();
        return pending;
    }

    private async Task<WebSocket?> WaitForPathAsync(
        string path,
        TimeSpan? wait,
        CancellationToken cancellationToken)
    {
        var state = GetPathState(path);
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pendingTask = WaitForPathCoreAsync(state, waitCts.Token);
        if (wait is null)
        {
            return await pendingTask.ConfigureAwait(false);
        }

        var delayTask = Task.Delay(wait.Value, cancellationToken);
        var winner = await Task.WhenAny(pendingTask, delayTask).ConfigureAwait(false);
        if (ReferenceEquals(winner, pendingTask))
        {
            try
            {
                return await pendingTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        waitCts.Cancel();
        WebSocket? late = null;
        try
        {
            late = await pendingTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }

        cancellationToken.ThrowIfCancellationRequested();
        return late ?? DisablePathAndTake(state);
    }

    private async Task<WebSocket?> WaitForPathCoreAsync(PathState state, CancellationToken cancellationToken)
    {
        while (true)
        {
            TaskCompletionSource signal;
            lock (gate)
            {
                if (state.Pending is not null)
                {
                    var pending = state.Pending;
                    state.Pending = null;
                    return pending;
                }

                if (state.Disabled)
                {
                    return null;
                }

                signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                state.Signal = signal;
            }

            using var registration = cancellationToken.Register(static value =>
            {
                var (host, pathState, waiter) =
                    ((DirectSessionHost Host, PathState State, TaskCompletionSource Waiter))value!;
                lock (host.gate)
                {
                    if (ReferenceEquals(pathState.Signal, waiter))
                    {
                        pathState.Signal = null;
                    }
                }

                waiter.TrySetCanceled();
            }, (this, state, signal));

            try
            {
                await signal.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken));
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var handedOff = false;
        SslStream? ssl = null;
        try
        {
            client.NoDelay = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HandshakeTimeout);
            ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.None,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, timeout.Token).ConfigureAwait(false);

            var request = await ReadHttpRequestAsync(ssl, timeout.Token).ConfigureAwait(false);
            if (request is null ||
                !request.TryGetValue("sec-websocket-key", out var webSocketKey) ||
                !IsValidWebSocketKey(webSocketKey) ||
                !request.TryGetValue("x-nexadirect-key", out var presentedKey) ||
                !FixedTimeEquals(presentedKey, Key))
            {
                await WriteHttpResponseAsync(ssl, "403 Forbidden", "Forbidden", timeout.Token)
                    .ConfigureAwait(false);
                return;
            }

            var path = request.TryGetValue(":path", out var requestPath) ? requestPath : string.Empty;
            PathState? state = path switch
            {
                "/screen" => screenState,
                "/data" => dataState,
                _ => null,
            };
            if (state is null || !TryClaimPath(state))
            {
                await WriteHttpResponseAsync(ssl, "409 Conflict", "Busy", timeout.Token)
                    .ConfigureAwait(false);
                return;
            }

            var supportsDataHandshake =
                path == "/data" &&
                request.TryGetValue("x-nexadirect-protocol", out var protocolVersion) &&
                protocolVersion == DirectWebSocketProtocol.DataProtocolVersion;
            var claimOwned = true;
            try
            {
                var accept = ComputeWebSocketAccept(webSocketKey);
                var protocolHeader = supportsDataHandshake
                    ? $"{DirectWebSocketProtocol.DataProtocolHeader}: " +
                        $"{DirectWebSocketProtocol.DataProtocolVersion}\r\n"
                    : string.Empty;
                var response = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n" +
                    protocolHeader +
                    "\r\n");
                await ssl.WriteAsync(response, timeout.Token).ConfigureAwait(false);
                await ssl.FlushAsync(timeout.Token).ConfigureAwait(false);

                var socket = WebSocket.CreateFromStream(ssl, new WebSocketCreationOptions
                {
                    IsServer = true,
                    KeepAliveInterval = TimeSpan.FromSeconds(20),
                });
                ssl = null;
                if (supportsDataHandshake)
                {
                    DataHandshakeSockets.Add(socket, new DataHandshakeMarker());
                }
                if (!Deliver(state, socket))
                {
                    CloseQuietly(socket);
                    return;
                }

                claimOwned = false;
                handedOff = true;
            }
            finally
            {
                if (claimOwned)
                {
                    ReleaseClaim(state);
                }
            }
        }
        catch (Exception ex) when (
            ex is OperationCanceledException or IOException or SocketException or
                AuthenticationException or ObjectDisposedException or WebSocketException or
                CryptographicException)
        {
        }
        finally
        {
            if (ssl is not null)
            {
                try
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                }
            }

            if (!handedOff)
            {
                client.Dispose();
            }
        }
    }

    private bool TryClaimPath(PathState state)
    {
        lock (gate)
        {
            if (state.Disabled || state.Claimed)
            {
                return false;
            }

            state.Claimed = true;
            return true;
        }
    }

    private void ReleaseClaim(PathState state)
    {
        lock (gate)
        {
            state.Claimed = false;
        }
    }

    private bool Deliver(PathState state, WebSocket socket)
    {
        TaskCompletionSource? signal;
        lock (gate)
        {
            if (state.Disabled)
            {
                return false;
            }

            state.Pending = socket;
            signal = state.Signal;
            state.Signal = null;
        }

        signal?.TrySetResult();
        return true;
    }

    private PathState GetPathState(string path) =>
        path switch
        {
            "screen" or "/screen" => screenState,
            "data" or "/data" => dataState,
            _ => throw new ArgumentException("Unknown direct session path.", nameof(path)),
        };

    private static async Task<Dictionary<string, string>?> ReadHttpRequestAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var headerBytes = await DirectWebSocketProtocol.ReadHeaderBlockAsync(
            stream,
            MaximumHeaderBytes,
            cancellationToken).ConfigureAwait(false);
        if (headerBytes is null)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(headerBytes);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return null;
        }

        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 3 ||
            requestLine[0] != "GET" ||
            !requestLine[2].StartsWith("HTTP/1.1", StringComparison.Ordinal))
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [":path"] = requestLine[1].Split('?', 2)[0],
        };
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0)
            {
                break;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                return null;
            }

            headers[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        if (!headers.TryGetValue("upgrade", out var upgrade) ||
            !upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase) ||
            !headers.TryGetValue("connection", out var connection) ||
            !connection.Contains("upgrade", StringComparison.OrdinalIgnoreCase) ||
            !headers.TryGetValue("sec-websocket-version", out var version) ||
            version != "13")
        {
            return null;
        }

        return headers;
    }

    private static async Task WriteHttpResponseAsync(
        Stream stream,
        string status,
        string body,
        CancellationToken cancellationToken)
    {
        var payload = Encoding.ASCII.GetBytes(body);
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\n" +
            "Connection: close\r\n" +
            "Content-Type: text/plain\r\n" +
            $"Content-Length: {payload.Length}\r\n\r\n");
        await stream.WriteAsync(headers, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsValidWebSocketKey(string value)
    {
        try
        {
            return Convert.FromBase64String(value).Length == 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ComputeWebSocketAccept(string key) =>
        Convert.ToBase64String(SHA1.HashData(
            Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

    private static bool FixedTimeEquals(string presented, string expected)
    {
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string CreateKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static IReadOnlyList<DirectEndpointCandidate> BuildCandidates(int port, bool loopbackOnly)
    {
        if (loopbackOnly)
        {
            return [new DirectEndpointCandidate(IPAddress.Loopback.ToString(), port)];
        }

        var addresses = new List<IPAddress>();
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up ||
                    network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(address) ||
                        address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!addresses.Contains(address))
                    {
                        addresses.Add(address);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        var ordered = addresses
            .OrderBy(AddressRank)
            .ThenBy(address => address.ToString(), StringComparer.Ordinal)
            .Take(8)
            .Select(address => new DirectEndpointCandidate(address.ToString(), port))
            .ToList();
        if (ordered.Count == 0)
        {
            ordered.Add(new DirectEndpointCandidate(IPAddress.Loopback.ToString(), port));
        }

        return ordered;
    }

    private static int AddressRank(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 4)
        {
            return 3;
        }

        if (bytes[0] == 192 && bytes[1] == 168)
        {
            return 0;
        }
        if (bytes[0] == 10)
        {
            return 0;
        }
        if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
        {
            return 0;
        }
        if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
        {
            return 1;
        }

        return 2;
    }

    private static void CloseQuietly(WebSocket? socket)
    {
        if (socket is null)
        {
            return;
        }

        try
        {
            socket.Abort();
            socket.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or WebSocketException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        acceptStop.Cancel();
        try
        {
            listener.Stop();
        }
        catch (SocketException)
        {
        }

        DisableAll();
        certificate.Dispose();
    }

    private sealed class DataHandshakeMarker
    {
    }

    private sealed class PathState
    {
        public bool Disabled { get; set; }
        public bool Claimed { get; set; }
        public WebSocket? Pending { get; set; }
        public TaskCompletionSource? Signal { get; set; }
    }
}

public static class DirectTransportConnector
{
    private const int MaximumResponseBytes = 8 * 1024;
    private static readonly TimeSpan CandidateTimeout = TimeSpan.FromMilliseconds(1200);
    private const int StaggerMs = 120;

    public static async Task<WebSocket> ConnectAsync(
        DirectEndpointInfo endpoint,
        string path,
        bool expectReady,
        CancellationToken cancellationToken)
    {
        if (endpoint.Candidates is not { Count: > 0 } candidates)
        {
            throw new IOException("The Host did not advertise a direct endpoint.");
        }

        var expectedCertificate = ParseCertificateFingerprint(endpoint.CertificateFingerprint);
        using var raceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task<WebSocket>>(candidates.Count);
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var delay = TimeSpan.FromMilliseconds(index * StaggerMs);
            pending.Add(ConnectCandidateAsync(
                endpoint,
                candidate,
                path,
                expectReady,
                expectedCertificate,
                delay,
                raceCancellation.Token));
        }

        Exception? lastError = null;
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(completed);
                try
                {
                    var socket = await completed.ConfigureAwait(false);
                    raceCancellation.Cancel();
                    DisposePending(pending);
                    return socket;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    raceCancellation.Cancel();
                    DisposePending(pending);
                    throw new OperationCanceledException(cancellationToken);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    lastError = ex;
                }
            }
        }
        finally
        {
            raceCancellation.Cancel();
            DisposePending(pending);
        }

        throw new IOException(
            lastError is null
                ? "The direct connection could not be established."
                : $"The direct connection could not be established: {lastError.Message}",
            lastError);
    }

    private static async Task<WebSocket> ConnectCandidateAsync(
        DirectEndpointInfo endpoint,
        DirectEndpointCandidate candidate,
        string path,
        bool expectReady,
        byte[] expectedCertificate,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CandidateTimeout);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, timeout.Token).ConfigureAwait(false);
        }

        var client = new TcpClient();
        SslStream? ssl = null;
        WebSocket? socket = null;
        var success = false;
        try
        {
            await client.ConnectAsync(candidate.Host, candidate.Port, timeout.Token).ConfigureAwait(false);
            client.NoDelay = true;
            ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "nexadesk-direct",
                EnabledSslProtocols = SslProtocols.None,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    CertificateMatches(certificate, expectedCertificate),
            }, timeout.Token).ConfigureAwait(false);

            var webSocketKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var protocolHeader = IsDataPath(path)
                ? $"{DirectWebSocketProtocol.DataProtocolHeader}: " +
                    $"{DirectWebSocketProtocol.DataProtocolVersion}\r\n"
                : string.Empty;
            var request = Encoding.ASCII.GetBytes(
                $"GET {path} HTTP/1.1\r\n" +
                "Host: nexadesk-direct\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Key: {webSocketKey}\r\n" +
                "Sec-WebSocket-Version: 13\r\n" +
                $"X-NexaDirect-Key: {endpoint.Key}\r\n" +
                protocolHeader + "\r\n");
            await ssl.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            await ssl.FlushAsync(timeout.Token).ConfigureAwait(false);

            var responseBytes = await DirectWebSocketProtocol.ReadHeaderBlockAsync(
                ssl,
                MaximumResponseBytes,
                timeout.Token).ConfigureAwait(false);
            if (responseBytes is null || !IsValidUpgradeResponse(responseBytes, webSocketKey))
            {
                throw new IOException("The direct Host rejected the connection.");
            }

            socket = WebSocket.CreateFromStream(ssl, new WebSocketCreationOptions
            {
                IsServer = false,
                KeepAliveInterval = TimeSpan.FromSeconds(20),
            });
            ssl = null;
            var negotiateDataHandshake =
                IsDataPath(path) && ResponseAdvertisesDataProtocol(responseBytes);
            if (expectReady || negotiateDataHandshake)
            {
                await DirectWebSocketProtocol.ExpectReadyAsync(socket, timeout.Token).ConfigureAwait(false);
                await DirectWebSocketProtocol.SendConfirmAsync(socket, timeout.Token).ConfigureAwait(false);
            }

            success = true;
            return socket;
        }
        finally
        {
            if (!success)
            {
                if (socket is not null)
                {
                    try
                    {
                        socket.Abort();
                        socket.Dispose();
                    }
                    catch (Exception ex) when (ex is ObjectDisposedException or WebSocketException)
                    {
                    }
                }
                else if (ssl is not null)
                {
                    try
                    {
                        await ssl.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                    }
                }

                client.Dispose();
            }
        }
    }

    private static bool IsDataPath(string path) =>
        string.Equals(path.TrimStart('/'), "data", StringComparison.Ordinal);

    private static bool ResponseAdvertisesDataProtocol(byte[] responseBytes)
    {
        var text = Encoding.ASCII.GetString(responseBytes);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            if (line[..separator].Trim().Equals(
                    DirectWebSocketProtocol.DataProtocolHeader,
                    StringComparison.OrdinalIgnoreCase) &&
                line[(separator + 1)..].Trim() == DirectWebSocketProtocol.DataProtocolVersion)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidUpgradeResponse(byte[] responseBytes, string webSocketKey)
    {
        var text = Encoding.ASCII.GetString(responseBytes);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || !lines[0].StartsWith("HTTP/1.1 101", StringComparison.Ordinal))
        {
            return false;
        }

        var expectedAccept = Convert.ToBase64String(SHA1.HashData(
            Encoding.ASCII.GetBytes(webSocketKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            if (line[..separator].Trim().Equals("Sec-WebSocket-Accept", StringComparison.OrdinalIgnoreCase) &&
                line[(separator + 1)..].Trim() == expectedAccept)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] ParseCertificateFingerprint(string value)
    {
        if (value.Length != 64)
        {
            throw new IOException("The direct Host certificate fingerprint is invalid.");
        }

        try
        {
            return Convert.FromHexString(value);
        }
        catch (FormatException ex)
        {
            throw new IOException("The direct Host certificate fingerprint is invalid.", ex);
        }
    }

    private static bool CertificateMatches(X509Certificate? certificate, byte[] expected)
    {
        if (certificate is null)
        {
            return false;
        }

        try
        {
            var actual = SHA256.HashData(certificate.GetRawCertData());
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static void DisposePending(List<Task<WebSocket>> tasks)
    {
        foreach (var task in tasks)
        {
            if (task.IsCompletedSuccessfully)
            {
                CloseQuietly(task.Result);
                continue;
            }

            if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    static completed =>
                    {
                        if (completed.IsCompletedSuccessfully)
                        {
                            CloseQuietly(completed.Result);
                        }
                        else
                        {
                            _ = completed.Exception;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                continue;
            }

            _ = task.Exception;
        }
    }

    private static void CloseQuietly(WebSocket? socket)
    {
        if (socket is null)
        {
            return;
        }

        try
        {
            socket.Abort();
            socket.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or WebSocketException)
        {
        }
    }
}

public static class DirectSessionClient
{
    private static readonly TimeSpan DiscoveryPollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromMilliseconds(2000);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(2200);

    /// <summary>
    /// Looks up the Host's advertised direct endpoint and tries to connect.
    /// Returns null when no endpoint is available or the direct path fails so
    /// the caller can use the relay without treating the failure as fatal.
    /// A cheap signed-in status poll waits for the Host's registration; the
    /// endpoint itself is fetched with a single device-proof lookup.
    /// </summary>
    public static async Task<WebSocket?> TryConnectAsync(
        RemoteApiClient api,
        Guid sessionId,
        DeviceIdentity identity,
        string path,
        bool waitForRegistration,
        TimeSpan registrationWait,
        CancellationToken cancellationToken)
    {
        var requestPath = "/" + path.TrimStart('/');
        // The screen path has always used the ready/confirm handshake. The data
        // path negotiates the same handshake during the HTTP upgrade, so peers
        // from earlier builds that do not support it keep working unchanged.
        var expectReady = requestPath == "/screen";
        var deadline = Environment.TickCount64 + (long)Math.Max(0, registrationWait.TotalMilliseconds);
        while (true)
        {
            DirectEndpointInfo? endpoint;
            try
            {
                using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                lookup.CancelAfter(LookupTimeout);
                var available = !waitForRegistration ||
                    await api.GetDirectEndpointStatusAsync(sessionId, identity, lookup.Token)
                        .ConfigureAwait(false);
                endpoint = available
                    ? await api.GetDirectEndpointAsync(sessionId, identity, lookup.Token)
                        .ConfigureAwait(false)
                    : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (
                ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                    OperationCanceledException or InvalidOperationException)
            {
                return null;
            }

            if (endpoint is { Candidates.Count: > 0 })
            {
                try
                {
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    connect.CancelAfter(ConnectTimeout);
                    return await DirectTransportConnector.ConnectAsync(
                        endpoint,
                        requestPath,
                        expectReady,
                        connect.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (
                    ex is IOException or OperationCanceledException or SocketException or
                        AuthenticationException or WebSocketException or ObjectDisposedException)
                {
                    return null;
                }
            }

            if (!waitForRegistration || Environment.TickCount64 >= deadline)
            {
                return null;
            }

            await Task.Delay(DiscoveryPollInterval, cancellationToken).ConfigureAwait(false);
        }
    }
}

internal static class DirectWebSocketProtocol
{
    public const string DataProtocolHeader = "X-NexaDirect-Protocol";
    public const string DataProtocolVersion = "2";
    private static readonly byte[] ReadyPayload = "{\"type\":\"direct-ready\"}"u8.ToArray();
    private static readonly byte[] ConfirmPayload = "{\"type\":\"direct-confirm\"}"u8.ToArray();

    public static async Task SendReadyAndWaitForConfirmAsync(
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        await socket.SendAsync(
            ReadyPayload,
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
        await ExpectMessageAsync(socket, "direct-confirm", cancellationToken).ConfigureAwait(false);
    }

    public static async Task SendConfirmAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        await socket.SendAsync(
            ConfirmPayload,
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
    }

    public static Task ExpectReadyAsync(WebSocket socket, CancellationToken cancellationToken) =>
        ExpectMessageAsync(socket, "direct-ready", cancellationToken);

    private static async Task ExpectMessageAsync(
        WebSocket socket,
        string expectedType,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[256];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("The direct peer closed the connection during the handshake.");
            }
            if (result.MessageType != WebSocketMessageType.Text || message.Length + result.Count > buffer.Length)
            {
                throw new WebSocketException("The direct peer sent an unexpected handshake message.");
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(message.ToArray());
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("type", out var type) &&
                    type.ValueKind == JsonValueKind.String &&
                    type.GetString() == expectedType)
                {
                    return;
                }
            }
            catch (JsonException)
            {
            }

            throw new WebSocketException("The direct peer sent an unexpected handshake message.");
        }
    }

    public static async Task<byte[]?> ReadHeaderBlockAsync(
        Stream stream,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        // Read one byte at a time so bytes after the terminating CRLFCRLF
        // (for example an immediate direct-ready WebSocket frame sent right
        // after the 101 response) remain in the stream for the WebSocket.
        var buffer = new byte[1];
        using var collected = new MemoryStream();
        while (collected.Length < maximumBytes)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (count <= 0)
            {
                return null;
            }

            collected.WriteByte(buffer[0]);
            var length = (int)collected.Length;
            if (length < 4)
            {
                continue;
            }

            var data = collected.GetBuffer();
            if (data[length - 4] == '\r' &&
                data[length - 3] == '\n' &&
                data[length - 2] == '\r' &&
                data[length - 1] == '\n')
            {
                return data.AsSpan(0, length - 4).ToArray();
            }
        }

        return null;
    }
}
