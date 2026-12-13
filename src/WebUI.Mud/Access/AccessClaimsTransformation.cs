using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>
/// Adds the user's snapshot as <see cref="AccessClaims"/> to the cookie principal, so the serialized authentication
/// state carries it to the WebAssembly client. Server checks still resolve a fresh snapshot.
/// </summary>
/// <remarks>
/// Endpoints with <see cref="SkipAccessClaimsMetadata"/> (public info screens, static assets) never read the user's
/// grants, so a signed-in browser on them costs no Access call. A failure to load the snapshot leaves the principal
/// without access claims (no grants) instead of failing the request.
/// </remarks>
public sealed class AccessClaimsTransformation(
    IAccessSnapshotResolver resolver,
    IHttpContextAccessor accessor,
    ILogger<AccessClaimsTransformation> logger) : IClaimsTransformation
{
    private const string MarkerType = "velotime_access_loaded";

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } || principal.HasClaim(c => c.Type == MarkerType))
            return principal;
        if (accessor.HttpContext?.GetEndpoint()?.Metadata.GetMetadata<SkipAccessClaimsMetadata>() is not null)
            return principal;
        AccessSnapshotDTO snapshot;
        try
        {
            snapshot = await resolver.GetAsync(principal, accessor.HttpContext?.RequestAborted ?? CancellationToken.None);
        }
        catch (Exception exception) when (accessor.HttpContext?.RequestAborted.IsCancellationRequested != true)
        {
            logger.LogWarning(exception, "Access snapshot lookup failed; the request carries on without access claims.");
            snapshot = AdministrationAuthorization.RealmSnapshot(principal);
        }
        var clone = principal.Clone();
        var target = (ClaimsIdentity)clone.Identity!;
        foreach (var claim in target.FindAll(AccessClaims.ClaimType).ToList()) target.RemoveClaim(claim);
        target.AddClaims(AccessClaims.ToClaims(snapshot));
        target.AddClaim(new Claim(MarkerType, "1"));
        return clone;
    }
}

/// <summary>
/// Endpoint metadata: the endpoint never uses the user's Access grants, so <see cref="AccessClaimsTransformation"/>
/// does not load them. Put it on anonymous endpoints only.
/// </summary>
public sealed class SkipAccessClaimsMetadata
{
    public static readonly SkipAccessClaimsMetadata Instance = new();
}
