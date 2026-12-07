using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace NexaRemote.Server;

internal sealed class ScreenRelay
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private const int MaximumControlBytes = 4 * 1024;
    private const int MaximumInputBytes = 8 * 1024;
    private const int BufferSize = 32 * 1024;
    private const int MaximumInputMessagesPerSecond = 1000;
    private static readonly byte[] ControlDisabledMessage = "{\"type\":\"control\",\"enabled\":false}"u8.ToArray();
    private static readonly byte[] ControlEnabledMessage = "{\"type\":\"control\",\"enabled\":true}"u8.ToArray();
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
                await RelaySessionAsync(room, cancellationToken);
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

    private static async Task RelaySessionAsync(Room room, CancellationToken cancellationToken)
    {
        if (room.Host is null || room.Controller is null)
        {
            throw new InvalidOperationException("Kedua perangkat belum terhubung.");
        }

        using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await SendControlStateAsync(room, enabled: false, relayCancellation.Token);
        var frameTask = ForwardHostMessagesAsync(room, relayCancellation.Token);
        var inputTask = ForwardControllerInputAsync(room, relayCancellation.Token);
        var completedTask = await Task.WhenAny(frameTask, inputTask);
        relayCancellation.Cancel();

        try
        {
            await completedTask;
        }
        finally
        {
            try
            {
                await Task.WhenAll(frameTask, inputTask);
            }
            catch (OperationCanceledException) when (relayCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private static async Task ForwardHostMessagesAsync(Room room, CancellationToken cancellationToken)
    {
        var host = room.Host ?? throw new InvalidOperationException("Host belum terhubung.");
        var controller = room.Controller ?? throw new InvalidOperationException("Controller belum terhubung.");
        var buffer = new byte[BufferSize];
        var frameBytes = 0;
        while (host.State == WebSocketState.Open && controller.State == WebSocketState.Open)
        {
            var result = await host.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                frameBytes += result.Count;
                if (frameBytes > MaximumFrameBytes)
                {
                    throw new WebSocketException("Screen frame exceeds the configured size limit.");
                }

                await SendFrameAsync(
                    controller,
                    room.ControllerSendLock,
                    buffer.AsMemory(0, result.Count),
                    result.EndOfMessage,
                    cancellationToken);
                if (result.EndOfMessage)
                {
                    frameBytes = 0;
                }
                continue;
            }

            if (frameBytes != 0)
            {
                throw new WebSocketException("The Host interrupted a screen frame with a control message.");
            }

            var payload = await ReceiveTextMessageAsync(
                host,
                buffer,
                result.Count,
                result.EndOfMessage,
                MaximumControlBytes,
                cancellationToken);
            var enabled = ParseControlRequest(payload);
            await SendControlStateAsync(room, enabled, cancellationToken);
        }
    }

    private static async Task ForwardControllerInputAsync(Room room, CancellationToken cancellationToken)
    {
        var host = room.Host ?? throw new InvalidOperationException("Host belum terhubung.");
        var controller = room.Controller ?? throw new InvalidOperationException("Controller belum terhubung.");
        var buffer = new byte[BufferSize];
        var windowStarted = Environment.TickCount64;
        var messageCount = 0;
        while (controller.State == WebSocketState.Open && host.State == WebSocketState.Open)
        {
            var result = await controller.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new WebSocketException("Only input messages are permitted from the Controller.");
            }

            var payload = await ReceiveTextMessageAsync(
                controller,
                buffer,
                result.Count,
                result.EndOfMessage,
                MaximumInputBytes,
                cancellationToken);
            if (!IsAllowedInputRequest(payload))
            {
                throw new WebSocketException("The Controller sent an unsupported input message.");
            }

            var now = Environment.TickCount64;
            if (now - windowStarted >= 1000)
            {
                windowStarted = now;
                messageCount = 0;
            }
            if (++messageCount > MaximumInputMessagesPerSecond)
            {
                throw new WebSocketException("The Controller exceeded the input message rate limit.");
            }

            if (!room.ControlEnabled)
            {
                continue;
            }

            await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
        }
    }

    private static bool ParseControlRequest(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "control" ||
                !root.TryGetProperty("enabled", out var enabled) ||
                enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new WebSocketException("The Host sent an invalid control message.");
            }

            return enabled.GetBoolean();
        }
        catch (JsonException exception)
        {
            throw new WebSocketException("The Host sent invalid control JSON.", exception);
        }
    }

    private static bool IsAllowedInputRequest(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "input" ||
                !root.TryGetProperty("kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            return kind.GetString() is "mouse-move" or "mouse-button" or "wheel" or "key";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<byte[]> ReceiveTextMessageAsync(
        WebSocket socket,
        byte[] buffer,
        int initialCount,
        bool initialEndOfMessage,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        if (initialCount > maximumBytes)
        {
            throw new WebSocketException("The control message exceeds the configured size limit.");
        }

        message.Write(buffer, 0, initialCount);
        var endOfMessage = initialEndOfMessage;
        while (!endOfMessage)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("The connection closed while a control message was being read.");
            }
            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new WebSocketException("Control messages must be sent as text.");
            }
            if (message.Length + result.Count > maximumBytes)
            {
                throw new WebSocketException("The control message exceeds the configured size limit.");
            }

            message.Write(buffer, 0, result.Count);
            endOfMessage = result.EndOfMessage;
        }

        return message.ToArray();
    }

    private static async Task SendControlStateAsync(Room room, bool enabled, CancellationToken cancellationToken)
    {
        Volatile.Write(ref room.ControlEnabledValue, enabled ? 1 : 0);
        var payload = enabled ? ControlEnabledMessage : ControlDisabledMessage;
        var host = room.Host ?? throw new InvalidOperationException("Host belum terhubung.");
        var controller = room.Controller ?? throw new InvalidOperationException("Controller belum terhubung.");
        await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
        await SendTextAsync(controller, room.ControllerSendLock, payload, cancellationToken);
    }

    private static async Task SendFrameAsync(
        WebSocket socket,
        SemaphoreSlim gate,
        ReadOnlyMemory<byte> payload,
        bool endOfMessage,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(payload, WebSocketMessageType.Binary, endOfMessage, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task SendTextAsync(
        WebSocket socket,
        SemaphoreSlim gate,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed class Room
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public SemaphoreSlim HostSendLock { get; } = new(1, 1);
        public SemaphoreSlim ControllerSendLock { get; } = new(1, 1);
        public TaskCompletionSource Paired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WebSocket? Host { get; set; }
        public WebSocket? Controller { get; set; }
        public int ControlEnabledValue;

        public bool ControlEnabled => Volatile.Read(ref ControlEnabledValue) == 1;
    }
}
