namespace NexaRemote.App;

internal enum RemotePowerAction
{
    Restart,
    ShutDown,
}

internal sealed record RemotePowerResult(bool Ok, string Message)
{
    public static RemotePowerResult Failure(string message) => new(false, message);
}

internal static class RemotePowerProtocol
{
    // Keeps even a worst-case JSON-escaped power-result payload under the relay's
    // 2048-byte limit and the 400-character message limit.
    public const int MaximumMessageLength = 300;
    public const string RestartWire = "restart";
    public const string ShutDownWire = "shutdown";

    public static string ToWire(RemotePowerAction action) =>
        action == RemotePowerAction.Restart ? RestartWire : ShutDownWire;

    public static bool TryParseAction(string? value, out RemotePowerAction action)
    {
        switch (value)
        {
            case RestartWire:
                action = RemotePowerAction.Restart;
                return true;
            case ShutDownWire:
                action = RemotePowerAction.ShutDown;
                return true;
            default:
                action = default;
                return false;
        }
    }

    public static string LimitMessage(string message, bool ok = false)
    {
        var trimmed = (message ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return ok
                ? "The power action was accepted by the Host."
                : "The power action could not be completed.";
        }
        if (trimmed.Length <= MaximumMessageLength)
        {
            return trimmed;
        }

        var cut = MaximumMessageLength - 3;
        if (char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }
        return $"{trimmed[..cut]}...";
    }
}
