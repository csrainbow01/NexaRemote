using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed record StreamFeedback(
    int RttMs,
    double RecvFps,
    int QueueDepth,
    int DroppedFrames,
    int FrameAgeMs,
    int FrameLagMs,
    bool RequestKeyFrame,
    long ReceivedAtMs);

internal sealed class HostShareConnection : IDisposable
{
    private const int MaximumTextBytes = 16 * 1024;
    private static readonly byte[] ControlOnMessage = "{\"type\":\"control\",\"enabled\":true}"u8.ToArray();
    private static readonly byte[] ControlOffMessage = "{\"type\":\"control\",\"enabled\":false}"u8.ToArray();
    private readonly WebSocket socket;
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private readonly TaskCompletionSource<bool> firstMessage = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<OutgoingText> controlQueue = new();
    private readonly SemaphoreSlim controlSignal = new(0, 1);
    private readonly SemaphoreSlim latestFrameSignal = new(0, 1);
    private readonly CancellationTokenSource sendStop = new();
    private byte[]? pendingLatestFrame;
    private int latestFramePumpRunning;
    private int controlPumpStopped;
    private int controlEnabled;
    private int requestedScreenVersion;
    private int keyFrameRequested;
    private int disposed;
    private StreamFeedback? latestFeedback;
    private long replacedFrames;
    private long bytesSent;
    private readonly object sendStatsLock = new();
    private double smoothedSendMs;

    public HostShareConnection(WebSocket socket)
    {
        this.socket = socket;
        _ = Task.Run(() => PumpControlAsync(sendStop.Token));
    }

    /// <summary>
    /// Completes with true once the first relay message arrives (the relay
    /// sends control state when the Controller joins), or false if the socket
    /// closes or stops before any message is received.
    /// </summary>
    public Task<bool> WaitForFirstMessageAsync() => firstMessage.Task;

    public event Action<bool>? ControlStateChanged;

    public event Action<string>? StatusMessage;

    public event Action<string, RemotePowerAction>? PowerRequested;

    public bool ControlEnabled => Volatile.Read(ref controlEnabled) == 1;

    public int RequestedScreenVersion => Volatile.Read(ref requestedScreenVersion);

    public StreamFeedback? GetLatestFeedback() => Volatile.Read(ref latestFeedback);

    public long ReplacedFrames => Interlocked.Read(ref replacedFrames);

    public long BytesSent => Interlocked.Read(ref bytesSent);

    public double SmoothedSendMs
    {
        get
        {
            lock (sendStatsLock)
            {
                return smoothedSendMs;
            }
        }
    }

    public bool ConsumeKeyFrameRequest() =>
        Interlocked.Exchange(ref keyFrameRequested, 0) != 0;

    public long GetSuggestedTransferBudgetBytesPerSecond()
    {
        var feedback = Volatile.Read(ref latestFeedback);
        if (feedback is null)
        {
            return 3L * 1024 * 1024;
        }

        if (feedback.QueueDepth >= 2 || feedback.RttMs > 150)
        {
            return 1536L * 1024;
        }

        return feedback.RttMs >= 0 && feedback.RttMs <= 80
            ? 6L * 1024 * 1024
            : 3L * 1024 * 1024;
    }

    public async Task SendScreenProtocolAsync(
        int version,
        string? codec,
        int width,
        int height,
        int fps,
        int bitrate,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "screen-protocol",
            version,
            codec,
            width,
            height,
            fps,
            bitrate,
        });
        await SendControlAsync(payload, cancellationToken);
    }

    public async Task SendFrameAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        await sendGate.WaitAsync(cancellationToken);
        try
        {
            while (controlQueue.TryDequeue(out var control))
            {
                await SendControlDirectAsync(control, cancellationToken);
            }

            if (socket.State != WebSocketState.Open)
            {
                throw new WebSocketException("Koneksi layar sudah ditutup.");
            }

            await socket.SendAsync(
                payload,
                WebSocketMessageType.Binary,
                endOfMessage: true,
                cancellationToken);
            Interlocked.Add(ref bytesSent, payload.Length);
        }
        finally
        {
            RecordFrameSend(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            sendGate.Release();
        }
    }

    private void RecordFrameSend(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || milliseconds < 0)
        {
            return;
        }

        lock (sendStatsLock)
        {
            smoothedSendMs = smoothedSendMs <= 0
                ? milliseconds
                : smoothedSendMs * 0.8 + milliseconds * 0.2;
        }
    }

    public void QueueLatestFrame(byte[] payload)
    {
        if (payload.Length == 0 ||
            Volatile.Read(ref disposed) != 0 ||
            sendStop.IsCancellationRequested)
        {
            return;
        }

        var previous = Interlocked.Exchange(ref pendingLatestFrame, payload);
        if (previous is not null)
        {
            Interlocked.Increment(ref replacedFrames);
        }

        if (Interlocked.CompareExchange(ref latestFramePumpRunning, 1, 0) == 0)
        {
            _ = Task.Run(PumpLatestFramesAsync);
        }
        else
        {
            Signal(latestFrameSignal);
        }
    }

    public async Task RequestControlAsync(bool enabled, CancellationToken cancellationToken)
    {
        var payload = enabled ? ControlOnMessage : ControlOffMessage;
        await SendControlAsync(payload, cancellationToken);

        SetControlState(enabled);
        StatusMessage?.Invoke(enabled
            ? "Kendali aktif untuk sesi ini. Tekan \"Cabut kendali\" untuk menghentikannya."
            : "Kendali dicabut. Controller kembali hanya dapat melihat layar.");
    }

    public Task SendPowerResultAsync(
        string requestId,
        RemotePowerAction action,
        bool ok,
        string message,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "power-result",
            requestId,
            action = RemotePowerProtocol.ToWire(action),
            ok,
            message = RemotePowerProtocol.LimitMessage(message, ok),
        });
        return SendControlAsync(payload, cancellationToken);
    }

    public async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[32 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
                if (result.MessageType != WebSocketMessageType.Text)
                {
                    throw new WebSocketException("Server mengirim data yang tidak dikenal ke Host.");
                }

                var payload = await ReceiveTextMessageAsync(
                    buffer,
                    result.Count,
                    result.EndOfMessage,
                    cancellationToken);
                firstMessage.TrySetResult(true);
                HandleMessage(payload);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (WebSocketException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            firstMessage.TrySetResult(false);
            SetControlState(enabled: false);
        }
    }

    private async Task SendControlAsync(byte[] payload, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueControl(new OutgoingText(payload, completion));
        await completion.Task.WaitAsync(cancellationToken);
    }

    private void EnqueueControl(OutgoingText item)
    {
        if (Volatile.Read(ref disposed) != 0 ||
            Volatile.Read(ref controlPumpStopped) != 0 ||
            sendStop.IsCancellationRequested)
        {
            item.Completion?.TrySetException(new WebSocketException("Koneksi layar ditutup."));
            return;
        }

        controlQueue.Enqueue(item);
        Signal(controlSignal);
    }

    private async Task PumpControlAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await controlSignal.WaitAsync(cancellationToken);
                while (!cancellationToken.IsCancellationRequested &&
                       controlQueue.TryDequeue(out var item))
                {
                    await sendGate.WaitAsync(cancellationToken);
                    try
                    {
                        await SendControlDirectAsync(item, cancellationToken);
                    }
                    finally
                    {
                        sendGate.Release();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            Volatile.Write(ref controlPumpStopped, 1);
            FailQueuedControl(new WebSocketException("Koneksi layar ditutup."));
        }
    }

    private async Task SendControlDirectAsync(OutgoingText item, CancellationToken cancellationToken)
    {
        if (socket.State != WebSocketState.Open)
        {
            var closed = new WebSocketException("Koneksi layar sudah ditutup.");
            item.Completion?.TrySetException(closed);
            throw closed;
        }

        try
        {
            await socket.SendAsync(
                item.Payload,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken);
        }
        catch (Exception ex)
        {
            item.Completion?.TrySetException(ex);
            throw;
        }

        item.Completion?.TrySetResult();
    }

    private async Task PumpLatestFramesAsync()
    {
        var cancellationToken = sendStop.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested &&
                   Volatile.Read(ref disposed) == 0)
            {
                var frame = Interlocked.Exchange(ref pendingLatestFrame, null);
                if (frame is null)
                {
                    await latestFrameSignal.WaitAsync(cancellationToken);
                    continue;
                }

                await SendFrameAsync(frame, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            Volatile.Write(ref latestFramePumpRunning, 0);
        }
    }

    private void FailQueuedControl(Exception exception)
    {
        while (controlQueue.TryDequeue(out var item))
        {
            item.Completion?.TrySetException(exception);
        }
    }

    private static void Signal(SemaphoreSlim signal)
    {
        if (signal.CurrentCount == 0)
        {
            try
            {
                signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    private void HandleMessage(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
            {
                return;
            }

            switch (type.GetString())
            {
                case "control":
                    if (root.TryGetProperty("enabled", out var enabled) &&
                        enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        SetControlState(enabled.GetBoolean());
                    }
                    break;
                case "input":
                    if (ControlEnabled)
                    {
                        try
                        {
                            RemoteInputInjector.Apply(payload);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException)
                        {
                            StatusMessage?.Invoke($"Input Controller diabaikan: {ex.Message}");
                        }
                    }
                    break;
                case "screen-protocol":
                    if (root.TryGetProperty("version", out var version) &&
                        version.TryGetInt32(out var requestedVersion) &&
                        requestedVersion is 1 or 2)
                    {
                        Volatile.Write(ref requestedScreenVersion, requestedVersion);
                    }
                    break;
                case "stream-feedback":
                    if (TryParseFeedback(root, out var feedback))
                    {
                        if (feedback.RequestKeyFrame)
                        {
                            Interlocked.Exchange(ref keyFrameRequested, 1);
                        }

                        Volatile.Write(ref latestFeedback, feedback);
                    }
                    break;
                case "latency-probe":
                    if (root.TryGetProperty("id", out var probeId) &&
                        probeId.ValueKind == JsonValueKind.Number &&
                        probeId.TryGetInt64(out var id) &&
                        id >= 0 &&
                        root.TryGetProperty("t0", out var sentAt) &&
                        sentAt.ValueKind == JsonValueKind.Number &&
                        sentAt.TryGetInt64(out var t0) &&
                        t0 >= 0)
                    {
                        var reply = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            type = "latency-probe",
                            id,
                            t0,
                        });
                        EnqueueControl(new OutgoingText(reply));
                    }
                    break;
                case "power-request":
                    if (root.TryGetProperty("requestId", out var requestIdElement) &&
                        requestIdElement.ValueKind == JsonValueKind.String &&
                        requestIdElement.GetString() is { Length: > 0 and <= 64 } requestId &&
                        Guid.TryParse(requestId, out _) &&
                        root.TryGetProperty("action", out var powerActionElement) &&
                        powerActionElement.ValueKind == JsonValueKind.String &&
                        RemotePowerProtocol.TryParseAction(
                            powerActionElement.GetString(),
                            out var powerAction))
                    {
                        PowerRequested?.Invoke(requestId, powerAction);
                    }
                    break;
            }
        }
        catch (JsonException ex)
        {
            StatusMessage?.Invoke($"Pesan server tidak valid: {ex.Message}");
        }
    }

    private static bool TryParseFeedback(JsonElement root, out StreamFeedback feedback)
    {
        feedback = null!;
        var rttMs = ReadInt(root, "rttMs", -1);
        var queue = ReadInt(root, "queue", 0);
        var dropped = ReadInt(root, "dropped", 0);
        var frameAgeMs = ReadInt(root, "frameAgeMs", 0);
        var frameHostMs = ReadInt(root, "frameHostMs", 0);
        var now = Environment.TickCount64;
        var frameLagMs = frameHostMs > 0
            ? ComputeFrameLagMs(frameHostMs, now)
            : -1;
        var recvFps = root.TryGetProperty("recvFps", out var fpsElement) &&
            fpsElement.ValueKind == JsonValueKind.Number &&
            fpsElement.TryGetDouble(out var fps) &&
            double.IsFinite(fps)
            ? Math.Clamp(fps, 0, 240)
            : 0;
        var requestKeyFrame = root.TryGetProperty("requestKeyframe", out var requestElement) &&
            requestElement.ValueKind == JsonValueKind.True;

        feedback = new StreamFeedback(
            Math.Clamp(rttMs, -1, 60_000),
            recvFps,
            Math.Clamp(queue, 0, 1000),
            Math.Clamp(dropped, 0, 1_000_000),
            Math.Clamp(frameAgeMs, 0, 60_000),
            frameLagMs,
            requestKeyFrame,
            now);
        return true;
    }

    // The viewer echoes the low 16 bits of the Host capture timestamp of the
    // newest frame it has received. Rebuilding the full timestamp against the
    // Host clock gives the end-to-end delivery lag (capture -> viewer ->
    // feedback -> Host) without any clock synchronisation between devices.
    internal static int ComputeFrameLagMs(int frameHostMs16, long nowMs) =>
        FrameLagClock.ComputeFrameLagMs(frameHostMs16, nowMs);

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out var value)
            ? value
            : fallback;
    }

    private void SetControlState(bool enabled)
    {
        var previous = Interlocked.Exchange(ref controlEnabled, enabled ? 1 : 0) == 1;
        if (previous && !enabled)
        {
            RemoteInputInjector.ReleaseAll();
        }
        if (previous != enabled)
        {
            ControlStateChanged?.Invoke(enabled);
        }
    }

    private async Task<byte[]> ReceiveTextMessageAsync(
        byte[] buffer,
        int initialCount,
        bool initialEndOfMessage,
        CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        if (initialCount > MaximumTextBytes)
        {
            throw new WebSocketException("Pesan server melebihi batas ukuran.");
        }

        message.Write(buffer, 0, initialCount);
        var endOfMessage = initialEndOfMessage;
        while (!endOfMessage)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("Koneksi ditutup saat membaca pesan server.");
            }
            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new WebSocketException("Pesan server harus berupa teks.");
            }
            if (message.Length + result.Count > MaximumTextBytes)
            {
                throw new WebSocketException("Pesan server melebihi batas ukuran.");
            }

            message.Write(buffer, 0, result.Count);
            endOfMessage = result.EndOfMessage;
        }

        return message.ToArray();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        SetControlState(enabled: false);
        sendStop.Cancel();
        FailQueuedControl(new WebSocketException("Koneksi layar ditutup."));
        Interlocked.Exchange(ref pendingLatestFrame, null);
        try
        {
            socket.Abort();
            socket.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (WebSocketException)
        {
        }
    }

    private sealed class OutgoingText
    {
        public OutgoingText(byte[] payload, TaskCompletionSource? completion = null)
        {
            Payload = payload;
            Completion = completion;
        }

        public byte[] Payload { get; }

        public TaskCompletionSource? Completion { get; }
    }
}
