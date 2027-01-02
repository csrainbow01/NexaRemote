using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Security.Claims;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexaRemote.Server;

var builder = WebApplication.CreateBuilder(args);
const string googleAuthenticationScheme = "NexaGoogle";
const string apiAuthorizationPolicy = "NexaApi";
var googleClientId = builder.Configuration["NEXA_REMOTE_GOOGLE_CLIENT_ID"];
var googleClientSecret = builder.Configuration["NEXA_REMOTE_GOOGLE_CLIENT_SECRET"];
var googleOAuthEnabled =
    !string.IsNullOrWhiteSpace(googleClientId) &&
    !string.IsNullOrWhiteSpace(googleClientSecret);
var githubClientId = builder.Configuration["NEXA_REMOTE_GITHUB_CLIENT_ID"];
var githubClientSecret = builder.Configuration["NEXA_REMOTE_GITHUB_CLIENT_SECRET"];
var githubOAuthEnabled =
    !string.IsNullOrWhiteSpace(githubClientId) &&
    !string.IsNullOrWhiteSpace(githubClientSecret);
var allowInitialRegistration = builder.Environment.IsDevelopment() ||
    string.Equals(
        builder.Configuration["NEXA_REMOTE_ALLOW_REGISTRATION"],
        "true",
        StringComparison.OrdinalIgnoreCase);
var allowGoogleRegistration = !string.Equals(
    builder.Configuration["NEXA_REMOTE_ALLOW_GOOGLE_REGISTRATION"],
    "false",
    StringComparison.OrdinalIgnoreCase);
var allowGitHubRegistration = !string.Equals(
    builder.Configuration["NEXA_REMOTE_ALLOW_GITHUB_REGISTRATION"],
    "false",
    StringComparison.OrdinalIgnoreCase);
var initialRegistrationGate = new SemaphoreSlim(1, 1);
var dataDirectory = Environment.GetEnvironmentVariable("NEXA_REMOTE_DATA_DIRECTORY")
    ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexaRemote",
        "Server");
Directory.CreateDirectory(dataDirectory);

builder.Services.AddDbContext<RemoteDbContext>(options =>
    options.UseSqlite($"Data Source={Path.Combine(dataDirectory, "nexa-remote.db")}"));
builder.Services.AddHttpClient("GoogleOAuthToken", client =>
    client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("GitHubOAuth", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("NexaDesk");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services
    .AddIdentityApiEndpoints<IdentityUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddEntityFrameworkStores<RemoteDbContext>();
builder.Services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, options =>
{
    options.BearerTokenExpiration = TimeSpan.FromHours(1);
    options.RefreshTokenExpiration = TimeSpan.FromDays(90);
});
builder.Services
    .AddAuthentication()
    .AddJwtBearer(googleAuthenticationScheme, options =>
    {
        options.Authority = "https://accounts.google.com";
        options.Audience = string.IsNullOrWhiteSpace(googleClientId)
            ? "google-oauth-not-configured"
            : googleClientId;
        options.TokenValidationParameters.ValidIssuers = ["https://accounts.google.com", "accounts.google.com"];
    })
    .AddScheme<AuthenticationSchemeOptions, GuestSupportAuthenticationHandler>(
        GuestSupportOwner.AuthenticationScheme,
        _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(apiAuthorizationPolicy, policy =>
    {
        policy.AddAuthenticationSchemes(
            IdentityConstants.BearerScheme,
            googleAuthenticationScheme,
            GuestSupportOwner.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
    });
});
builder.Services.AddSingleton<DeviceProofChallengeStore>();
builder.Services.AddSingleton<EmailLoginCodes>();
builder.Services.AddSingleton<EmailCodeSender>();
builder.Services.AddSingleton<ScreenRelay>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    options.AddPolicy("device-challenge", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    options.AddPolicy("session-request", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
});

var app = builder.Build();
app.UseForwardedHeaders();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<RemoteDbContext>();
    await database.Database.EnsureCreatedAsync();
    await GuestSupportOwner.EnsureExistsAsync(
        scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>());
    await SessionSchemaMigrator.MigrateLegacySchemaAsync(
        database,
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
            .CreateLogger("SessionSchemaMigrator"));
}

app.Use(async (context, next) =>
{
    if (GuestSupportOwner.TryRewriteRequest(
            context.Request.Path,
            context.Request.Method,
            out var rewrittenPath))
    {
        context.Items[GuestSupportOwner.RequestMarker] = true;
        context.Request.Path = rewrittenPath;
    }

    await next();
});
app.UseRouting();
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(20),
});
app.UseAuthentication();
app.UseAuthorization();
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new { message = "Terjadi kesalahan pada server." });
    });
});

if (!app.Environment.IsDevelopment())
{
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.Equals("/auth/register", StringComparison.OrdinalIgnoreCase))
        {
            await next();
            return;
        }

        if (!allowInitialRegistration)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await initialRegistrationGate.WaitAsync(context.RequestAborted);
        try
        {
            using var scope = context.RequestServices.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            if (await userManager.Users.AnyAsync(
                    user => user.Id != GuestSupportOwner.UserId,
                    context.RequestAborted))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next();
        }
        finally
        {
            initialRegistrationGate.Release();
        }
    });
}

var auth = app.MapGroup("/auth").RequireRateLimiting("auth");
auth.MapIdentityApi<IdentityUser>();
auth.MapGet("/google/config", () => Results.Ok(new GoogleOAuthConfigResponse(
    googleOAuthEnabled,
    googleOAuthEnabled ? googleClientId : null)));
auth.MapGet("/github/config", () => Results.Ok(new GitHubOAuthConfigResponse(
    githubOAuthEnabled,
    githubOAuthEnabled ? githubClientId : null)));
auth.MapPost("/google/exchange", async (
    GoogleOAuthCodeExchangeRequest request,
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken) =>
{
    if (!googleOAuthEnabled)
    {
        return (IResult)Results.Problem(
            "Google sign-in belum dikonfigurasi sepenuhnya pada server.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (string.IsNullOrWhiteSpace(request.Code) ||
        request.Code.Length > 4096 ||
        !IsValidPkceCodeVerifier(request.CodeVerifier) ||
        !Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out var redirectUri) ||
        redirectUri.Scheme != Uri.UriSchemeHttp ||
        !string.Equals(redirectUri.Host, "127.0.0.1", StringComparison.Ordinal) ||
        redirectUri.IsDefaultPort ||
        redirectUri.AbsolutePath != "/" ||
        !string.IsNullOrEmpty(redirectUri.Query) ||
        !string.IsNullOrEmpty(redirectUri.Fragment))
    {
        return (IResult)Results.BadRequest(new { message = "Data pertukaran OAuth Google tidak valid." });
    }

    using var tokenRequest = new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["client_id"] = googleClientId!,
        ["client_secret"] = googleClientSecret!,
        ["code"] = request.Code,
        ["code_verifier"] = request.CodeVerifier!,
        ["grant_type"] = "authorization_code",
        ["redirect_uri"] = redirectUri.AbsoluteUri,
    });
    using var response = await httpClientFactory
        .CreateClient("GoogleOAuthToken")
        .PostAsync("https://oauth2.googleapis.com/token", tokenRequest, cancellationToken);
    var token = await response.Content.ReadFromJsonAsync<GoogleOAuthTokenResponse>(
        cancellationToken: cancellationToken);
    if (!response.IsSuccessStatusCode)
    {
        var reason = token?.ErrorDescription ?? token?.Error ?? $"{(int)response.StatusCode}";
        return (IResult)Results.BadRequest(new { message = $"Pertukaran token Google gagal: {reason}" });
    }

    if (string.IsNullOrWhiteSpace(token?.IdToken))
    {
        return (IResult)Results.Problem(
            "Google tidak mengembalikan ID token setelah pertukaran kode.",
            statusCode: StatusCodes.Status502BadGateway);
    }

    return (IResult)Results.Ok(new GoogleOAuthCodeExchangeResponse(token.IdToken));
});
auth.MapPost("/github/exchange", async (
    GitHubOAuthCodeExchangeRequest request,
    IHttpClientFactory httpClientFactory,
    UserManager<IdentityUser> userManager,
    SignInManager<IdentityUser> signInManager,
    IOptionsMonitor<BearerTokenOptions> bearerTokenOptions,
    CancellationToken cancellationToken) =>
{
    if (!githubOAuthEnabled)
    {
        return (IResult)Results.Problem(
            "GitHub sign-in belum dikonfigurasi sepenuhnya pada server.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (string.IsNullOrWhiteSpace(request.Code) ||
        request.Code.Length > 4096 ||
        !IsValidPkceCodeVerifier(request.CodeVerifier) ||
        !Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out var redirectUri) ||
        redirectUri.Scheme != Uri.UriSchemeHttp ||
        !string.Equals(redirectUri.Host, "127.0.0.1", StringComparison.Ordinal) ||
        redirectUri.IsDefaultPort ||
        redirectUri.AbsolutePath != "/" ||
        !string.IsNullOrEmpty(redirectUri.Query) ||
        !string.IsNullOrEmpty(redirectUri.Fragment))
    {
        return (IResult)Results.BadRequest(new { message = "Data pertukaran OAuth GitHub tidak valid." });
    }

    var httpClient = httpClientFactory.CreateClient("GitHubOAuth");
    using var tokenRequest = new HttpRequestMessage(
        HttpMethod.Post,
        "https://github.com/login/oauth/access_token")
    {
        Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = githubClientId!,
            ["client_secret"] = githubClientSecret!,
            ["code"] = request.Code,
            ["code_verifier"] = request.CodeVerifier!,
            ["redirect_uri"] = redirectUri.AbsoluteUri,
        }),
    };
    tokenRequest.Headers.Accept.ParseAdd("application/vnd.github+json");
    using var tokenResponse = await httpClient.SendAsync(
        tokenRequest,
        cancellationToken);
    GitHubOAuthTokenResponse? token = null;
    try
    {
        token = await tokenResponse.Content.ReadFromJsonAsync<GitHubOAuthTokenResponse>(
            cancellationToken: cancellationToken);
    }
    catch (System.Text.Json.JsonException)
    {
    }
    if (!tokenResponse.IsSuccessStatusCode ||
        !string.IsNullOrWhiteSpace(token?.Error) ||
        string.IsNullOrWhiteSpace(token?.AccessToken))
    {
        var reason = token?.ErrorDescription ?? token?.Error ?? $"{(int)tokenResponse.StatusCode}";
        return (IResult)Results.BadRequest(new { message = $"Pertukaran token GitHub gagal: {reason}" });
    }

    using var userRequest = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
    userRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
    userRequest.Headers.Accept.ParseAdd("application/vnd.github+json");
    userRequest.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
    using var userResponse = await httpClient.SendAsync(userRequest, cancellationToken);
    if (!userResponse.IsSuccessStatusCode)
    {
        return (IResult)Results.Problem(
            "GitHub tidak mengembalikan profil akun.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    var profile = await userResponse.Content.ReadFromJsonAsync<GitHubUserResponse>(
        cancellationToken: cancellationToken);
    if (profile is null || profile.Id <= 0)
    {
        return (IResult)Results.Problem(
            "Profil akun GitHub tidak valid.",
            statusCode: StatusCodes.Status502BadGateway);
    }

    using var emailsRequest = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user/emails");
    emailsRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
    emailsRequest.Headers.Accept.ParseAdd("application/vnd.github+json");
    emailsRequest.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
    using var emailsResponse = await httpClient.SendAsync(emailsRequest, cancellationToken);
    if (!emailsResponse.IsSuccessStatusCode)
    {
        return (IResult)Results.Problem(
            "GitHub tidak mengembalikan alamat email akun.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    var emails = await emailsResponse.Content.ReadFromJsonAsync<GitHubEmailResponse[]>(
        cancellationToken: cancellationToken);
    var email = EmailLoginCodes.NormalizeEmail(emails?
        .Where(candidate => candidate.Verified && !string.IsNullOrWhiteSpace(candidate.Email))
        .OrderByDescending(candidate => candidate.Primary)
        .Select(candidate => candidate.Email)
        .FirstOrDefault());
    if (email is null)
    {
        return (IResult)Results.BadRequest(
            new { message = "Akun GitHub tidak memiliki email terverifikasi." });
    }

    var subject = profile.Id.ToString(CultureInfo.InvariantCulture);
    await initialRegistrationGate.WaitAsync(cancellationToken);
    try
    {
        var user = await userManager.FindByLoginAsync("GitHub", subject);
        if (user is null)
        {
            user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                if (!allowGitHubRegistration)
                {
                    return (IResult)Results.NotFound();
                }

                user = new IdentityUser
                {
                    Id = $"github:{subject}",
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                };
                var created = await userManager.CreateAsync(user);
                if (!created.Succeeded)
                {
                    return (IResult)Results.Conflict(new
                    {
                        message = string.Join("; ", created.Errors.Select(error => error.Description)),
                    });
                }
            }

            var linked = await userManager.AddLoginAsync(
                user,
                new UserLoginInfo("GitHub", subject, "GitHub"));
            if (!linked.Succeeded)
            {
                return (IResult)Results.Conflict(new
                {
                    message = string.Join("; ", linked.Errors.Select(error => error.Description)),
                });
            }
        }

        var tokenPrincipal = await signInManager.CreateUserPrincipalAsync(user);
        var now = DateTimeOffset.UtcNow;
        var tokenOptions = bearerTokenOptions.Get(IdentityConstants.BearerScheme);
        var accessTicket = new AuthenticationTicket(
            tokenPrincipal,
            new AuthenticationProperties
            {
                ExpiresUtc = now + tokenOptions.BearerTokenExpiration,
            },
            $"{IdentityConstants.BearerScheme}:AccessToken");
        var refreshTicket = new AuthenticationTicket(
            tokenPrincipal,
            new AuthenticationProperties
            {
                ExpiresUtc = now + tokenOptions.RefreshTokenExpiration,
            },
            $"{IdentityConstants.BearerScheme}:RefreshToken");
        return (IResult)Results.Ok(new GitHubLoginResponse(
            "Bearer",
            tokenOptions.BearerTokenProtector.Protect(accessTicket),
            (int)tokenOptions.BearerTokenExpiration.TotalSeconds,
            email,
            tokenOptions.RefreshTokenProtector.Protect(refreshTicket)));
    }
    finally
    {
        initialRegistrationGate.Release();
    }
});
auth.MapPost("/google", async (
    HttpContext context,
    UserManager<IdentityUser> userManager,
    SignInManager<IdentityUser> signInManager,
    IOptionsMonitor<BearerTokenOptions> bearerTokenOptions,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(googleClientId))
    {
        return Results.Problem(
            "Google sign-in belum dikonfigurasi pada server.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var authentication = await context.AuthenticateAsync(googleAuthenticationScheme);
    if (!authentication.Succeeded || authentication.Principal is null)
    {
        return Results.Unauthorized();
    }

    var principal = authentication.Principal;
    var subject = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ??
        principal.FindFirst("sub")?.Value;
    var email = principal.FindFirst(ClaimTypes.Email)?.Value ??
        principal.FindFirst("email")?.Value;
    var emailVerified = principal.FindFirst("email_verified")?.Value;
    var authorization = context.Request.Headers.Authorization.ToString();
    if (string.IsNullOrWhiteSpace(subject) ||
        string.IsNullOrWhiteSpace(email) ||
        !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(emailVerified, "true", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Unauthorized();
    }

    await initialRegistrationGate.WaitAsync(cancellationToken);
    try
    {
        var user = await userManager.FindByLoginAsync("Google", subject);
        if (user is null)
        {
            user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                if (!allowGoogleRegistration)
                {
                    return Results.NotFound();
                }

                user = new IdentityUser
                {
                    Id = subject,
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                };
                var created = await userManager.CreateAsync(user);
                if (!created.Succeeded)
                {
                    return Results.Conflict(new
                    {
                        message = string.Join("; ", created.Errors.Select(error => error.Description)),
                    });
                }
            }

            var linked = await userManager.AddLoginAsync(
                user,
                new UserLoginInfo("Google", subject, "Google"));
            if (!linked.Succeeded)
            {
                return Results.Conflict(new
                {
                    message = string.Join("; ", linked.Errors.Select(error => error.Description)),
                });
            }
        }

        var tokenPrincipal = await signInManager.CreateUserPrincipalAsync(user);
        var now = DateTimeOffset.UtcNow;
        var tokenOptions = bearerTokenOptions.Get(IdentityConstants.BearerScheme);
        var accessTicket = new AuthenticationTicket(
            tokenPrincipal,
            new AuthenticationProperties
            {
                ExpiresUtc = now + tokenOptions.BearerTokenExpiration,
            },
            $"{IdentityConstants.BearerScheme}:AccessToken");
        var refreshTicket = new AuthenticationTicket(
            tokenPrincipal,
            new AuthenticationProperties
            {
                ExpiresUtc = now + tokenOptions.RefreshTokenExpiration,
            },
            $"{IdentityConstants.BearerScheme}:RefreshToken");
        return Results.Ok(new GoogleLoginResponse(
            "Bearer",
            tokenOptions.BearerTokenProtector.Protect(accessTicket),
            (int)tokenOptions.BearerTokenExpiration.TotalSeconds,
            email,
            tokenOptions.RefreshTokenProtector.Protect(refreshTicket)));
    }
    finally
    {
        initialRegistrationGate.Release();
    }
});

auth.MapPost("/email/send-code", async (
    EmailCodeRequest request,
    EmailLoginCodes codes,
    EmailCodeSender sender,
    UserManager<IdentityUser> userManager,
    IHostEnvironment environment,
    IConfiguration configuration,
    ILoggerFactory loggerFactory,
    CancellationToken cancellationToken) =>
{
    var email = EmailLoginCodes.NormalizeEmail(request.Email);
    if (email is null)
    {
        return Results.BadRequest(new { message = "Masukkan alamat email yang valid." });
    }

    var issue = codes.Issue(email);
    if (issue.RetryAfter is TimeSpan retryAfter)
    {
        return Results.Json(
            new
            {
                message =
                    $"Tunggu {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))} detik sebelum meminta kode baru.",
            },
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    var user = await userManager.FindByEmailAsync(email);
    if (user is not null && issue.Code is not null)
    {
        try
        {
            await sender.SendAsync(email, issue.Code, cancellationToken);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or FormatException)
        {
            loggerFactory
                .CreateLogger("EmailCodeSender")
                .LogError(ex, "Failed to send a NexaDesk login code to {Email}.", email);
            return Results.Problem(
                "Kode verifikasi tidak dapat dikirim saat ini. Coba lagi nanti.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    var exposeCode =
        user is not null &&
        issue.Code is not null &&
        environment.IsDevelopment() &&
        string.Equals(
            configuration["NEXA_REMOTE_DEV_EMAIL_CODES"],
            "true",
            StringComparison.OrdinalIgnoreCase);
    return Results.Ok(new EmailCodeSentResponse(
        "Jika email terdaftar, kode verifikasi telah dikirim.",
        exposeCode ? issue.Code : null));
});

auth.MapPost("/email/verify-code", async (
    EmailCodeVerifyRequest request,
    EmailLoginCodes codes,
    UserManager<IdentityUser> userManager,
    SignInManager<IdentityUser> signInManager,
    IOptionsMonitor<BearerTokenOptions> bearerTokenOptions) =>
{
    var email = EmailLoginCodes.NormalizeEmail(request.Email);
    var code = request.Code?.Trim();
    if (email is null || string.IsNullOrWhiteSpace(code) || code.Length != 6)
    {
        return Results.BadRequest(new { message = "Kode verifikasi tidak valid." });
    }

    if (!codes.Verify(email, code))
    {
        return Results.Unauthorized();
    }

    var user = await userManager.FindByEmailAsync(email);
    if (user is null)
    {
        return Results.Unauthorized();
    }

    var tokenPrincipal = await signInManager.CreateUserPrincipalAsync(user);
    var now = DateTimeOffset.UtcNow;
    var tokenOptions = bearerTokenOptions.Get(IdentityConstants.BearerScheme);
    var accessTicket = new AuthenticationTicket(
        tokenPrincipal,
        new AuthenticationProperties
        {
            ExpiresUtc = now + tokenOptions.BearerTokenExpiration,
        },
        $"{IdentityConstants.BearerScheme}:AccessToken");
    var refreshTicket = new AuthenticationTicket(
        tokenPrincipal,
        new AuthenticationProperties
        {
            ExpiresUtc = now + tokenOptions.RefreshTokenExpiration,
        },
        $"{IdentityConstants.BearerScheme}:RefreshToken");
    return Results.Ok(new EmailLoginResponse(
        "Bearer",
        tokenOptions.BearerTokenProtector.Protect(accessTicket),
        (int)tokenOptions.BearerTokenExpiration.TotalSeconds,
        email,
        tokenOptions.RefreshTokenProtector.Protect(refreshTicket)));
});

var api = app.MapGroup("/api").RequireAuthorization(apiAuthorizationPolicy);

api.MapPost("/challenges", (HttpContext context, DeviceProofChallengeStore challenges) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(challenges.Create(userId));
    }
    catch (InvalidOperationException)
    {
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
}).RequireRateLimiting("device-challenge");

api.MapPost("/devices", async (
    RegisterDeviceRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    CancellationToken cancellationToken) =>
{
    var name = request.Name?.Trim();
    var fingerprint = request.Fingerprint?.Replace(":", "", StringComparison.Ordinal).Trim();
    var publicKeyText = request.PublicKey?.Trim();
    if (string.IsNullOrWhiteSpace(name) || name.Length > 80 ||
        fingerprint is null || fingerprint.Length != 64 ||
        publicKeyText is null || publicKeyText.Length > 2048)
    {
        return Results.BadRequest(new { message = "Nama atau identitas perangkat tidak valid." });
    }

    byte[] publicKey;
    try
    {
        publicKey = Convert.FromBase64String(publicKeyText);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
        if (bytesRead != publicKey.Length ||
            ecdsa.KeySize != 256 ||
            ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
        {
            return Results.BadRequest(new { message = "Kunci publik harus berupa ECDSA P-256." });
        }
    }
    catch (Exception ex) when (ex is FormatException or CryptographicException)
    {
        return Results.BadRequest(new { message = "Kunci publik perangkat tidak valid." });
    }

    var expectedFingerprint = Convert.ToHexString(SHA256.HashData(publicKey));
    if (!CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedFingerprint),
            Encoding.ASCII.GetBytes(fingerprint.ToUpperInvariant())))
    {
        return Results.BadRequest(new { message = "Fingerprint tidak cocok dengan kunci publik." });
    }

    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan kunci perangkat tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    if (challenge is null ||
        !DeviceProof.Verify(publicKey, challenge, "device-enroll", expectedFingerprint, signature))
    {
        return Results.Unauthorized();
    }

    var device = await database.Devices.FirstOrDefaultAsync(
        entry => entry.UserId == userId && entry.Fingerprint == expectedFingerprint,
        cancellationToken);
    if (device is null)
    {
        device = new RemoteDevice
        {
            UserId = userId,
            Name = name,
            Fingerprint = expectedFingerprint,
            PublicKey = publicKey,
            SupportId = await VerificationCode.CreateSupportIdAsync(database, cancellationToken),
            CreatedAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
        };
        database.Devices.Add(device);
    }
    else
    {
        device.Name = name;
        device.PublicKey = publicKey;
        device.LastSeenAt = DateTimeOffset.UtcNow;
        if (device.SupportId <= 0)
        {
            device.SupportId = await VerificationCode.CreateSupportIdAsync(database, cancellationToken);
        }
    }

    await database.SaveChangesAsync(cancellationToken);
    return Results.Ok(new DeviceResponse(
        device.Id,
        device.Name,
        device.Fingerprint,
        device.SupportId,
        device.LastSeenAt));
});

api.MapGet("/devices", async (
    string? fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    // Clients pass their own fingerprint while signed in. Treat the device-list
    // poll as a presence heartbeat so other devices on the same account see this
    // PC as online instead of letting LastSeenAt go stale after enrollment.
    if (!string.IsNullOrWhiteSpace(fingerprint))
    {
        var normalizedFingerprint = fingerprint
            .Replace(":", "", StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
        var current = await database.Devices.FirstOrDefaultAsync(
            device => device.UserId == userId && device.Fingerprint == normalizedFingerprint,
            cancellationToken);
        if (current is not null)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - current.LastSeenAt > TimeSpan.FromSeconds(5))
            {
                current.LastSeenAt = now;
                await database.SaveChangesAsync(cancellationToken);
            }
        }
    }

    var devices = await database.Devices
        .Where(device => device.UserId == userId)
        .OrderBy(device => device.Name)
        .Select(device => new DeviceResponse(
            device.Id,
            device.Name,
            device.Fingerprint,
            device.SupportId,
            device.LastSeenAt))
        .ToListAsync(cancellationToken);
    return Results.Ok(devices);
});

api.MapGet("/devices/{deviceId:guid}/support", async (
    Guid deviceId,
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var device = await database.Devices.FirstOrDefaultAsync(
        entry => entry.Id == deviceId &&
            entry.UserId == userId &&
            entry.Fingerprint == normalizedFingerprint,
        cancellationToken);
    return device is null
        ? Results.NotFound()
        : Results.Ok(new SupportSettingsResponse(
            device.Id,
            device.SupportId,
            device.SupportEnabled,
            device.CodeRefreshPolicy,
            device.CodeExpiresAtUnixMs,
            device.VerificationCodeHash is not null));
});

api.MapPost("/devices/{deviceId:guid}/support", async (
    Guid deviceId,
    string fingerprint,
    UpdateSupportSettingsRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }
    if (!VerificationCode.IsRefreshPolicy(request.RefreshPolicy))
    {
        return Results.BadRequest(new { message = "Kebijakan pembaruan kode tidak valid." });
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var device = await database.Devices.FirstOrDefaultAsync(
        entry => entry.Id == deviceId &&
            entry.UserId == userId &&
            entry.Fingerprint == normalizedFingerprint,
        cancellationToken);
    if (device is null)
    {
        return Results.NotFound();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan pengaturan dukungan tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var enabled = request.Enabled.ToString().ToLowerInvariant();
    var resource = $"{device.Id:N}|{enabled}|{request.RefreshPolicy}";
    if (challenge is null ||
        !DeviceProof.Verify(device.PublicKey, challenge, "support-settings", resource, signature))
    {
        return Results.Unauthorized();
    }

    device.SupportEnabled = request.Enabled;
    device.CodeRefreshPolicy = request.RefreshPolicy;
    List<Guid> activeSessionIds = [];
    string? verificationCode = null;
    if (request.Enabled)
    {
        var generated = VerificationCode.Create(
            device.CodeRefreshPolicy,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        device.VerificationCodeSalt = generated.Salt;
        device.VerificationCodeHash = generated.Hash;
        device.CodeExpiresAtUnixMs = generated.ExpiresAtUnixMs;
        verificationCode = generated.Code;
    }
    else
    {
        device.VerificationCodeSalt = null;
        device.VerificationCodeHash = null;
        device.CodeExpiresAtUnixMs = null;
        var activeSessions = await database.Sessions
            .Where(session => session.HostDeviceId == device.Id &&
                session.Status == SessionStatus.Approved)
            .ToListAsync(cancellationToken);
        foreach (var session in activeSessions)
        {
            session.Status = SessionStatus.Ended;
            session.DecidedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            activeSessionIds.Add(session.Id);
        }
    }

    await database.SaveChangesAsync(cancellationToken);
    foreach (var sessionId in activeSessionIds)
    {
        screenRelay.End(sessionId);
    }

    return Results.Ok(new SupportSettingsResponse(
        device.Id,
        device.SupportId,
        device.SupportEnabled,
        device.CodeRefreshPolicy,
        device.CodeExpiresAtUnixMs,
        device.VerificationCodeHash is not null,
        verificationCode));
});

api.MapPost("/devices/{deviceId:guid}/verification-code/refresh", async (
    Guid deviceId,
    string fingerprint,
    RefreshVerificationCodeRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var device = await database.Devices.FirstOrDefaultAsync(
        entry => entry.Id == deviceId &&
            entry.UserId == userId &&
            entry.Fingerprint == normalizedFingerprint,
        cancellationToken);
    if (device is null)
    {
        return Results.NotFound();
    }
    if (!device.SupportEnabled)
    {
        return Results.Conflict(new { message = "Aktifkan Allow Remote Support sebelum memperbarui kode." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan pembaruan kode tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    if (challenge is null ||
        !DeviceProof.Verify(
            device.PublicKey,
            challenge,
            "support-code-refresh",
            $"{device.Id:N}",
            signature))
    {
        return Results.Unauthorized();
    }

    var generated = VerificationCode.Create(
        device.CodeRefreshPolicy,
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    device.VerificationCodeSalt = generated.Salt;
    device.VerificationCodeHash = generated.Hash;
    device.CodeExpiresAtUnixMs = generated.ExpiresAtUnixMs;
    await database.SaveChangesAsync(cancellationToken);
    return Results.Ok(new VerificationCodeResponse(
        generated.Code,
        generated.ExpiresAtUnixMs,
        device.CodeRefreshPolicy));
});

api.MapPost("/sessions", async (
    CreateSessionRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var host = await database.Devices.FirstOrDefaultAsync(
        device => device.Id == request.HostDeviceId && device.UserId == userId,
        cancellationToken);
    var controller = await database.Devices.FirstOrDefaultAsync(
        device => device.UserId == userId &&
            device.Fingerprint == request.ControllerFingerprint,
        cancellationToken);
    if (host is null || controller is null)
    {
        return Results.BadRequest(new { message = "Perangkat host atau controller tidak valid." });
    }

    var selfSession = controller.Id == host.Id;
    if (selfSession != request.SelfSession)
    {
        return Results.BadRequest(new { message = "Perangkat host atau controller tidak valid." });
    }
    if (request.TransferOnly && request.FullAccess)
    {
        return Results.BadRequest(new { message = "Sesi transfer file tidak dapat meminta kontrol penuh." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan permintaan sesi tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var requestResource = request.FullAccess
        ? $"{host.Id:N}|{controller.Fingerprint}|full:1"
        : request.TransferOnly
            ? $"{host.Id:N}|{controller.Fingerprint}|transfer:1"
            : $"{host.Id:N}|{controller.Fingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            controller.PublicKey,
            challenge,
            "session-request",
            requestResource,
            signature))
    {
        return Results.Unauthorized();
    }

    var now = DateTimeOffset.UtcNow;
    var nowUnixMs = now.ToUnixTimeMilliseconds();
    var pending = await database.Sessions.AnyAsync(
        session => session.HostDeviceId == host.Id &&
            session.ControllerDeviceId == controller.Id &&
            session.Status == SessionStatus.Pending &&
            session.ExpiresAtUnixMs > nowUnixMs,
        cancellationToken);
    if (pending)
    {
        return Results.Conflict(new { message = "Permintaan koneksi yang sama masih menunggu persetujuan." });
    }

    // Sessions between devices on the same account are approved immediately.
    // The Host still enforces its AllowSameAccountAccess preference before sharing.
    var approvedHostSessions = await database.Sessions
        .Where(session => session.HostDeviceId == host.Id &&
            session.Status == SessionStatus.Approved)
        .ToListAsync(cancellationToken);
    var endedSessions = new List<Guid>();
    foreach (var stale in approvedHostSessions.Where(session => session.ExpiresAtUnixMs <= nowUnixMs))
    {
        if (SessionLifecycle.MarkEnded(stale))
        {
            endedSessions.Add(stale.Id);
        }
    }
    // Reconnecting from the same Controller replaces its previous Approved
    // session instead of failing with a conflict. This keeps one-click
    // same-account access working after retries, double starts, or an app
    // restart while the old session was still marked active. Sessions owned
    // by any other Controller still block with 409 below.
    foreach (var previous in approvedHostSessions.Where(session =>
        session.Status == SessionStatus.Approved &&
        session.ControllerDeviceId == controller.Id))
    {
        if (SessionLifecycle.MarkEnded(previous))
        {
            endedSessions.Add(previous.Id);
        }
    }
    if (endedSessions.Count > 0)
    {
        await database.SaveChangesAsync(cancellationToken);
        foreach (var endedSessionId in endedSessions)
        {
            screenRelay.End(endedSessionId);
        }
    }
    if (approvedHostSessions.Any(session => session.Status == SessionStatus.Approved))
    {
        return Results.Conflict(new { message = "Host sedang memiliki sesi aktif." });
    }

    host.LastSeenAt = now;
    controller.LastSeenAt = now;
    var session = new RemoteSession
    {
        HostDeviceId = host.Id,
        ControllerDeviceId = controller.Id,
        Status = SessionStatus.Approved,
        RequestedAtUnixMs = nowUnixMs,
        ExpiresAtUnixMs = now.AddMinutes(2).ToUnixTimeMilliseconds(),
        DecidedAtUnixMs = nowUnixMs,
        TrustedAutoApproved = !selfSession,
        ControllerRequestedFullAccess = !request.TransferOnly && request.FullAccess,
        AutoControl = !request.TransferOnly && !selfSession && request.FullAccess,
        TransferOnly = request.TransferOnly,
    };
    database.Sessions.Add(session);
    await database.SaveChangesAsync(cancellationToken);
    return Results.Accepted($"/api/sessions/{session.Id}", new SessionResponse(
        session.Id,
        session.Status.ToString(),
        DateTimeOffset.FromUnixTimeMilliseconds(session.RequestedAtUnixMs),
        DateTimeOffset.FromUnixTimeMilliseconds(session.ExpiresAtUnixMs),
        session.TransferOnly));
});

api.MapPost("/sessions/support", async (
    CreateSupportSessionRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }
    if (request.HostSupportId is < 100_000_000 or > 999_999_999)
    {
        return Results.BadRequest(new { message = "Device ID tidak valid." });
    }

    var controllerFingerprint = request.ControllerFingerprint
        .Replace(":", "", StringComparison.Ordinal)
        .ToUpperInvariant();
    var verificationCode = request.VerificationCode.Trim().ToUpperInvariant();
    var host = await database.Devices.FirstOrDefaultAsync(
        device => device.SupportId == request.HostSupportId &&
            device.UserId == userId &&
            device.SupportEnabled,
        cancellationToken);
    var controller = await database.Devices.FirstOrDefaultAsync(
        device => device.UserId == userId &&
            device.Fingerprint == controllerFingerprint,
        cancellationToken);
    if (host is null || controller is null || controller.Id == host.Id)
    {
        return Results.BadRequest(new { message = "Perangkat tidak ditemukan pada akun ini atau Remote Support tidak aktif." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan permintaan dukungan tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var resource = $"{host.SupportId}|{controller.Fingerprint}|{verificationCode}";
    if (challenge is null ||
        !DeviceProof.Verify(
            controller.PublicKey,
            challenge,
            "support-session-request",
            resource,
            signature))
    {
        return Results.Unauthorized();
    }
    if (!VerificationCode.Verify(host, verificationCode, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
    {
        return Results.Unauthorized();
    }

    var activeSession = await database.Sessions.AnyAsync(
        session => session.HostDeviceId == host.Id && session.Status == SessionStatus.Approved,
        cancellationToken);
    if (activeSession)
    {
        return Results.Conflict(new { message = "Host sedang memiliki sesi Remote Support aktif." });
    }

    var now = DateTimeOffset.UtcNow;
    var nowUnixMs = now.ToUnixTimeMilliseconds();
    var autoControl = userId != GuestSupportOwner.UserId;
    var session = new RemoteSession
    {
        HostDeviceId = host.Id,
        ControllerDeviceId = controller.Id,
        Status = SessionStatus.Approved,
        RequestedAtUnixMs = nowUnixMs,
        ExpiresAtUnixMs = now.AddDays(1).ToUnixTimeMilliseconds(),
        DecidedAtUnixMs = nowUnixMs,
        AutoControl = autoControl,
    };
    host.LastSeenAt = now;
    controller.LastSeenAt = now;
    database.Sessions.Add(session);
    await database.SaveChangesAsync(cancellationToken);
    return Results.Accepted($"/api/sessions/{session.Id}", new SessionResponse(
        session.Id,
        session.Status.ToString(),
        DateTimeOffset.FromUnixTimeMilliseconds(session.RequestedAtUnixMs),
        DateTimeOffset.FromUnixTimeMilliseconds(session.ExpiresAtUnixMs),
        session.TransferOnly));
}).RequireRateLimiting("session-request");

api.MapGet("/sessions/active", async (
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var active = await database.Sessions
        .Where(session => session.HostDevice.UserId == userId &&
            session.HostDevice.Fingerprint == normalizedFingerprint &&
            session.HostDevice.SupportEnabled &&
            !session.TrustedAutoApproved &&
            !session.TransferOnly &&
            session.HostDeviceId != session.ControllerDeviceId &&
            session.Status == SessionStatus.Approved)
        .OrderBy(session => session.RequestedAtUnixMs)
        .Select(session => new ActiveSessionResponse(
            session.Id,
            session.ControllerDevice.Name,
            session.RequestedAtUnixMs,
            session.AutoControl,
            session.TransferOnly))
        .ToListAsync(cancellationToken);
    return Results.Ok(active);
});

api.MapGet("/sessions/pending", async (
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var pending = await database.Sessions
        .Where(session => session.HostDevice.UserId == userId &&
            session.HostDevice.Fingerprint == normalizedFingerprint &&
            session.Status == SessionStatus.Pending &&
            session.ExpiresAtUnixMs > nowUnixMs)
        .OrderBy(session => session.RequestedAtUnixMs)
        .Select(session => new PendingSessionResponse(
            session.Id,
            session.ControllerDevice.Name,
            session.ControllerDevice.Fingerprint,
            DateTimeOffset.FromUnixTimeMilliseconds(session.RequestedAtUnixMs),
            DateTimeOffset.FromUnixTimeMilliseconds(session.ExpiresAtUnixMs),
            session.ControllerRequestedFullAccess))
        .ToListAsync(cancellationToken);
    return Results.Ok(pending);
});

api.MapGet("/sessions/trusted-active", async (
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var active = await database.Sessions
        .Where(session => session.HostDevice.UserId == userId &&
            session.HostDevice.Fingerprint == normalizedFingerprint &&
            session.TrustedAutoApproved &&
            session.Status == SessionStatus.Approved &&
            session.ExpiresAtUnixMs > nowUnixMs)
        .OrderBy(session => session.RequestedAtUnixMs)
        .Select(session => new ActiveSessionResponse(
            session.Id,
            session.ControllerDevice.Name,
            session.RequestedAtUnixMs,
            session.AutoControl,
            session.TransferOnly))
        .ToListAsync(cancellationToken);
    return Results.Ok(active);
});

api.MapGet("/trusted-controllers", async (
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var host = await database.Devices.FirstOrDefaultAsync(
        device => device.UserId == userId && device.Fingerprint == normalizedFingerprint,
        cancellationToken);
    if (host is null)
    {
        return Results.NotFound();
    }

    var trustedControllers = await database.TrustedControllerGrants
        .Where(grant => grant.HostDeviceId == host.Id)
        .Join(
            database.Devices,
            grant => grant.ControllerDeviceId,
            controller => controller.Id,
            (grant, controller) => new { Grant = grant, Controller = controller })
        .Where(entry => entry.Controller.UserId == userId)
        .OrderBy(entry => entry.Controller.Name)
        .Select(entry => new TrustedControllerResponse(
            entry.Controller.Name,
            entry.Controller.Fingerprint,
            entry.Grant.GrantedAtUnixMs))
        .ToListAsync(cancellationToken);
    return Results.Ok(trustedControllers);
});

api.MapPost("/trusted-controllers/revoke", async (
    string fingerprint,
    RevokeTrustedControllerRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var hostFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var controllerFingerprint = request.ControllerFingerprint?
        .Replace(":", "", StringComparison.Ordinal)
        .ToUpperInvariant();
    if (string.IsNullOrWhiteSpace(controllerFingerprint) || controllerFingerprint.Length != 64)
    {
        return Results.BadRequest(new { message = "Fingerprint Controller tidak valid." });
    }
    var host = await database.Devices.FirstOrDefaultAsync(
        device => device.UserId == userId && device.Fingerprint == hostFingerprint,
        cancellationToken);
    var controller = await database.Devices.FirstOrDefaultAsync(
        device => device.UserId == userId && device.Fingerprint == controllerFingerprint,
        cancellationToken);
    if (host is null || controller is null)
    {
        return Results.NotFound();
    }

    var grant = await database.TrustedControllerGrants.FirstOrDefaultAsync(
        entry => entry.HostDeviceId == host.Id &&
            entry.ControllerDeviceId == controller.Id,
        cancellationToken);
    if (grant is null)
    {
        return Results.NotFound();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan pencabutan izin tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var resource = $"{hostFingerprint}|{controllerFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            host.PublicKey,
            challenge,
            "trusted-controller-revoke",
            resource,
            signature))
    {
        return Results.Unauthorized();
    }

    var activeSessions = await database.Sessions
        .Include(session => session.HostDevice)
        .Where(session => session.HostDeviceId == host.Id &&
            session.ControllerDeviceId == controller.Id &&
            session.Status == SessionStatus.Approved)
        .ToListAsync(cancellationToken);
    database.TrustedControllerGrants.Remove(grant);
    foreach (var session in activeSessions)
    {
        SessionLifecycle.MarkEnded(session);
    }

    await database.SaveChangesAsync(cancellationToken);
    foreach (var session in activeSessions)
    {
        screenRelay.End(session.Id);
    }

    return Results.NoContent();
});

api.MapPost("/sessions/{sessionId:guid}/decision", async (
    Guid sessionId,
    string fingerprint,
    DecideSessionRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.HostDevice.UserId == userId &&
            entry.HostDevice.Fingerprint == fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant(),
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }
    if (request.TrustController && !request.Approved)
    {
        return Results.BadRequest(new { message = "Controller hanya dapat dipercaya saat sesi disetujui." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan keputusan tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var decision = request.Approved ? "approve" : "reject";
    var decisionResource = request.TrustController
        ? $"{session.Id:N}|{decision}|{session.HostDevice.Fingerprint}|trust:1"
        : $"{session.Id:N}|{decision}|{session.HostDevice.Fingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            session.HostDevice.PublicKey,
            challenge,
            "session-decision",
            decisionResource,
            signature))
    {
        return Results.Unauthorized();
    }

    if (session.Status != SessionStatus.Pending ||
        session.ExpiresAtUnixMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
    {
        return Results.Conflict(new { message = "Permintaan sesi sudah kedaluwarsa atau sudah diproses." });
    }

    session.Status = request.Approved ? SessionStatus.Approved : SessionStatus.Rejected;
    session.DecidedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    if (request.TrustController)
    {
        session.TrustedAutoApproved = false;
        var existingGrant = await database.TrustedControllerGrants.AnyAsync(
            grant => grant.HostDeviceId == session.HostDeviceId &&
                grant.ControllerDeviceId == session.ControllerDeviceId,
            cancellationToken);
        if (!existingGrant)
        {
            database.TrustedControllerGrants.Add(new TrustedControllerGrant
            {
                HostDeviceId = session.HostDeviceId,
                ControllerDeviceId = session.ControllerDeviceId,
                GrantedAtUnixMs = session.DecidedAtUnixMs.Value,
            });
        }
    }

    await database.SaveChangesAsync(cancellationToken);
    return Results.Ok(new SessionResponse(
        session.Id,
        session.Status.ToString(),
        DateTimeOffset.FromUnixTimeMilliseconds(session.RequestedAtUnixMs),
        DateTimeOffset.FromUnixTimeMilliseconds(session.ExpiresAtUnixMs),
        session.TransferOnly));
});

api.MapPost("/sessions/{sessionId:guid}/trust", async (
    Guid sessionId,
    string fingerprint,
    TrustSessionRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var hostFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId &&
            entry.HostDevice.Fingerprint == hostFingerprint,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }

    var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    if (session.Status != SessionStatus.Approved ||
        session.ExpiresAtUnixMs <= nowUnixMs)
    {
        return Results.Conflict(new { message = "Sesi tidak aktif sehingga Controller tidak dapat dipercaya." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan izin tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var resource = $"{session.Id:N}|trust|{hostFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            session.HostDevice.PublicKey,
            challenge,
            "session-trust",
            resource,
            signature))
    {
        return Results.Unauthorized();
    }

    var grant = await database.TrustedControllerGrants.FirstOrDefaultAsync(
        entry => entry.HostDeviceId == session.HostDeviceId &&
            entry.ControllerDeviceId == session.ControllerDeviceId,
        cancellationToken);
    if (grant is null)
    {
        grant = new TrustedControllerGrant
        {
            HostDeviceId = session.HostDeviceId,
            ControllerDeviceId = session.ControllerDeviceId,
            GrantedAtUnixMs = nowUnixMs,
        };
        database.TrustedControllerGrants.Add(grant);
        await database.SaveChangesAsync(cancellationToken);
    }

    return Results.Ok(new TrustedControllerResponse(
        session.ControllerDevice.Name,
        session.ControllerDevice.Fingerprint,
        grant.GrantedAtUnixMs));
});

api.MapGet("/sessions/{sessionId:guid}", async (
    Guid sessionId,
    HttpContext context,
    RemoteDbContext database,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var session = await database.Sessions
        .Where(entry => entry.Id == sessionId &&
            (entry.HostDevice.UserId == userId || entry.ControllerDevice.UserId == userId))
        .Select(entry => new SessionResponse(
            entry.Id,
            entry.Status.ToString(),
            DateTimeOffset.FromUnixTimeMilliseconds(entry.RequestedAtUnixMs),
            DateTimeOffset.FromUnixTimeMilliseconds(entry.ExpiresAtUnixMs),
            entry.TransferOnly))
        .FirstOrDefaultAsync(cancellationToken);
    return session is null ? Results.NotFound() : Results.Ok(session);
});

api.MapPost("/sessions/{sessionId:guid}/end", async (
    Guid sessionId,
    string fingerprint,
    EndSessionRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }
    if (request.Role is not ("host" or "controller"))
    {
        return Results.BadRequest(new { message = "Peran perangkat tidak valid." });
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }

    var device = request.Role == "host" ? session.HostDevice : session.ControllerDevice;
    if (!string.Equals(device.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan penghentian sesi tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var resource = $"{session.Id:N}|{request.Role}|{normalizedFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(device.PublicKey, challenge, "session-end", resource, signature))
    {
        return Results.Unauthorized();
    }
    if (session.Status == SessionStatus.Approved)
    {
        await SessionLifecycle.EndApprovedAsync(database, session, screenRelay, cancellationToken);
    }
    else if (session.Status == SessionStatus.Pending)
    {
        session.Status = SessionStatus.Ended;
        session.DecidedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await database.SaveChangesAsync(cancellationToken);
    }

    return Results.Ok(new SessionResponse(
        session.Id,
        session.Status.ToString(),
        DateTimeOffset.FromUnixTimeMilliseconds(session.RequestedAtUnixMs),
        DateTimeOffset.FromUnixTimeMilliseconds(session.ExpiresAtUnixMs),
        session.TransferOnly));
});

api.MapPost("/sessions/{sessionId:guid}/direct-endpoint", async (
    Guid sessionId,
    string fingerprint,
    RegisterDirectEndpointRequest request,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.Status == SessionStatus.Approved &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }
    if (!string.Equals(session.HostDevice.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    if (request.Candidates is not { Count: > 0 and <= 8 } candidates)
    {
        return Results.BadRequest(new { message = "Kandidat koneksi langsung tidak valid." });
    }

    var normalizedCandidates = new List<DirectEndpointCandidateRequest>(candidates.Count);
    foreach (var candidate in candidates)
    {
        if (candidate is null ||
            string.IsNullOrWhiteSpace(candidate.Host) ||
            candidate.Host.Length > 64 ||
            !IPAddress.TryParse(candidate.Host, out _) ||
            candidate.Port is < 1 or > 65535)
        {
            return Results.BadRequest(new { message = "Alamat koneksi langsung tidak valid." });
        }

        normalizedCandidates.Add(new DirectEndpointCandidateRequest(candidate.Host, candidate.Port));
    }

    var certificateFingerprint = request.CertificateFingerprint?.Trim().ToLowerInvariant();
    if (certificateFingerprint is not { Length: 64 } ||
        !certificateFingerprint.All(Uri.IsHexDigit))
    {
        return Results.BadRequest(new { message = "Sidik sertifikat koneksi langsung tidak valid." });
    }

    var key = request.Key?.Trim();
    if (key is not { Length: >= 32 and <= 128 } ||
        !key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
    {
        return Results.BadRequest(new { message = "Kunci koneksi langsung tidak valid." });
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.Signature ?? string.Empty);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan koneksi langsung tidak valid." });
    }

    var challenge = challenges.Consume(request.ChallengeId, userId);
    var resource = $"{session.Id:N}|host|{normalizedFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            session.HostDevice.PublicKey,
            challenge,
            "direct-register",
            resource,
            signature))
    {
        return Results.Unauthorized();
    }

    screenRelay.RegisterDirectEndpoint(
        session.Id,
        new DirectEndpointRegistration(normalizedCandidates, certificateFingerprint, key));
    return Results.NoContent();
});

api.MapGet("/sessions/{sessionId:guid}/direct-endpoint", async (
    Guid sessionId,
    string role,
    string fingerprint,
    Guid challengeId,
    string signature,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }
    if (role != "controller")
    {
        return Results.BadRequest(new { message = "Peran perangkat tidak valid." });
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.Status == SessionStatus.Approved &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }
    if (!string.Equals(session.ControllerDevice.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    byte[] proofSignature;
    try
    {
        proofSignature = Convert.FromBase64String(signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan koneksi langsung tidak valid." });
    }

    var challenge = challenges.Consume(challengeId, userId);
    var resource = $"{session.Id:N}|controller|{normalizedFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            session.ControllerDevice.PublicKey,
            challenge,
            "direct-lookup",
            resource,
            proofSignature))
    {
        return Results.Unauthorized();
    }

    var endpoint = screenRelay.GetDirectEndpoint(session.Id);
    return endpoint is null ? Results.NotFound() : Results.Ok(endpoint);
});

api.MapGet("/sessions/{sessionId:guid}/direct-endpoint/status", async (
    Guid sessionId,
    string fingerprint,
    HttpContext context,
    RemoteDbContext database,
    ScreenRelay screenRelay,
    CancellationToken cancellationToken) =>
{
    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.Status == SessionStatus.Approved &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }
    if (!string.Equals(session.ControllerDevice.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(new DirectEndpointStatusResponse(screenRelay.GetDirectEndpoint(session.Id) is not null));
});

api.MapGet("/sessions/{sessionId:guid}/screen", async (
    Guid sessionId,
    string role,
    string fingerprint,
    Guid challengeId,
    string signature,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    ILogger<ScreenRelay> logger,
    CancellationToken cancellationToken) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        return Results.BadRequest(new { message = "Koneksi layar harus menggunakan WebSocket." });
    }
    if (role is not ("host" or "controller"))
    {
        return Results.BadRequest(new { message = "Peran perangkat tidak valid." });
    }

    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.Status == SessionStatus.Approved &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }
    if (session.TransferOnly)
    {
        return Results.BadRequest(new { message = "Sesi transfer file tidak mendukung layar." });
    }

    var device = role == "host" ? session.HostDevice : session.ControllerDevice;
    if (!string.Equals(device.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }
    device.LastSeenAt = DateTimeOffset.UtcNow;
    await database.SaveChangesAsync(cancellationToken);

    byte[] proofSignature;
    try
    {
        proofSignature = Convert.FromBase64String(signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan koneksi layar tidak valid." });
    }

    var challenge = challenges.Consume(challengeId, userId);
    var resource = $"{session.Id:N}|{role}|{normalizedFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            device.PublicKey,
            challenge,
            "screen-connect",
            resource,
            proofSignature))
    {
        return Results.Unauthorized();
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var joined = true;
    var relayPaired = false;
    logger.LogInformation(
        "Screen endpoint connected: session {SessionId}, role {Role}.",
        session.Id,
        role);
    try
    {
        await screenRelay.JoinAsync(
            session.Id,
            role,
            socket,
            cancellationToken,
            session.AutoControl,
            onPaired: () => relayPaired = true);
    }
    catch (InvalidOperationException ex)
    {
        joined = false;
        logger.LogInformation(
            "Duplicate screen endpoint join rejected: session {SessionId}, role {Role}: {Message}",
            session.Id,
            role,
            ex.Message);
        if (socket.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await socket.CloseAsync(
                System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation,
                "A session endpoint is already connected.",
                CancellationToken.None);
        }
    }
    catch (System.Net.WebSockets.WebSocketException ex)
    {
        logger.LogInformation(ex, "Screen relay ended for session {SessionId}.", sessionId);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        logger.LogDebug("Screen relay request ended for session {SessionId}.", sessionId);
    }
    finally
    {
        logger.LogInformation(
            "Screen endpoint closed: session {SessionId}, role {Role}, joined {Joined}, relayPaired {RelayPaired}.",
            session.Id,
            role,
            joined,
            relayPaired);
        // A Host may open the relay as a fallback while advertising a direct
        // listener, then abandon the relay before a Controller ever joins it.
        // Only a paired relay session owns the session's lifetime.
        if (joined && relayPaired)
        {
            await SessionLifecycle.EndApprovedAsync(database, session, screenRelay, CancellationToken.None);
        }
    }
    return Results.Empty;
});

api.MapGet("/sessions/{sessionId:guid}/data", async (
    Guid sessionId,
    string role,
    string fingerprint,
    Guid challengeId,
    string signature,
    HttpContext context,
    RemoteDbContext database,
    DeviceProofChallengeStore challenges,
    ScreenRelay screenRelay,
    ILogger<ScreenRelay> logger,
    CancellationToken cancellationToken) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        return Results.BadRequest(new { message = "Kanal data harus menggunakan WebSocket." });
    }
    if (role is not ("host" or "controller"))
    {
        return Results.BadRequest(new { message = "Peran perangkat tidak valid." });
    }

    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var normalizedFingerprint = fingerprint.Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
    var session = await database.Sessions
        .Include(entry => entry.HostDevice)
        .Include(entry => entry.ControllerDevice)
        .FirstOrDefaultAsync(entry =>
            entry.Id == sessionId &&
            entry.Status == SessionStatus.Approved &&
            entry.HostDevice.UserId == userId &&
            entry.ControllerDevice.UserId == userId,
            cancellationToken);
    if (session is null)
    {
        return Results.NotFound();
    }

    var device = role == "host" ? session.HostDevice : session.ControllerDevice;
    if (!string.Equals(device.Fingerprint, normalizedFingerprint, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }
    device.LastSeenAt = DateTimeOffset.UtcNow;
    await database.SaveChangesAsync(cancellationToken);

    byte[] proofSignature;
    try
    {
        proofSignature = Convert.FromBase64String(signature);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { message = "Tanda tangan kanal data tidak valid." });
    }

    var challenge = challenges.Consume(challengeId, userId);
    var resource = $"{session.Id:N}|{role}|{normalizedFingerprint}";
    if (challenge is null ||
        !DeviceProof.Verify(
            device.PublicKey,
            challenge,
            "data-connect",
            resource,
            proofSignature))
    {
        return Results.Unauthorized();
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    logger.LogInformation(
        "Data endpoint connected: session {SessionId}, role {Role}.",
        session.Id,
        role);
    try
    {
        // Terminal access reuses the data channel, but only same-account
        // full-control sessions between two different PCs are eligible.
        var allowTerminal =
            !session.TransferOnly &&
            session.AutoControl &&
            session.ControllerRequestedFullAccess;
        await screenRelay.JoinDataAsync(session.Id, role, socket, cancellationToken, allowTerminal);
    }
    catch (InvalidOperationException ex)
    {
        logger.LogInformation(
            "Duplicate data endpoint join rejected: session {SessionId}, role {Role}: {Message}",
            session.Id,
            role,
            ex.Message);
        if (socket.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await socket.CloseAsync(
                System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation,
                "A data endpoint is already connected.",
                CancellationToken.None);
        }
    }
    catch (System.Net.WebSockets.WebSocketException ex)
    {
        logger.LogInformation(ex, "Data relay ended for session {SessionId}.", sessionId);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        logger.LogDebug("Data relay request ended for session {SessionId}.", sessionId);
    }
    finally
    {
        logger.LogInformation(
            "Data endpoint closed: session {SessionId}, role {Role}.",
            session.Id,
            role);
    }

    return Results.Empty;
});

app.MapGet("/health", () => Results.Ok(new { status = "ready" }));

app.Run();

static bool IsValidPkceCodeVerifier(string? verifier) =>
    verifier is { Length: >= 43 and <= 128 } &&
    verifier.All(character =>
        char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~');

public partial class Program { }
