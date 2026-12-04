using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace VeloTime.Module.Facilities.Api.Test;

public sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "FacilitiesTest";
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.ContainsKey("X-Test-Anonymous")) return Task.FromResult(AuthenticateResult.NoResult());
        // X-Test-Grant: "{permission}|facility|{id}" adds a facility-scoped Access grant (LegacyTestAccess claim format).
        var grants = Request.Headers["X-Test-Grant"].Where(value => !string.IsNullOrEmpty(value))
            .Select(value => new Claim(VeloTime.Module.Access.Interface.AccessClaims.ClaimType, value!));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new
            {
                roles = new[] { Request.Headers["X-Test-Role"].FirstOrDefault() ?? "facilities-admin" }
            })),
            .. grants
        ], SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}