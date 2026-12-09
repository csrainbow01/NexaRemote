using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed record PersistedAccountSession(string Email, string RefreshToken);

internal static class AccountSessionStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NexaRemote.AccountSession.v1");
    private static readonly string SessionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexaRemote",
        "account-session.dat");

    public static PersistedAccountSession? Load()
    {
        try
        {
            if (!File.Exists(SessionPath))
            {
                return null;
            }

            var protectedBytes = File.ReadAllBytes(SessionPath);
            var plainBytes = ProtectedData.Unprotect(
                protectedBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            var session = JsonSerializer.Deserialize<PersistedAccountSession>(plainBytes);
            return session is not null &&
                !string.IsNullOrWhiteSpace(session.Email) &&
                !string.IsNullOrWhiteSpace(session.RefreshToken)
                ? session
                : null;
        }
        catch (Exception ex) when (
            ex is IOException or
            UnauthorizedAccessException or
            CryptographicException or
            JsonException or
            NotSupportedException)
        {
            return null;
        }
    }

    public static void Save(string email, string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var directory = Path.GetDirectoryName(SessionPath)!;
        Directory.CreateDirectory(directory);
        var plainBytes = JsonSerializer.SerializeToUtf8Bytes(
            new PersistedAccountSession(email, refreshToken));
        var protectedBytes = ProtectedData.Protect(
            plainBytes,
            Entropy,
            DataProtectionScope.CurrentUser);
        var temporaryPath = SessionPath + ".tmp";
        File.WriteAllBytes(temporaryPath, protectedBytes);
        File.Move(temporaryPath, SessionPath, overwrite: true);
    }

    public static void Clear()
    {
        try
        {
            File.Delete(SessionPath);
            File.Delete(SessionPath + ".tmp");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
