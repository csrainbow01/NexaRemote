using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace NexaRemote.Server;

public sealed class DeviceProofChallengeStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private const int MaximumOutstandingChallenges = 4096;
    private readonly ConcurrentDictionary<Guid, StoredChallenge> challenges = new();

    public ProofChallenge Create(string userId)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in challenges)
        {
            if (entry.Value.ExpiresAt <= now)
            {
                challenges.TryRemove(entry.Key, out _);
            }
        }

        if (challenges.Count >= MaximumOutstandingChallenges)
        {
            throw new InvalidOperationException("Terlalu banyak tantangan autentikasi perangkat.");
        }

        var id = Guid.NewGuid();
        var value = RandomNumberGenerator.GetBytes(32);
        var stored = new StoredChallenge(userId, value, now.Add(Lifetime));
        if (!challenges.TryAdd(id, stored))
        {
            throw new InvalidOperationException("Tidak dapat membuat tantangan autentikasi perangkat.");
        }

        return new ProofChallenge(id, Convert.ToBase64String(value), stored.ExpiresAt);
    }

    public byte[]? Consume(Guid id, string userId)
    {
        if (!challenges.TryRemove(id, out var stored) ||
            stored.ExpiresAt <= DateTimeOffset.UtcNow ||
            !string.Equals(stored.UserId, userId, StringComparison.Ordinal))
        {
            return null;
        }

        return stored.Value;
    }

    private sealed record StoredChallenge(string UserId, byte[] Value, DateTimeOffset ExpiresAt);
}

public sealed record ProofChallenge(Guid Id, string Value, DateTimeOffset ExpiresAt);

internal static class DeviceProof
{
    public static bool Verify(
        byte[] publicKey,
        byte[] challenge,
        string purpose,
        string resource,
        byte[] signature)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
            var curve = ecdsa.ExportParameters(false).Curve.Oid.Value;
            return bytesRead == publicKey.Length &&
                ecdsa.KeySize == 256 &&
                curve == "1.2.840.10045.3.1.7" &&
                ecdsa.VerifyData(
                    CreatePayload(challenge, purpose, resource),
                    signature,
                    HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] CreatePayload(byte[] challenge, string purpose, string resource)
    {
        var payload = $"{purpose}\n{Convert.ToBase64String(challenge)}\n{resource}";
        return Encoding.UTF8.GetBytes(payload);
    }
}
