using System.Security.Claims;
using VeloTime.Module.Access.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>A rider the signed-in user coaches; <paramref name="Name"/> is null when the rider has no statistics profile.</summary>
public sealed record CoachedRider(Guid Id, string? Name);

/// <summary>
/// The riders the signed-in user coaches (api/access-contract.md "Coach access (phase 3)"), read from the
/// <c>velotime_access</c> claims. Hiding the switcher is presentation only: Statistics checks every rider read.
/// </summary>
public static class CoachedRiders
{
    public static IReadOnlyList<Guid> Ids(ClaimsPrincipal? user) =>
        user?.Identity?.IsAuthenticated == true ? AccessClaims.FromClaims(user).CoachedRiders() : [];

    /// <summary>
    /// Profile names for <paramref name="ids"/> (plus <paramref name="selected"/> when it is not among them), sorted by
    /// name. A missing profile or a failed lookup leaves the name empty; the list still works.
    /// </summary>
    public static async Task<IReadOnlyList<CoachedRider>> LoadAsync(IReadOnlyList<Guid> ids, Guid? selected, IRiderSessionService sessions,
        CancellationToken cancellationToken)
    {
        var all = selected is { } rider && !ids.Contains(rider) ? [.. ids, rider] : ids;
        var riders = await Task.WhenAll(all.Select(async id =>
        {
            try { return new CoachedRider(id, (await sessions.GetRiderProfileAsync(id, cancellationToken))?.ProfileName); }
            catch (HttpRequestException) { return new CoachedRider(id, null); }
        }));
        return riders.OrderBy(r => r.Name is null).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id).ToList();
    }
}
