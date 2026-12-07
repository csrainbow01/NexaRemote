namespace NexaRemote.Server;

internal static class SessionLifecycle
{
    public static async Task EndApprovedAsync(
        RemoteDbContext database,
        RemoteSession session,
        ScreenRelay screenRelay,
        CancellationToken cancellationToken)
    {
        if (!MarkEnded(session))
        {
            return;
        }

        await database.SaveChangesAsync(cancellationToken);
        screenRelay.End(session.Id);
    }

    public static bool MarkEnded(RemoteSession session)
    {
        if (session.Status != SessionStatus.Approved)
        {
            return false;
        }

        session.Status = SessionStatus.Ended;
        session.DecidedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (session.HostDevice.CodeRefreshPolicy == "AfterEverySessionEnds")
        {
            session.HostDevice.VerificationCodeSalt = null;
            session.HostDevice.VerificationCodeHash = null;
            session.HostDevice.CodeExpiresAtUnixMs = null;
        }

        return true;
    }
}
