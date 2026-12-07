using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace NexaRemote.Server;

internal static class VerificationCode
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const int CodeLength = 8;
    private const int Iterations = 120_000;
    private static readonly string[] RefreshPolicies =
    [
        "AfterEverySessionEnds",
        "EveryHour",
        "Every12Hours",
        "Every24Hours",
        "Off",
    ];

    public static bool IsRefreshPolicy(string value) =>
        RefreshPolicies.Contains(value, StringComparer.Ordinal);

    public static async Task<long> CreateSupportIdAsync(
        RemoteDbContext database,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var supportId = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
            if (!await database.Devices.AnyAsync(device => device.SupportId == supportId, cancellationToken))
            {
                return supportId;
            }
        }

        throw new InvalidOperationException("Tidak dapat membuat ID dukungan perangkat yang unik.");
    }

    public static (string Code, byte[] Salt, byte[] Hash, long? ExpiresAtUnixMs) Create(
        string refreshPolicy,
        long nowUnixMs)
    {
        if (!IsRefreshPolicy(refreshPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(refreshPolicy));
        }

        var code = string.Concat(Enumerable.Range(0, CodeLength)
            .Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]));
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = DeriveHash(code, salt);
        var lifetime = refreshPolicy switch
        {
            "EveryHour" => TimeSpan.FromHours(1),
            "Every12Hours" => TimeSpan.FromHours(12),
            "Every24Hours" => TimeSpan.FromHours(24),
            _ => (TimeSpan?)null,
        };
        long? expiresAtUnixMs = lifetime is null
            ? null
            : nowUnixMs + (long)lifetime.Value.TotalMilliseconds;
        return (code, salt, hash, expiresAtUnixMs);
    }

    public static bool Verify(RemoteDevice device, string code, long nowUnixMs)
    {
        var normalizedCode = code.Trim().ToUpperInvariant();
        if (normalizedCode.Length != CodeLength ||
            normalizedCode.Any(character => Alphabet.IndexOf(character) < 0) ||
            device.VerificationCodeSalt is null ||
            device.VerificationCodeHash is null ||
            device.CodeExpiresAtUnixMs is long expiry && expiry <= nowUnixMs)
        {
            return false;
        }

        var candidate = DeriveHash(normalizedCode, device.VerificationCodeSalt);
        return CryptographicOperations.FixedTimeEquals(candidate, device.VerificationCodeHash);
    }

    private static byte[] DeriveHash(string code, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(code),
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            outputLength: 32);
}
