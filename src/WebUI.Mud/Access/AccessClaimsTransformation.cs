using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// Adds the user's snapshot as <see cref="AccessClaims"/> to the cookie principal, so the serialized authentication
/// state carries it to the WebAssembly client. Server checks still resolve a fresh snapshot.
/// </summary>
public sealed class AccessClaimsTransformation(IAccessSnapshotResolver resolver) : IClaimsTransformation
{
    private const string MarkerType = "velotime_access_loaded";

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity || principal.HasClaim(c => c.Type == MarkerType))
            return principal;
        var snapshot = await resolver.GetAsync(principal, CancellationToken.None);
        var clone = principal.Clone();
        var target = (ClaimsIdentity)clone.Identity!;
        foreach (var claim in target.FindAll(AccessClaims.ClaimType).ToList()) target.RemoveClaim(claim);
        target.AddClaims(AccessClaims.ToClaims(snapshot));
        target.AddClaim(new Claim(MarkerType, "1"));
        return clone;
    }
}
