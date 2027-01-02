using System.Net.WebSockets;
using System.Text;

namespace NexaRemote.App;

/// <summary>
/// Controller-side Terminal protocol endpoint. It shares the session data
/// channel with file transfer but only consumes terminal frames addressed to
/// its own terminal id.
/// </summary>
internal sealed class TerminalSession : IDisposable
{
    private readonly SessionDataChannel channel;
    private readonly SynchronizationContext? uiContext;
    private readonly object decodeSync = new();
    private readonly Decoder stdoutDecoder = Encoding.UTF8.GetDecoder();
    private readonly Decoder stderrDecoder = Encoding.UTF8.GetDecoder();
    private string? faultMessage;
    private int finished;
    private int disposed;
    private int closedReported;

    public TerminalSession(SessionDataChannel channel, Guid terminalId)
    {
        this.channel = channel;
        TerminalId = terminalId;
        uiContext = SynchronizationContext.Current;
        channel.TextReceived += HandleTextReceived;
        channel.Closed += HandleClosed;
        channel.Faulted += HandleFaulted;
    }

    public Guid TerminalId { get; }

    public bool IsFinished => Volatile.Read(ref finished) != 0;

    public event Action<bool, string>? OutputReceived;

    public event Action<int, string?>? Exited;

    public event Action<string>? ErrorReceived;

    public event Action<string>? ChannelClosed;

    public Task StartAsync(
        TerminalShell shell,
        int columns,
        int rows,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return channel.SendTextAsync(
            TerminalProtocol.CreateStart(TerminalId, shell, columns, rows),
            cancellationToken);
    }

    public Task SendInputAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (data.Length is < 1 or > TerminalProtocol.MaximumInputBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        return channel.SendTextAsync(
            TerminalProtocol.CreateInput(TerminalId, data),
            cancellationToken);
    }

    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return Task.CompletedTask;
        }

        return channel.SendTextAsync(
            TerminalProtocol.CreateClose(TerminalId),
            cancellationToken);
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(TerminalSession));
        }
    }

    private void HandleTextReceived(byte[] payload)
    {
        if (Volatile.Read(ref disposed) != 0 ||
            !TerminalProtocol.ContainsTerminalMarker(payload) ||
            !TerminalProtocol.TryParseHostMessage(payload, out var message) ||
            message is null ||
            message.TerminalId != TerminalId)
        {
            return;
        }

        switch (message)
        {
            case TerminalOutputMessage output:
                if (Volatile.Read(ref finished) != 0)
                {
                    return;
                }

                var decoded = Decode(output.IsError, output.Data, flush: false);
                if (decoded.Length > 0)
                {
                    Post(() => OutputReceived?.Invoke(output.IsError, decoded));
                }
                break;
            case TerminalExitMessage exit:
                if (Interlocked.Exchange(ref finished, 1) != 0)
                {
                    return;
                }

                var stdoutTail = Decode(isError: false, [], flush: true);
                var stderrTail = Decode(isError: true, [], flush: true);
                Post(() =>
                {
                    if (stdoutTail.Length > 0)
                    {
                        OutputReceived?.Invoke(false, stdoutTail);
                    }
                    if (stderrTail.Length > 0)
                    {
                        OutputReceived?.Invoke(true, stderrTail);
                    }
                    Exited?.Invoke(exit.Code, exit.Message);
                });
                break;
            case TerminalErrorMessage error:
                if (Interlocked.Exchange(ref finished, 1) != 0)
                {
                    return;
                }

                Post(() => ErrorReceived?.Invoke(error.Message));
                break;
        }
    }

    private string Decode(bool isError, byte[] data, bool flush)
    {
        lock (decodeSync)
        {
            var decoder = isError ? stderrDecoder : stdoutDecoder;
            var chars = new char[Encoding.UTF8.GetMaxCharCount(data.Length) + 2];
            decoder.Convert(
                data,
                chars,
                flush,
                out _,
                out var charsUsed,
                out _);
            return charsUsed == 0 ? string.Empty : new string(chars, 0, charsUsed);
        }
    }

    private void HandleFaulted(string message)
    {
        Volatile.Write(ref faultMessage, message);
    }

    private void HandleClosed()
    {
        if (Interlocked.Exchange(ref closedReported, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref finished, 1);
        var fault = Volatile.Read(ref faultMessage);
        var reason = string.IsNullOrWhiteSpace(fault)
            ? "The data connection was closed."
            : $"The data connection was closed: {fault}";
        Post(() => ChannelClosed?.Invoke(reason));
    }

    private void Post(Action action)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        if (uiContext is null)
        {
            action();
            return;
        }

        uiContext.Post(static state => ((Action)state!)(), action);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        channel.TextReceived -= HandleTextReceived;
        channel.Closed -= HandleClosed;
        channel.Faulted -= HandleFaulted;
    }
}
