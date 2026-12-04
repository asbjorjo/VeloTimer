using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using VeloTime.Module.Access.Interface;

namespace VeloTime.WebUI.Mud.Client;

/// <summary>
/// Which facilities the signed-in user may pick on an admin page, read from the serialized <see cref="AccessClaims"/>
/// (api/access-contract.md "Facility scope (phase 2)"). It only decides what pickers and buttons offer; every server
/// route checks the facility again.
/// </summary>
public sealed class FacilityAccess
{
    private readonly AccessSnapshotDTO _snapshot;

    private FacilityAccess(AccessSnapshotDTO snapshot) => _snapshot = snapshot;

    public static FacilityAccess For(ClaimsPrincipal? user) =>
        new(user is null ? new AccessSnapshotDTO() : AccessClaims.FromClaims(user));

    /// <summary>The access of the cascaded user; no authentication state offers nothing.</summary>
    public static async Task<FacilityAccess> ForAsync(Task<AuthenticationState>? state) =>
        For(state is null ? null : (await state).User);

    /// <summary>
    /// The facilities on which the user holds any of <paramref name="permissions"/>, or null when a platform grant
    /// covers every facility.
    /// </summary>
    public IReadOnlySet<Guid>? Facilities(params string[] permissions)
    {
        var union = new HashSet<Guid>();
        foreach (var permission in permissions)
        {
            if (_snapshot.ObjectsWith(permission, AccessObjectTypes.Facility) is not { } facilities) return null;
            union.UnionWith(facilities);
        }
        return union;
    }

    /// <summary>The items whose facility the user holds any of <paramref name="permissions"/> on.</summary>
    public IReadOnlyList<T> Filter<T>(IEnumerable<T> items, Func<T, Guid> facilityId, params string[] permissions) =>
        Facilities(permissions) is { } permitted ? items.Where(item => permitted.Contains(facilityId(item))).ToList() : items.ToList();

    /// <summary>Whether the user holds <paramref name="permission"/> on the platform (creating, deleting, unassigned objects).</summary>
    public bool OnPlatform(string permission) => _snapshot.Has(permission, AccessScope.Platform);

    /// <summary>Whether the user holds <paramref name="permission"/> on <paramref name="facilityId"/> (or the platform).</summary>
    public bool OnFacility(string permission, Guid facilityId) => _snapshot.Has(permission, AccessScope.Facility(facilityId));

    /// <summary>Whether the named shared policy (<see cref="AccessPolicies"/>) is satisfied.</summary>
    public bool Satisfies(string policy) => AccessPolicies.Find(policy)?.IsSatisfiedBy(_snapshot) == true;
}
