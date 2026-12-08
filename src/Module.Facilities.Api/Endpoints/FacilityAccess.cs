using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;

namespace VeloTime.Module.Facilities.Api.Endpoints;

/// <summary>
/// Object checks behind the Anywhere entry policies (api/access-contract.md "Facility scope (phase 2)"): the policy
/// opens the route when the permission is held on any facility, and the handler checks the facility it acts on.
/// </summary>
internal static class FacilityAccess
{
    /// <summary>Whether the caller holds any of <paramref name="permissions"/> on the facility; null (unknown facility) needs the platform.</summary>
    public static async Task<bool> AllowsAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid? facilityId,
        CancellationToken cancellationToken, params string[] permissions)
    {
        var snapshot = await access.GetAsync(user, cancellationToken);
        var scope = facilityId is { } id ? AccessScope.Facility(id) : AccessScope.Platform;
        return snapshot.HasAnyOf(scope, permissions);
    }

    public static Task<bool> ManagesAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid? facilityId,
        CancellationToken cancellationToken) =>
        AllowsAsync(user, access, facilityId, cancellationToken, AccessPermissions.FacilityManage);

    /// <summary>Timing links may be changed by facility or timing managers of the coursepoint's facility.</summary>
    public static Task<bool> LinksTimingAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid? facilityId,
        CancellationToken cancellationToken) =>
        AllowsAsync(user, access, facilityId, cancellationToken, AccessPermissions.FacilityManage, AccessPermissions.TimingManage);

    public static ProblemHttpResult Forbidden(string detail) =>
        TypedResults.Problem(detail: detail, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Route filter for <c>/facility/{facilityId}/...</c>: facility.manage on that facility.</summary>
    public static async ValueTask<object?> RequireFacilityManage(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        Guid? facilityId = Guid.TryParse(http.GetRouteValue("facilityId")?.ToString(), out var id) ? id : null;
        if (!await ManagesAsync(http.User, http.RequestServices.GetRequiredService<IAccessSnapshotResolver>(), facilityId, http.RequestAborted))
            return Forbidden("Changing a facility's course layouts or sport needs facility.manage on the facility.");
        return await next(context);
    }

    /// <summary>
    /// Route filter for <c>/coursepoint/{id}/timing-*</c>: facility.manage or timing.manage on the coursepoint's facility
    /// (from its layouts' segments). A coursepoint in no layout has no facility, so it needs the platform.
    /// </summary>
    public static async ValueTask<object?> RequireCoursePointTimingLink(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        Guid? facilityId = null;
        if (Guid.TryParse(http.GetRouteValue("id")?.ToString(), out var pointId))
            facilityId = await CoursePointFacilityAsync(http.RequestServices.GetRequiredService<Storage.FacilityDbContext>(), pointId,
                http.RequestAborted);
        if (!await LinksTimingAsync(http.User, http.RequestServices.GetRequiredService<IAccessSnapshotResolver>(), facilityId, http.RequestAborted))
            return Forbidden("Timing links need facility.manage or timing.manage on the coursepoint's facility.");
        return await next(context);
    }

    public static Task<Guid?> CoursePointFacilityAsync(Storage.FacilityDbContext storage, Guid id, CancellationToken cancellationToken) =>
        storage.Set<Model.CourseSegment>()
            .Where(segment => segment.Start.Id == id || segment.End.Id == id).Select(segment => (Guid?)segment.Revision.CourseLayout.FacilityId)
            .Distinct().SingleOrDefaultAsync(cancellationToken);
}
