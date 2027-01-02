using System.Net.WebSockets;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

/// <summary>
/// Selects the screen/data transport for a Host session. The Host advertises
/// a direct listener and also opens the relay as a pending fallback. If the
/// Controller reaches the direct listener first, the relay socket is discarded
/// and the direct path is used; otherwise the already-open relay socket is
/// used with no extra connection delay.
/// </summary>
internal sealed class HostSessionLink : IDisposable
{
    private const int DirectDataWaitMs = 3500;
    private readonly HostShareConnection connection;
    private readonly DirectSessionHost? directHost;
    private int disposed;

    private HostSessionLink(HostShareConnection connection, DirectSessionHost? directHost, bool isDirect)
    {
        this.connection = connection;
        this.directHost = directHost;
        IsDirect = isDirect;
    }

    public HostShareConnection Connection => connection;

    public bool IsDirect { get; }

    public Task ReceiveTask { get; private set; } = Task.CompletedTask;

    public static async Task<HostSessionLink> ConnectScreenAsync(
        RemoteApiClient api,
        DeviceIdentity identity,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var directHost = await DirectSessionHost.TryOpenAsync(
            api,
            sessionId,
            identity,
            loopbackOnly: false,
            cancellationToken).ConfigureAwait(false);
        try
        {
            if (directHost is null)
            {
                var relayOnly = await api.ConnectScreenAsync(
                    sessionId,
                    identity,
                    DeviceKeyRole.Host,
                    cancellationToken).ConfigureAwait(false);
                return CreateRelayLink(relayOnly, cancellationToken);
            }

            var relaySocket = await api.ConnectScreenAsync(
                sessionId,
                identity,
                DeviceKeyRole.Host,
                cancellationToken).ConfigureAwait(false);
            var relayConnection = new HostShareConnection(relaySocket);
            var relayReceiveTask = relayConnection.ReceiveAsync(cancellationToken);
            using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var cancelTask = Task.Delay(Timeout.Infinite, waitCancellation.Token);
            Task<WebSocket?>? directTask = directHost.WaitForScreenAsync(waitCancellation.Token);
            Task<bool>? relayFirstMessage = relayConnection.WaitForFirstMessageAsync();
            try
            {
                while (true)
                {
                    // If the Controller already paired through the relay, it is
                    // using the relay socket, so the relay must win the race.
                    if (relayFirstMessage is { IsCompletedSuccessfully: true, Result: true })
                    {
                        return await ChooseRelayAsync(
                            relayConnection,
                            relayReceiveTask,
                            directTask,
                            directHost,
                            waitCancellation,
                            cancellationToken).ConfigureAwait(false);
                    }

                    var waits = new List<Task>(3);
                    if (directTask is not null)
                    {
                        waits.Add(directTask);
                    }
                    if (relayFirstMessage is not null)
                    {
                        waits.Add(relayFirstMessage);
                    }
                    waits.Add(cancelTask);
                    var winner = await Task.WhenAny(waits).ConfigureAwait(false);
                    if (ReferenceEquals(winner, cancelTask))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new OperationCanceledException(cancellationToken);
                    }

                    if (relayFirstMessage is { IsCompletedSuccessfully: true, Result: true })
                    {
                        return await ChooseRelayAsync(
                            relayConnection,
                            relayReceiveTask,
                            directTask,
                            directHost,
                            waitCancellation,
                            cancellationToken).ConfigureAwait(false);
                    }

                    if (directTask is not null && ReferenceEquals(winner, directTask))
                    {
                        var directSocket = await directTask.ConfigureAwait(false);
                        directTask = null;
                        if (directSocket is not null)
                        {
                            if (relayFirstMessage is { IsCompletedSuccessfully: true, Result: true })
                            {
                                CloseQuietly(directSocket);
                                return await ChooseRelayAsync(
                                    relayConnection,
                                    relayReceiveTask,
                                    directTask,
                                    directHost,
                                    waitCancellation,
                                    cancellationToken).ConfigureAwait(false);
                            }

                            waitCancellation.Cancel();
                            // The relay was only a pending fallback. Closing it before
                            // a Controller joined does not end the session on the server.
                            relayConnection.Dispose();
                            Observe(relayReceiveTask);
                            var directConnection = new HostShareConnection(directSocket);
                            return new HostSessionLink(
                                directConnection,
                                directHost,
                                isDirect: true)
                            {
                                ReceiveTask = directConnection.ReceiveAsync(cancellationToken),
                            };
                        }

                        if (relayFirstMessage is null)
                        {
                            throw new WebSocketException(
                                "The screen connection closed before the Controller joined.");
                        }

                        // Direct handshake was abandoned or failed; relay is the only path.
                        continue;
                    }

                    if (relayFirstMessage is not null && ReferenceEquals(winner, relayFirstMessage))
                    {
                        var paired = await relayFirstMessage.ConfigureAwait(false);
                        if (paired)
                        {
                            return await ChooseRelayAsync(
                                relayConnection,
                                relayReceiveTask,
                                directTask,
                                directHost,
                                waitCancellation,
                                cancellationToken).ConfigureAwait(false);
                        }

                        // The relay socket closed before the Controller joined.
                        relayFirstMessage = null;
                        if (directTask is null)
                        {
                            throw new WebSocketException(
                                "The screen connection closed before the Controller joined.");
                        }
                    }
                }
            }
            catch
            {
                waitCancellation.Cancel();
                relayConnection.Dispose();
                Observe(relayReceiveTask);
                await CloseDirectSocketAsync(directTask).ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            directHost?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Attaches the file/clipboard data channel. On the direct screen path the
    /// Host briefly waits for the Controller's direct data socket before
    /// falling back to the relay data socket.
    /// </summary>
    public async Task AttachDataAsync(
        RemoteApiClient api,
        DeviceIdentity identity,
        Guid sessionId,
        Action<SessionDataChannel> attach,
        Action<string> status,
        CancellationToken cancellationToken,
        string failureLabel = "File transfer")
    {
        SessionDataChannel? channel = null;
        WebSocket? socket = null;
        try
        {
            if (IsDirect && directHost is not null)
            {
                socket = await directHost.WaitForDataAsync(
                    TimeSpan.FromMilliseconds(DirectDataWaitMs),
                    cancellationToken);
            }

            socket ??= await api.ConnectDataAsync(
                sessionId,
                identity,
                DeviceKeyRole.Host,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            channel = new SessionDataChannel(socket);
            socket = null;
            attach(channel);
            _ = channel.ReceiveAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CloseQuietly(socket);
            channel?.Dispose();
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or WebSocketException or
                TaskCanceledException or InvalidOperationException or IOException or
                ObjectDisposedException)
        {
            CloseQuietly(socket);
            channel?.Dispose();
            status($"{failureLabel} is unavailable: {ex.Message}");
        }
    }

    private static async Task<HostSessionLink> ChooseRelayAsync(
        HostShareConnection relayConnection,
        Task relayReceiveTask,
        Task<WebSocket?>? directTask,
        DirectSessionHost directHost,
        CancellationTokenSource waitCancellation,
        CancellationToken receiveToken)
    {
        waitCancellation.Cancel();
        directHost.Dispose();
        await CloseDirectSocketAsync(directTask).ConfigureAwait(false);
        return new HostSessionLink(relayConnection, directHost: null, isDirect: false)
        {
            ReceiveTask = relayReceiveTask,
        };
    }

    private static HostSessionLink CreateRelayLink(WebSocket socket, CancellationToken cancellationToken)
    {
        var connection = new HostShareConnection(socket);
        return new HostSessionLink(connection, directHost: null, isDirect: false)
        {
            ReceiveTask = connection.ReceiveAsync(cancellationToken),
        };
    }

    private static async Task CloseDirectSocketAsync(Task<WebSocket?>? directTask)
    {
        if (directTask is null)
        {
            return;
        }

        try
        {
            CloseQuietly(await directTask.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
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

    private static void Observe(Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        connection.Dispose();
        directHost?.Dispose();
        Observe(ReceiveTask);
    }
}

/// <summary>
/// Data-only link for a transfer-only Host session. The Host advertises a
/// direct listener and opens the relay data socket as a pending fallback.
/// If the Controller connects directly within the short wait, the direct
/// socket wins and the unused relay socket is discarded; otherwise the
/// already-open relay socket is used. Neither socket is read until the caller
/// has attached the FileTransferSession subscribers and calls StartReceive, so
/// early requests such as fs-list cannot be lost.
/// </summary>
internal sealed class HostDataLink : IDisposable
{
    private const int DirectDataWaitMs = 3500;
    private readonly SessionDataChannel channel;
    private readonly CancellationToken receiveCancellationToken;
    private Task? receiveTask;
    private int receiveStarted;
    private int disposed;

    private HostDataLink(SessionDataChannel channel, CancellationToken cancellationToken)
    {
        this.channel = channel;
        receiveCancellationToken = cancellationToken;
    }

    public SessionDataChannel Channel => channel;

    public Task ReceiveTask => Volatile.Read(ref receiveTask) ?? Task.CompletedTask;

    public void StartReceive()
    {
        if (Interlocked.Exchange(ref receiveStarted, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref receiveTask, channel.ReceiveAsync(receiveCancellationToken));
    }

    public static async Task<HostDataLink> ConnectAsync(
        RemoteApiClient api,
        DeviceIdentity identity,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var directHost = await DirectSessionHost.TryOpenAsync(
            api,
            sessionId,
            identity,
            loopbackOnly: false,
            cancellationToken).ConfigureAwait(false);
        try
        {
            if (directHost is null)
            {
                var relayOnlySocket = await api.ConnectDataAsync(
                    sessionId,
                    identity,
                    DeviceKeyRole.Host,
                    cancellationToken).ConfigureAwait(false);
                return new HostDataLink(new SessionDataChannel(relayOnlySocket), cancellationToken);
            }

            using var raceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<WebSocket?> directTask = directHost.WaitForDataAsync(
                TimeSpan.FromMilliseconds(DirectDataWaitMs),
                raceCancellation.Token);
            Task<WebSocket?> relayTask = ConnectRelayAsync(raceCancellation.Token);
            try
            {
                var first = await Task.WhenAny(relayTask, directTask).ConfigureAwait(false);
                if (ReferenceEquals(first, directTask))
                {
                    var directSocket = await directTask.ConfigureAwait(false);
                    if (directSocket is not null)
                    {
                        // The direct handshake completed. Cancel a relay attempt
                        // that is still in flight and close any socket it produced.
                        raceCancellation.Cancel();
                        ObserveAndClose(relayTask);
                        directHost.Dispose();
                        directHost = null;
                        return new HostDataLink(new SessionDataChannel(directSocket), cancellationToken);
                    }

                    // Direct transport was not available; the relay socket is
                    // still the pending fallback.
                    var fallbackSocket = await relayTask.ConfigureAwait(false);
                    if (fallbackSocket is null)
                    {
                        throw new IOException("The relay data connection was not established.");
                    }
                    directHost.Dispose();
                    directHost = null;
                    return new HostDataLink(new SessionDataChannel(fallbackSocket), cancellationToken);
                }

                WebSocket? relaySocket = null;
                Exception? relayFailure = null;
                try
                {
                    relaySocket = await relayTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (
                    ex is RemoteApiException or HttpRequestException or WebSocketException or
                        TaskCanceledException or OperationCanceledException or IOException or
                        InvalidOperationException)
                {
                    relayFailure = ex;
                }

                var directSocketAfterRelay = await directTask.ConfigureAwait(false);
                if (directSocketAfterRelay is not null)
                {
                    CloseQuietly(relaySocket);
                    directHost.Dispose();
                    directHost = null;
                    return new HostDataLink(new SessionDataChannel(directSocketAfterRelay), cancellationToken);
                }

                if (relayFailure is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(relayFailure).Throw();
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (relaySocket is null)
                {
                    throw new IOException("The relay data connection was not established.");
                }
                directHost.Dispose();
                directHost = null;
                return new HostDataLink(new SessionDataChannel(relaySocket), cancellationToken);
            }
            catch
            {
                raceCancellation.Cancel();
                ObserveAndClose(directTask);
                ObserveAndClose(relayTask);
                throw;
            }
        }
        catch
        {
            directHost?.Dispose();
            throw;
        }

        async Task<WebSocket?> ConnectRelayAsync(CancellationToken token) =>
            await api.ConnectDataAsync(
                sessionId,
                identity,
                DeviceKeyRole.Host,
                token).ConfigureAwait(false);
    }

    private static void ObserveAndClose(Task<WebSocket?> task)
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

        channel.Dispose();
        _ = ReceiveTask.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
