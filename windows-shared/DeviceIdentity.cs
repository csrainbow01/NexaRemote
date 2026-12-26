using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace NexaRemote.Windows.Shared;

public enum DeviceKeyRole
{
    Host,
    Controller,
}

[SupportedOSPlatform("windows")]
public sealed record DeviceIdentity(string Fingerprint, string PublicKey)
{
    // Each PC has exactly one device identity that acts as both host and controller.
    // The legacy Host key name is reused so upgrades keep the existing registration
    // instead of enrolling a second device.
    private const string UnifiedKeyName = "NexaRemote.Windows.Host.DeviceIdentity";

    public static DeviceIdentity LoadOrCreate(DeviceKeyRole role)
    {
        _ = role;
        const string keyName = UnifiedKeyName;
        using var key = CngKey.Exists(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            ? CngKey.Open(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            : CngKey.Create(
                CngAlgorithm.ECDsaP256,
                keyName,
                new CngKeyCreationParameters
                {
                    KeyUsage = CngKeyUsages.Signing,
                    ExportPolicy = CngExportPolicies.None,
                    Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                });
        using var signer = new ECDsaCng(key);
        var exportedPublicKey = signer.ExportSubjectPublicKeyInfo();
        var digest = SHA256.HashData(exportedPublicKey);
        var fingerprint = digest.Chunk(2).Select(bytes => Convert.ToHexString(bytes));
        return new DeviceIdentity(
            string.Join(':', fingerprint),
            Convert.ToBase64String(exportedPublicKey));
    }

    public static byte[] SignProof(
        DeviceKeyRole role,
        string purpose,
        string resource,
        byte[] challenge)
    {
        _ = role;
        const string keyName = UnifiedKeyName;
        var payload = CreateProofPayload(challenge, purpose, resource);
        using var key = CngKey.Open(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var signer = new ECDsaCng(key);
        return signer.SignData(payload, HashAlgorithmName.SHA256);
    }

    public static byte[] CreateProofPayload(byte[] challenge, string purpose, string resource)
    {
        var payload = $"{purpose}\n{Convert.ToBase64String(challenge)}\n{resource}";
        return Encoding.UTF8.GetBytes(payload);
    }
}
