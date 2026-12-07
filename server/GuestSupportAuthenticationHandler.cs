using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace NexaRemote.Server;

public sealed class GuestSupportAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Context.Items.ContainsKey(GuestSupportOwner.RequestMarker))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var ticket = new AuthenticationTicket(
            GuestSupportOwner.CreatePrincipal(),
            Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
