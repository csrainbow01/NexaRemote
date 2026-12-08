using System.Net.WebSockets;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed class HostShareConnection : IDisposable
{
    private const int MaximumTextBytes = 16 * 1024;
    private static readonly byte[] ControlOnMessage = "{\"type\":\"control\",\"enabled\":true}"u8.ToArray();
    private static readonly byte[] ControlOffMessage = "{\"type\":\"control\",\"enabled\":false}"u8.ToArray();
    private readonly ClientWebSocket socket;
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private int controlEnabled;
    private int disposed;

    public HostShareConnection(ClientWebSocket socket)
    {
        this.socket = socket;
    }

    public event Action<bool>? ControlStateChanged;

    public event Action<string>? StatusMessage;

    public bool ControlEnabled => Volatile.Read(ref controlEnabled) == 1;

    public async Task SendFrameAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        await sendGate.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(
                payload,
                WebSocketMessageType.Binary,
                endOfMessage: true,
                cancellationToken);
        }
        finally
        {
            sendGate.Release();
        }
    }

    public async Task RequestControlAsync(bool enabled, CancellationToken cancellationToken)
    {
        var payload = enabled ? ControlOnMessage : ControlOffMessage;
        await sendGate.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(
                payload,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken);
        }
        finally
        {
            sendGate.Release();
        }

        SetControlState(enabled);
        StatusMessage?.Invoke(enabled
            ? "Kendali aktif untuk sesi ini. Tekan \"Cabut kendali\" untuk menghentikannya."
            : "Kendali dicabut. Controller kembali hanya dapat melihat layar.");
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
            SetControlState(enabled: false);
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
            }
        }
        catch (JsonException ex)
        {
            StatusMessage?.Invoke($"Pesan server tidak valid: {ex.Message}");
        }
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
        socket.Dispose();
    }
}
