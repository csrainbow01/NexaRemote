using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace NexaRemote.Server;

internal sealed class ScreenRelay
{
    private const int MaximumFrameBytes = 4 * 1024 * 1024;
    private const int MaximumControlBytes = 4 * 1024;
    private const int MaximumInputBytes = 8 * 1024;
    private const int MaximumScreenProtocolBytes = 1024;
    private const int MaximumPowerRequestBytes = 512;
    private const int MaximumPowerResultBytes = 2048;
    private const int MaximumPowerMessageChars = 400;
    private const int MaximumDataTextBytes = 128 * 1024;
    private const int MaximumDataBinaryBytes = 512 * 1024;
    private const int MaximumTerminalTextBytes = 48 * 1024;
    private const int MaximumTerminalInputBytes = 8 * 1024;
    private const int MaximumTerminalOutputBytes = 32 * 1024;
    private const int MaximumTerminalMessageChars = 400;
    private const int MinimumTerminalColumns = 20;
    private const int MaximumTerminalColumns = 500;
    private const int MinimumTerminalRows = 5;
    private const int MaximumTerminalRows = 200;
    private const int BufferSize = 32 * 1024;
    private const int DataBufferSize = 64 * 1024;
    private const int MaximumMouseMovesPerSecond = 150;
    private const int MaximumOtherInputMessagesPerSecond = 3000;
    private const long DirectEndpointLifetimeMs = 60 * 60 * 1000;
    private static readonly byte[] ControlDisabledMessage = "{\"type\":\"control\",\"enabled\":false}"u8.ToArray();
    private static readonly byte[] ControlEnabledMessage = "{\"type\":\"control\",\"enabled\":true}"u8.ToArray();
    private static readonly string[] AllowedDataMessageTypes =
    [
        "file-offer",
        "file-accept",
        "file-decline",
        "file-cancel",
        "file-complete",
        "file-ack",
        "file-chunk-ack",
        "file-request",
        "file-pause",
        "file-resume",
        "fs-list",
        "fs-list-result",
        "fs-mkdir",
        "fs-mkdir-result",
        "clipboard-files",
        "data-ping",
        "data-pong",
        "terminal-start",
        "terminal-input",
        "terminal-close",
        "terminal-output",
        "terminal-exit",
        "terminal-error",
    ];
    private readonly ConcurrentDictionary<Guid, Room> rooms = new();
    private readonly ConcurrentDictionary<Guid, Room> dataRooms = new();
    private readonly ConcurrentDictionary<Guid, DirectEndpointEntry> directEndpoints = new();

    public void End(Guid sessionId)
    {
        EndRoom(rooms, sessionId);
        EndRoom(dataRooms, sessionId);
        directEndpoints.TryRemove(sessionId, out _);
    }

    public void RegisterDirectEndpoint(Guid sessionId, DirectEndpointRegistration registration)
    {
        var now = Environment.TickCount64;
        foreach (var entry in directEndpoints)
        {
            if (now - entry.Value.RegisteredAtMs > DirectEndpointLifetimeMs)
            {
                directEndpoints.TryRemove(entry.Key, out _);
            }
        }

        directEndpoints[sessionId] = new DirectEndpointEntry(registration, now);
    }

    public DirectEndpointRegistration? GetDirectEndpoint(Guid sessionId)
    {
        if (!directEndpoints.TryGetValue(sessionId, out var entry))
        {
            return null;
        }

        if (Environment.TickCount64 - entry.RegisteredAtMs > DirectEndpointLifetimeMs)
        {
            directEndpoints.TryRemove(sessionId, out _);
            return null;
        }

        return entry.Registration;
    }

    private static void EndRoom(ConcurrentDictionary<Guid, Room> source, Guid sessionId)
    {
        if (!source.TryGetValue(sessionId, out var room))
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
        CancellationToken cancellationToken,
        bool initialControl = false,
        Action? onPaired = null)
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
            onPaired?.Invoke();
            if (role == "host")
            {
                await RelaySessionAsync(room, initialControl, cancellationToken);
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

    public async Task JoinDataAsync(
        Guid sessionId,
        string role,
        WebSocket socket,
        CancellationToken cancellationToken,
        bool allowTerminal = false)
    {
        var room = dataRooms.GetOrAdd(sessionId, static _ => new Room());
        await room.Gate.WaitAsync(cancellationToken);
        try
        {
            if (role == "host")
            {
                if (room.Host is not null)
                {
                    throw new InvalidOperationException("Host sudah terhubung ke kanal data ini.");
                }

                room.Host = socket;
            }
            else
            {
                if (room.Controller is not null)
                {
                    throw new InvalidOperationException("Controller sudah terhubung ke kanal data ini.");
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
                await RelayDataSessionAsync(sessionId, room, allowTerminal, cancellationToken);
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
            if (dataRooms.TryGetValue(sessionId, out var current) && ReferenceEquals(current, room))
            {
                dataRooms.TryRemove(sessionId, out _);
            }
        }
    }

    private async Task RelayDataSessionAsync(
        Guid sessionId,
        Room room,
        bool allowTerminal,
        CancellationToken cancellationToken)
    {
        if (room.Host is null || room.Controller is null)
        {
            throw new InvalidOperationException("Kedua perangkat belum terhubung ke kanal data.");
        }

        using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var hostTask = ForwardDataMessagesAsync(
            sessionId,
            room.Host,
            room.Controller,
            room.ControllerSendLock,
            fromController: false,
            allowTerminal,
            relayCancellation.Token);
        var controllerTask = ForwardDataMessagesAsync(
            sessionId,
            room.Controller,
            room.Host,
            room.HostSendLock,
            fromController: true,
            allowTerminal,
            relayCancellation.Token);
        var completedTask = await Task.WhenAny(hostTask, controllerTask);
        relayCancellation.Cancel();

        try
        {
            await completedTask;
        }
        finally
        {
            try
            {
                await Task.WhenAll(hostTask, controllerTask);
            }
            catch (OperationCanceledException) when (relayCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private async Task ForwardDataMessagesAsync(
        Guid sessionId,
        WebSocket from,
        WebSocket to,
        SemaphoreSlim sendLock,
        bool fromController,
        bool allowTerminal,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[DataBufferSize];
        while (from.State == WebSocketState.Open && to.State == WebSocketState.Open)
        {
            var result = await from.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            var messageType = result.MessageType;
            var maximumBytes = messageType == WebSocketMessageType.Binary
                ? MaximumDataBinaryBytes
                : MaximumDataTextBytes;
            using var message = new MemoryStream();
            while (true)
            {
                if (message.Length + result.Count > maximumBytes)
                {
                    throw new WebSocketException("The data message exceeds the configured size limit.");
                }

                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    break;
                }

                result = await from.ReceiveAsync(buffer.AsMemory(), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
                if (result.MessageType != messageType)
                {
                    throw new WebSocketException("The data message mixed text and binary content.");
                }
            }

            if (messageType == WebSocketMessageType.Binary)
            {
                if (message.Length < 16)
                {
                    throw new WebSocketException("The data chunk is missing its transfer header.");
                }
            }
            else
            {
                var text = message.GetBuffer().AsSpan(0, (int)message.Length);
                if (!TryValidateDataText(text, fromController, allowTerminal, out var isTerminal))
                {
                    throw new WebSocketException("The data channel received an unsupported message.");
                }

                // Terminal traffic is only relayed while the screen session exists
                // and full control is currently enabled. Dropping the message keeps
                // the data channel (and any file transfer) alive when control is
                // revoked; the Host also enforces the same rule on direct links.
                if (isTerminal && !CanRelayTerminal(sessionId))
                {
                    continue;
                }
            }

            await SendDataAsync(
                to,
                sendLock,
                message.GetBuffer().AsMemory(0, (int)message.Length),
                messageType,
                cancellationToken);
        }
    }

    private bool CanRelayTerminal(Guid sessionId)
    {
        if (!rooms.TryGetValue(sessionId, out var screenRoom) ||
            screenRoom.Completed.Task.IsCompleted)
        {
            return false;
        }

        return screenRoom.ControlEnabled;
    }

    private static bool IsTerminalMessageType(string? messageType) =>
        messageType is "terminal-start" or "terminal-input" or "terminal-close" or
            "terminal-output" or "terminal-exit" or "terminal-error";

    private static bool TryValidateDataText(
        ReadOnlySpan<byte> payload,
        bool fromController,
        bool allowTerminal,
        out bool isTerminal)
    {
        isTerminal = false;
        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions
            {
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var messageType = type.GetString();
            if (messageType is null || Array.IndexOf(AllowedDataMessageTypes, messageType) < 0)
            {
                return false;
            }

            if (!IsTerminalMessageType(messageType))
            {
                return true;
            }

            isTerminal = true;
            if (!allowTerminal ||
                payload.Length > MaximumTerminalTextBytes ||
                !IsValidTerminalText(root, messageType, fromController))
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidTerminalText(
        JsonElement root,
        string messageType,
        bool fromController)
    {
        if (!root.TryGetProperty("terminalId", out var terminalIdElement) ||
            terminalIdElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var terminalId = terminalIdElement.GetString();
        if (terminalId is not { Length: 36 } ||
            !Guid.TryParseExact(terminalId, "D", out _))
        {
            return false;
        }

        if (fromController)
        {
            switch (messageType)
            {
                case "terminal-start":
                    return root.TryGetProperty("shell", out var shellElement) &&
                        shellElement.ValueKind == JsonValueKind.String &&
                        shellElement.GetString() is "powershell" or "cmd" &&
                        TryReadBoundedInt(root, "cols", MinimumTerminalColumns, MaximumTerminalColumns, out _) &&
                        TryReadBoundedInt(root, "rows", MinimumTerminalRows, MaximumTerminalRows, out _);
                case "terminal-input":
                    return TryReadTerminalBase64(root, "data", MaximumTerminalInputBytes, out _);
                case "terminal-close":
                    return true;
                default:
                    return false;
            }
        }

        switch (messageType)
        {
            case "terminal-output":
                return root.TryGetProperty("stream", out var streamElement) &&
                    streamElement.ValueKind == JsonValueKind.String &&
                    streamElement.GetString() is "stdout" or "stderr" &&
                    TryReadTerminalBase64(root, "data", MaximumTerminalOutputBytes, out _);
            case "terminal-exit":
                if (!root.TryGetProperty("code", out var codeElement) ||
                    codeElement.ValueKind != JsonValueKind.Number ||
                    !codeElement.TryGetInt32(out _))
                {
                    return false;
                }

                if (root.TryGetProperty("message", out var exitMessageElement))
                {
                    if (exitMessageElement.ValueKind == JsonValueKind.Null)
                    {
                        return true;
                    }
                    if (exitMessageElement.ValueKind != JsonValueKind.String ||
                        exitMessageElement.GetString() is not { Length: <= MaximumTerminalMessageChars })
                    {
                        return false;
                    }
                }

                return true;
            case "terminal-error":
                return root.TryGetProperty("message", out var errorElement) &&
                    errorElement.ValueKind == JsonValueKind.String &&
                    errorElement.GetString() is { Length: > 0 and <= MaximumTerminalMessageChars } errorMessage &&
                    !string.IsNullOrWhiteSpace(errorMessage);
            default:
                return false;
        }
    }

    private static bool TryReadBoundedInt(
        JsonElement root,
        string name,
        int minimum,
        int maximum,
        out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out value) &&
            value >= minimum &&
            value <= maximum;
    }

    private static bool TryReadTerminalBase64(
        JsonElement root,
        string name,
        int maximumRawBytes,
        out byte[] bytes)
    {
        bytes = [];
        if (!root.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = element.GetString();
        if (text is null ||
            !IsCanonicalTerminalBase64(text) ||
            text.Length > ((maximumRawBytes + 2) / 3) * 4)
        {
            return false;
        }

        var buffer = new byte[(text.Length / 4) * 3];
        if (!Convert.TryFromBase64String(text, buffer, out var written) ||
            written < 1 ||
            written > maximumRawBytes)
        {
            return false;
        }

        bytes = buffer.AsSpan(0, written).ToArray();
        return true;
    }

    private static bool IsCanonicalTerminalBase64(string value)
    {
        if (value.Length == 0 || value.Length % 4 != 0)
        {
            return false;
        }

        var padding = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '=')
            {
                if (index < value.Length - 2)
                {
                    return false;
                }
                padding++;
                continue;
            }
            if (padding > 0)
            {
                return false;
            }
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or
                (>= '0' and <= '9') or '+' or '/'))
            {
                return false;
            }
        }

        if (padding > 2)
        {
            return false;
        }
        if (padding == 0)
        {
            return true;
        }

        // Canonical base64 requires the unused low bits of the final data
        // character to be zero so every byte sequence has one encoding.
        var last = TerminalBase64Value(value[value.Length - padding - 1]);
        return padding == 1 ? (last & 0x03) == 0 : (last & 0x0F) == 0;
    }

    private static int TerminalBase64Value(char character) =>
        character switch
        {
            >= 'A' and <= 'Z' => character - 'A',
            >= 'a' and <= 'z' => character - 'a' + 26,
            >= '0' and <= '9' => character - '0' + 52,
            '+' => 62,
            '/' => 63,
            _ => -1,
        };

    private static async Task RelaySessionAsync(
        Room room,
        bool initialControl,
        CancellationToken cancellationToken)
    {
        if (room.Host is null || room.Controller is null)
        {
            throw new InvalidOperationException("Kedua perangkat belum terhubung.");
        }

        using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await SendControlStateAsync(room, enabled: initialControl, relayCancellation.Token);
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
            var messageType = ReadMessageType(payload);
            if (messageType == "screen-protocol")
            {
                if (!IsValidScreenProtocol(payload))
                {
                    throw new WebSocketException("The Host sent an invalid screen protocol message.");
                }

                await SendTextAsync(controller, room.ControllerSendLock, payload, cancellationToken);
                continue;
            }

            if (messageType == "latency-probe")
            {
                if (!IsValidLatencyProbe(payload))
                {
                    throw new WebSocketException("The Host sent an invalid latency probe message.");
                }

                await SendTextAsync(controller, room.ControllerSendLock, payload, cancellationToken);
                continue;
            }

            if (messageType == "power-result")
            {
                if (!IsValidPowerResult(payload))
                {
                    throw new WebSocketException("The Host sent an invalid power result message.");
                }

                await SendTextAsync(controller, room.ControllerSendLock, payload, cancellationToken);
                continue;
            }

            if (messageType != "control")
            {
                throw new WebSocketException("The Host sent an unsupported control message.");
            }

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
        var mouseMoveCount = 0;
        var otherInputCount = 0;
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

            var inputKind = ReadInputKind(payload);
            if (inputKind is not null)
            {
                var now = Environment.TickCount64;
                if (now - windowStarted >= 1000)
                {
                    windowStarted = now;
                    mouseMoveCount = 0;
                    otherInputCount = 0;
                }

                if (inputKind == "mouse-move")
                {
                    if (++mouseMoveCount > MaximumMouseMovesPerSecond)
                    {
                        continue;
                    }
                }
                else if (++otherInputCount > MaximumOtherInputMessagesPerSecond)
                {
                    continue;
                }

                if (!room.ControlEnabled)
                {
                    continue;
                }

                await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
                continue;
            }

            if (IsValidScreenProtocol(payload))
            {
                await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
                continue;
            }

            if (IsValidStreamFeedback(payload))
            {
                await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
                continue;
            }

            if (IsValidLatencyProbe(payload))
            {
                await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
                continue;
            }

            if (IsValidPowerRequest(payload))
            {
                if (!room.ControlEnabled)
                {
                    continue;
                }

                await SendTextAsync(host, room.HostSendLock, payload, cancellationToken);
                continue;
            }

            throw new WebSocketException("The Controller sent an unsupported input message.");
        }
    }

    private static string? ReadMessageType(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String)
            {
                return type.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static bool IsValidScreenProtocol(byte[] payload)
    {
        if (payload.Length > MaximumScreenProtocolBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "screen-protocol" ||
                !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var versionValue) ||
                versionValue is not (1 or 2))
            {
                return false;
            }

            if (root.TryGetProperty("codec", out var codec) &&
                (codec.ValueKind != JsonValueKind.String || codec.GetString()!.Length > 16))
            {
                return false;
            }

            if (!IsValidOptionalNumber(root, "width", 2, 8192) ||
                !IsValidOptionalNumber(root, "height", 2, 8192) ||
                !IsValidOptionalNumber(root, "fps", 1, 120) ||
                !IsValidOptionalNumber(root, "bitrate", 0, 50_000_000))
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidOptionalNumber(
        JsonElement root,
        string name,
        int minimum,
        int maximum,
        bool allowDouble = false)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        if (value.TryGetInt32(out var number))
        {
            return number >= minimum && number <= maximum;
        }

        return allowDouble &&
               value.TryGetDouble(out var real) &&
               double.IsFinite(real) &&
               real >= minimum &&
               real <= maximum;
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

    private static string? ReadInputKind(byte[] payload)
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
                return null;
            }

            var value = kind.GetString();
            return value is "mouse-move" or "mouse-button" or "wheel" or "key"
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsValidLatencyProbe(byte[] payload)
    {
        if (payload.Length > MaximumScreenProtocolBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "latency-probe" ||
                !root.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.Number ||
                !id.TryGetInt64(out var idValue) ||
                idValue < 0 ||
                !root.TryGetProperty("t0", out var sentAt) ||
                sentAt.ValueKind != JsonValueKind.Number ||
                !sentAt.TryGetInt64(out var sentAtValue) ||
                sentAtValue < 0)
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidPowerRequest(byte[] payload)
    {
        if (payload.Length > MaximumPowerRequestBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                type.GetString() == "power-request" &&
                IsValidPowerRequestId(root) &&
                TryReadPowerAction(root, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidPowerResult(byte[] payload)
    {
        if (payload.Length > MaximumPowerResultBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "power-result" ||
                !IsValidPowerRequestId(root) ||
                !TryReadPowerAction(root, out _) ||
                !root.TryGetProperty("ok", out var ok) ||
                ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("message", out var message) ||
                message.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var text = message.GetString();
            return text is not null && text.Length <= MaximumPowerMessageChars;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidPowerRequestId(JsonElement root)
    {
        if (!root.TryGetProperty("requestId", out var requestId) ||
            requestId.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = requestId.GetString();
        return !string.IsNullOrEmpty(value) &&
            value.Length <= 64 &&
            Guid.TryParse(value, out _);
    }

    private static bool TryReadPowerAction(JsonElement root, out string action)
    {
        action = string.Empty;
        if (!root.TryGetProperty("action", out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = element.GetString();
        if (value is not ("restart" or "shutdown"))
        {
            return false;
        }

        action = value;
        return true;
    }

    private static bool IsValidStreamFeedback(byte[] payload)
    {
        if (payload.Length > MaximumScreenProtocolBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "stream-feedback")
            {
                return false;
            }

            if (!IsValidOptionalNumber(root, "rttMs", -1, 60_000) ||
                !IsValidOptionalNumber(root, "queue", 0, 1000) ||
                !IsValidOptionalNumber(root, "dropped", 0, 1_000_000) ||
                !IsValidOptionalNumber(root, "frameAgeMs", 0, 60_000) ||
                !IsValidOptionalNumber(root, "recvFps", 0, 240, allowDouble: true) ||
                !IsValidOptionalBoolean(root, "requestKeyframe"))
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidOptionalBoolean(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return true;
        }

        return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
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

    private static async Task SendDataAsync(
        WebSocket socket,
        SemaphoreSlim gate,
        ReadOnlyMemory<byte> payload,
        WebSocketMessageType messageType,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(payload, messageType, endOfMessage: true, cancellationToken);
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

    private sealed class DirectEndpointEntry
    {
        public DirectEndpointEntry(DirectEndpointRegistration registration, long registeredAtMs)
        {
            Registration = registration;
            RegisteredAtMs = registeredAtMs;
        }

        public DirectEndpointRegistration Registration { get; }

        public long RegisteredAtMs { get; }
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
