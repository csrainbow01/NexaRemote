using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed record FileOffer(
    Guid Id,
    string FileName,
    long Size,
    string SourcePath,
    string DestinationFolder);

internal sealed record FileTransferSnapshot(
    Guid Id,
    string FileName,
    string Direction,
    long Size,
    long Transferred,
    string Status,
    bool IsError,
    string SendPath,
    string ReceivePath,
    bool IsPaused,
    bool CanPause,
    bool CanResume,
    bool CanCancel)
{
    public int Percent => Size <= 0
        ? 0
        : (int)Math.Clamp(Transferred * 100L / Size, 0L, 100L);

    public bool IsFinished =>
        Status is "Completed" or "Declined" or "Cancelled" or "Disconnected" ||
        Status.StartsWith("Failed", StringComparison.Ordinal) ||
        Status.StartsWith("Declined", StringComparison.Ordinal);
}

internal sealed class FileTransferSession : IDisposable
{
    private const int LegacyChunkBytes = 256 * 1024;
    private const int ChunkBytes = 64 * 1024;
    private const int ChunkWindow = 8;
    private const int MinimumPeerChunkBytes = 1024;
    private const int MaximumPeerChunkBytes = 256 * 1024;
    private const int RetransmitBaseMs = 350;
    private const int RetransmitMaxMs = 2000;
    private const int MaximumChunkAttempts = 12;
    private const long DefaultBudgetBytesPerSecond = 3L * 1024 * 1024;
    private const long MinimumBudgetBytesPerSecond = 256L * 1024;
    private const long MaximumBudgetBytesPerSecond = 12L * 1024 * 1024;
    private const long TokenBurstBytes = 512 * 1024;
    private const long MaximumFileBytes = 64L * 1024 * 1024 * 1024;
    private const int MaximumFileNameLength = 180;
    private const int MaximumHistoryEntries = 50;
    private const int MaximumClipboardBatchFiles = 64;
    private const int TargetListResultBytes = 48 * 1024;
    private const int MaximumListResultBytes = 96 * 1024;
    private static readonly TimeSpan OfferTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadRequestTimeout = TimeSpan.FromMinutes(10);
    private readonly SessionDataChannel channel;
    private readonly Func<long>? budgetBytesPerSecond;
    private readonly SynchronizationContext? uiContext;
    private readonly object sync = new();
    private readonly Dictionary<Guid, TransferState> states = [];
    private readonly Dictionary<Guid, TaskCompletionSource<bool>> offerResponses = [];
    private readonly Dictionary<Guid, TaskCompletionSource<string?>> ackResponses = [];
    private readonly Dictionary<Guid, TaskCompletionSource<ListPage>> listRequests = [];
    private readonly Dictionary<Guid, TaskCompletionSource<string?>> mkdirRequests = [];
    private readonly Dictionary<Guid, ClipboardBatch> clipboardBatches = [];
    private readonly Dictionary<Guid, ClipboardBatch> clipboardFiles = [];
    private readonly List<TransferState> sendQueue = [];
    private readonly CancellationTokenSource lifetime = new();
    private long sendBudgetTokens = TokenBurstBytes;
    private long sendBudgetUpdatedAt = Environment.TickCount64;
    private int disposed;
    private int workerRunning;
    private bool queuePaused;

    public FileTransferSession(SessionDataChannel channel, Func<long>? budgetBytesPerSecond = null)
    {
        this.channel = channel;
        this.budgetBytesPerSecond = budgetBytesPerSecond;
        uiContext = SynchronizationContext.Current;
        DownloadDirectory = CreateDownloadDirectory();
        channel.TextReceived += HandleText;
        channel.BinaryReceived += HandleBinary;
        channel.Closed += HandleClosed;
        channel.Faulted += HandleFaulted;
    }

    public event Action? Changed;

    public event Action<FileOffer>? OfferReceived;

    public event Action<string>? StatusMessage;

    public event Action? ChannelClosed;

    // Raised on the UI context after every file in a clipboard batch has been
    // received. The paths are the saved copies the local clipboard should point
    // at so the user can paste them into Explorer.
    public event Action<IReadOnlyList<string>>? ClipboardFilesReceived;

    public string DownloadDirectory { get; }

    public bool IsSending => states.Values.Any(state => state.Outgoing && state.Active);

    public IReadOnlyList<FileTransferSnapshot> GetSnapshots()
    {
        lock (sync)
        {
            return states.Values
                .OrderByDescending(state => state.CreatedAt)
                .Select(state =>
                {
                    var finished = IsFinishedLocked(state);
                    var effectivePaused = state.Paused || (!finished && !state.Started && queuePaused);
                    var canPause = !finished && !effectivePaused &&
                        (state.Active || !state.Started);
                    var canResume = !finished && effectivePaused;
                    var canCancel = !finished &&
                        !(state.Outgoing && !state.Started && state.Status == "Declined");
                    return new FileTransferSnapshot(
                        state.Id,
                        state.FileName,
                        state.Outgoing ? "Send" : "Receive",
                        state.Size,
                        state.Transferred,
                        state.Status,
                        state.IsError,
                        state.SourcePath,
                        state.DestinationPath,
                        effectivePaused,
                        canPause,
                        canResume,
                        canCancel);
                })
                .ToList();
        }
    }

    public async Task SendFilesAsync(
        IReadOnlyList<string> paths,
        string destinationFolder,
        CancellationToken cancellationToken = default)
    {
        var created = new List<TransferState>();
        foreach (var path in paths)
        {
            var state = CreateOutgoingState(path, destinationFolder, Guid.NewGuid(), autoAccept: false);
            if (state is null)
            {
                continue;
            }

            created.Add(state);
        }

        if (created.Count == 0)
        {
            return;
        }

        lock (sync)
        {
            foreach (var state in created)
            {
                states[state.Id] = state;
                state.Completion = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                sendQueue.Add(state);
            }

            TrimHistoryLocked();
        }

        Notify();
        EnsureWorker();
        await Task.WhenAll(created.Select(state => state.Completion!.Task))
            .WaitAsync(cancellationToken);
    }

    // Mirrors files copied on this device to the peer during an active session.
    // The peer auto-accepts the batch into its clipboard staging folder and then
    // points its own clipboard at the saved copies, without opening File Transfer.
    public async Task SendClipboardFilesAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        var batchId = Guid.NewGuid();
        var created = new List<TransferState>();
        var ids = new List<string>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumClipboardBatchFiles))
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            var id = Guid.NewGuid();
            var state = CreateOutgoingState(path, string.Empty, id, autoAccept: true);
            if (state is null)
            {
                continue;
            }

            state.ClipboardBatchId = batchId;
            created.Add(state);
            ids.Add(id.ToString("D"));
        }

        if (created.Count == 0)
        {
            return;
        }

        // Register the outgoing states before announcing the batch. The peer
        // may accept a file before the announcement send completes, and an
        // accept for a state that is not registered yet would be dropped.
        lock (sync)
        {
            foreach (var state in created)
            {
                states[state.Id] = state;
                state.Completion = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            TrimHistoryLocked();
        }

        try
        {
            // The batch announcement must be written before the worker emits the
            // first file-offer for the batch.
            await channel.SendTextAsync(JsonSerializer.Serialize(new
            {
                type = "clipboard-files",
                batchId = batchId.ToString("D"),
                files = ids,
            }), cancellationToken);
        }
        catch
        {
            lock (sync)
            {
                foreach (var state in created)
                {
                    states.Remove(state.Id);
                }
            }

            throw;
        }

        lock (sync)
        {
            sendQueue.AddRange(created);
        }

        Notify();
        EnsureWorker();
    }

    public async Task RequestDownloadAsync(
        IReadOnlyList<string> remotePaths,
        string localDestinationFolder)
    {
        var destination = FileListing.Normalize(localDestinationFolder);
        if (!channel.IsOpen)
        {
            throw new WebSocketException("The transfer channel is closed.");
        }

        foreach (var remotePath in remotePaths)
        {
            var id = Guid.NewGuid();
            var name = Path.GetFileName(remotePath);
            var state = new TransferState(id, name, outgoing: false, size: 0)
            {
                SourcePath = remotePath,
                DestinationFolder = destination,
                DestinationPath = Path.Combine(destination, name),
                IsDownloadRequest = true,
                Status = "Waiting for remote…",
                Completion = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously),
            };
            lock (sync)
            {
                states[id] = state;
                TrimHistoryLocked();
            }

            Notify();
            try
            {
                await channel.SendTextAsync(JsonSerializer.Serialize(new
                {
                    type = "file-request",
                    id = id.ToString("D"),
                    path = remotePath,
                    destination = state.DestinationFolder,
                }), lifetime.Token);
            }
            catch (Exception ex) when (
                ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                    OperationCanceledException)
            {
                lock (sync)
                {
                    state.Status = ex is OperationCanceledException
                        ? "Cancelled"
                        : $"Failed: {ex.Message}";
                    state.IsError = ex is not OperationCanceledException;
                    state.Finished = true;
                    state.Completion?.TrySetResult(true);
                }

                Notify();
                throw new WebSocketException(
                    $"The download request could not be sent: {ex.Message}",
                    ex);
            }

            _ = ExpireDownloadRequestAsync(state);
        }
    }

    public void Pause(Guid id)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || IsFinishedLocked(state) || state.Paused)
        {
            return;
        }

        state.Paused = true;
        if (state.Active)
        {
            state.Gate.Pause();
            _ = SendTextAsync(new
            {
                type = "file-pause",
                id = id.ToString("D"),
            }, CancellationToken.None);
        }

        state.Status = "Paused";
        Notify();
    }

    public void Resume(Guid id)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || IsFinishedLocked(state) || !state.Paused)
        {
            return;
        }

        ResumeState(state);
        EnsureWorker();
    }

    public void PauseAll()
    {
        lock (sync)
        {
            queuePaused = true;
        }

        foreach (var state in SnapshotStates())
        {
            if (!IsFinishedLocked(state) && !state.Paused)
            {
                Pause(state.Id);
            }
        }
    }

    public void ResumeAll()
    {
        lock (sync)
        {
            queuePaused = false;
        }

        foreach (var state in SnapshotStates())
        {
            if (!IsFinishedLocked(state) && state.Paused)
            {
                ResumeState(state);
            }
        }

        EnsureWorker();
    }

    public void Cancel(Guid id)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
            if (state is not null)
            {
                sendQueue.Remove(state);
            }
        }

        if (state is null || IsFinishedLocked(state))
        {
            return;
        }

        state.Cancellation?.Cancel();
        state.Active = false;
        CleanupIncoming(state, deletePartial: true);
        state.Status = "Cancelled";
        state.IsError = false;
        state.Finished = true;
        state.Completion?.TrySetResult(true);
        if (state.OfferResponse is not null)
        {
            state.OfferResponse.TrySetResult(false);
        }

        _ = SendTextAsync(new
        {
            type = "file-cancel",
            id = id.ToString("D"),
        }, CancellationToken.None);
        Notify();
        CompleteClipboardBatch(state);
    }

    public void CancelAll()
    {
        foreach (var state in SnapshotStates())
        {
            if (!IsFinishedLocked(state))
            {
                Cancel(state.Id);
            }
        }
    }

    public void ClearFinished()
    {
        lock (sync)
        {
            foreach (var state in states.Values.Where(IsFinishedLocked).ToList())
            {
                states.Remove(state.Id);
            }
        }

        Notify();
    }

    public async Task RespondToOfferAsync(
        Guid id,
        bool accept,
        string? destinationFolder,
        CancellationToken cancellationToken)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
            if (state is null || state.Outgoing || state.Responded || IsFinishedLocked(state))
            {
                return;
            }

            state.Responded = true;
        }

        if (!accept)
        {
            state.Status = "Declined";
            state.IsError = false;
            state.Finished = true;
            state.Completion?.TrySetResult(true);
            Notify();
            await TrySendTextAsync(new
            {
                type = "file-decline",
                id = id.ToString("D"),
                reason = "Declined by the receiver.",
            }, cancellationToken);
            return;
        }

        if (!string.IsNullOrWhiteSpace(destinationFolder))
        {
            try
            {
                state.DestinationFolder = FileListing.Normalize(destinationFolder);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                state.Status = $"Failed: {ex.Message}";
                state.IsError = true;
                state.Finished = true;
                state.Completion?.TrySetResult(true);
                Notify();
                await TrySendTextAsync(new
                {
                    type = "file-decline",
                    id = id.ToString("D"),
                    reason = ex.Message,
                }, cancellationToken);
                return;
            }
        }

        await AcceptOfferAsync(state, cancellationToken);
    }

    public async Task<IReadOnlyList<FileEntry>> ListRemoteAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var all = new List<FileEntry>();
        var normalized = FileListing.Normalize(path);
        var offset = 0;
        for (var page = 0; page < 256; page++)
        {
            var requestId = Guid.NewGuid();
            var response = new TaskCompletionSource<ListPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sync)
            {
                listRequests[requestId] = response;
            }

            try
            {
                await channel.SendTextAsync(JsonSerializer.Serialize(new
                {
                    type = "fs-list",
                    requestId = requestId.ToString("D"),
                    path = normalized,
                    offset,
                    limit = FileListing.PageSize,
                }), cancellationToken);

                ListPage result;
                try
                {
                    result = await response.Task.WaitAsync(ListTimeout, cancellationToken);
                }
                catch (TimeoutException)
                {
                    throw new IOException("The remote device did not respond.");
                }

                if (!string.IsNullOrWhiteSpace(result.Error))
                {
                    throw new IOException(result.Error);
                }

                all.AddRange(result.Entries);
                if (!result.HasMore || result.Entries.Count == 0)
                {
                    return all;
                }

                offset += result.Entries.Count;
            }
            finally
            {
                lock (sync)
                {
                    listRequests.Remove(requestId);
                }
            }
        }

        return all;
    }

    public async Task CreateRemoteFolderAsync(
        string parentPath,
        string name,
        CancellationToken cancellationToken = default)
    {
        var parent = FileListing.Normalize(parentPath);
        var folderName = name.Trim();
        if (string.IsNullOrWhiteSpace(folderName) ||
            folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            folderName is "." or "..")
        {
            throw new ArgumentException("The folder name is not valid.", nameof(name));
        }

        var path = FileListing.Combine(parent, folderName);
        var requestId = Guid.NewGuid();
        var response = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            mkdirRequests[requestId] = response;
        }

        try
        {
            await channel.SendTextAsync(JsonSerializer.Serialize(new
            {
                type = "fs-mkdir",
                requestId = requestId.ToString("D"),
                path,
            }), cancellationToken);
            string? error;
            try
            {
                error = await response.Task.WaitAsync(ListTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new IOException("The remote device did not respond.");
            }

            if (error is not null)
            {
                throw new IOException(error);
            }
        }
        finally
        {
            lock (sync)
            {
                mkdirRequests.Remove(requestId);
            }
        }
    }

    private TransferState? CreateOutgoingState(
        string path,
        string destinationFolder,
        Guid id,
        bool autoAccept)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                ReportStatus($"File not found: {Path.GetFileName(path)}");
                return null;
            }
            if (info.Length > MaximumFileBytes)
            {
                ReportStatus($"{info.Name} exceeds the 64 GB limit.");
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ReportStatus($"The file cannot be read: {ex.Message}");
            return null;
        }

        var destination = string.Empty;
        try
        {
            destination = FileListing.Normalize(destinationFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            destination = destinationFolder;
        }

        return new TransferState(id, info.Name, outgoing: true, size: info.Length)
        {
            SourcePath = info.FullName,
            DestinationFolder = destination,
            DestinationPath = string.IsNullOrEmpty(destination)
                ? info.Name
                : Path.Combine(destination, info.Name),
            AutoAccept = autoAccept,
            Status = "Queued",
        };
    }

    private void EnsureWorker()
    {
        if (Interlocked.CompareExchange(ref workerRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(ProcessQueueAsync);
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                TransferState? next = null;
                lock (sync)
                {
                    if (queuePaused)
                    {
                        workerRunning = 0;
                        return;
                    }

                    // Clipboard files go ahead of queued file transfers so
                    // Ctrl+C on one PC then Ctrl+V on the other feels immediate.
                    next = sendQueue.FirstOrDefault(state =>
                            !state.Finished && !state.Paused && state.ClipboardBatchId != Guid.Empty) ??
                        sendQueue.FirstOrDefault(state => !state.Finished && !state.Paused);
                    if (next is null)
                    {
                        workerRunning = 0;
                        return;
                    }

                    sendQueue.Remove(next);
                }

                await SendFileCoreAsync(next);
            }
        }
        finally
        {
            var restart = false;
            lock (sync)
            {
                if (Volatile.Read(ref workerRunning) != 0)
                {
                    workerRunning = 0;
                }

                restart = !queuePaused &&
                    sendQueue.Any(state => !state.Finished && !state.Paused);
            }

            if (restart)
            {
                EnsureWorker();
            }
        }
    }

    private async Task SendFileCoreAsync(TransferState state)
    {
        if (state.Finished)
        {
            state.Completion?.TrySetResult(true);
            return;
        }

        state.Started = true;
        state.Status = state.AutoAccept ? "Preparing…" : "Waiting for approval…";
        using var transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token);
        state.Cancellation = transferCancellation;
        state.OfferResponse = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            offerResponses[state.Id] = state.OfferResponse;
        }

        try
        {
            await channel.SendTextAsync(JsonSerializer.Serialize(new
            {
                type = "file-offer",
                id = state.Id.ToString("D"),
                name = state.FileName,
                size = state.Size,
                source = state.SourcePath,
                destination = state.DestinationFolder,
                autoAccept = state.AutoAccept,
                chunked = true,
                chunkSize = ChunkBytes,
            }), transferCancellation.Token);
            Notify();

            bool accepted;
            try
            {
                accepted = await state.OfferResponse.Task.WaitAsync(
                    OfferTimeout,
                    transferCancellation.Token);
            }
            catch (TimeoutException)
            {
                state.Status = "The receiver did not respond.";
                state.IsError = true;
                state.Finished = true;
                await TrySendTextAsync(new
                {
                    type = "file-cancel",
                    id = state.Id.ToString("D"),
                }, CancellationToken.None);
                return;
            }

            if (!accepted)
            {
                state.Status = "Declined";
                state.Finished = true;
                return;
            }

            state.Active = true;
            state.Status = state.Paused ? "Paused" : "Sending…";
            Notify();

            await using var stream = new FileStream(
                state.SourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            string digest;
            if (state.PeerSupportsChunked)
            {
                digest = await SendChunkedAsync(
                    state,
                    stream,
                    hash,
                    Math.Clamp(state.ChunkSize, MinimumPeerChunkBytes, MaximumPeerChunkBytes),
                    transferCancellation.Token);
            }
            else
            {
                digest = await SendLegacyAsync(state, stream, hash, transferCancellation.Token);
            }

            var ack = new TaskCompletionSource<string?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            state.AckResponse = ack;
            lock (sync)
            {
                ackResponses[state.Id] = ack;
            }

            await channel.SendTextAsync(JsonSerializer.Serialize(new
            {
                type = "file-complete",
                id = state.Id.ToString("D"),
                sha256 = digest,
            }), transferCancellation.Token);

            string? error;
            try
            {
                error = await ack.Task.WaitAsync(AckTimeout, transferCancellation.Token);
            }
            catch (TimeoutException)
            {
                error = "The receiver did not confirm the file.";
            }

            if (error is null)
            {
                state.Status = "Completed";
                state.IsError = false;
            }
            else
            {
                state.Status = $"Failed: {error}";
                state.IsError = true;
            }
        }
        catch (OperationCanceledException)
        {
            state.Status = "Cancelled";
            state.IsError = false;
            await TrySendTextAsync(new
            {
                type = "file-cancel",
                id = state.Id.ToString("D"),
            }, CancellationToken.None);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or System.Net.WebSockets.WebSocketException)
        {
            state.Status = $"Failed: {ex.Message}";
            state.IsError = true;
            await TrySendTextAsync(new
            {
                type = "file-cancel",
                id = state.Id.ToString("D"),
            }, CancellationToken.None);
        }
        finally
        {
            lock (state.WindowSync)
            {
                state.Inflight = null;
            }

            state.Active = false;
            state.Finished = true;
            state.Cancellation = null;
            state.OfferResponse = null;
            state.AckResponse = null;
            lock (sync)
            {
                offerResponses.Remove(state.Id);
                ackResponses.Remove(state.Id);
            }

            state.Completion?.TrySetResult(true);
            Notify();
        }
    }

    private async Task<string> SendLegacyAsync(
        TransferState state,
        FileStream stream,
        IncrementalHash hash,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[LegacyChunkBytes];
        var packet = new byte[16 + LegacyChunkBytes];
        while (true)
        {
            await state.Gate.WaitAsync(cancellationToken);
            if (state.Paused)
            {
                continue;
            }

            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read <= 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
            state.Id.TryWriteBytes(packet.AsSpan(0, 16));
            buffer.AsSpan(0, read).CopyTo(packet.AsSpan(16));
            await channel.SendBinaryAsync(
                packet.AsMemory(0, 16 + read),
                cancellationToken);
            state.Transferred += read;
            var now = Environment.TickCount64;
            if (now - state.LastProgressTick >= 80)
            {
                state.LastProgressTick = now;
                Notify();
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private async Task<string> SendChunkedAsync(
        TransferState state,
        FileStream stream,
        IncrementalHash hash,
        int chunkSize,
        CancellationToken cancellationToken)
    {
        var totalChunks = (int)((state.Size + chunkSize - 1) / chunkSize);
        var inflight = new Dictionary<int, InflightChunk>();
        var nextIndex = 0;
        var readBuffer = new byte[chunkSize];
        lock (state.WindowSync)
        {
            state.Inflight = inflight;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await state.Gate.WaitAsync(cancellationToken);
                if (state.Paused)
                {
                    continue;
                }
                if (state.Finished)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                var now = Environment.TickCount64;
                InflightChunk? retry = null;
                lock (state.WindowSync)
                {
                    foreach (var entry in inflight.Values)
                    {
                        if (now < entry.NextRetryAt)
                        {
                            continue;
                        }

                        if (entry.Attempts >= MaximumChunkAttempts)
                        {
                            throw new IOException("The receiver stopped acknowledging file chunks.");
                        }

                        retry = entry;
                        break;
                    }

                    if (retry is not null)
                    {
                        var delay = (int)Math.Min(
                            RetransmitMaxMs,
                            RetransmitBaseMs * Math.Pow(2, Math.Min(retry.Attempts - 1, 4)));
                        retry.NextRetryAt = now + delay;
                        retry.Attempts++;
                    }
                }

                if (retry is not null)
                {
                    await channel.SendBinaryAsync(retry.Payload, cancellationToken);
                    continue;
                }

                var windowHasSpace = false;
                lock (state.WindowSync)
                {
                    windowHasSpace = inflight.Count < ChunkWindow;
                }

                if (windowHasSpace && nextIndex < totalChunks)
                {
                    await WaitForSendBudgetAsync(20 + chunkSize, cancellationToken);
                    if (state.Paused)
                    {
                        continue;
                    }

                    var expectedLength = (int)Math.Min(
                        chunkSize,
                        state.Size - (long)nextIndex * chunkSize);
                    if (expectedLength <= 0)
                    {
                        throw new IOException("The file size changed while it was being sent.");
                    }

                    var read = await stream.ReadAtLeastAsync(
                        readBuffer.AsMemory(0, expectedLength),
                        expectedLength,
                        throwOnEndOfStream: false,
                        cancellationToken);
                    if (read != expectedLength)
                    {
                        throw new IOException("The file size changed while it was being sent.");
                    }

                    hash.AppendData(readBuffer, 0, read);
                    var packet = new byte[20 + read];
                    state.Id.TryWriteBytes(packet.AsSpan(0, 16));
                    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16, 4), nextIndex);
                    readBuffer.AsSpan(0, read).CopyTo(packet.AsSpan(20));
                    var index = nextIndex;
                    var entry = new InflightChunk(
                        index,
                        read,
                        packet,
                        Environment.TickCount64 + RetransmitBaseMs);
                    lock (state.WindowSync)
                    {
                        inflight[index] = entry;
                    }
                    nextIndex++;
                    await channel.SendBinaryAsync(packet, cancellationToken);
                    continue;
                }

                var complete = false;
                lock (state.WindowSync)
                {
                    complete = nextIndex >= totalChunks && inflight.Count == 0;
                }
                if (complete)
                {
                    break;
                }

                await Task.Delay(15, cancellationToken);
            }

            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            lock (state.WindowSync)
            {
                if (ReferenceEquals(state.Inflight, inflight))
                {
                    state.Inflight = null;
                }
            }
        }
    }

    private async Task WaitForSendBudgetAsync(int bytes, CancellationToken cancellationToken)
    {
        while (true)
        {
            var requested = budgetBytesPerSecond?.Invoke() ?? DefaultBudgetBytesPerSecond;
            var rate = Math.Clamp(
                requested,
                MinimumBudgetBytesPerSecond,
                MaximumBudgetBytesPerSecond);
            var now = Environment.TickCount64;
            var elapsed = Math.Max(0, now - sendBudgetUpdatedAt);
            sendBudgetUpdatedAt = now;
            sendBudgetTokens = Math.Min(
                TokenBurstBytes,
                sendBudgetTokens + elapsed * rate / 1000);
            if (sendBudgetTokens >= bytes)
            {
                sendBudgetTokens -= bytes;
                return;
            }

            var deficit = bytes - sendBudgetTokens;
            var waitMs = (int)Math.Clamp(
                (deficit * 1000 + rate - 1) / rate,
                4,
                200);
            await Task.Delay(waitMs, cancellationToken);
        }
    }

    private async Task AcceptOfferAsync(TransferState state, CancellationToken cancellationToken)
    {
        try
        {
            var folder = string.IsNullOrWhiteSpace(state.DestinationFolder)
                ? DownloadDirectory
                : state.DestinationFolder;
            Directory.CreateDirectory(folder);
            var finalPath = BuildUniquePath(folder, state.FileName);
            var tempPath = finalPath + "." + state.Id.ToString("N") + ".part";
            state.Stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous);
            state.Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            state.TempPath = tempPath;
            state.FinalPath = finalPath;
            state.Active = true;
            state.Responded = true;
            state.Status = "Receiving…";
            state.DestinationPath = finalPath;
            Notify();
            await TrySendTextAsync(new
            {
                type = "file-accept",
                id = state.Id.ToString("D"),
                chunked = state.ChunkedTransfer,
                chunkSize = state.ChunkSize,
            }, cancellationToken);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or JsonException)
        {
            state.Status = $"Failed to prepare the file: {ex.Message}";
            state.IsError = true;
            state.Active = false;
            state.Finished = true;
            state.Completion?.TrySetResult(true);
            CleanupIncoming(state, deletePartial: true);
            Notify();
            CompleteClipboardBatch(state);
            await TrySendTextAsync(new
            {
                type = "file-decline",
                id = state.Id.ToString("D"),
                reason = ex.Message,
            }, cancellationToken);
        }
    }

    private void ResumeState(TransferState state)
    {
        state.Paused = false;
        if (state.Active)
        {
            state.Gate.Resume();
            _ = SendTextAsync(new
            {
                type = "file-resume",
                id = state.Id.ToString("D"),
            }, CancellationToken.None);
        }

        state.Status = state.Active
            ? state.Outgoing ? "Sending…" : "Receiving…"
            : "Queued";
        Notify();
    }

    private void HandleText(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var type = typeElement.GetString();
            switch (type)
            {
                case "clipboard-files":
                    HandleClipboardFiles(root);
                    return;
                case "fs-list":
                    HandleListRequest(root);
                    return;
                case "fs-list-result":
                    HandleListResult(root);
                    return;
                case "fs-mkdir":
                    HandleMkdirRequest(root);
                    return;
                case "fs-mkdir-result":
                    HandleMkdirResult(root);
                    return;
            }

            if (!root.TryGetProperty("id", out var idElement) ||
                idElement.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(idElement.GetString(), out var id))
            {
                return;
            }

            switch (type)
            {
                case "file-offer":
                    HandleOffer(id, root);
                    break;
                case "file-accept":
                    HandleAccept(id, root);
                    break;
                case "file-decline":
                    ResolveOffer(id, accepted: false);
                    break;
                case "file-cancel":
                    HandleCancel(id);
                    break;
                case "file-request":
                    HandleDownloadRequest(id, root);
                    break;
                case "file-pause":
                    HandlePause(id);
                    break;
                case "file-resume":
                    HandleResume(id, root);
                    break;
                case "file-complete":
                    var sha256 = root.TryGetProperty("sha256", out var hashElement) &&
                        hashElement.ValueKind == JsonValueKind.String
                        ? hashElement.GetString()
                        : null;
                    _ = CompleteIncomingAsync(id, sha256, CancellationToken.None);
                    break;
                case "file-ack":
                    ResolveAck(id, root);
                    break;
                case "file-chunk-ack":
                    HandleChunkAck(id, root);
                    break;
            }
        }
        catch (JsonException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void HandleClipboardFiles(JsonElement root)
    {
        if (!root.TryGetProperty("batchId", out var batchElement) ||
            batchElement.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(batchElement.GetString(), out var batchId) ||
            batchId == Guid.Empty ||
            !root.TryGetProperty("files", out var filesElement) ||
            filesElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var expected = new HashSet<Guid>();
        foreach (var file in filesElement.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(file.GetString(), out var fileId) ||
                fileId == Guid.Empty)
            {
                continue;
            }

            expected.Add(fileId);
            if (expected.Count >= MaximumClipboardBatchFiles)
            {
                break;
            }
        }

        if (expected.Count == 0)
        {
            return;
        }

        var folder = Path.Combine(
            DownloadDirectory,
            "Clipboard",
            $"Clip-{DateTime.Now:yyyyMMdd-HHmmss}-{batchId.ToString("N")[..6]}");
        var batch = new ClipboardBatch(batchId, folder, expected);
        lock (sync)
        {
            if (clipboardBatches.ContainsKey(batchId))
            {
                return;
            }

            clipboardBatches[batchId] = batch;
            foreach (var fileId in expected)
            {
                clipboardFiles[fileId] = batch;
            }
        }
    }

    private void HandleListRequest(JsonElement root)
    {
        if (!TryReadRequestId(root, out var requestId))
        {
            return;
        }

        var path = GetString(root, "path") ?? FileListing.RootPath;
        var offset = (int)Math.Clamp(GetInt64(root, "offset", 0), 0, 1_000_000);
        var limit = (int)Math.Clamp(
            GetInt64(root, "limit", FileListing.PageSize),
            1,
            FileListing.PageSize);
        _ = Task.Run(() => RespondToListAsync(requestId, path, offset, limit));
    }

    private async Task RespondToListAsync(Guid requestId, string path, int offset, int limit)
    {
        IReadOnlyList<FileEntry> all;
        var responsePath = path;
        string? error = null;
        try
        {
            responsePath = FileListing.Normalize(path);
            all = FileListing.List(responsePath);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            all = [];
            error = ex.Message;
        }

        if (error is not null)
        {
            await TrySendTextAsync(
                BuildListResult(requestId, responsePath, offset, [], hasMore: false, error),
                CancellationToken.None);
            return;
        }

        var page = all.Skip(offset).Take(limit).ToList();
        var selected = new List<FileEntry>(page.Count);
        foreach (var entry in page)
        {
            selected.Add(entry);
            var hasMore = offset + selected.Count < all.Count;
            var size = JsonSerializer.SerializeToUtf8Bytes(
                BuildListResult(requestId, responsePath, offset, selected, hasMore, null)).Length;
            if (selected.Count == 1 && size > MaximumListResultBytes)
            {
                await TrySendTextAsync(
                    BuildListResult(
                        requestId,
                        responsePath,
                        offset,
                        [],
                        hasMore: false,
                        "The folder entry path is too long to display."),
                    CancellationToken.None);
                return;
            }

            if (selected.Count > 1 && size > TargetListResultBytes)
            {
                selected.RemoveAt(selected.Count - 1);
                break;
            }
        }

        var hasMoreEntries = offset + selected.Count < all.Count;
        await TrySendTextAsync(
            BuildListResult(requestId, responsePath, offset, selected, hasMoreEntries, null),
            CancellationToken.None);
    }

    private static object BuildListResult(
        Guid requestId,
        string path,
        int offset,
        IReadOnlyList<FileEntry> entries,
        bool hasMore,
        string? error) => new
        {
            type = "fs-list-result",
            requestId = requestId.ToString("D"),
            path,
            offset,
            entries = entries.Select(entry => new
            {
                n = entry.Name,
                p = entry.FullPath,
                d = entry.IsDirectory,
                s = entry.Size,
                m = entry.Modified == DateTime.MinValue
                    ? 0
                    : new DateTimeOffset(entry.Modified).ToUnixTimeMilliseconds(),
                t = entry.Type,
            }).ToArray(),
            hasMore,
            error,
        };

    private void HandleListResult(JsonElement root)
    {
        if (!TryReadRequestId(root, out var requestId))
        {
            return;
        }

        TaskCompletionSource<ListPage>? response;
        lock (sync)
        {
            listRequests.TryGetValue(requestId, out response);
        }

        if (response is null)
        {
            return;
        }

        var entries = new List<FileEntry>();
        if (root.TryGetProperty("entries", out var entriesElement) &&
            entriesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entriesElement.EnumerateArray())
            {
                var name = GetString(entry, "n");
                var fullPath = GetString(entry, "p");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(fullPath))
                {
                    continue;
                }

                var isDirectory = GetBool(entry, "d");
                var modifiedMs = GetInt64(entry, "m", 0);
                entries.Add(new FileEntry(
                    name,
                    fullPath,
                    isDirectory,
                    IsDrive: isDirectory && string.Equals(
                        Path.GetPathRoot(fullPath),
                        fullPath,
                        StringComparison.OrdinalIgnoreCase),
                    GetInt64(entry, "s", 0),
                    modifiedMs <= 0
                        ? DateTime.MinValue
                        : DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs).LocalDateTime,
                    GetString(entry, "t") ?? (isDirectory ? "Folder" : "File")));
            }
        }

        response.TrySetResult(new ListPage(
            entries,
            GetBool(root, "hasMore"),
            GetString(root, "error")));
    }

    private void HandleMkdirRequest(JsonElement root)
    {
        if (!TryReadRequestId(root, out var requestId))
        {
            return;
        }

        var path = GetString(root, "path");
        string? error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("The folder path is not valid.");
            }

            Directory.CreateDirectory(FileListing.Normalize(path));
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            error = ex.Message;
        }

        _ = TrySendTextAsync(new
        {
            type = "fs-mkdir-result",
            requestId = requestId.ToString("D"),
            error,
        }, CancellationToken.None);
    }

    private void HandleMkdirResult(JsonElement root)
    {
        if (!TryReadRequestId(root, out var requestId))
        {
            return;
        }

        TaskCompletionSource<string?>? response;
        lock (sync)
        {
            mkdirRequests.TryGetValue(requestId, out response);
        }

        response?.TrySetResult(GetString(root, "error"));
    }

    private void HandleOffer(Guid id, JsonElement root)
    {
        if (!root.TryGetProperty("name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("size", out var sizeElement) ||
            sizeElement.ValueKind != JsonValueKind.Number ||
            !sizeElement.TryGetInt64(out var size) ||
            size < 0 ||
            size > MaximumFileBytes)
        {
            return;
        }

        var name = Path.GetFileName(nameElement.GetString() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255)
        {
            return;
        }

        var source = GetString(root, "source") ?? name;
        var destination = GetString(root, "destination") ?? string.Empty;
        var autoAccept = GetBool(root, "autoAccept");
        var chunked = GetBool(root, "chunked");
        var chunkSize = (int)Math.Clamp(
            GetInt64(root, "chunkSize", ChunkBytes),
            MinimumPeerChunkBytes,
            MaximumPeerChunkBytes);

        TransferState? state;
        lock (sync)
        {
            clipboardFiles.TryGetValue(id, out var clipboardBatch);
            if (clipboardBatch is not null)
            {
                autoAccept = true;
                destination = clipboardBatch.Folder;
            }

            if (states.TryGetValue(id, out var existing) &&
                existing.IsDownloadRequest &&
                !existing.Finished)
            {
                existing.FileName = name;
                existing.Size = size;
                existing.SourcePath = source;
                existing.ChunkedTransfer = chunked;
                existing.ChunkSize = chunkSize;
                existing.Status = "Receiving…";
                state = existing;
            }
            else
            {
                if (states.ContainsKey(id))
                {
                    return;
                }

                state = new TransferState(id, name, outgoing: false, size)
                {
                    SourcePath = source,
                    DestinationFolder = destination,
                    DestinationPath = string.IsNullOrWhiteSpace(destination)
                        ? name
                        : Path.Combine(destination, name),
                    Status = autoAccept ? "Receiving…" : "Waiting for approval…",
                    Completion = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously),
                    AutoAccept = autoAccept,
                    ChunkedTransfer = chunked,
                    ChunkSize = chunkSize,
                    ClipboardBatch = clipboardBatch,
                };
                states[id] = state;
                TrimHistoryLocked();
            }
        }

        Notify();
        if (autoAccept || state.IsDownloadRequest)
        {
            _ = AcceptOfferAsync(state, CancellationToken.None);
            return;
        }

        Post(() => OfferReceived?.Invoke(new FileOffer(
            id,
            name,
            size,
            source,
            string.IsNullOrWhiteSpace(destination) ? DownloadDirectory : destination)));
    }

    private void HandleDownloadRequest(Guid id, JsonElement root)
    {
        var path = GetString(root, "path");
        var destination = GetString(root, "destination") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        TransferState? existing;
        lock (sync)
        {
            states.TryGetValue(id, out existing);
        }

        if (existing is not null)
        {
            return;
        }

        var state = CreateOutgoingState(path, destination, id, autoAccept: true);
        if (state is null)
        {
            _ = SendTextAsync(new
            {
                type = "file-cancel",
                id = id.ToString("D"),
            }, CancellationToken.None);
            return;
        }

        lock (sync)
        {
            states[id] = state;
            state.Completion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            sendQueue.Add(state);
            TrimHistoryLocked();
        }

        Notify();
        EnsureWorker();
    }

    private async Task ExpireDownloadRequestAsync(TransferState state)
    {
        try
        {
            await Task.Delay(DownloadRequestTimeout, lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (sync)
        {
            if (state.Finished || !state.IsDownloadRequest)
            {
                return;
            }
        }

        state.Status = "The remote device did not respond.";
        state.IsError = true;
        state.Finished = true;
        state.Completion?.TrySetResult(true);
        Notify();
    }

    private void HandleAccept(Guid id, JsonElement root)
    {
        lock (sync)
        {
            if (states.TryGetValue(id, out var state))
            {
                state.PeerSupportsChunked = GetBool(root, "chunked");
                if (state.PeerSupportsChunked)
                {
                    state.ChunkSize = (int)Math.Clamp(
                        GetInt64(root, "chunkSize", ChunkBytes),
                        MinimumPeerChunkBytes,
                        MaximumPeerChunkBytes);
                }
            }
        }

        ResolveOffer(id, accepted: true);
    }

    private void ResolveOffer(Guid id, bool accepted)
    {
        TaskCompletionSource<bool>? response;
        lock (sync)
        {
            offerResponses.TryGetValue(id, out response);
            if (!accepted && states.TryGetValue(id, out var state) && !state.Active)
            {
                state.Status = "Declined";
                state.Finished = true;
            }
        }

        response?.TrySetResult(accepted);
        Notify();
    }

    private void ResolveAck(Guid id, JsonElement root)
    {
        var ok = root.TryGetProperty("ok", out var okElement) &&
            okElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            okElement.GetBoolean();
        var message = root.TryGetProperty("message", out var messageElement) &&
            messageElement.ValueKind == JsonValueKind.String
            ? messageElement.GetString()
            : null;
        TaskCompletionSource<string?>? ack;
        lock (sync)
        {
            ackResponses.TryGetValue(id, out ack);
        }

        ack?.TrySetResult(ok ? null : message ?? "Verification failed.");
        Notify();
    }

    private void HandleChunkAck(Guid id, JsonElement root)
    {
        if (!root.TryGetProperty("index", out var indexElement) ||
            indexElement.ValueKind != JsonValueKind.Number ||
            !indexElement.TryGetInt32(out var index) ||
            index < 0)
        {
            return;
        }

        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || !state.Outgoing || !state.Active)
        {
            return;
        }

        var changed = false;
        var notify = false;
        lock (state.WindowSync)
        {
            if (state.Inflight is not null &&
                state.Inflight.Remove(index, out var entry))
            {
                state.Transferred += entry.Length;
                changed = true;
                var now = Environment.TickCount64;
                if (now - state.LastProgressTick >= 80)
                {
                    state.LastProgressTick = now;
                    notify = true;
                }
            }
        }

        if (changed && notify)
        {
            Notify();
        }
    }

    private void HandlePause(Guid id)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || IsFinishedLocked(state))
        {
            return;
        }

        state.Paused = true;
        if (state.Active)
        {
            state.Gate.Pause();
        }

        state.Status = "Paused";
        Notify();
    }

    private void HandleResume(Guid id, JsonElement root)
    {
        _ = root;
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || IsFinishedLocked(state) || !state.Paused)
        {
            return;
        }

        ResumeState(state);
    }

    private void HandleCancel(Guid id)
    {
        TransferState? state;
        ClipboardBatch? orphanBatch = null;
        lock (sync)
        {
            states.TryGetValue(id, out state);
            if (state is not null)
            {
                sendQueue.Remove(state);
            }
            else
            {
                clipboardFiles.TryGetValue(id, out orphanBatch);
            }
        }

        if (state is null)
        {
            // The sender withdrew a clipboard file before its offer arrived.
            // Mark it finished so the rest of the batch can still complete.
            if (orphanBatch is not null)
            {
                CompleteClipboardFile(id, orphanBatch, null);
            }

            return;
        }

        if (IsFinishedLocked(state))
        {
            return;
        }

        state.Cancellation?.Cancel();
        state.Active = false;
        state.OfferResponse?.TrySetResult(false);
        state.AckResponse?.TrySetResult("Cancelled.");
        CleanupIncoming(state, deletePartial: true);
        state.Status = "Cancelled";
        state.IsError = false;
        state.Finished = true;
        state.Completion?.TrySetResult(true);
        Notify();
        CompleteClipboardBatch(state);
    }

    private async Task CompleteIncomingAsync(
        Guid id,
        string? sha256,
        CancellationToken cancellationToken)
    {
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || state.Outgoing || !state.Active)
        {
            return;
        }

        string? error = null;
        try
        {
            if (state.Transferred != state.Size)
            {
                error = "The file size does not match.";
            }

            var actualHash = state.Hash is null
                ? null
                : Convert.ToHexString(state.Hash.GetHashAndReset()).ToLowerInvariant();
            if (error is null &&
                !string.IsNullOrWhiteSpace(sha256) &&
                actualHash is not null &&
                !string.Equals(sha256, actualHash, StringComparison.OrdinalIgnoreCase))
            {
                error = "The SHA-256 hash does not match.";
            }

            if (state.Stream is not null)
            {
                await state.Stream.FlushAsync(cancellationToken);
                await state.Stream.DisposeAsync();
                state.Stream = null;
            }

            if (error is null && state.TempPath is not null && state.FinalPath is not null)
            {
                File.Move(state.TempPath, state.FinalPath);
                state.Status = "Completed";
                state.IsError = false;
            }
            else
            {
                error ??= "The file could not be completed.";
                state.Status = $"Failed: {error}";
                state.IsError = true;
                CleanupIncoming(state, deletePartial: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            state.Status = $"Failed: {ex.Message}";
            state.IsError = true;
            CleanupIncoming(state, deletePartial: true);
        }
        finally
        {
            state.Active = false;
            state.Finished = true;
            state.Completion?.TrySetResult(true);
            Notify();
            CompleteClipboardBatch(state);
        }

        await TrySendTextAsync(new
        {
            type = "file-ack",
            id = id.ToString("D"),
            ok = error is null,
            message = error,
        }, CancellationToken.None);
    }

    private void HandleBinary(byte[] payload)
    {
        if (payload.Length < 16)
        {
            return;
        }

        var id = new Guid(payload.AsSpan(0, 16));
        TransferState? state;
        lock (sync)
        {
            states.TryGetValue(id, out state);
        }

        if (state is null || state.Outgoing || !state.Active || state.Stream is null)
        {
            return;
        }

        if (state.ChunkedTransfer)
        {
            HandleChunkBinary(state, id, payload);
            return;
        }

        if (payload.Length <= 16)
        {
            return;
        }

        var data = payload.AsSpan(16);
        if (state.Transferred + data.Length > state.Size)
        {
            state.Status = "Failed: More data than the file size.";
            state.IsError = true;
            state.Active = false;
            state.Finished = true;
            CleanupIncoming(state, deletePartial: true);
            Notify();
            CompleteClipboardBatch(state);
            return;
        }

        try
        {
            state.Stream.Write(data);
            state.Hash?.AppendData(data);
            state.Transferred += data.Length;
            var now = Environment.TickCount64;
            if (now - state.LastProgressTick >= 80)
            {
                state.LastProgressTick = now;
                Notify();
            }
        }
        catch (IOException ex)
        {
            state.Status = $"Failed to write the file: {ex.Message}";
            state.IsError = true;
            state.Active = false;
            state.Finished = true;
            CleanupIncoming(state, deletePartial: true);
            Notify();
            CompleteClipboardBatch(state);
        }
    }

    private void HandleChunkBinary(TransferState state, Guid id, byte[] payload)
    {
        if (payload.Length <= 20 || state.Stream is null)
        {
            return;
        }

        var index = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(16, 4));
        if (index < 0)
        {
            return;
        }

        var data = payload.AsSpan(20);
        var chunkSize = Math.Max(MinimumPeerChunkBytes, state.ChunkSize);
        if (data.Length > chunkSize)
        {
            FailIncoming(state, "The file chunk exceeds the negotiated size.");
            return;
        }

        if (index < state.ExpectedChunkIndex)
        {
            _ = SendChunkAckAsync(id, index);
            return;
        }

        if (index > state.ExpectedChunkIndex)
        {
            state.BufferedChunks ??= new Dictionary<int, byte[]>();
            if (state.BufferedChunks.ContainsKey(index))
            {
                _ = SendChunkAckAsync(id, index);
                return;
            }

            if (state.BufferedChunks.Count >= 32)
            {
                return;
            }

            state.BufferedChunks[index] = data.ToArray();
            _ = SendChunkAckAsync(id, index);
            return;
        }

        if (!WriteIncomingChunk(state, index, data))
        {
            return;
        }

        _ = SendChunkAckAsync(id, index);
        state.ExpectedChunkIndex++;
        if (state.BufferedChunks is not { Count: > 0 })
        {
            return;
        }

        while (state.BufferedChunks.Remove(state.ExpectedChunkIndex, out var buffered))
        {
            if (!WriteIncomingChunk(state, state.ExpectedChunkIndex, buffered))
            {
                return;
            }

            _ = SendChunkAckAsync(id, state.ExpectedChunkIndex);
            state.ExpectedChunkIndex++;
        }
    }

    private bool WriteIncomingChunk(TransferState state, int index, ReadOnlySpan<byte> data)
    {
        var chunkSize = Math.Max(MinimumPeerChunkBytes, state.ChunkSize);
        var offset = (long)index * chunkSize;
        if (offset >= state.Size)
        {
            FailIncoming(state, "The file chunk is out of range.");
            return false;
        }

        var expectedLength = (int)Math.Min(chunkSize, state.Size - offset);
        if (data.Length != expectedLength)
        {
            FailIncoming(state, "The file chunk size does not match.");
            return false;
        }

        if (state.Transferred + data.Length > state.Size)
        {
            FailIncoming(state, "More data than the file size.");
            return false;
        }

        try
        {
            state.Stream!.Write(data);
            state.Hash?.AppendData(data);
            state.Transferred += data.Length;
            var now = Environment.TickCount64;
            if (now - state.LastProgressTick >= 80)
            {
                state.LastProgressTick = now;
                Notify();
            }
            return true;
        }
        catch (IOException ex)
        {
            FailIncoming(state, $"Failed to write the file: {ex.Message}");
            return false;
        }
    }

    private void FailIncoming(TransferState state, string error)
    {
        state.Status = error.StartsWith("Failed", StringComparison.Ordinal)
            ? error
            : $"Failed: {error}";
        state.IsError = true;
        state.Active = false;
        state.Finished = true;
        state.Cancellation?.Cancel();
        CleanupIncoming(state, deletePartial: true);
        Notify();
        CompleteClipboardBatch(state);
    }

    private void CompleteClipboardBatch(TransferState state)
    {
        var batch = state.ClipboardBatch;
        if (batch is null)
        {
            return;
        }

        state.ClipboardBatch = null;
        var finalPath = string.Equals(state.Status, "Completed", StringComparison.Ordinal)
            ? state.FinalPath
            : null;
        CompleteClipboardFile(state.Id, batch, finalPath);
    }

    private void CompleteClipboardFile(Guid fileId, ClipboardBatch batch, string? finalPath)
    {
        List<string>? ready = null;
        lock (sync)
        {
            if (!batch.FinishedFiles.Add(fileId))
            {
                return;
            }

            if (finalPath is not null && File.Exists(finalPath))
            {
                batch.CompletedPaths.Add(finalPath);
            }

            if (batch.FinishedFiles.Count >= batch.ExpectedIds.Count)
            {
                clipboardBatches.Remove(batch.BatchId);
                foreach (var expectedId in batch.ExpectedIds)
                {
                    clipboardFiles.Remove(expectedId);
                }

                if (batch.CompletedPaths.Count > 0)
                {
                    ready = batch.CompletedPaths.ToList();
                }
            }
        }

        if (ready is not null)
        {
            Post(() => ClipboardFilesReceived?.Invoke(ready));
        }
    }

    private Task SendChunkAckAsync(Guid id, int index) =>
        TrySendTextAsync(new
        {
            type = "file-chunk-ack",
            id = id.ToString("D"),
            index,
        }, CancellationToken.None);

    private void HandleClosed()
    {
        lock (sync)
        {
            foreach (var state in states.Values)
            {
                if (IsFinishedLocked(state))
                {
                    continue;
                }

                state.Active = false;
                state.Finished = true;
                state.ClipboardBatch = null;
                state.Cancellation?.Cancel();
                CleanupIncoming(state, deletePartial: true);
                state.Status = "Disconnected";
                state.IsError = true;
                state.Completion?.TrySetResult(true);
                state.OfferResponse?.TrySetResult(false);
                state.AckResponse?.TrySetResult("Disconnected.");
            }

            clipboardBatches.Clear();
            clipboardFiles.Clear();
            sendQueue.Clear();
            foreach (var request in listRequests.Values)
            {
                request.TrySetResult(new ListPage([], HasMore: false, "Disconnected."));
            }

            listRequests.Clear();
            foreach (var request in mkdirRequests.Values)
            {
                request.TrySetResult("Disconnected.");
            }

            mkdirRequests.Clear();
        }

        Post(() =>
        {
            ChannelClosed?.Invoke();
            Changed?.Invoke();
        });
    }

    private void HandleFaulted(string message)
    {
        ReportStatus($"The transfer channel failed: {message}");
    }

    private void ReportStatus(string message) =>
        Post(() => StatusMessage?.Invoke(message));

    private void AddState(TransferState state)
    {
        lock (sync)
        {
            states[state.Id] = state;
            TrimHistoryLocked();
        }

        Notify();
    }

    private void TrimHistoryLocked()
    {
        if (states.Count <= MaximumHistoryEntries)
        {
            return;
        }

        foreach (var entry in states.Values
            .Where(IsFinishedLocked)
            .OrderBy(state => state.CreatedAt)
            .Take(states.Count - MaximumHistoryEntries)
            .ToList())
        {
            states.Remove(entry.Id);
        }
    }

    private static bool IsFinishedLocked(TransferState state) => state.Finished;

    private IEnumerable<TransferState> SnapshotStates()
    {
        lock (sync)
        {
            return states.Values.ToList();
        }
    }

    private void CleanupIncoming(TransferState state, bool deletePartial)
    {
        try
        {
            state.Stream?.Dispose();
        }
        catch (IOException)
        {
        }

        state.Stream = null;
        state.Hash?.Dispose();
        state.Hash = null;
        if (deletePartial && state.TempPath is not null)
        {
            try
            {
                File.Delete(state.TempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void Notify() => Post(() => Changed?.Invoke());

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

    private async Task TrySendTextAsync(object message, CancellationToken cancellationToken)
    {
        try
        {
            if (!channel.IsOpen)
            {
                return;
            }

            await channel.SendTextAsync(
                JsonSerializer.Serialize(message),
                cancellationToken);
        }
        catch (Exception ex) when (
            ex is System.Net.WebSockets.WebSocketException or
                OperationCanceledException or
                ObjectDisposedException)
        {
        }
    }

    private Task SendTextAsync(object message, CancellationToken cancellationToken) =>
        TrySendTextAsync(message, cancellationToken);

    private static bool TryReadRequestId(JsonElement root, out Guid requestId)
    {
        requestId = Guid.Empty;
        return root.TryGetProperty("requestId", out var requestElement) &&
            requestElement.ValueKind == JsonValueKind.String &&
            Guid.TryParse(requestElement.GetString(), out requestId);
    }

    private static string? GetString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;
    }

    private static long GetInt64(JsonElement root, string name, long fallback = 0)
    {
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt64(out var value)
            ? value
            : fallback;
    }

    private static bool GetBool(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            element.GetBoolean();
    }

    private static string CreateDownloadDirectory()
    {
        string downloads;
        try
        {
            downloads = AppPreferences.Load().DownloadDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "NexaDesk");
        }

        try
        {
            Directory.CreateDirectory(downloads);
            return downloads;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            var fallback = Path.Combine(Path.GetTempPath(), "NexaDesk");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    private static string BuildUniquePath(string directory, string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "file";
        }

        var invalid = Path.GetInvalidFileNameChars();
        safeName = new string(safeName
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray())
            .Trim();
        if (safeName.Length == 0)
        {
            safeName = "file";
        }
        if (safeName.Length > MaximumFileNameLength)
        {
            var extension = Path.GetExtension(safeName);
            var stemLength = Math.Max(1, MaximumFileNameLength - extension.Length);
            safeName = safeName[..stemLength] + extension;
        }

        var candidate = Path.Combine(directory, safeName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var name = Path.GetFileNameWithoutExtension(safeName);
        var extension2 = Path.GetExtension(safeName);
        for (var index = 1; index < 10_000; index++)
        {
            candidate = Path.Combine(directory, $"{name} ({index}){extension2}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{name}-{Guid.NewGuid():N}{extension2}");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        channel.TextReceived -= HandleText;
        channel.BinaryReceived -= HandleBinary;
        channel.Closed -= HandleClosed;
        channel.Faulted -= HandleFaulted;
        lifetime.Cancel();
        lock (sync)
        {
            foreach (var state in states.Values)
            {
                state.Cancellation?.Cancel();
                CleanupIncoming(state, deletePartial: true);
                state.Completion?.TrySetResult(true);
                state.ClipboardBatch = null;
            }

            states.Clear();
            sendQueue.Clear();
            foreach (var request in listRequests.Values)
            {
                request.TrySetResult(new ListPage([], HasMore: false, "Disconnected."));
            }

            listRequests.Clear();
            foreach (var request in mkdirRequests.Values)
            {
                request.TrySetResult("Disconnected.");
            }

            mkdirRequests.Clear();
            offerResponses.Clear();
            ackResponses.Clear();
            clipboardBatches.Clear();
            clipboardFiles.Clear();
        }

        lifetime.Dispose();
    }

    private sealed record ListPage(
        IReadOnlyList<FileEntry> Entries,
        bool HasMore,
        string? Error);

    private sealed class ClipboardBatch
    {
        public ClipboardBatch(Guid batchId, string folder, HashSet<Guid> expectedIds)
        {
            BatchId = batchId;
            Folder = folder;
            ExpectedIds = expectedIds;
        }

        public Guid BatchId { get; }

        public string Folder { get; }

        public HashSet<Guid> ExpectedIds { get; }

        public HashSet<Guid> FinishedFiles { get; } = [];

        public List<string> CompletedPaths { get; } = [];
    }

    private sealed class TransferState
    {
        public TransferState(Guid id, string fileName, bool outgoing, long size)
        {
            Id = id;
            FileName = fileName;
            Outgoing = outgoing;
            Size = size;
        }

        public Guid Id { get; }

        public string FileName { get; set; }

        public bool Outgoing { get; }

        public long Size { get; set; }

        public string SourcePath { get; set; } = string.Empty;

        public string DestinationFolder { get; set; } = string.Empty;

        public string DestinationPath { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public bool IsError { get; set; }

        public bool Active { get; set; }

        public bool Started { get; set; }

        public bool Responded { get; set; }

        public bool Paused { get; set; }

        public bool Finished { get; set; }

        public bool AutoAccept { get; set; }

        public bool IsDownloadRequest { get; set; }

        public Guid ClipboardBatchId { get; set; }

        public ClipboardBatch? ClipboardBatch { get; set; }

        public bool PeerSupportsChunked { get; set; }

        public bool ChunkedTransfer { get; set; }

        public int ChunkSize { get; set; } = ChunkBytes;

        public int ExpectedChunkIndex { get; set; }

        public Dictionary<int, byte[]>? BufferedChunks { get; set; }

        public Dictionary<int, InflightChunk>? Inflight { get; set; }

        public object WindowSync { get; } = new();

        public long Transferred { get; set; }

        public long CreatedAt { get; } = Environment.TickCount64;

        public long LastProgressTick { get; set; }

        public FileStream? Stream { get; set; }

        public IncrementalHash? Hash { get; set; }

        public string? TempPath { get; set; }

        public string? FinalPath { get; set; }

        public CancellationTokenSource? Cancellation { get; set; }

        public TaskCompletionSource<bool>? Completion { get; set; }

        public TaskCompletionSource<bool>? OfferResponse { get; set; }

        public TaskCompletionSource<string?>? AckResponse { get; set; }

        public PauseGate Gate { get; } = new();
    }

    private sealed class InflightChunk
    {
        public InflightChunk(int index, int length, byte[] payload, long nextRetryAt)
        {
            Index = index;
            Length = length;
            Payload = payload;
            NextRetryAt = nextRetryAt;
        }

        public int Index { get; }

        public int Length { get; }

        public byte[] Payload { get; }

        public int Attempts { get; set; } = 1;

        public long NextRetryAt { get; set; }
    }

    private sealed class PauseGate
    {
        private TaskCompletionSource? wait;

        public void Pause() =>
            Interlocked.CompareExchange(
                ref wait,
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                null);

        public void Resume()
        {
            var current = Interlocked.Exchange(ref wait, null);
            current?.TrySetResult();
        }

        public Task WaitAsync(CancellationToken cancellationToken)
        {
            var current = Volatile.Read(ref wait);
            return current is null
                ? Task.CompletedTask
                : current.Task.WaitAsync(cancellationToken);
        }
    }
}
