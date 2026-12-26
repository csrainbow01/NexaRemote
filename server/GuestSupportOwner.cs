using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace NexaRemote.Server;

public static class GuestSupportOwner
{
    public const string UserId = "nexa-remote-guest-owner";
    public const string Email = "guest-owner@nexa.invalid";
    public const string RequestMarker = "NexaRemote.GuestSupportRequest";
    public const string AuthenticationScheme = "NexaRemoteGuest";

    public static async Task EnsureExistsAsync(UserManager<IdentityUser> userManager)
    {
        var existing = await userManager.FindByIdAsync(UserId);
        if (existing is not null)
        {
            return;
        }

        if (await userManager.FindByEmailAsync(Email) is not null)
        {
            throw new InvalidOperationException("The guest support owner email is already in use.");
        }

        var user = new IdentityUser
        {
            Id = UserId,
            UserName = Email,
            Email = Email,
            EmailConfirmed = true,
        };
        var result = await userManager.CreateAsync(user);
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"Could not initialize guest support: {errors}");
        }
    }

    public static bool TryRewriteRequest(
        PathString requestPath,
        string method,
        out PathString rewrittenPath)
    {
        rewrittenPath = default;
        var segments = (requestPath.Value ?? "")
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 3 ||
            !EqualsSegment(segments[0], "api") ||
            !EqualsSegment(segments[1], "guest"))
        {
            return false;
        }

        var route = segments.Skip(2).ToArray();
        var isAllowed = method.ToUpperInvariant() switch
        {
            "POST" => IsPostRoute(route),
            "GET" => IsGetRoute(route),
            _ => false,
        };
        if (!isAllowed)
        {
            return false;
        }

        rewrittenPath = new PathString($"/api/{string.Join('/', route)}");
        return true;
    }

    public static ClaimsPrincipal CreatePrincipal() => new(
        new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, UserId)],
            authenticationType: "NexaRemoteGuest"));

    private static bool IsPostRoute(string[] route)
    {
        if (route.Length == 1)
        {
            return EqualsSegment(route[0], "challenges") ||
                EqualsSegment(route[0], "devices");
        }

        if (route.Length == 2 && EqualsSegment(route[0], "sessions"))
        {
            return EqualsSegment(route[1], "support");
        }

        if (route.Length == 3 && EqualsSegment(route[0], "sessions") && Guid.TryParse(route[1], out _))
        {
            return EqualsSegment(route[2], "end") ||
                EqualsSegment(route[2], "direct-endpoint");
        }

        if (route.Length == 3 &&
            EqualsSegment(route[0], "devices") &&
            Guid.TryParse(route[1], out _))
        {
            return EqualsSegment(route[2], "support");
        }

        return route.Length == 4 &&
            EqualsSegment(route[0], "devices") &&
            Guid.TryParse(route[1], out _) &&
            EqualsSegment(route[2], "verification-code") &&
            EqualsSegment(route[3], "refresh");
    }

    private static bool IsGetRoute(string[] route)
    {
        if (route.Length == 2 && EqualsSegment(route[0], "sessions"))
        {
            return EqualsSegment(route[1], "active") ||
                Guid.TryParse(route[1], out _);
        }

        if (route.Length == 3 && EqualsSegment(route[0], "devices"))
        {
            return Guid.TryParse(route[1], out _) &&
                EqualsSegment(route[2], "support");
        }

        return
            (route.Length == 3 &&
                EqualsSegment(route[0], "sessions") &&
                Guid.TryParse(route[1], out _) &&
                (EqualsSegment(route[2], "screen") ||
                    EqualsSegment(route[2], "data") ||
                    EqualsSegment(route[2], "direct-endpoint"))) ||
            (route.Length == 4 &&
                EqualsSegment(route[0], "sessions") &&
                Guid.TryParse(route[1], out _) &&
                EqualsSegment(route[2], "direct-endpoint") &&
                EqualsSegment(route[3], "status"));
    }

    private static bool EqualsSegment(string value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
}
