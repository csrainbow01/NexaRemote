using System.Collections.Concurrent;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace NexaRemote.Server;

public sealed class EmailLoginCodes
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ResendDelay = TimeSpan.FromSeconds(30);
    private const int MaxAttempts = 5;

    private readonly ConcurrentDictionary<string, CodeEntry> entries =
        new(StringComparer.OrdinalIgnoreCase);

    public static string? NormalizeEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 254 ||
            !MailAddress.TryCreate(trimmed, out var address) ||
            !string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed.ToLowerInvariant();
    }

    public EmailCodeIssue Issue(string email)
    {
        var now = DateTimeOffset.UtcNow;
        var entry = entries.GetOrAdd(email, _ => new CodeEntry());
        lock (entry)
        {
            if (entry.CodeHash is not null && entry.ExpiresAt > now)
            {
                var retryAfter = entry.IssuedAt + ResendDelay - now;
                if (retryAfter > TimeSpan.Zero)
                {
                    return new EmailCodeIssue(null, retryAfter);
                }
            }

            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            entry.CodeHash = Hash(code);
            entry.IssuedAt = now;
            entry.ExpiresAt = now + CodeLifetime;
            entry.Attempts = 0;
            return new EmailCodeIssue(code, null);
        }
    }

    public bool Verify(string email, string code)
    {
        if (!entries.TryGetValue(email, out var entry))
        {
            return false;
        }

        lock (entry)
        {
            var now = DateTimeOffset.UtcNow;
            if (entry.CodeHash is null ||
                entry.ExpiresAt <= now ||
                entry.Attempts >= MaxAttempts)
            {
                entries.TryRemove(email, out _);
                return false;
            }

            entry.Attempts++;
            if (!CryptographicOperations.FixedTimeEquals(entry.CodeHash, Hash(code)))
            {
                if (entry.Attempts >= MaxAttempts)
                {
                    entries.TryRemove(email, out _);
                }

                return false;
            }

            entries.TryRemove(email, out _);
            return true;
        }
    }

    private static byte[] Hash(string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(code));

    private sealed class CodeEntry
    {
        public byte[]? CodeHash { get; set; }

        public DateTimeOffset IssuedAt { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public int Attempts { get; set; }
    }
}

public sealed record EmailCodeIssue(string? Code, TimeSpan? RetryAfter);
