using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace NexaRemote.Server;

internal sealed class ScreenRelay
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private const int BufferSize = 32 * 1024;
    private readonly ConcurrentDictionary<Guid, Room> rooms = new();

    public void End(Guid sessionId)
    {
        if (!rooms.TryGetValue(sessionId, out var room))
        {
            return;
        }

        room.Completed.TrySetResult();
        room.Paired.TrySetResult();
        room.Host?.Abort();
        room.Controller?.Abort();
    }

    public async Task JoinAsync(
        Guid sessionId,
        string role,
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        var room = rooms.GetOrAdd(sessionId, static _ => new Room());
        await room.Gate.WaitAsync(cancellationToken);
        try
        {
            if (role == "host")
            {
                if (room.Host is not null)
                {
                    throw new InvalidOperationException("Host sudah terhubung ke sesi ini.");
                }

                room.Host = socket;
            }
            else
            {
                if (room.Controller is not null)
                {
                    throw new InvalidOperationException("Controller sudah terhubung ke sesi ini.");
                }

                room.Controller = socket;
            }

            if (room.Host is not null && room.Controller is not null)
            {
                room.Paired.TrySetResult();
            }
        }
        finally
        {
            room.Gate.Release();
        }

        try
        {
            await room.Paired.Task.WaitAsync(cancellationToken);
            if (role == "host")
            {
                await RelayHostScreenAsync(room, cancellationToken);
            }
            else
            {
                await room.Completed.Task.WaitAsync(cancellationToken);
            }
        }
        finally
        {
            room.Completed.TrySetResult();
            room.Paired.TrySetResult();
            room.Host?.Abort();
            room.Controller?.Abort();
            if (rooms.TryGetValue(sessionId, out var current) && ReferenceEquals(current, room))
            {
                rooms.TryRemove(sessionId, out _);
            }
        }
    }

    private static async Task RelayHostScreenAsync(Room room, CancellationToken cancellationToken)
    {
        var host = room.Host ?? throw new InvalidOperationException("Host belum terhubung.");
        var controller = room.Controller ?? throw new InvalidOperationException("Controller belum terhubung.");
        using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var forwardTask = ForwardFramesAsync(host, controller, relayCancellation.Token);
        var monitorTask = MonitorControllerAsync(controller, relayCancellation.Token);
        var completedTask = await Task.WhenAny(forwardTask, monitorTask);
        relayCancellation.Cancel();

        try
        {
            await completedTask;
        }
        finally
        {
            try
            {
                await Task.WhenAll(forwardTask, monitorTask);
            }
            catch (OperationCanceledException) when (relayCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private static async Task ForwardFramesAsync(
        WebSocket host,
        WebSocket controller,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var frameBytes = 0;
        while (host.State == WebSocketState.Open && controller.State == WebSocketState.Open)
        {
            var result = await host.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
            if (result.MessageType != WebSocketMessageType.Binary)
            {
                throw new WebSocketException("Only binary screen frames are permitted.");
            }

            frameBytes += result.Count;
            if (frameBytes > MaximumFrameBytes)
            {
                throw new WebSocketException("Screen frame exceeds the configured size limit.");
            }

            await controller.SendAsync(
                buffer.AsMemory(0, result.Count),
                WebSocketMessageType.Binary,
                result.EndOfMessage,
                cancellationToken);
            if (result.EndOfMessage)
            {
                frameBytes = 0;
            }
        }
    }

    private static async Task MonitorControllerAsync(WebSocket controller, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        while (controller.State == WebSocketState.Open)
        {
            var result = await controller.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            throw new WebSocketException("Controller messages are not allowed in screen-view mode.");
        }
    }

    private sealed class Room
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public TaskCompletionSource Paired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WebSocket? Host { get; set; }
        public WebSocket? Controller { get; set; }
    }
}
