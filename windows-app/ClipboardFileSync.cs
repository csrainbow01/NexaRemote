using System.Net.WebSockets;
using System.Runtime.InteropServices;

namespace NexaRemote.App;

// Mirrors file lists copied to the Windows clipboard (Ctrl+C in Explorer) to the
// other side of the session and puts received clipboard files back on the local
// clipboard, so Ctrl+V pastes them without opening the File Transfer window.
internal sealed class ClipboardFileSync : IDisposable
{
    private const int PollIntervalMs = 500;
    private static long lastProgrammaticSequence;
    private readonly FileTransferSession session;
    private readonly Action<string>? reportStatus;
    private readonly System.Windows.Forms.Timer timer;
    private uint lastSeenSequence;
    private int disposed;

    public ClipboardFileSync(FileTransferSession session, Action<string>? reportStatus = null)
    {
        this.session = session;
        this.reportStatus = reportStatus;
        lastSeenSequence = GetClipboardSequenceNumber();
        session.ClipboardFilesReceived += HandleClipboardFilesReceived;
        timer = new System.Windows.Forms.Timer
        {
            Interval = PollIntervalMs,
        };
        timer.Tick += (_, _) => PollClipboard();
    }

    public void Start(bool announceCurrent)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        lastSeenSequence = GetClipboardSequenceNumber();
        timer.Start();
        if (announceCurrent)
        {
            var files = ReadClipboardFiles();
            if (files is { Count: > 0 })
            {
                Announce(files);
            }
        }
    }

    private void PollClipboard()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var sequence = GetClipboardSequenceNumber();
        if (sequence == lastSeenSequence)
        {
            return;
        }

        var files = ReadClipboardFiles();
        if (files is null)
        {
            // Another process is holding the clipboard open; try again next tick.
            return;
        }

        lastSeenSequence = sequence;
        if (sequence == (uint)Interlocked.Read(ref lastProgrammaticSequence))
        {
            // This change was made by HandleClipboardFilesReceived on this PC.
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        Announce(files);
    }

    private void Announce(IReadOnlyList<string> files)
    {
        _ = AnnounceAsync(files);
    }

    private async Task AnnounceAsync(IReadOnlyList<string> files)
    {
        try
        {
            await session.SendClipboardFilesAsync(files);
        }
        catch (Exception ex) when (
            ex is WebSocketException or OperationCanceledException or ObjectDisposedException or
                IOException or InvalidOperationException)
        {
            if (Volatile.Read(ref disposed) == 0)
            {
                reportStatus?.Invoke($"Clipboard sync failed: {ex.Message}");
            }
        }
    }

    private void HandleClipboardFilesReceived(IReadOnlyList<string> paths)
    {
        if (Volatile.Read(ref disposed) != 0 || paths.Count == 0)
        {
            return;
        }

        var existing = ReadClipboardFiles();
        if (existing is not null && SamePaths(existing, paths))
        {
            lastSeenSequence = GetClipboardSequenceNumber();
            return;
        }

        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, paths.ToArray());
            // DROPEFFECT_COPY tells Explorer to paste copies instead of moving.
            data.SetData(
                "Preferred DropEffect",
                new MemoryStream(BitConverter.GetBytes(1)));
            Clipboard.SetDataObject(data, copy: true);
            var sequence = GetClipboardSequenceNumber();
            Interlocked.Exchange(ref lastProgrammaticSequence, sequence);
        }
        catch (ExternalException ex)
        {
            reportStatus?.Invoke($"Could not update the clipboard: {ex.Message}");
        }
        catch (ThreadStateException)
        {
        }
    }

    private static bool SamePaths(IReadOnlyList<string> first, IReadOnlyList<string> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        for (var index = 0; index < first.Count; index++)
        {
            if (!string.Equals(first[index], second[index], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    // Returns null while the clipboard is locked by another process so the
    // caller can retry on the next tick instead of mistaking it for "no files".
    private static IReadOnlyList<string>? ReadClipboardFiles()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var list = Clipboard.GetFileDropList();
                if (list is null || list.Count == 0)
                {
                    return Array.Empty<string>();
                }

                var result = new List<string>(list.Count);
                foreach (var entry in list)
                {
                    if (!string.IsNullOrWhiteSpace(entry))
                    {
                        result.Add(entry);
                    }
                }

                return result;
            }
            catch (ExternalException)
            {
                Thread.Sleep(15);
            }
            catch (ThreadStateException)
            {
                return null;
            }
        }

        return null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        session.ClipboardFilesReceived -= HandleClipboardFilesReceived;
        timer.Stop();
        timer.Dispose();
    }
}
