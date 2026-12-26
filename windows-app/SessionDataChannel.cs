using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed class SessionDataChannel : IDisposable
{
    private const int MaximumTextBytes = 128 * 1024;
    private const int MaximumBinaryBytes = 512 * 1024;
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);
    private const string PingMessage = "{\"type\":\"data-ping\"}";
    private const string PongMessage = "{\"type\":\"data-pong\"}";
    private readonly WebSocket socket;
    private readonly ConcurrentQueue<OutgoingMessage> textQueue = new();
    private readonly ConcurrentQueue<OutgoingMessage> binaryQueue = new();
    private readonly SemaphoreSlim sendSignal = new(0, 1);
    private readonly CancellationTokenSource sendStop = new();
    private readonly CancellationTokenSource receiveStop = new();
    private readonly object subscriberGate = new();
    private readonly SemaphoreSlim textSubscriberSignal = new(0, 1);
    private readonly SemaphoreSlim binarySubscriberSignal = new(0, 1);
    private Action<byte[]>? textReceived;
    private Action<byte[]>? binaryReceived;
    private int disposed;
    private int sendPumpStopped;
    private long binaryMessagesSent;
    private long textMessagesSent;

    public SessionDataChannel(WebSocket socket)
    {
        this.socket = socket;
        _ = Task.Run(() => PumpSendsAsync(sendStop.Token));
        _ = Task.Run(() => HeartbeatLoopAsync(sendStop.Token));
    }

    public event Action<byte[]>? TextReceived
    {
        add
        {
            if (value is null)
            {
                return;
            }

            lock (subscriberGate)
            {
                textReceived += value;
            }
            Signal(textSubscriberSignal);
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            lock (subscriberGate)
            {
                textReceived -= value;
            }
        }
    }

    public event Action<byte[]>? BinaryReceived
    {
        add
        {
            if (value is null)
            {
                return;
            }

            lock (subscriberGate)
            {
                binaryReceived += value;
            }
            Signal(binarySubscriberSignal);
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            lock (subscriberGate)
            {
                binaryReceived -= value;
            }
        }
    }

    public event Action? Closed;
    public event Action<string>? Faulted;

    public bool IsOpen =>
        Volatile.Read(ref disposed) == 0 &&
        socket.State == WebSocketState.Open;

    public long TextMessagesSent => Interlocked.Read(ref textMessagesSent);

    public long BinaryMessagesSent => Interlocked.Read(ref binaryMessagesSent);

    public async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            receiveStop.Token);
        var ct = linked.Token;
        var buffer = new byte[32 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
                if (result.MessageType is not (WebSocketMessageType.Text or WebSocketMessageType.Binary))
                {
                    throw new WebSocketException("Kanal data menerima pesan dengan format yang tidak didukung.");
                }

                var messageType = result.MessageType;
                var maximumBytes = messageType == WebSocketMessageType.Binary
                    ? MaximumBinaryBytes
                    : MaximumTextBytes;
                using var message = new MemoryStream();
                while (true)
                {
                    if (message.Length + result.Count > maximumBytes)
                    {
                        throw new WebSocketException("Pesan kanal data melebihi batas ukuran.");
                    }

                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        break;
                    }

                    result = await socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    if (result.MessageType != messageType)
                    {
                        throw new WebSocketException("Kanal data mencampur pesan teks dan biner.");
                    }
                }

                var payload = message.ToArray();
                if (messageType == WebSocketMessageType.Text)
                {
                    if (TryHandleHeartbeat(payload))
                    {
                        continue;
                    }

                    // The controller may send its first file-transfer request
                    // before the host UI thread has finished constructing the
                    // FileTransferSession that subscribes to this channel.
                    // Back-pressure the socket instead of dropping the frame.
                    while (true)
                    {
                        await WaitForTextSubscriberAsync(ct).ConfigureAwait(false);
                        Action<byte[]>? textHandler;
                        lock (subscriberGate)
                        {
                            textHandler = textReceived;
                        }
                        if (textHandler is null)
                        {
                            continue;
                        }

                        try
                        {
                            textHandler(payload);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            Faulted?.Invoke(ex.Message);
                        }
                        break;
                    }
                }
                else
                {
                    while (true)
                    {
                        await WaitForBinarySubscriberAsync(ct).ConfigureAwait(false);
                        Action<byte[]>? binaryHandler;
                        lock (subscriberGate)
                        {
                            binaryHandler = binaryReceived;
                        }
                        if (binaryHandler is null)
                        {
                            continue;
                        }

                        try
                        {
                            binaryHandler(payload);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            Faulted?.Invoke(ex.Message);
                        }
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (WebSocketException ex)
        {
            Faulted?.Invoke(ex.Message);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Closed?.Invoke();
        }
    }

    private async ValueTask WaitForTextSubscriberAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (subscriberGate)
            {
                if (textReceived is not null)
                {
                    return;
                }
            }

            await textSubscriberSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask WaitForBinarySubscriberAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (subscriberGate)
            {
                if (binaryReceived is not null)
                {
                    return;
                }
            }

            await binarySubscriberSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task SendTextAsync(string payload, CancellationToken cancellationToken) =>
        EnqueueSend(
            Encoding.UTF8.GetBytes(payload),
            WebSocketMessageType.Text,
            cancellationToken);

    private bool TryHandleHeartbeat(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var messageType = type.GetString();
            if (messageType == "data-ping")
            {
                _ = SendHeartbeatAsync(PongMessage, CancellationToken.None);
                return true;
            }

            return messageType == "data-pong";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Cloudflare Tunnel and similar reverse proxies drop WebSocket connections
    // that carry no frames for about 100 seconds. The data channel is idle
    // whenever no file is being transferred, so both ends exchange a small
    // application-level ping/pong to keep the channel alive for the whole
    // session.
    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, cancellationToken);
                if (Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                await SendTextAsync(PingMessage, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task SendHeartbeatAsync(string payload, CancellationToken cancellationToken)
    {
        try
        {
            await SendTextAsync(payload, cancellationToken);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException)
        {
        }
    }

    public Task SendBinaryAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken) =>
        EnqueueSend(payload, WebSocketMessageType.Binary, cancellationToken);

    private Task EnqueueSend(
        ReadOnlyMemory<byte> payload,
        WebSocketMessageType messageType,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0 ||
            Volatile.Read(ref sendPumpStopped) != 0 ||
            sendStop.IsCancellationRequested)
        {
            return Task.FromException(new WebSocketException("Kanal data sudah ditutup."));
        }

        var limit = messageType == WebSocketMessageType.Binary
            ? MaximumBinaryBytes
            : MaximumTextBytes;
        if (payload.Length > limit)
        {
            return Task.FromException(new WebSocketException("Pesan kanal data melebihi batas ukuran."));
        }

        byte[] buffer;
        int count = payload.Length;
        var pooled = false;
        if (messageType == WebSocketMessageType.Binary)
        {
            buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, count));
            payload.Span.CopyTo(buffer);
            pooled = true;
        }
        else
        {
            buffer = payload.ToArray();
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new OutgoingMessage(buffer, count, messageType, pooled, completion);
        (messageType == WebSocketMessageType.Text ? textQueue : binaryQueue).Enqueue(message);
        Signal(sendSignal);
        return cancellationToken.CanBeCanceled
            ? completion.Task.WaitAsync(cancellationToken)
            : completion.Task;
    }

    private async Task PumpSendsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                while (!cancellationToken.IsCancellationRequested &&
                       textQueue.TryDequeue(out var text))
                {
                    await SendOneAsync(text, cancellationToken);
                }

                if (binaryQueue.TryDequeue(out var binary))
                {
                    await SendOneAsync(binary, cancellationToken);
                    continue;
                }

                await sendSignal.WaitAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            FailQueues(ex);
        }
        finally
        {
            Volatile.Write(ref sendPumpStopped, 1);
            FailQueues(new WebSocketException("Kanal data sudah ditutup."));
        }
    }

    private async Task SendOneAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        try
        {
            if (socket.State != WebSocketState.Open)
            {
                throw new WebSocketException("Kanal data sudah ditutup.");
            }

            await socket.SendAsync(
                new ReadOnlyMemory<byte>(message.Buffer, 0, message.Count),
                message.MessageType,
                endOfMessage: true,
                cancellationToken);
            if (message.MessageType == WebSocketMessageType.Text)
            {
                Interlocked.Increment(ref textMessagesSent);
            }
            else
            {
                Interlocked.Increment(ref binaryMessagesSent);
            }
            ReturnBuffer(message);
            message.Completion.TrySetResult();
        }
        catch (Exception ex)
        {
            ReturnBuffer(message);
            message.Completion.TrySetException(ex);
            throw;
        }
    }

    private void FailQueues(Exception exception)
    {
        while (textQueue.TryDequeue(out var text))
        {
            ReturnBuffer(text);
            text.Completion.TrySetException(exception);
        }

        while (binaryQueue.TryDequeue(out var binary))
        {
            ReturnBuffer(binary);
            binary.Completion.TrySetException(exception);
        }
    }

    private static void ReturnBuffer(OutgoingMessage message)
    {
        if (message.Pooled && message.Buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(message.Buffer);
            message.Buffer = Array.Empty<byte>();
            message.Pooled = false;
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        sendStop.Cancel();
        receiveStop.Cancel();
        FailQueues(new ObjectDisposedException(nameof(SessionDataChannel)));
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

    private sealed class OutgoingMessage
    {
        public OutgoingMessage(
            byte[] buffer,
            int count,
            WebSocketMessageType messageType,
            bool pooled,
            TaskCompletionSource completion)
        {
            Buffer = buffer;
            Count = count;
            MessageType = messageType;
            Pooled = pooled;
            Completion = completion;
        }

        public byte[] Buffer { get; set; }
        public int Count { get; }
        public WebSocketMessageType MessageType { get; }
        public bool Pooled { get; set; }
        public TaskCompletionSource Completion { get; }
    }
}
