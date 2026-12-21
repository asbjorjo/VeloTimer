using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Api.Endpoints;

/// <summary>
/// Facility scope checks for Timing (api/access-contract.md "Facility scope (phase 2)"). An installation is scoped by its
/// current facility assignment; unassigned and unknown installations are scoped to the platform.
/// </summary>
internal static class TimingAccess
{
    public static readonly string[] ViewPermissions = [AccessPermissions.TimingView, AccessPermissions.TimingManage];

    /// <summary>The scope of a facility id; <see cref="Guid.Empty"/> or null (unassigned) is the platform.</summary>
    public static AccessScope ScopeOf(Guid? facilityId) =>
        facilityId is { } id && id != Guid.Empty ? AccessScope.Facility(id) : AccessScope.Platform;

    /// <summary>The installation's current facility scope, or the platform when it is unassigned or does not exist.</summary>
    public static async Task<AccessScope> InstallationScopeAsync(TimingDbContext storage, Guid installationId, CancellationToken cancellationToken)
    {
        var facility = await storage.Set<Installation>().AsNoTracking().Where(i => i.Id == installationId)
            .Select(i => (Guid?)i.Facility).SingleOrDefaultAsync(cancellationToken);
        return ScopeOf(facility);
    }

    /// <summary>Whether the caller holds <c>timing.manage</c> on the installation's current facility (or the platform).</summary>
    public static async Task<bool> CanManageInstallationAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, TimingDbContext storage,
        Guid installationId, CancellationToken cancellationToken)
    {
        var scope = await InstallationScopeAsync(storage, installationId, cancellationToken);
        return (await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.TimingManage, scope);
    }

    /// <summary>Whether the caller holds <c>timing.view</c> or <c>timing.manage</c> on the installation's current facility.</summary>
    public static async Task<bool> CanViewInstallationAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, TimingDbContext storage,
        Guid installationId, CancellationToken cancellationToken)
    {
        var scope = await InstallationScopeAsync(storage, installationId, cancellationToken);
        return (await access.GetAsync(user, cancellationToken)).HasAnyOf(scope, ViewPermissions);
    }

    /// <summary>
    /// Whether the caller may save <paramref name="installationId"/> (null: create) with <paramref name="newFacilityId"/>
    /// from <paramref name="validFromUtc"/>, or over its whole history with <paramref name="allHistory"/>. It needs <c>timing.manage</c> on the current facility and on the new one
    /// (unassigned is the platform). A back-dated change also rewrites the history of every assignment that overlaps the
    /// effective date, so it needs <c>timing.manage</c> on each of those facilities as well.
    /// </summary>
    public static async Task<bool> CanSaveInstallationAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, TimingDbContext storage,
        Guid? installationId, Guid? newFacilityId, DateTime? validFromUtc, bool allHistory, CancellationToken cancellationToken)
    {
        var snapshot = await access.GetAsync(user, cancellationToken);
        List<AccessScope> scopes = [ScopeOf(newFacilityId)];
        if (installationId is { } id)
        {
            var current = await storage.Set<Installation>().AsNoTracking().Where(i => i.Id == id)
                .Select(i => (Guid?)i.Facility).SingleOrDefaultAsync(cancellationToken);
            // An unknown installation answers 404 from the service; only the target facility matters then.
            if (current is not null)
            {
                scopes.Add(ScopeOf(current));
                if (allHistory || validFromUtc is not null)
                {
                    var assignments = storage.Set<InstallationFacilityAssignment>().AsNoTracking().Where(a => a.InstallationId == id);
                    if (!allHistory && validFromUtc is { } from)
                    {
                        var fromUtc = InstallationFacilityService.Utc(from);
                        assignments = assignments.Where(a => a.ValidToUtc == null || a.ValidToUtc > fromUtc);
                    }
                    var overlapped = await assignments.Select(a => a.FacilityId).Distinct().ToListAsync(cancellationToken);
                    scopes.AddRange(overlapped.Select(facility => ScopeOf(facility)));
                }
            }
        }
        return scopes.Distinct().All(scope => snapshot.Has(AccessPermissions.TimingManage, scope));
    }

    /// <summary>
    /// The facilities on which the caller holds any of <paramref name="permissions"/>, or null when a platform entry
    /// covers every facility (and unassigned installations).
    /// </summary>
    public static IReadOnlyList<Guid>? FacilitiesWithAny(AccessSnapshotDTO snapshot, params string[] permissions)
    {
        var union = new HashSet<Guid>();
        foreach (var permission in permissions)
        {
            if (snapshot.ObjectsWith(permission, AccessObjectTypes.Facility) is not { } facilities) return null;
            union.UnionWith(facilities);
        }
        return union.ToList();
    }
}

/// <summary>
/// Object check for routes keyed by an installation id: 403 unless the caller holds the permission on the
/// installation's current facility (the platform for unassigned and unknown installations).
/// </summary>
internal sealed class InstallationAccessFilter(string routeKey, bool manage) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.RouteValues[routeKey]?.ToString() is not { } raw || !Guid.TryParse(raw, out var id))
            return Results.NotFound();
        var services = http.RequestServices;
        var access = services.GetRequiredService<IAccessSnapshotResolver>();
        var storage = services.GetRequiredService<TimingDbContext>();
        var allowed = manage
            ? await TimingAccess.CanManageInstallationAsync(http.User, access, storage, id, http.RequestAborted)
            : await TimingAccess.CanViewInstallationAsync(http.User, access, storage, id, http.RequestAborted);
        return allowed ? await next(context) : Results.Forbid();
    }
}

internal static class InstallationAccessFilterExtensions
{
    /// <summary>Requires <c>timing.manage</c> on the installation in route value <paramref name="routeKey"/>.</summary>
    public static RouteHandlerBuilder RequireInstallationManage(this RouteHandlerBuilder builder, string routeKey = "id") =>
        builder.AddEndpointFilter(new InstallationAccessFilter(routeKey, manage: true)).Produces(StatusCodes.Status403Forbidden);

    /// <summary>Requires <c>timing.view</c> or <c>timing.manage</c> on the installation in route value <paramref name="routeKey"/>.</summary>
    public static RouteHandlerBuilder RequireInstallationView(this RouteHandlerBuilder builder, string routeKey = "id") =>
        builder.AddEndpointFilter(new InstallationAccessFilter(routeKey, manage: false)).Produces(StatusCodes.Status403Forbidden);
}
