using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;

namespace VeloTime.Platform.Test;

/// <summary>
/// The signed-in user of a static page render, as the WebAssembly client sees it: the server's Access snapshot as
/// <see cref="AccessClaims"/>. Pages read it through the cascaded <see cref="AuthenticationState"/>.
/// </summary>
internal static class TestAccessRendering
{
    public static ClaimsPrincipal PlatformAdministrator() => User(new AccessSnapshotDTO { PlatformAdministrator = true });

    /// <summary>A user holding <paramref name="grants"/> on single facilities and nothing on the platform.</summary>
    public static ClaimsPrincipal FacilityUser(params (string Permission, Guid Facility)[] grants) => User(new AccessSnapshotDTO
    {
        Permissions = grants.Select(grant => new AccessPermissionEntry(grant.Permission, AccessObjectTypes.Facility, grant.Facility)).ToList()
    });

    public static ClaimsPrincipal User(AccessSnapshotDTO snapshot) =>
        new(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), .. AccessClaims.ToClaims(snapshot)], "test"));

    public static IServiceCollection AddTestAuthenticationState(this IServiceCollection services, ClaimsPrincipal user)
    {
        services.AddCascadingAuthenticationState();
        services.AddSingleton<AuthenticationStateProvider>(new FixedAuthenticationState(user));
        return services;
    }

    private sealed class FixedAuthenticationState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }
}
