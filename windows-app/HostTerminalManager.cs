using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;

namespace NexaRemote.App;

/// <summary>
/// Host side of the interactive Terminal. Up to <see cref="MaximumConcurrentTerminals"/>
/// shells may be active per data channel. The relay validates terminal frames,
/// but direct peer-to-peer data bypasses it, so this manager independently
/// enforces eligibility, active full control, session limits, and process
/// cleanup.
/// </summary>
internal sealed class HostTerminalManager : IDisposable
{
    public const int MaximumConcurrentTerminals = 8;
    private const int MaximumQueuedInputBytes = 512 * 1024;
    private const int ErrorBurst = 8;
    private const long ErrorWindowMs = 1000;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly SessionDataChannel channel;
    private readonly bool allowTerminal;
    private readonly Func<bool> isControlEnabled;
    private readonly object sync = new();
    private readonly Dictionary<Guid, HostTerminal> active = new();
    private int disposed;
    private long errorWindowStarted;
    private int errorWindowCount;

    public HostTerminalManager(
        SessionDataChannel channel,
        bool allowTerminal,
        Func<bool> isControlEnabled)
    {
        this.channel = channel;
        this.allowTerminal = allowTerminal;
        this.isControlEnabled = isControlEnabled;
        channel.TextReceived += HandleTextReceived;
        channel.BinaryReceived += HandleBinaryReceived;
        channel.Closed += HandleChannelClosed;
    }

    public void TerminateAll(string message)
    {
        HostTerminal[] terminals;
        lock (sync)
        {
            terminals = active.Values.ToArray();
        }

        foreach (var terminal in terminals)
        {
            terminal.Terminate(message, overrideExitCode: -1);
        }
    }

    private void HandleChannelClosed()
    {
        Dispose();
    }

    private static void HandleBinaryReceived(byte[] payload)
    {
        // With file transfer disabled the terminal-only data channel still
        // needs a binary subscriber; otherwise ReceiveAsync would block
        // waiting for one if the peer sent a file chunk. Discard it.
    }

    private void HandleTextReceived(byte[] payload)
    {
        if (Volatile.Read(ref disposed) != 0 ||
            !TerminalProtocol.ContainsTerminalMarker(payload) ||
            !TerminalProtocol.TryReadEnvelope(payload, out var type, out var envelopeId))
        {
            return;
        }

        if (type is not (TerminalProtocol.StartType or TerminalProtocol.InputType or
            TerminalProtocol.CloseType))
        {
            return;
        }

        if (!TerminalProtocol.TryParseControllerMessage(payload, out var parsed) ||
            parsed is null)
        {
            if (type == TerminalProtocol.StartType)
            {
                SendErrorLimited(envelopeId, "The terminal start request was not valid.");
            }
            return;
        }

        switch (parsed)
        {
            case TerminalStartMessage start:
                HandleStart(start);
                break;
            case TerminalInputMessage input:
                HandleInput(input);
                break;
            case TerminalCloseMessage close:
                HandleClose(close);
                break;
        }
    }

    private void HandleStart(TerminalStartMessage start)
    {
        HostTerminal? terminal = null;
        string? failure = null;
        string? rejected = null;
        lock (sync)
        {
            // Control revocation (screen receive loop) and Terminal start
            // (data receive loop) run on different threads. Re-check
            // eligibility and control under the same lock used by
            // TerminateAll/Dispose so a shell cannot start after revocation.
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }
            if (!allowTerminal)
            {
                rejected = "Interactive Terminal is not available for this session.";
            }
            else if (!IsControlActive())
            {
                rejected = "Full control is not active for this session.";
            }
            else if (active.TryGetValue(start.TerminalId, out var existing) && !existing.IsTerminated)
            {
                rejected = "A terminal with this ID is already running.";
            }
            else if (active.Values.Count(candidate => !candidate.IsTerminated) >= MaximumConcurrentTerminals)
            {
                rejected = "Too many terminal sessions are running on this PC.";
            }
            else
            {
                try
                {
                    terminal = new HostTerminal(
                        start.TerminalId,
                        start.Shell,
                        channel,
                        HandleTerminalExited,
                        HandleInputOverflow);
                    active[start.TerminalId] = terminal;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failure = $"The terminal could not start: {ex.Message}";
                }
            }
        }

        if (rejected is not null)
        {
            SendErrorLimited(start.TerminalId, rejected);
            return;
        }
        if (terminal is null)
        {
            SendErrorLimited(
                start.TerminalId,
                failure ?? "The terminal could not start.");
            return;
        }

        // Start reading the process only after the session is visible as active,
        // so an immediate exit can never race the cleanup callback.
        terminal.Begin();
    }

    private void HandleInput(TerminalInputMessage input)
    {
        HostTerminal? terminal;
        lock (sync)
        {
            active.TryGetValue(input.TerminalId, out terminal);
        }

        if (terminal is null)
        {
            SendErrorLimited(input.TerminalId, "The terminal is not running.");
            return;
        }

        if (!allowTerminal || !IsControlActive())
        {
            SendErrorLimited(input.TerminalId, "Full control is not active for this session.");
            terminal.Terminate("Full control was turned off.", overrideExitCode: -1);
            return;
        }

        terminal.EnqueueInput(input.Data);
    }

    private void HandleClose(TerminalCloseMessage close)
    {
        HostTerminal? terminal;
        lock (sync)
        {
            active.TryGetValue(close.TerminalId, out terminal);
        }

        if (terminal is not null)
        {
            terminal.Terminate("Terminal closed by the Controller.", overrideExitCode: -1);
        }
    }

    private bool IsControlActive() => isControlEnabled();

    private void HandleInputOverflow(HostTerminal terminal)
    {
        if (terminal.TerminalId == Guid.Empty)
        {
            return;
        }

        SendErrorLimited(terminal.TerminalId, "Terminal input is arriving too quickly.");
        terminal.Terminate("Terminal input backlog exceeded the limit.", overrideExitCode: -1);
    }

    private void HandleTerminalExited(HostTerminal terminal)
    {
        lock (sync)
        {
            if (active.TryGetValue(terminal.TerminalId, out var current) &&
                ReferenceEquals(current, terminal))
            {
                active.Remove(terminal.TerminalId);
            }
        }

        terminal.Dispose();
    }

    private void SendErrorLimited(Guid terminalId, string message)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var now = Environment.TickCount64;
        lock (sync)
        {
            if (now - errorWindowStarted >= ErrorWindowMs)
            {
                errorWindowStarted = now;
                errorWindowCount = 0;
            }
            if (++errorWindowCount > ErrorBurst)
            {
                return;
            }
        }

        _ = SendSafeAsync(TerminalProtocol.CreateError(terminalId, message));
    }

    internal async Task SendSafeAsync(string payload)
    {
        try
        {
            await channel.SendTextAsync(payload, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        channel.TextReceived -= HandleTextReceived;
        channel.BinaryReceived -= HandleBinaryReceived;
        channel.Closed -= HandleChannelClosed;
        HostTerminal[] terminals;
        lock (sync)
        {
            terminals = active.Values.ToArray();
            active.Clear();
        }

        foreach (var terminal in terminals)
        {
            terminal.Dispose();
        }
    }

    private sealed class HostTerminal : IDisposable
    {
        private const int OutputChunkBytes = TerminalProtocol.MaximumOutputChunkBytes;
        private readonly Guid terminalId;
        private readonly SessionDataChannel channel;
        private readonly Action<HostTerminal> exited;
        private readonly Action<HostTerminal> inputOverflow;
        private readonly Process process;
        private readonly Queue<byte[]> inputQueue = new();
        private readonly object inputSync = new();
        private readonly object stateSync = new();
        private readonly SemaphoreSlim inputSignal = new(0, 1);
        private readonly CancellationTokenSource lifetime = new();
        private readonly Task inputTask;
        private Task outputTask = Task.CompletedTask;
        private Task exitTask = Task.CompletedTask;
        private long queuedInputBytes;
        private string? terminationMessage;
        private int forcedExitCode;
        private int hasForcedExitCode;
        private int exitSent;
        private int terminated;
        private int disposed;
        private int started;

        public HostTerminal(
            Guid terminalId,
            TerminalShell shell,
            SessionDataChannel channel,
            Action<HostTerminal> exited,
            Action<HostTerminal> inputOverflow)
        {
            this.terminalId = terminalId;
            this.channel = channel;
            this.exited = exited;
            this.inputOverflow = inputOverflow;
            var startInfo = BuildStartInfo(shell);
            process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = false,
            };
            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException("Windows did not start the shell process.");
                }
            }
            catch
            {
                process.Dispose();
                throw;
            }

            inputTask = Task.Run(PumpInputAsync);
        }

        public Guid TerminalId => terminalId;

        public bool IsTerminated => Volatile.Read(ref terminated) != 0;

        public void Begin()
        {
            lock (stateSync)
            {
                if (Volatile.Read(ref started) != 0 ||
                    Volatile.Read(ref terminated) != 0 ||
                    Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                Volatile.Write(ref started, 1);
            }

            outputTask = Task.WhenAll(
                PumpOutputAsync(isError: false),
                PumpOutputAsync(isError: true));
            exitTask = Task.Run(WaitForExitAsync);
        }

        private static ProcessStartInfo BuildStartInfo(TerminalShell shell)
        {
            var systemDirectory = Environment.SystemDirectory;
            var cmdPath = Path.Combine(systemDirectory, "cmd.exe");
            var powershellPath = Path.Combine(
                systemDirectory,
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            var workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            {
                workingDirectory = Environment.CurrentDirectory;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = cmdPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workingDirectory,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom,
            };
            startInfo.ArgumentList.Add("/D");
            startInfo.ArgumentList.Add("/Q");
            startInfo.ArgumentList.Add("/S");
            startInfo.ArgumentList.Add("/C");
            startInfo.ArgumentList.Add(shell == TerminalShell.PowerShell
                // The outer cmd sets the console code page to UTF-8 before
                // handing the redirected pipes to Windows PowerShell.
                ? $"chcp 65001>nul & {powershellPath} -NoLogo -NoProfile -NoExit -OutputFormat Text -Command -"
                // Command Prompt remains line-oriented and is best-effort for
                // non-ANSI characters; the Controller UI notes this limitation.
                : $"chcp 65001>nul & {cmdPath} /D /Q /K");
            return startInfo;
        }

        public void EnqueueInput(byte[] data)
        {
            if (data.Length == 0 || Volatile.Read(ref terminated) != 0 ||
                Volatile.Read(ref exitSent) != 0)
            {
                return;
            }

            var overflow = false;
            lock (inputSync)
            {
                if (queuedInputBytes + data.Length > MaximumQueuedInputBytes)
                {
                    overflow = true;
                }
                else
                {
                    inputQueue.Enqueue(data);
                    queuedInputBytes += data.Length;
                }
            }

            if (overflow)
            {
                inputOverflow(this);
                return;
            }

            if (inputSignal.CurrentCount == 0)
            {
                try
                {
                    inputSignal.Release();
                }
                catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
                {
                }
            }
        }

        private async Task PumpInputAsync()
        {
            var cancellationToken = lifetime.Token;
            try
            {
                var stream = process.StandardInput.BaseStream;
                while (!cancellationToken.IsCancellationRequested)
                {
                    await inputSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        byte[]? chunk;
                        lock (inputSync)
                        {
                            if (!inputQueue.TryDequeue(out chunk))
                            {
                                chunk = null;
                            }
                            else
                            {
                                queuedInputBytes -= chunk.Length;
                            }
                        }

                        if (chunk is null)
                        {
                            break;
                        }

                        await stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (
                ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        private async Task PumpOutputAsync(bool isError)
        {
            var cancellationToken = lifetime.Token;
            var buffer = new byte[OutputChunkBytes];
            try
            {
                var stream = isError
                    ? process.StandardError.BaseStream
                    : process.StandardOutput.BaseStream;
                while (!cancellationToken.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        return;
                    }

                    if (Volatile.Read(ref exitSent) != 0 ||
                        cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    var payload = TerminalProtocol.CreateOutput(
                        terminalId,
                        isError,
                        buffer.AsSpan(0, read));
                    // Await each send before reading more so a slow link applies
                    // backpressure instead of buffering unbounded output.
                    await channel.SendTextAsync(payload, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (
                ex is IOException or ObjectDisposedException or InvalidOperationException or
                    WebSocketException)
            {
            }
        }

        private async Task WaitForExitAsync()
        {
            try
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }

            // Let buffered output drain briefly, but never let a background
            // child that inherited the pipes keep the terminal open forever.
            var drain = Task.WhenAll(outputTask);
            await Task.WhenAny(drain, Task.Delay(500)).ConfigureAwait(false);
            SendExitOnce();
            lock (inputSync)
            {
                inputQueue.Clear();
                queuedInputBytes = 0;
            }
            lifetime.Cancel();
            TryCloseInput();
            exited(this);
        }

        public void Terminate(string? message, int? overrideExitCode = null)
        {
            bool sendExitNow;
            lock (stateSync)
            {
                if (Volatile.Read(ref terminated) != 0)
                {
                    return;
                }

                Volatile.Write(ref terminated, 1);
                if (!string.IsNullOrWhiteSpace(message) && terminationMessage is null)
                {
                    terminationMessage = TerminalProtocol.LimitMessage(message);
                }
                if (overrideExitCode is { } code)
                {
                    forcedExitCode = code;
                    Volatile.Write(ref hasForcedExitCode, 1);
                }
                // If the process was never begun, WaitForExitAsync is not
                // watching it, so this call must deliver the single exit event.
                sendExitNow = Volatile.Read(ref started) == 0;
            }

            TryKill();
            if (sendExitNow)
            {
                SendExitOnce();
                lifetime.Cancel();
                exited(this);
            }
        }

        private void TryKill()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or System.ComponentModel.Win32Exception or
                    NotSupportedException or ObjectDisposedException)
            {
            }
        }

        private void TryCloseInput()
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        private void SendExitOnce()
        {
            if (Interlocked.Exchange(ref exitSent, 1) != 0)
            {
                return;
            }

            var code = -1;
            if (Volatile.Read(ref hasForcedExitCode) != 0)
            {
                code = forcedExitCode;
            }
            else
            {
                try
                {
                    code = process.HasExited ? process.ExitCode : -1;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                }
            }

            var message = terminationMessage;
            _ = SendExitAsync(code, message);
        }

        private async Task SendExitAsync(int code, string? message)
        {
            try
            {
                await channel.SendTextAsync(
                    TerminalProtocol.CreateExit(terminalId, code, message),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (
                ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                    OperationCanceledException or IOException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            bool kill;
            lock (stateSync)
            {
                kill = Volatile.Read(ref terminated) == 0;
                // Host form disposal, channel close, or session cleanup: stop
                // the tree without trying to send anything on a dead channel.
                Volatile.Write(ref terminated, 1);
            }
            if (kill)
            {
                TryKill();
            }
            lifetime.Cancel();
            TryCloseInput();
            try
            {
                process.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }
            inputSignal.Dispose();
        }
    }
}
