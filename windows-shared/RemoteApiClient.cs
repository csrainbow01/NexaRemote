using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;

namespace NexaRemote.Windows.Shared;

public sealed class RemoteApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Uri baseAddress;
    private readonly HttpClient httpClient;
    private readonly bool guestMode;
    private string? accessToken;
    private string? refreshToken;
    private DateTimeOffset accessTokenExpiresAt;

    public RemoteApiClient(bool guestMode = false)
    {
        this.guestMode = guestMode;
        var configuredUrl = Environment.GetEnvironmentVariable("NEXA_REMOTE_SERVER_URL");
        baseAddress = new Uri(
            string.IsNullOrWhiteSpace(configuredUrl)
                ? "https://nexa-remote.cslink.web.id/"
                : configuredUrl,
            UriKind.Absolute);
        if (baseAddress.Scheme != Uri.UriSchemeHttps &&
            !(baseAddress.IsLoopback && baseAddress.Scheme == Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException("URL server harus menggunakan HTTPS.");
        }

        httpClient = new HttpClient(RemoteNetworking.CreateHttpHandler())
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(15),
        };
    }

    public bool IsAuthenticated => accessToken is not null;
    public bool CanUseSupport => guestMode || IsAuthenticated;
    public string? RefreshToken => refreshToken;
    public DateTimeOffset AccessTokenExpiresAt => accessTokenExpiresAt;

    public async Task<GoogleOAuthConfig> GetGoogleOAuthConfigAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync("auth/google/config", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GoogleOAuthConfig>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan konfigurasi Google.");
    }

    public async Task<string> ExchangeGoogleCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "auth/google/exchange",
            new GoogleOAuthCodeExchangeRequest(code, codeVerifier, redirectUri),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<GoogleOAuthCodeExchangeResponse>(
            JsonOptions,
            cancellationToken);
        return string.IsNullOrWhiteSpace(result?.IdToken)
            ? throw new RemoteApiException("Server tidak mengembalikan ID token Google.")
            : result.IdToken;
    }

    public async Task<GitHubOAuthConfig> GetGitHubOAuthConfigAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync("auth/github/config", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GitHubOAuthConfig>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan konfigurasi GitHub.");
    }

    public async Task<string> ExchangeGitHubCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "auth/github/exchange",
            new GitHubOAuthCodeExchangeRequest(code, codeVerifier, redirectUri),
            JsonOptions,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new RemoteApiException(
                "Akun GitHub ini belum terdaftar dan pendaftaran akun baru sudah ditutup. Gunakan akun GitHub yang sudah terhubung.",
                response.StatusCode);
        }

        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<GitHubLoginResponse>(
            JsonOptions,
            cancellationToken);
        if (result is null || string.IsNullOrWhiteSpace(result.AccessToken))
        {
            throw new RemoteApiException("Server tidak mengembalikan token login GitHub.");
        }

        ApplyToken(result);
        return result.Email;
    }

    public async Task LoginAsync(string email, string password, bool createAccount, CancellationToken cancellationToken = default)
    {
        if (createAccount)
        {
            using var registration = await httpClient.PostAsJsonAsync(
                "auth/register",
                new LoginRequest(email, password),
                JsonOptions,
                cancellationToken);
            if (registration.StatusCode == HttpStatusCode.NotFound)
            {
                throw new RemoteApiException(
                    "Pendaftaran akun baru sudah ditutup. Gunakan \"Masuk dengan Email\" dengan akun yang sudah ada, atau masuk dengan Google.",
                    registration.StatusCode);
            }

            await EnsureSuccessAsync(registration, cancellationToken);
        }

        using var response = await httpClient.PostAsJsonAsync(
            "auth/login?useCookies=false",
            new LoginRequest(email, password),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOptions, cancellationToken);
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            throw new RemoteApiException("Server tidak mengembalikan token login.");
        }

        ApplyToken(token);
    }

    public async Task RefreshSessionAsync(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "auth/refresh",
            new RefreshRequest(refreshToken),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOptions, cancellationToken);
        if (token is null ||
            string.IsNullOrWhiteSpace(token.AccessToken) ||
            string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            throw new RemoteApiException("Server tidak mengembalikan token sesi yang diperbarui.");
        }

        ApplyToken(token);
    }

    public async Task<string> LoginWithGoogleAsync(
        string idToken,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "auth/google");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new RemoteApiException(
                "Akun Google ini belum terdaftar dan pendaftaran akun baru sudah ditutup. Gunakan akun Google yang sudah terhubung.",
                response.StatusCode);
        }

        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<GoogleLoginResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status login Google.");
        if (string.IsNullOrWhiteSpace(result.AccessToken))
        {
            throw new RemoteApiException("Server tidak mengembalikan token login Google.");
        }

        ApplyToken(result);
        return result.Email;
    }

    public async Task<EmailCodeSendResult> SendEmailLoginCodeAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "auth/email/send-code",
            new EmailCodeRequest(email),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<EmailCodeSendResult>(
                JsonOptions,
                cancellationToken)
            ?? new EmailCodeSendResult(
                "Jika email terdaftar, kode verifikasi telah dikirim.",
                null);
    }

    public async Task<string> LoginWithEmailCodeAsync(
        string email,
        string code,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "auth/email/verify-code",
            new EmailCodeVerifyRequest(email, code),
            JsonOptions,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new RemoteApiException(
                "Kode verifikasi salah atau sudah kedaluwarsa.",
                response.StatusCode);
        }

        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<EmailLoginResponse>(
                JsonOptions,
                cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status login email.");
        if (string.IsNullOrWhiteSpace(result.AccessToken))
        {
            throw new RemoteApiException("Server tidak mengembalikan token login email.");
        }

        ApplyToken(result);
        return result.Email;
    }

    public async Task<DeviceResponse> RegisterDeviceAsync(
        string name,
        DeviceKeyRole role,
        DeviceIdentity identity,
        CancellationToken cancellationToken = default)
    {
        var challenge = await GetChallengeAsync(cancellationToken);
        var signature = DeviceIdentity.SignProof(
            role,
            "device-enroll",
            identity.Fingerprint.Replace(":", "", StringComparison.Ordinal),
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath("api/devices"),
            new RegisterDeviceRequest(
                name,
                identity.Fingerprint,
                identity.PublicKey,
                challenge.Id,
                Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<DeviceResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan identitas perangkat.");
    }

    public async Task<SupportSettingsResponse> GetSupportSettingsAsync(
        DeviceResponse device,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(device.Fingerprint);
        using var response = await httpClient.GetAsync(
            ApiPath($"api/devices/{device.Id:D}/support?fingerprint={fingerprint}"),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SupportSettingsResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan pengaturan Remote Support.");
    }

    public async Task<SupportSettingsResponse> SetSupportSettingsAsync(
        DeviceResponse device,
        DeviceIdentity identity,
        bool enabled,
        string refreshPolicy,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var enabledText = enabled.ToString().ToLowerInvariant();
        var resource = $"{device.Id:N}|{enabledText}|{refreshPolicy}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Host,
            "support-settings",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath($"api/devices/{device.Id:D}/support?fingerprint={Uri.EscapeDataString(fingerprint)}"),
            new UpdateSupportSettingsRequest(
                enabled,
                refreshPolicy,
                challenge.Id,
                Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SupportSettingsResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan pengaturan Remote Support.");
    }

    public async Task<VerificationCodeResponse> RefreshVerificationCodeAsync(
        DeviceResponse device,
        DeviceIdentity identity,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Host,
            "support-code-refresh",
            $"{device.Id:N}",
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath($"api/devices/{device.Id:D}/verification-code/refresh?fingerprint={Uri.EscapeDataString(fingerprint)}"),
            new RefreshVerificationCodeRequest(challenge.Id, Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<VerificationCodeResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan kode verifikasi baru.");
    }

    public async Task<IReadOnlyList<DeviceResponse>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync("api/devices", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<DeviceResponse>>(JsonOptions, cancellationToken)
            ?? [];
    }

    public async Task<IReadOnlyList<DeviceResponse>> GetDevicesAsync(
        DeviceIdentity identity,
        CancellationToken cancellationToken = default)
    {
        var currentFingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        using var response = await httpClient.GetAsync(
            ApiPath($"api/devices?fingerprint={Uri.EscapeDataString(currentFingerprint)}"),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var devices = await response.Content.ReadFromJsonAsync<List<DeviceResponse>>(JsonOptions, cancellationToken)
            ?? [];
        return devices
            .Where(device => !string.Equals(
                device.Fingerprint,
                currentFingerprint,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public async Task<SessionResponse> RequestSessionAsync(
        Guid hostDeviceId,
        DeviceIdentity identity,
        bool requestFullAccess = false,
        CancellationToken cancellationToken = default,
        bool selfSession = false,
        bool transferOnly = false)
    {
        if (requestFullAccess && transferOnly)
        {
            throw new RemoteApiException("Sesi transfer file tidak dapat meminta kontrol penuh.");
        }
        var controllerFingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = requestFullAccess
            ? $"{hostDeviceId:N}|{controllerFingerprint}|full:1"
            : transferOnly
                ? $"{hostDeviceId:N}|{controllerFingerprint}|transfer:1"
                : $"{hostDeviceId:N}|{controllerFingerprint}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Controller,
            "session-request",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            "api/sessions",
            new CreateSessionRequest(
                hostDeviceId,
                controllerFingerprint,
                challenge.Id,
                Convert.ToBase64String(signature),
                requestFullAccess,
                selfSession,
                transferOnly),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status permintaan sesi.");
    }

    public async Task<SessionResponse> RequestSupportSessionAsync(
        long hostSupportId,
        string verificationCode,
        DeviceIdentity identity,
        CancellationToken cancellationToken = default)
    {
        var controllerFingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var normalizedCode = verificationCode.Trim().ToUpperInvariant();
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{hostSupportId}|{controllerFingerprint}|{normalizedCode}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Controller,
            "support-session-request",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath("api/sessions/support"),
            new CreateSupportSessionRequest(
                hostSupportId,
                controllerFingerprint,
                normalizedCode,
                challenge.Id,
                Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status sesi dukungan.");
    }

    public async Task<IReadOnlyList<ActiveSessionResponse>> GetActiveSessionsAsync(
        string hostFingerprint,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(hostFingerprint.Replace(":", "", StringComparison.Ordinal));
        using var response = await httpClient.GetAsync(
            ApiPath($"api/sessions/active?fingerprint={fingerprint}"),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ActiveSessionResponse>>(JsonOptions, cancellationToken)
            ?? [];
    }

    public async Task<SessionResponse> EndSessionAsync(
        Guid sessionId,
        string deviceFingerprint,
        DeviceIdentity identity,
        DeviceKeyRole role,
        CancellationToken cancellationToken = default)
    {
        var roleName = role switch
        {
            DeviceKeyRole.Host => "host",
            DeviceKeyRole.Controller => "controller",
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
        var fingerprint = deviceFingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{sessionId:N}|{roleName}|{fingerprint.ToUpperInvariant()}";
        var signature = DeviceIdentity.SignProof(
            role,
            "session-end",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath($"api/sessions/{sessionId:D}/end?fingerprint={Uri.EscapeDataString(fingerprint)}"),
            new EndSessionRequest(roleName, challenge.Id, Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status sesi setelah dihentikan.");
    }

    public async Task<IReadOnlyList<PendingSessionResponse>> GetPendingSessionsAsync(
        string hostFingerprint,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(hostFingerprint.Replace(":", "", StringComparison.Ordinal));
        using var response = await httpClient.GetAsync($"api/sessions/pending?fingerprint={fingerprint}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<PendingSessionResponse>>(JsonOptions, cancellationToken)
            ?? [];
    }

    public async Task<IReadOnlyList<ActiveSessionResponse>> GetTrustedActiveSessionsAsync(
        string hostFingerprint,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(hostFingerprint.Replace(":", "", StringComparison.Ordinal));
        using var response = await httpClient.GetAsync(
            $"api/sessions/trusted-active?fingerprint={fingerprint}",
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Older servers do not expose trusted-active sessions. Treat the feature as empty
            // instead of surfacing a 404 on every two-second poll.
            return [];
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ActiveSessionResponse>>(JsonOptions, cancellationToken)
            ?? [];
    }

    public async Task<IReadOnlyList<TrustedControllerResponse>> GetTrustedControllersAsync(
        string hostFingerprint,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(hostFingerprint.Replace(":", "", StringComparison.Ordinal));
        using var response = await httpClient.GetAsync(
            $"api/trusted-controllers?fingerprint={fingerprint}",
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<TrustedControllerResponse>>(JsonOptions, cancellationToken)
            ?? [];
    }

    public async Task RevokeTrustedControllerAsync(
        string hostFingerprint,
        DeviceIdentity hostIdentity,
        string controllerFingerprint,
        CancellationToken cancellationToken = default)
    {
        var normalizedHostFingerprint = hostFingerprint.Replace(":", "", StringComparison.Ordinal);
        var normalizedControllerFingerprint = controllerFingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{normalizedHostFingerprint}|{normalizedControllerFingerprint}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Host,
            "trusted-controller-revoke",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            $"api/trusted-controllers/revoke?fingerprint={Uri.EscapeDataString(normalizedHostFingerprint)}",
            new RevokeTrustedControllerRequest(
                normalizedControllerFingerprint,
                challenge.Id,
                Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<SessionResponse> DecideSessionAsync(
        Guid sessionId,
        string hostFingerprint,
        DeviceKeyRole role,
        bool approved,
        bool trustController = false,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = Uri.EscapeDataString(hostFingerprint.Replace(":", "", StringComparison.Ordinal));
        var normalizedFingerprint = hostFingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var decision = approved ? "approve" : "reject";
        var resource = trustController
            ? $"{sessionId:N}|{decision}|{normalizedFingerprint}|trust:1"
            : $"{sessionId:N}|{decision}|{normalizedFingerprint}";
        var signature = DeviceIdentity.SignProof(
            role,
            "session-decision",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            $"api/sessions/{sessionId}/decision?fingerprint={fingerprint}",
            new DecideSessionRequest(approved, challenge.Id, Convert.ToBase64String(signature), trustController),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan keputusan sesi.");
    }

    public async Task<TrustedControllerResponse> TrustControllerAsync(
        Guid sessionId,
        string hostFingerprint,
        DeviceIdentity hostIdentity,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = hostFingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{sessionId:N}|trust|{fingerprint}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Host,
            "session-trust",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            $"api/sessions/{sessionId:D}/trust?fingerprint={Uri.EscapeDataString(fingerprint)}",
            new TrustSessionRequest(challenge.Id, Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TrustedControllerResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan Controller terpercaya.");
    }

    public async Task<SessionResponse> GetSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(
            ApiPath($"api/sessions/{sessionId}"),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan status sesi.");
    }

    public Task<ClientWebSocket> ConnectScreenAsync(
        Guid sessionId,
        DeviceIdentity identity,
        DeviceKeyRole role,
        CancellationToken cancellationToken = default) =>
        ConnectSessionSocketAsync(
            sessionId,
            identity,
            role,
            "screen-connect",
            "screen",
            "tampilan layar",
            cancellationToken);

    public Task<ClientWebSocket> ConnectDataAsync(
        Guid sessionId,
        DeviceIdentity identity,
        DeviceKeyRole role,
        CancellationToken cancellationToken = default) =>
        ConnectSessionSocketAsync(
            sessionId,
            identity,
            role,
            "data-connect",
            "data",
            "kanal data",
            cancellationToken);

    public async Task RegisterDirectEndpointAsync(
        Guid sessionId,
        DeviceIdentity hostIdentity,
        DirectEndpointInfo endpoint,
        CancellationToken cancellationToken = default)
    {
        var fingerprint = hostIdentity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{sessionId:N}|host|{fingerprint}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Host,
            "direct-register",
            resource,
            Convert.FromBase64String(challenge.Value));
        using var response = await httpClient.PostAsJsonAsync(
            ApiPath($"api/sessions/{sessionId:D}/direct-endpoint?fingerprint={Uri.EscapeDataString(fingerprint)}"),
            new RegisterDirectEndpointRequest(
                endpoint.Candidates
                    .Select(candidate => new DirectEndpointCandidate(candidate.Host, candidate.Port))
                    .ToArray(),
                endpoint.CertificateFingerprint,
                endpoint.Key,
                challenge.Id,
                Convert.ToBase64String(signature)),
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<bool> GetDirectEndpointStatusAsync(
        Guid sessionId,
        DeviceIdentity controllerIdentity,
        CancellationToken cancellationToken = default)
    {
        if (!guestMode && string.IsNullOrWhiteSpace(accessToken))
        {
            return false;
        }

        var fingerprint = controllerIdentity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        using var response = await httpClient.GetAsync(
            ApiPath($"api/sessions/{sessionId:D}/direct-endpoint/status?fingerprint={Uri.EscapeDataString(fingerprint)}"),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        var status = await response.Content
            .ReadFromJsonAsync<DirectEndpointStatusResponse>(JsonOptions, cancellationToken);
        return status?.Available == true;
    }

    public async Task<DirectEndpointInfo?> GetDirectEndpointAsync(
        Guid sessionId,
        DeviceIdentity controllerIdentity,
        CancellationToken cancellationToken = default)
    {
        if (!guestMode && string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        var fingerprint = controllerIdentity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{sessionId:N}|controller|{fingerprint}";
        var signature = DeviceIdentity.SignProof(
            DeviceKeyRole.Controller,
            "direct-lookup",
            resource,
            Convert.FromBase64String(challenge.Value));
        var path = ApiPath($"api/sessions/{sessionId:D}/direct-endpoint") +
            $"?role=controller&fingerprint={Uri.EscapeDataString(fingerprint)}" +
            $"&challengeId={challenge.Id:D}&signature={Uri.EscapeDataString(Convert.ToBase64String(signature))}";
        using var response = await httpClient.GetAsync(path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<DirectEndpointInfo>(JsonOptions, cancellationToken);
    }

    private async Task<ClientWebSocket> ConnectSessionSocketAsync(
        Guid sessionId,
        DeviceIdentity identity,
        DeviceKeyRole role,
        string purpose,
        string endpoint,
        string description,
        CancellationToken cancellationToken)
    {
        if (!guestMode && string.IsNullOrWhiteSpace(accessToken))
        {
            throw new RemoteApiException($"Login diperlukan sebelum membuka {description}.");
        }

        var roleName = role switch
        {
            DeviceKeyRole.Host => "host",
            DeviceKeyRole.Controller => "controller",
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
        var fingerprint = identity.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var challenge = await GetChallengeAsync(cancellationToken);
        var resource = $"{sessionId:N}|{roleName}|{fingerprint}";
        var signature = DeviceIdentity.SignProof(
            role,
            purpose,
            resource,
            Convert.FromBase64String(challenge.Value));
        var path = ApiPath($"api/sessions/{sessionId:D}/{endpoint}") +
            $"?role={roleName}&fingerprint={Uri.EscapeDataString(fingerprint)}" +
            $"&challengeId={challenge.Id:D}&signature={Uri.EscapeDataString(Convert.ToBase64String(signature))}";
        var uri = new UriBuilder(new Uri(baseAddress, path))
        {
            Scheme = baseAddress.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
        }.Uri;

        var socket = new ClientWebSocket();
        RemoteNetworking.Configure(socket.Options);
        if (!guestMode && !string.IsNullOrWhiteSpace(accessToken))
        {
            socket.Options.SetRequestHeader("Authorization", $"Bearer {accessToken}");
        }
        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<ProofChallenge> GetChallengeAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsync(
            ApiPath("api/challenges"),
            content: null,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProofChallenge>(JsonOptions, cancellationToken)
            ?? throw new RemoteApiException("Server tidak mengembalikan tantangan autentikasi perangkat.");
    }

    public void Dispose() => httpClient.Dispose();

    private void ApplyToken(TokenResponse token) =>
        ApplyToken(token.AccessToken, token.RefreshToken, token.ExpiresIn);

    private void ApplyToken(GoogleLoginResponse token) =>
        ApplyToken(token.AccessToken, token.RefreshToken, token.ExpiresIn);

    private void ApplyToken(GitHubLoginResponse token) =>
        ApplyToken(token.AccessToken, token.RefreshToken, token.ExpiresIn);

    private void ApplyToken(EmailLoginResponse token) =>
        ApplyToken(token.AccessToken, token.RefreshToken, token.ExpiresIn);

    private void ApplyToken(string accessToken, string refreshToken, int expiresIn)
    {
        this.accessToken = accessToken;
        this.refreshToken = refreshToken;
        accessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, expiresIn));
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = TryReadErrorMessage(body) ??
            $"{(int)response.StatusCode} {response.ReasonPhrase}";
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            message = "Terlalu banyak percobaan. Tunggu satu menit lalu coba lagi.";
        }
        throw new RemoteApiException(message, response.StatusCode);
    }

    private string ApiPath(string path)
    {
        if (!guestMode)
        {
            return path;
        }

        const string apiPrefix = "api/";
        return path.StartsWith(apiPrefix, StringComparison.Ordinal)
            ? $"api/guest/{path[apiPrefix.Length..]}"
            : path;
    }

    private static string? TryReadErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("message", out var message))
            {
                return message.GetString();
            }
            if (root.TryGetProperty("detail", out var detail))
            {
                return detail.GetString();
            }
            if (root.TryGetProperty("title", out var title))
            {
                return title.GetString();
            }
            if (root.TryGetProperty("errors", out var errors))
            {
                var firstError = errors.EnumerateObject()
                    .SelectMany(property => property.Value.EnumerateArray())
                    .Select(error => error.GetString())
                    .FirstOrDefault(error => !string.IsNullOrWhiteSpace(error));
                if (firstError is not null)
                {
                    return firstError;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private sealed record RegisterDirectEndpointRequest(
        IReadOnlyList<DirectEndpointCandidate> Candidates,
        string CertificateFingerprint,
        string Key,
        Guid ChallengeId,
        string Signature);

    private sealed record DirectEndpointStatusResponse(bool Available);

    private sealed record LoginRequest(string Email, string Password);

    private sealed record GoogleOAuthCodeExchangeRequest(
        string Code,
        string CodeVerifier,
        string RedirectUri);

    private sealed record GoogleOAuthCodeExchangeResponse(string IdToken);

    private sealed record GitHubOAuthCodeExchangeRequest(
        string Code,
        string CodeVerifier,
        string RedirectUri);

    private sealed record EmailCodeRequest(string Email);

    private sealed record EmailCodeVerifyRequest(string Email, string Code);

    private sealed record EmailLoginResponse(
        string TokenType,
        string AccessToken,
        int ExpiresIn,
        string Email,
        string RefreshToken);

    private sealed record TokenResponse(string TokenType, string AccessToken, int ExpiresIn, string RefreshToken);

    private sealed record RefreshRequest(string RefreshToken);

    private sealed record ProofChallenge(Guid Id, string Value);

    private sealed record RegisterDeviceRequest(
        string Name,
        string Fingerprint,
        string PublicKey,
        Guid ChallengeId,
        string Signature);

    private sealed record CreateSessionRequest(
        Guid HostDeviceId,
        string ControllerFingerprint,
        Guid ChallengeId,
        string Signature,
        bool FullAccess,
        bool SelfSession,
        bool TransferOnly);

    private sealed record UpdateSupportSettingsRequest(
        bool Enabled,
        string RefreshPolicy,
        Guid ChallengeId,
        string Signature);

    private sealed record RefreshVerificationCodeRequest(Guid ChallengeId, string Signature);

    private sealed record CreateSupportSessionRequest(
        long HostSupportId,
        string ControllerFingerprint,
        string VerificationCode,
        Guid ChallengeId,
        string Signature);

    private sealed record EndSessionRequest(string Role, Guid ChallengeId, string Signature);

    private sealed record DecideSessionRequest(
        bool Approved,
        Guid ChallengeId,
        string Signature,
        bool TrustController);

    private sealed record TrustSessionRequest(
        Guid ChallengeId,
        string Signature);

    private sealed record RevokeTrustedControllerRequest(
        string ControllerFingerprint,
        Guid ChallengeId,
        string Signature);

    public sealed record DeviceResponse(
        Guid Id,
        string Name,
        string Fingerprint,
        long SupportId,
        DateTimeOffset LastSeenAt)
    {
        public override string ToString() => Name;
    }

    public sealed record GoogleOAuthConfig(bool Enabled, string? ClientId);

    public sealed record GitHubOAuthConfig(bool Enabled, string? ClientId);

    private sealed record GoogleLoginResponse(
        string TokenType,
        string AccessToken,
        int ExpiresIn,
        string Email,
        string RefreshToken);

    private sealed record GitHubLoginResponse(
        string TokenType,
        string AccessToken,
        int ExpiresIn,
        string Email,
        string RefreshToken);

    public sealed record SessionResponse(
        Guid Id,
        string Status,
        DateTimeOffset RequestedAt,
        DateTimeOffset ExpiresAt,
        bool TransferOnly = false);

    public sealed record SupportSettingsResponse(
        Guid DeviceId,
        long SupportId,
        bool Enabled,
        string RefreshPolicy,
        long? CodeExpiresAtUnixMs,
        bool HasVerificationCode,
        string? VerificationCode);

    public sealed record VerificationCodeResponse(
        string VerificationCode,
        long? CodeExpiresAtUnixMs,
        string RefreshPolicy);

    public sealed record ActiveSessionResponse(
        Guid Id,
        string ControllerName,
        long RequestedAtUnixMs,
        bool FullAccess = false,
        bool TransferOnly = false);

    public sealed record TrustedControllerResponse(
        string ControllerName,
        string ControllerFingerprint,
        long GrantedAtUnixMs);

    public sealed record PendingSessionResponse(
        Guid Id,
        string ControllerName,
        string ControllerFingerprint,
        DateTimeOffset RequestedAt,
        DateTimeOffset ExpiresAt,
        bool FullAccessRequested = false)
    {
        public override string ToString() =>
            $"{ControllerName} · {ControllerFingerprint[..Math.Min(11, ControllerFingerprint.Length)]} · menunggu persetujuan";
    }
}

public sealed record EmailCodeSendResult(string Message, string? DevelopmentCode);

public sealed class RemoteApiException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
