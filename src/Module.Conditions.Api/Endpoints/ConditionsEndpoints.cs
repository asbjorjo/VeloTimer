using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Frost;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Conditions.Api.Endpoints;

/// <summary>
/// Public reads of current conditions (api/conditions-contract.md). Only facilities with Website in effect are shown:
/// one that is not answers 402, as Statistics does; batch reads leave it out. Facility admins read the status and history
/// of their facilities through the admin routes.
/// </summary>
public static class ConditionsEndpoints
{
    public static IEndpointRouteBuilder MapConditionsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").WithTags("Conditions").AllowAnonymous();
        group.MapGet(ConditionsRoutes.FacilityCurrent, Current).WithName("GetFacilityConditions")
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        group.MapGet(ConditionsRoutes.FacilitiesCurrent, CurrentMany).WithName("ListFacilityConditions")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        group.MapGet(ConditionsRoutes.FacilityHistory, History).WithName("GetFacilityConditionsHistory")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);

        // Facility admins: Facilities.Admin is the entry gate; each handler checks facility.manage on the facility. No
        // subscription gate, so an admin sees the conditions of a facility that does not publish them yet.
        var admin = app.MapGroup("").WithTags("ConditionsAdmin").RequireAuthorization(AccessPolicies.Facilities);
        admin.MapGet(ConditionsRoutes.AdminFacility, Status).WithName("GetFacilityConditionsStatus")
            .Produces(StatusCodes.Status403Forbidden);
        admin.MapGet(ConditionsRoutes.AdminFacilityHistory, AdminHistory).WithName("GetFacilityConditionsAdminHistory")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);
        admin.MapPost(ConditionsRoutes.AdminFacilityObservations, StartObservations).WithName("StartFacilityObservations")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status403Forbidden);
        return app;
    }

    private static async Task<Results<Ok<FacilityConditionsHistoryDTO>, NotFound, ProblemHttpResult>> History(Guid facilityId,
        [FromQuery] string? bucket, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        FacilityConditionsHistory history, IFacilityVisibility visibility, TimeProvider clock, ILoggerFactory logs,
        CancellationToken cancellationToken)
    {
        if (!(await VisibleAsync(visibility, clock, logs, cancellationToken)).Contains(facilityId))
            return Inactive();
        if (Range(bucket, from, to, clock) is not { } range) return BadRange();
        var facility = await history.FacilityAsync(facilityId, cancellationToken);
        if (facility is null || facility.ConditionsOff) return TypedResults.NotFound();
        return TypedResults.Ok(await history.ReadAsync(facility, range.Bucket, range.From, range.To, cancellationToken));
    }

    private static async Task<Results<Ok<FacilityConditionsStatusDTO>, NotFound, ForbidHttpResult>> Status(Guid facilityId,
        ClaimsPrincipal user, IAccessSnapshotResolver access, FacilityConditionsHistory history, HttpContext http,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        var facility = await history.FacilityAsync(facilityId, cancellationToken);
        return facility is null ? TypedResults.NotFound() : TypedResults.Ok(await history.StatusAsync(facility, cancellationToken));
    }

    private static async Task<Results<Ok<FacilityConditionsHistoryDTO>, NotFound, ForbidHttpResult, ProblemHttpResult>> AdminHistory(
        Guid facilityId, [FromQuery] string? bucket, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        ClaimsPrincipal user, IAccessSnapshotResolver access, FacilityConditionsHistory history, TimeProvider clock,
        HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        if (Range(bucket, from, to, clock) is not { } range) return BadRange();
        // The switch only hides conditions from riders: admins still see what has been stored.
        var facility = await history.FacilityAsync(facilityId, cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        return TypedResults.Ok(await history.ReadAsync(facility, range.Bucket, range.From, range.To, cancellationToken));
    }

    /// <summary>
    /// Starts fetching station observations from <see cref="ObservationBackfillRequest.From"/>: the worker fetches a month at
    /// a time up to now and then keeps following. 409 when Frost is not configured, the facility has no pin, or its
    /// conditions are switched off.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ForbidHttpResult, ProblemHttpResult>> StartObservations(Guid facilityId,
        ObservationBackfillRequest request, ClaimsPrincipal user, IAccessSnapshotResolver access, FacilityConditionsHistory history,
        FrostFetcher frost, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        var facility = await history.FacilityAsync(facilityId, cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        var now = clock.GetUtcNow();
        if (request.From >= now || request.From < now - ConditionsRoutes.MaximumBackfill)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Start in the past, at most {ConditionsRoutes.MaximumBackfill.TotalDays / 366:0} years back.");
        if (!frost.Available(facility))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
                detail: "Observations need Frost configured on the server, a map pin, and conditions switched on for the facility.",
                extensions: new Dictionary<string, object?> { ["code"] = "conditions.observations_unavailable" });
        await frost.StartAsync(facility, request.From, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The bucket and range asked for: hours over the last 30 days, or days over the last year, by default. Null when
    /// the bucket is unknown, the range is empty or longer than the bucket allows.
    /// </summary>
    public static (ConditionsBucket Bucket, DateTimeOffset From, DateTimeOffset To)? Range(string? bucket, DateTimeOffset? from,
        DateTimeOffset? to, TimeProvider clock)
    {
        ConditionsBucket kind;
        if (string.IsNullOrEmpty(bucket) || bucket.Equals("hour", StringComparison.OrdinalIgnoreCase)) kind = ConditionsBucket.Hour;
        else if (bucket.Equals("day", StringComparison.OrdinalIgnoreCase)) kind = ConditionsBucket.Day;
        else return null;
        var end = (to ?? clock.GetUtcNow()).ToUniversalTime();
        var start = (from ?? end - (kind == ConditionsBucket.Hour ? TimeSpan.FromDays(30) : TimeSpan.FromDays(365))).ToUniversalTime();
        var longest = kind == ConditionsBucket.Hour ? ConditionsRoutes.MaximumHourRange : ConditionsRoutes.MaximumDayRange;
        return start < end && end - start <= longest ? (kind, start, end) : null;
    }

    private static ProblemHttpResult BadRange() => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
        detail: $"Use bucket hour or day, from before to, at most {ConditionsRoutes.MaximumHourRange.TotalDays:0} days of hours " +
                $"or {ConditionsRoutes.MaximumDayRange.TotalDays:0} days of days.");

    private static ProblemHttpResult Inactive() =>
        TypedResults.Problem(statusCode: StatusCodes.Status402PaymentRequired, title: "Facility subscription inactive",
            detail: "This facility's data is not published: its Website subscription is not active.",
            extensions: new Dictionary<string, object?> { ["code"] = "facility.subscription_inactive" });

    private static async Task<bool> ManagesAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid facilityId,
        CancellationToken cancellationToken) =>
        (await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.FacilityManage, AccessScope.Facility(facilityId));

    private static async Task<Results<Ok<FacilityConditionsDTO>, NotFound, ProblemHttpResult>> Current(Guid facilityId,
        FacilityConditionsReader reader, IFacilityVisibility visibility, TimeProvider clock, ILoggerFactory logs,
        CancellationToken cancellationToken)
    {
        if (!(await VisibleAsync(visibility, clock, logs, cancellationToken)).Contains(facilityId))
            return Inactive();
        var conditions = await reader.CurrentAsync([facilityId], cancellationToken);
        return conditions.Count == 1 ? TypedResults.Ok(conditions[0]) : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<List<FacilityConditionsDTO>>, ProblemHttpResult>> CurrentMany(
        [FromQuery(Name = "ids")] Guid[]? ids, FacilityConditionsReader reader, IFacilityVisibility visibility, TimeProvider clock,
        ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var requested = (ids ?? []).Distinct().ToList();
        if (requested.Count > ConditionsRoutes.MaximumBatch)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Ask for at most {ConditionsRoutes.MaximumBatch} facilities.");
        var visible = await VisibleAsync(visibility, clock, logs, cancellationToken);
        var allowed = requested.Where(visible.Contains).ToList();
        if (allowed.Count == 0) return TypedResults.Ok(new List<FacilityConditionsDTO>());
        return TypedResults.Ok((await reader.CurrentAsync(allowed, cancellationToken))
            .OrderBy(conditions => allowed.IndexOf(conditions.FacilityId)).ToList());
    }

    /// <summary>Facilities with Website in effect; none when the snapshot cannot be read (fails closed).</summary>
    private static async Task<HashSet<Guid>> VisibleAsync(IFacilityVisibility visibility, TimeProvider clock, ILoggerFactory logs,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await visibility.VisibleFacilitiesAsync(FacilityFeatures.Website, clock, cancellationToken)).ToHashSet();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logs.CreateLogger("VeloTime.Module.Conditions.Visibility")
                .LogWarning(exception, "Facility visibility could not be read; hiding every facility until it can.");
            return [];
        }
    }
}
