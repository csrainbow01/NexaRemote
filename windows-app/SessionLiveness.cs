using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

/// <summary>
/// Server-side liveness helpers for direct sessions. Direct screen/data sockets
/// bypass the relay server, so ending a session through the dashboard (or the
/// other device) cannot close them on its own. These helpers poll the approved
/// session state and cancel local work when the server reports it ended, and
/// cancel immediately when the peer closes the screen socket.
/// </summary>
internal static class SessionLiveness
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1500);
    private const string ApprovedStatus = "Approved";

    public static async Task WatchAsync(
        RemoteApiClient api,
        Guid sessionId,
        Action onEnded,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                var session = await api.GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(session.Status, ApprovedStatus, StringComparison.Ordinal))
                {
                    onEnded();
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (
                ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                    System.Text.Json.JsonException)
            {
                // Temporary server/network failures do not end an active direct
                // session; the next tick retries.
            }
        }
    }

    public static void CancelWhenCompleted(Task task, CancellationTokenSource cancellation)
    {
        _ = task.ContinueWith(
            static (_, state) =>
            {
                try
                {
                    ((CancellationTokenSource)state!).Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            },
            cancellation,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
