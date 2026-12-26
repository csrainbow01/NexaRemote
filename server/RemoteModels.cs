using System.Text.Json.Serialization;

namespace NexaRemote.Server;

public sealed class RemoteDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string UserId { get; set; }

    public required string Name { get; set; }

    public required string Fingerprint { get; set; }

    public required byte[] PublicKey { get; set; }

    public long SupportId { get; set; }

    public bool SupportEnabled { get; set; }

    public string CodeRefreshPolicy { get; set; } = "AfterEverySessionEnds";

    public byte[]? VerificationCodeSalt { get; set; }

    public byte[]? VerificationCodeHash { get; set; }

    public long? CodeExpiresAtUnixMs { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
}

public enum SessionStatus
{
    Pending,
    Approved,
    Rejected,
    Ended,
}

public sealed class RemoteSession
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid HostDeviceId { get; set; }

    public RemoteDevice HostDevice { get; set; } = null!;

    public Guid ControllerDeviceId { get; set; }

    public RemoteDevice ControllerDevice { get; set; } = null!;

    public SessionStatus Status { get; set; }

    public long RequestedAtUnixMs { get; set; }

    public long ExpiresAtUnixMs { get; set; }

    public long? DecidedAtUnixMs { get; set; }

    public bool TrustedAutoApproved { get; set; }

    public bool ControllerRequestedFullAccess { get; set; }

    public bool AutoControl { get; set; }

    public bool TransferOnly { get; set; }
}

public sealed class TrustedControllerGrant
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid HostDeviceId { get; set; }

    public Guid ControllerDeviceId { get; set; }

    public long GrantedAtUnixMs { get; set; }
}

public sealed record RegisterDeviceRequest(
    string? Name,
    string? Fingerprint,
    string? PublicKey,
    Guid ChallengeId,
    string Signature);

public sealed record DeviceResponse(
    Guid Id,
    string Name,
    string Fingerprint,
    long SupportId,
    DateTimeOffset LastSeenAt);

public sealed record SupportSettingsResponse(
    Guid DeviceId,
    long SupportId,
    bool Enabled,
    string RefreshPolicy,
    long? CodeExpiresAtUnixMs,
    bool HasVerificationCode,
    string? VerificationCode = null);

public sealed record UpdateSupportSettingsRequest(
    bool Enabled,
    string RefreshPolicy,
    Guid ChallengeId,
    string Signature);

public sealed record RefreshVerificationCodeRequest(
    Guid ChallengeId,
    string Signature);

public sealed record VerificationCodeResponse(
    string VerificationCode,
    long? CodeExpiresAtUnixMs,
    string RefreshPolicy);

public sealed record CreateSupportSessionRequest(
    long HostSupportId,
    string ControllerFingerprint,
    string VerificationCode,
    Guid ChallengeId,
    string Signature);

public sealed record EndSessionRequest(
    string Role,
    Guid ChallengeId,
    string Signature);

public sealed record ActiveSessionResponse(
    Guid Id,
    string ControllerName,
    long RequestedAtUnixMs,
    bool FullAccess = false,
    bool TransferOnly = false);

public sealed record CreateSessionRequest(
    Guid HostDeviceId,
    string ControllerFingerprint,
    Guid ChallengeId,
    string Signature,
    bool FullAccess = false,
    bool SelfSession = false,
    bool TransferOnly = false);

public sealed record DecideSessionRequest(
    bool Approved,
    Guid ChallengeId,
    string Signature,
    bool TrustController = false);

public sealed record TrustSessionRequest(
    Guid ChallengeId,
    string Signature);

public sealed record RevokeTrustedControllerRequest(
    string ControllerFingerprint,
    Guid ChallengeId,
    string Signature);

public sealed record SessionResponse(
    Guid Id,
    string Status,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    bool TransferOnly = false);

public sealed record PendingSessionResponse(
    Guid Id,
    string ControllerName,
    string ControllerFingerprint,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    bool FullAccessRequested = false);

public sealed record TrustedControllerResponse(
    string ControllerName,
    string ControllerFingerprint,
    long GrantedAtUnixMs);

public sealed record DirectEndpointCandidateRequest(string Host, int Port);

public sealed record RegisterDirectEndpointRequest(
    IReadOnlyList<DirectEndpointCandidateRequest>? Candidates,
    string? CertificateFingerprint,
    string? Key,
    Guid ChallengeId,
    string? Signature);

public sealed record DirectEndpointRegistration(
    IReadOnlyList<DirectEndpointCandidateRequest> Candidates,
    string CertificateFingerprint,
    string Key);

public sealed record DirectEndpointStatusResponse(bool Available);

public sealed record GoogleOAuthConfigResponse(bool Enabled, string? ClientId);

public sealed record GoogleOAuthCodeExchangeRequest(
    string? Code,
    string? CodeVerifier,
    string? RedirectUri);

public sealed record GoogleOAuthCodeExchangeResponse(string IdToken);

public sealed record GoogleOAuthTokenResponse(
    [property: JsonPropertyName("id_token")]
    string? IdToken,
    [property: JsonPropertyName("error")]
    string? Error,
    [property: JsonPropertyName("error_description")]
    string? ErrorDescription);

public sealed record GoogleLoginResponse(
    string TokenType,
    string AccessToken,
    int ExpiresIn,
    string Email,
    string RefreshToken);

public sealed record GitHubOAuthConfigResponse(bool Enabled, string? ClientId);

public sealed record GitHubOAuthCodeExchangeRequest(
    string? Code,
    string? CodeVerifier,
    string? RedirectUri);

public sealed record GitHubOAuthTokenResponse(
    [property: JsonPropertyName("access_token")]
    string? AccessToken,
    [property: JsonPropertyName("token_type")]
    string? TokenType,
    [property: JsonPropertyName("scope")]
    string? Scope,
    [property: JsonPropertyName("error")]
    string? Error,
    [property: JsonPropertyName("error_description")]
    string? ErrorDescription);

public sealed record GitHubUserResponse(
    [property: JsonPropertyName("id")]
    long Id,
    [property: JsonPropertyName("login")]
    string? Login,
    [property: JsonPropertyName("email")]
    string? Email);

public sealed record GitHubEmailResponse(
    [property: JsonPropertyName("email")]
    string? Email,
    [property: JsonPropertyName("primary")]
    bool Primary,
    [property: JsonPropertyName("verified")]
    bool Verified);

public sealed record GitHubLoginResponse(
    string TokenType,
    string AccessToken,
    int ExpiresIn,
    string Email,
    string RefreshToken);

public sealed record EmailCodeRequest(string? Email);

public sealed record EmailCodeVerifyRequest(string? Email, string? Code);

public sealed record EmailCodeSentResponse(string Message, string? DevelopmentCode = null);

public sealed record EmailLoginResponse(
    string TokenType,
    string AccessToken,
    int ExpiresIn,
    string Email,
    string RefreshToken);
