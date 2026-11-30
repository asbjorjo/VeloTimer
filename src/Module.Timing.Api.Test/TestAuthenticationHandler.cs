using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace VeloTime.Module.Timing.Api.Test;

public sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TimingTest";
    public static readonly Guid DefaultOwnerId = Guid.Parse("00000000-0000-0000-0000-000000000123");

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.ContainsKey("X-Test-Anonymous")) return Task.FromResult(AuthenticateResult.NoResult());
        List<Claim> claims = [
            new Claim("sub", Request.Headers["X-Test-Subject"].FirstOrDefault() ?? DefaultOwnerId.ToString()),
            new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new
            {
                roles = new[] { Request.Headers["X-Test-Role"].FirstOrDefault() ?? "timing-admin" }
            }))
        ];
        // Facility-scoped grants: X-Test-Grant: "timing.view|{facilityId}" (repeatable).
        foreach (var grant in Request.Headers["X-Test-Grant"])
        {
            var parts = grant?.Split('|');
            if (parts is [var permission, var facility] && Guid.TryParse(facility, out var facilityId))
                claims.Add(VeloTime.TestSupport.LegacyTestAccess.FacilityGrant(permission, facilityId));
        }
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}