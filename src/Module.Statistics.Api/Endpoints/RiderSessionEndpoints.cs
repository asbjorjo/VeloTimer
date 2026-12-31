using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The signed-in rider's own riding sessions (see docs/rider-sessions-plan.md). Every route reads the subject from
/// the token: a rider sees only sessions owned by them at their start, and only their own entries in them.
/// Sessions without a valid entry (warm-ups with samples only) are not listed. Quantities use SI units.
/// The <c>/riders/{riderId}</c> routes return the same data read-only for the rider themself or a coach holding
/// <c>rider.view</c> on that rider (api/access-contract.md "Coach access (phase 3)"); platform admins need a grant too.
/// </summary>
internal static class RiderSessionEndpoints
{
    internal const int MaxPageSize = 100;
    internal const int MaxSamples = 5000;
    internal const int MaxSelectedItems = 50;
    /// <summary>The most parts read for one Multi result (a 4000 m is 16 laps).</summary>
    internal const int MaxParts = 200;
    internal const int MaxTrendSessions = 100;
    /// <summary>A facility counts as the rider's for notices when they rode there within this many days (issue #213).</summary>
    internal const int RecentFacilityDays = 30;
    internal const int MaxRecentFacilities = 5;

    internal static void MapRiderSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/session-items", GetSelectedItems).WithName("GetOwnSessionItems")
            .WithSummary("Get the statistics items the signed-in rider shows on their session pages")
            .Produces<RiderSessionItemsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapPut("/session-items", SaveSelectedItems).WithName("SaveOwnSessionItems")
            .WithSummary($"Replace the statistics items the signed-in rider shows on their session pages (at most {MaxSelectedItems})")
            .Produces<RiderSessionItemsDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/items/{statisticsItemId:guid}/session-bests", Trend).WithName("GetOwnItemSessionTrend")
            .WithSummary($"Get the signed-in rider's best valid result for a statistics item in each of their latest sessions (at most {MaxTrendSessions}), oldest first; from/to keep sessions overlapping that range")
            .Produces<RiderItemTrendDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/items/{statisticsItemId:guid}/drop-off", DropOffTrend).WithName("GetOwnItemDropOffTrend")
            .WithSummary($"Get the signed-in rider's sprint drop-off for a statistics item in each of their latest sessions (at most {MaxTrendSessions}), oldest first; maxSeconds keeps only efforts up to that time; from/to keep sessions overlapping that range")
            .Produces<RiderDropOffTrendDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/recent-facilities", RecentFacilities).WithName("GetOwnRecentFacilities")
            .WithSummary($"List the facilities where the signed-in rider rode in the last {RecentFacilityDays} days, most recent first (at most {MaxRecentFacilities})")
            .Produces<RiderRecentFacilitiesDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        var sessions = me.MapGroup("/sessions");
        sessions.MapGet("", List).WithName("ListOwnRidingSessions")
            .WithSummary("List the signed-in rider's riding sessions with at least one valid result, newest first")
            .Produces<RiderSessionsPageDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        sessions.MapGet("{id:guid}", Get).WithName("GetOwnRidingSession")
            .WithSummary("Get one of the signed-in rider's sessions with the best valid result per statistics item")
            .Produces<RiderSessionDetailDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        sessions.MapGet("{id:guid}/entries", ListEntries).WithName("ListOwnRidingSessionEntries")
            .WithSummary("List the signed-in rider's results in a session in time order, optionally for one statistics item")
            .Produces<IReadOnlyList<RiderSessionEntryDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        sessions.MapGet("{id:guid}/samples", ListSamples).WithName("ListOwnRidingSessionSamples")
            .WithSummary($"List up to {MaxSamples} samples of a session in time order; from/to keep the samples wholly inside that range (one set)")
            .Produces<RiderSessionSamplesDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        sessions.MapGet("{id:guid}/entries/{entryId:guid}/parts", ListParts).WithName("ListOwnRidingSessionEntryParts")
            .WithSummary($"List the parts of a Multi result (its parent item's results inside it, up to {MaxParts}) in time order, with intermediate times")
            .Produces<IReadOnlyList<RiderSessionEntryDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        sessions.MapGet("{id:guid}/sets", ListSets).WithName("ListOwnRidingSessionSets")
            .WithSummary("List a session's sets (riding between track exits) with their speed lines, and its fastest flying efforts")
            .Produces<RiderSessionSetsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);

        // The MCP server reads riders, the caller included, through these routes with mcp:read personal tokens
        // (docs/mcp-server-plan.md); every route here is a GET.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}").RequireAuthorization()
            .AllowPersonalToken(PersonalTokenScopes.McpRead).WithTags(["RiderSessions"]);
        rider.MapGet("/profile", GetRiderProfile).WithName("GetRiderProfile")
            .WithSummary("Get a rider's profile name and visibility (the rider themself or their coach)")
            .Produces<RiderProfileDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        rider.MapGet("/session-items", GetRiderSelectedItems).WithName("GetRiderSessionItems")
            .WithSummary("Get the statistics items a rider shows on their session pages (the rider themself or their coach)")
            .Produces<RiderSessionItemsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        rider.MapGet("/items/{statisticsItemId:guid}/session-bests", RiderTrend).WithName("GetRiderItemSessionTrend")
            .WithSummary($"Get a rider's best valid result for a statistics item in each of their latest sessions (at most {MaxTrendSessions}), oldest first; from/to keep sessions overlapping that range (the rider themself or their coach)")
            .Produces<RiderItemTrendDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        rider.MapGet("/items/{statisticsItemId:guid}/drop-off", RiderDropOffTrend).WithName("GetRiderItemDropOffTrend")
            .WithSummary($"Get a rider's sprint drop-off for a statistics item in each of their latest sessions (at most {MaxTrendSessions}), oldest first; maxSeconds keeps only efforts up to that time; from/to keep sessions overlapping that range (the rider themself or their coach)")
            .Produces<RiderDropOffTrendDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        var riderSessions = rider.MapGroup("/riding-sessions");
        riderSessions.MapGet("", RiderList).WithName("ListRiderRidingSessions")
            .WithSummary("List a rider's riding sessions with at least one valid result, newest first (the rider themself or their coach)")
            .Produces<RiderSessionsPageDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        riderSessions.MapGet("{id:guid}", RiderGet).WithName("GetRiderRidingSession")
            .WithSummary("Get one of a rider's sessions with the best valid result per statistics item (the rider themself or their coach)")
            .Produces<RiderSessionDetailDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        riderSessions.MapGet("{id:guid}/entries", RiderListEntries).WithName("ListRiderRidingSessionEntries")
            .WithSummary("List a rider's results in a session in time order, optionally for one statistics item (the rider themself or their coach)")
            .Produces<IReadOnlyList<RiderSessionEntryDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        riderSessions.MapGet("{id:guid}/samples", RiderListSamples).WithName("ListRiderRidingSessionSamples")
            .WithSummary($"List up to {MaxSamples} samples of a rider's session in time order; from/to keep the samples wholly inside that range (the rider themself or their coach)")
            .Produces<RiderSessionSamplesDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        riderSessions.MapGet("{id:guid}/entries/{entryId:guid}/parts", RiderListParts).WithName("ListRiderRidingSessionEntryParts")
            .WithSummary($"List the parts of a rider's Multi result (up to {MaxParts}) in time order, with intermediate times (the rider themself or their coach)")
            .Produces<IReadOnlyList<RiderSessionEntryDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        riderSessions.MapGet("{id:guid}/sets", RiderListSets).WithName("ListRiderRidingSessionSets")
            .WithSummary("List a rider's session sets with their speed lines, and its fastest flying efforts (the rider themself or their coach)")
            .Produces<RiderSessionSetsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);

        // The Export service's reads for sending a rider's own session to the rider's services without the rider present
        // (docs/session-export-plan.md, phase 3). Service accounts with statistics.sessions.export only: a platform admin's
        // token never opens them. The facility gate applies as for any non-admin caller.
        var export = endpoints.MapGroup("/export/riders/{riderId:guid}/riding-sessions")
            .RequireAuthorization(AccessPolicies.SessionsExport).WithTags(["RiderSessions"]);
        export.MapGet("{id:guid}", ExportGet).WithName("GetRidingSessionForExport")
            .WithSummary("Get one of a rider's sessions for export (Export service account only)")
            .Produces<RiderSessionDetailDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        export.MapGet("{id:guid}/samples", ExportSamples).WithName("ListRidingSessionSamplesForExport")
            .WithSummary($"List up to {MaxSamples} samples of a rider's session for export (Export service account only)")
            .Produces<RiderSessionSamplesDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        // The merged export (api/device-recording-contract.md "Export"): the same device data as the rider's own read.
        export.MapGet("{id:guid}/device-data", ExportDeviceData).WithName("GetRidingSessionDeviceDataForExport")
            .WithSummary("Get the device recordings of one of a rider's sessions, pinned to the passings, for export (Export service account only)")
            .Produces<SessionDeviceDataDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        // The temperature in the file and the conditions line in the description (api/export-contract.md "Conditions").
        export.MapGet("{id:guid}/conditions", ExportConditions).WithName("GetRidingSessionConditionsForExport")
            .WithSummary("Get the atmospheric conditions during one of a rider's sessions, for export (Export service account only)")
            .Produces<RiderSessionConditionsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
    }

    private static async Task<Results<Ok<RiderSessionConditionsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ExportConditions(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        AdministrationAuthorization.IsServiceAccount(user)
            ? await RiderConditionsEndpoints.SessionOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionDetailDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ExportGet(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        AdministrationAuthorization.IsServiceAccount(user)
            ? await GetOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionSamplesDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ExportSamples(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        AdministrationAuthorization.IsServiceAccount(user)
            ? await SamplesOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<SessionDeviceDataDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ExportDeviceData(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        AdministrationAuthorization.IsServiceAccount(user)
            ? await DeviceRecordingEndpoints.DataOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    /// <summary>
    /// Whether the caller may read <paramref name="riderId"/>'s pages: the rider themself, or a holder of a
    /// <c>rider.view</c> grant on exactly that rider. Platform admin and platform entries do not count (decision 2).
    /// </summary>
    internal static async Task<bool> MayViewAsync(Guid riderId, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken cancellationToken)
    {
        if (Rider(user) is not { } caller) return false;
        if (caller == riderId) return true;
        return (await access.GetAsync(user, cancellationToken)).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(riderId));
    }

    private static async Task<Results<Ok<RiderProfileDTO>, NotFound, ForbidHttpResult>> GetRiderProfile(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        if (!await MayViewAsync(riderId, user, access, cancellationToken)) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var profile = await storage.Set<StatsProfile>().AsNoTracking().Where(p => p.UserId == riderId)
            .Select(p => new RiderProfileDTO(p.UserId, p.ProfileName, p.IsPublic)).SingleOrDefaultAsync(cancellationToken);
        return profile is null ? TypedResults.NotFound() : TypedResults.Ok(profile);
    }

    private static async Task<Results<Ok<RiderSessionItemsDTO>, ForbidHttpResult>> GetRiderSelectedItems(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        CancellationToken cancellationToken) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await SelectedItemsOf(riderId, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderItemTrendDTO>, ProblemHttpResult, ForbidHttpResult>> RiderTrend(
        Guid riderId, Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access,
        StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken, int limit = 30, DateTimeOffset? from = null,
        DateTimeOffset? to = null) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await TrendOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderDropOffTrendDTO>, ProblemHttpResult, ForbidHttpResult>> RiderDropOffTrend(
        Guid riderId, Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access,
        StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken, int limit = 30, double? maxSeconds = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await DropOffTrendOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, cancellationToken, limit, maxSeconds, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionsPageDTO>, ProblemHttpResult, ForbidHttpResult>> RiderList(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken, Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        int offset = 0, int pageSize = 20) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await ListOf(riderId, await gate.ScopeAsync(cancellationToken), http, storage, cancellationToken, facilityId, from, to, offset, pageSize)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionDetailDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderGet(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await GetOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderListEntries(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken, Guid? statisticsItemId = null) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await EntriesOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken, statisticsItemId)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionSamplesDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderListSamples(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await SamplesOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderListParts(
        Guid riderId, Guid id, Guid entryId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, CancellationToken cancellationToken) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await PartsOf(riderId, await gate.ScopeAsync(cancellationToken), id, entryId, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionSetsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderListSets(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage, FacilityGate gate,
        CancellationToken cancellationToken) =>
        await MayViewAsync(riderId, user, access, cancellationToken)
            ? await SetsOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionItemsDTO>, ForbidHttpResult>> GetSelectedItems(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken) =>
        Rider(user) is { } rider ? await SelectedItemsOf(rider, http, storage, cancellationToken) : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionItemsDTO>, ForbidHttpResult>> SelectedItemsOf(
        Guid rider, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new RiderSessionItemsDTO(await storage.Set<RiderSessionItemPreference>().AsNoTracking()
            .Where(p => p.UserId == rider).OrderBy(p => p.Order).Select(p => p.StatisticsItemId).ToListAsync(cancellationToken)));
    }

    private static async Task<Results<Ok<RiderSessionItemsDTO>, ProblemHttpResult, ForbidHttpResult>> SaveSelectedItems(
        RiderSessionItemsDTO request, ClaimsPrincipal user, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (Rider(user) is not { } rider) return TypedResults.Forbid();
        var ids = request.StatisticsItemIds ?? [];
        if (ids.Count > MaxSelectedItems || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Select at most {MaxSelectedItems} distinct, nonempty statistics items.");
        var known = await storage.Set<StatisticsItem>().Where(i => ids.Contains(i.Id)).CountAsync(cancellationToken);
        if (known != ids.Count)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Every selected statistics item must exist.");
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await storage.Set<RiderSessionItemPreference>().Where(p => p.UserId == rider).ExecuteDeleteAsync(cancellationToken);
        storage.AddRange(ids.Select((id, index) => new RiderSessionItemPreference { UserId = rider, StatisticsItemId = id, Order = index }));
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(new RiderSessionItemsDTO(ids.ToList()));
    }

    /// <summary>Any session counts, warm-ups without a valid result included; facilities hidden by their subscription do not.</summary>
    private static async Task<Results<Ok<RiderRecentFacilitiesDTO>, ForbidHttpResult>> RecentFacilities(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken)
    {
        if (Rider(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var since = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().UtcDateTime.AddDays(-RecentFacilityDays);
        var facilities = await Owned(storage, rider, await gate.ScopeAsync(cancellationToken))
            .Where(s => s.TimeEnd >= since && (s.OwnedUntil == null || s.OwnedUntil >= since))
            .GroupBy(s => s.FacilityId)
            .Select(g => new { FacilityId = g.Key, Last = g.Max(s => s.OwnedUntil ?? s.TimeEnd) })
            .OrderByDescending(f => f.Last).ThenBy(f => f.FacilityId)
            .Take(MaxRecentFacilities)
            .Select(f => f.FacilityId)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new RiderRecentFacilitiesDTO(facilities, RecentFacilityDays));
    }

    private static async Task<Results<Ok<RiderSessionsPageDTO>, ProblemHttpResult, ForbidHttpResult>> List(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, int offset = 0, int pageSize = 20) =>
        Rider(user) is { } rider
            ? await ListOf(rider, await gate.ScopeAsync(cancellationToken), http, storage, cancellationToken, facilityId, from, to, offset, pageSize)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionsPageDTO>, ProblemHttpResult, ForbidHttpResult>> ListOf(
        Guid rider, FacilityScope scope, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize)
    {
        if (offset < 0 || pageSize is < 1 or > MaxPageSize || offset > int.MaxValue - pageSize || facilityId == Guid.Empty
            || (from.HasValue && to.HasValue && from >= to))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonnegative offset, a page size of 1-{MaxPageSize}, a nonempty facility ID and from before to.");
        http.Response.Headers.CacheControl = "no-store";

        if (facilityId is { } requested && !scope.Allows(requested)) return FacilityInactive.Problem();
        var query = Owned(storage, rider, scope).WithOwnResult(storage);
        if (facilityId is { } facility) query = query.Where(s => s.FacilityId == facility);
        query = query.Overlapping(from, to);
        var page = await query.OrderByDescending(s => s.TimeStart).Skip(offset).Take(pageSize + 1).ToListAsync(cancellationToken);
        var more = page.Count > pageSize;
        if (more) page.RemoveAt(pageSize);
        await OwnedSessions.ClipAsync(storage, page, cancellationToken);

        var items = await ItemsAsync(storage, rider, page, cancellationToken);
        return TypedResults.Ok(new RiderSessionsPageDTO(
            page.Select(s => Summary(s, items.GetValueOrDefault(s.Id, []))).ToList(), more ? offset + pageSize : null));
    }

    private static async Task<Results<Ok<RiderSessionDetailDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Get(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        Rider(user) is { } rider ? await GetOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken) : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionDetailDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> GetOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken) is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        await OwnedSessions.ClipAsync(storage, [session], cancellationToken);

        var entries = await storage.OwnEntries(session)
            .Select(e => new
            {
                e.Id, StatisticsItemId = e.StatisticsItem.Id, Name = e.StatisticsItem.Name, ItemDistance = e.StatisticsItem.Distance,
                IsLap = e.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout,
                e.TimeEnd, e.Duration, e.Speed, e.IsValid, e.DernyPaced, e.LeaderboardExclusion
            })
            .ToListAsync(cancellationToken);
        var itemIds = entries.Select(e => e.StatisticsItemId).Distinct().ToList();
        var riderValid = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(e => e.StatsProfileUserId == rider && e.IsValid && itemIds.Contains(e.StatisticsItem.Id)).Visible(scope);
        var allTime = (await riderValid.GroupBy(e => e.StatisticsItem.Id)
                .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id)
                    .Select(e => new { StatisticsItemId = e.StatisticsItem.Id, e.Id }).First())
                .ToListAsync(cancellationToken))
            .ToDictionary(b => b.StatisticsItemId, b => b.Id);
        var previous = await PreviousBestsAsync(storage, rider, scope, session, itemIds, cancellationToken);
        var bests = entries.GroupBy(e => e.StatisticsItemId)
            .Select(group =>
            {
                var best = group.Where(e => e.IsValid).OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).FirstOrDefault();
                var first = group.First();
                var before = previous.GetValueOrDefault(group.Key);
                return new RiderSessionItemBestDTO(group.Key, first.Name, first.ItemDistance, best?.Id, best?.Duration, best?.Speed,
                    best is null ? null : Utc(best.TimeEnd), group.Count(e => e.IsValid), group.Count(),
                    best is not null && allTime.GetValueOrDefault(group.Key) == best.Id,
                    before?.SessionId, before is null ? null : Utc(before.TimeStart), before?.Duration, best?.DernyPaced == true, first.IsLap,
                    best?.LeaderboardExclusion.Shown());
            })
            .OrderBy(b => b.ItemDistanceMetres).ThenBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.StatisticsItemId)
            .ToList();
        var items = bests.Select(b => new RiderSessionItemDTO(b.StatisticsItemId, b.Name, b.IsLap)).ToList();
        var exclusions = await storage.Set<LeaderboardExclusion>().AsNoTracking()
            .Where(p => p.FacilityId == session.FacilityId && p.EndsAtUtc > session.TimeStart && p.StartsAtUtc < session.TimeEnd)
            .OrderBy(p => p.StartsAtUtc).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        return TypedResults.Ok(new RiderSessionDetailDTO(Summary(session, items), bests)
        {
            LeaderboardExclusions = exclusions
                .Select(p => new SessionLeaderboardExclusionDTO(p.Kind, p.Reason, Utc(p.StartsAtUtc), Utc(p.EndsAtUtc))).ToList()
        });
    }

    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> ListEntries(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        Guid? statisticsItemId = null) =>
        Rider(user) is { } rider ? await EntriesOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken, statisticsItemId) : TypedResults.Forbid();

    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> EntriesOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        Guid? statisticsItemId)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await FindAsync(storage, rider, id, cancellationToken) is not { } session) return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        var query = storage.OwnEntries(session);
        if (statisticsItemId is { } item) query = query.Where(e => e.StatisticsItem.Id == item);
        var entries = await query
            .Select(e => new { e.Id, StatisticsItemId = e.StatisticsItem.Id, e.TimeStart, e.TimeEnd, e.Duration, e.Speed,
                e.DistanceMetres, e.IsValid, e.InvalidReason, e.DernyPaced, e.LeaderboardExclusion,
                PartCount = e.StatisticsItemConfig is MultiStatisticsItemConfig ? (int?)((MultiStatisticsItemConfig)e.StatisticsItemConfig).Repetitions : null })
            .ToListAsync(cancellationToken);
        var intermediates = await IntermediateTimes.ForEntriesAsync(storage, entries.Select(e => e.Id).ToArray(), cancellationToken);
        var breakdowns = await SprintBreakdown.ForEntriesAsync(storage, entries.Select(e => e.Id).ToArray(), cancellationToken);
        return TypedResults.Ok<IReadOnlyList<RiderSessionEntryDTO>>(entries
            .OrderBy(e => e.TimeEnd).ThenBy(e => e.TimeStart).ThenBy(e => e.Id)
            .Select(e => new RiderSessionEntryDTO(e.Id, e.StatisticsItemId, Utc(e.TimeStart), Utc(e.TimeEnd), e.Duration, e.Speed,
                e.DistanceMetres, e.IsValid, e.InvalidReason, e.DernyPaced, e.LeaderboardExclusion.Shown())
            {
                Intermediates = intermediates.GetValueOrDefault(e.Id, []), Breakdown = breakdowns.GetValueOrDefault(e.Id), PartCount = e.PartCount
            })
            .ToList());
    }

    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> ListParts(
        Guid id, Guid entryId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        Rider(user) is { } rider ? await PartsOf(rider, await gate.ScopeAsync(cancellationToken), id, entryId, http, storage, cancellationToken) : TypedResults.Forbid();

    /// <summary>
    /// The parts of a Multi result: the parent configuration's results of the same transponder and facility inside its
    /// span (the contributor window the recompute and the public splits use), in completion order, each with its
    /// intermediate times. Not found when the result is not the rider's in this session or not a Multi result.
    /// </summary>
    private static async Task<Results<Ok<IReadOnlyList<RiderSessionEntryDTO>>, NotFound, ProblemHttpResult, ForbidHttpResult>> PartsOf(
        Guid rider, FacilityScope scope, Guid id, Guid entryId, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await FindAsync(storage, rider, id, cancellationToken) is not { } session) return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        var multi = await (
                from entry in storage.OwnEntries(session)
                where entry.Id == entryId
                join config in storage.Set<MultiStatisticsItemConfig>().AsNoTracking() on entry.StatisticsItemConfigKey equals config.Key
                select new { entry.Id })
            .SingleOrDefaultAsync(cancellationToken);
        if (multi is null) return TypedResults.NotFound();
        var parts = await (
                from entry in storage.Set<StatisticsEntry>().AsNoTracking()
                where entry.Id == entryId
                join config in storage.Set<MultiStatisticsItemConfig>() on entry.StatisticsItemConfigKey equals config.Key
                join parent in storage.Set<StatisticsEntry>() on config.ParentConfig.Key equals parent.StatisticsItemConfigKey
                where parent.StatisticsItemKey == config.ParentConfig.StatisticsItem.Key
                    && parent.TransponderId == entry.TransponderId
                    && parent.FacilityKey == entry.FacilityKey
                    && parent.TimeStart >= entry.TimeStart && parent.TimeEnd <= entry.TimeEnd
                orderby parent.TimeEnd, parent.Id
                select new { parent.Id, StatisticsItemId = parent.StatisticsItem.Id, parent.TimeStart, parent.TimeEnd, parent.Duration, parent.Speed,
                    parent.DistanceMetres, parent.IsValid, parent.InvalidReason, parent.DernyPaced, parent.LeaderboardExclusion })
            .Take(MaxParts)
            .ToListAsync(cancellationToken);
        var intermediates = await IntermediateTimes.ForEntriesAsync(storage, parts.Select(e => e.Id).ToArray(), cancellationToken);
        return TypedResults.Ok<IReadOnlyList<RiderSessionEntryDTO>>(parts
            .Select(e => new RiderSessionEntryDTO(e.Id, e.StatisticsItemId, Utc(e.TimeStart), Utc(e.TimeEnd), e.Duration, e.Speed,
                e.DistanceMetres, e.IsValid, e.InvalidReason, e.DernyPaced, e.LeaderboardExclusion.Shown()) { Intermediates = intermediates.GetValueOrDefault(e.Id, []) })
            .ToList());
    }

    private static async Task<Results<Ok<RiderSessionSamplesDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ListSamples(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        Rider(user) is { } rider ? await SamplesOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken, from, to) : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionSetsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> ListSets(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        Rider(user) is { } rider ? await SetsOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken) : TypedResults.Forbid();

    /// <summary>
    /// The session's samples in time order; with <paramref name="from"/>/<paramref name="to"/> only those wholly inside that
    /// range, so the session page can read one set when it is opened.
    /// </summary>
    private static async Task<Results<Ok<RiderSessionSamplesDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> SamplesOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        if (from > to)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Use from at or before to.");
        http.Response.Headers.CacheControl = "no-store";
        if (await FindAsync(storage, rider, id, cancellationToken) is not { } session) return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        var query = storage.OwnSamples(session);
        if (from is { } start)
        {
            var utc = start.UtcDateTime;
            query = query.Where(s => s.TimeStart >= utc);
        }
        if (to is { } end)
        {
            var utc = end.UtcDateTime;
            query = query.Where(s => s.TimeEnd <= utc);
        }
        var samples = await query
            .OrderBy(s => s.TimeStart).ThenBy(s => s.Id).Take(MaxSamples + 1).ToListAsync(cancellationToken);
        var truncated = samples.Count > MaxSamples;
        if (truncated) samples.RemoveAt(MaxSamples);
        return TypedResults.Ok(new RiderSessionSamplesDTO(samples
            .Select(s => new RiderSessionSampleDTO(Utc(s.TimeStart), Utc(s.TimeEnd), s.Duration, s.Distance, s.Speed,
                s.ClosedLoopDistanceMetres, s.CourseLayoutId, s.CoursePointStartId, s.CoursePointEndId)).ToList(), truncated));
    }

    /// <summary>
    /// The session's sets, speed lines and flying efforts from all its samples (up to <see cref="RiderSessionSets.MaxSamples"/>)
    /// and the validity of the rider's results in it, so invalid efforts stay out of top speeds and the speed line.
    /// </summary>
    private static async Task<Results<Ok<RiderSessionSetsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> SetsOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await FindAsync(storage, rider, id, cancellationToken) is not { } session) return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        var samples = await storage.OwnSamples(session)
            .OrderBy(s => s.TimeStart).ThenBy(s => s.Id).Take(RiderSessionSets.MaxSamples + 1)
            .Select(s => new RiderSessionSets.SampleRow(s.TimeStart, s.TimeEnd, s.Duration, s.Distance, s.Speed))
            .ToListAsync(cancellationToken);
        var truncated = samples.Count > RiderSessionSets.MaxSamples;
        if (truncated) samples.RemoveAt(RiderSessionSets.MaxSamples);
        var entries = await storage.OwnEntries(session)
            .Select(e => new RiderSessionSets.EntryRow(e.TimeStart, e.TimeEnd, e.IsValid))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(RiderSessionSets.Build(samples, entries, truncated));
    }

    private sealed record PreviousBest(Guid SessionId, DateTime TimeStart, TimeSpan Duration);

    /// <summary>
    /// Per item, the rider's best in their latest owned session before <paramref name="session"/> that has a valid
    /// result for the item. Sessions of one rider do not overlap, so earlier sessions start before this one.
    /// </summary>
    private static async Task<Dictionary<Guid, PreviousBest>> PreviousBestsAsync(StatisticsDbContext storage, Guid rider,
        FacilityScope scope, RidingSession session, List<Guid> itemIds, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0) return [];
        var earlier = Owned(storage, rider, scope).Where(s => s.TimeStart < session.TimeStart && s.Id != session.Id);
        var bests = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(e => e.StatsProfileUserId == rider && e.IsValid && itemIds.Contains(e.StatisticsItem.Id))
            .Join(earlier, e => e.SessionId, s => s.Id, (e, s) => new { StatisticsItemId = e.StatisticsItem.Id, e.SessionId, s.TimeStart, e.Duration, e.TimeEnd, e.Id })
            .GroupBy(e => new { e.StatisticsItemId, e.SessionId, e.TimeStart })
            .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id)
                .Select(e => new { e.StatisticsItemId, e.SessionId, e.TimeStart, e.Duration }).First())
            .ToListAsync(cancellationToken);
        return bests.GroupBy(b => b.StatisticsItemId).ToDictionary(g => g.Key, g =>
        {
            var latest = g.OrderByDescending(b => b.TimeStart).ThenByDescending(b => b.SessionId).First();
            return new PreviousBest(latest.SessionId, latest.TimeStart, latest.Duration);
        });
    }

    private static async Task<Results<Ok<RiderItemTrendDTO>, ProblemHttpResult, ForbidHttpResult>> Trend(
        Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        int limit = 30, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        Rider(user) is { } rider
            ? await TrendOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderItemTrendDTO>, ProblemHttpResult, ForbidHttpResult>> TrendOf(
        Guid rider, FacilityScope scope, Guid statisticsItemId, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        int limit, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (statisticsItemId == Guid.Empty || limit is < 1 or > MaxTrendSessions || from >= to)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonempty statistics item ID, a limit of 1-{MaxTrendSessions} and from before to.");
        http.Response.Headers.CacheControl = "no-store";
        var points = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(e => e.StatsProfileUserId == rider && e.IsValid && e.StatisticsItem.Id == statisticsItemId)
            .Join(Owned(storage, rider, scope).Overlapping(from, to), e => e.SessionId, s => s.Id, (e, s) => new { e.SessionId, s.TimeStart, e.Duration, e.Speed, e.TimeEnd, e.Id })
            .GroupBy(e => new { e.SessionId, e.TimeStart })
            .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id)
                .Select(e => new { e.SessionId, e.TimeStart, e.Duration, e.Speed }).First())
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new RiderItemTrendDTO(statisticsItemId, points
            .OrderByDescending(p => p.TimeStart).ThenByDescending(p => p.SessionId).Take(limit).Reverse()
            .Select(p => new RiderSessionBestPointDTO(p.SessionId, Utc(p.TimeStart), p.Duration, p.Speed)).ToList()));
    }

    private static async Task<Results<Ok<RiderDropOffTrendDTO>, ProblemHttpResult, ForbidHttpResult>> DropOffTrend(
        Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        int limit = 30, double? maxSeconds = null, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        Rider(user) is { } rider
            ? await DropOffTrendOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, cancellationToken, limit, maxSeconds, from, to)
            : TypedResults.Forbid();

    /// <summary>
    /// Drop-off per session (docs/sprint-breakdown-plan.md): the latest <paramref name="limit"/> sessions with valid results
    /// of the item from configurations with the sprint breakdown on. Each session gets an equal share of
    /// <see cref="SprintBreakdown.MaxEntries"/>: its fastest valid results, each broken down at read time, so older sessions
    /// keep their points however many results the newest ones have, and easy laps (warm-up, cool-down) stay out of the median. With <paramref name="maxSeconds"/>,
    /// only results of at most that many seconds count as sprint efforts (rolling laps drop out); sessions without one are left out.
    /// </summary>
    private static async Task<Results<Ok<RiderDropOffTrendDTO>, ProblemHttpResult, ForbidHttpResult>> DropOffTrendOf(
        Guid rider, FacilityScope scope, Guid statisticsItemId, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken,
        int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (statisticsItemId == Guid.Empty || limit is < 1 or > MaxTrendSessions || from >= to)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonempty statistics item ID, a limit of 1-{MaxTrendSessions} and from before to.");
        if (maxSeconds is { } seconds && (!double.IsFinite(seconds) || seconds <= 0 || seconds > MaxEffortSeconds))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: $"Use a maxSeconds above 0 and at most {MaxEffortSeconds}.");
        http.Response.Headers.CacheControl = "no-store";
        var entries = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.StatsProfileUserId == rider && entry.IsValid && entry.StatisticsItem.Id == statisticsItemId);
        if (maxSeconds is { } threshold)
        {
            var maxDuration = TimeSpan.FromSeconds(threshold);
            entries = entries.Where(entry => entry.Duration <= maxDuration);
        }
        var efforts =
            from entry in entries
            join config in storage.Set<SimpleStatisticsItemConfig>().AsNoTracking() on entry.StatisticsItemConfigKey equals config.Key
            where config.SprintBreakdown
            join session in Owned(storage, rider, scope).Overlapping(@from, to) on entry.SessionId equals session.Id
            select new { entry.Id, entry.SessionId, SessionStart = session.TimeStart, entry.Duration, entry.TimeEnd };
        var sessions = await efforts.Select(e => new { e.SessionId, e.SessionStart }).Distinct()
            .OrderByDescending(e => e.SessionStart).ThenByDescending(e => e.SessionId).Take(limit)
            .ToListAsync(cancellationToken);
        if (sessions.Count == 0) return TypedResults.Ok(new RiderDropOffTrendDTO(statisticsItemId, []));
        var sessionIds = sessions.Select(e => e.SessionId).ToArray();
        // Ids and times only; the breakdowns below read samples for the chosen few per session.
        var bySession = (await efforts.Where(e => sessionIds.Contains(e.SessionId))
                .Select(e => new { e.Id, e.SessionId, e.Duration, e.TimeEnd })
                .ToListAsync(cancellationToken))
            .ToLookup(e => e.SessionId);
        var perSession = Math.Max(1, SprintBreakdown.MaxEntries / sessions.Count);
        var chosen = sessions.ToDictionary(session => session.SessionId, session => bySession[session.SessionId]
            .OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).Take(perSession).ToList());
        var breakdowns = await SprintBreakdown.ForEntriesAsync(storage,
            chosen.Values.SelectMany(efforts => efforts.Select(e => e.Id)).ToArray(), cancellationToken,
            leadIn: false); // The trend shows drop-off and entry speed only.
        var points = sessions.OrderBy(e => e.SessionStart).ThenBy(e => e.SessionId).Select(session =>
        {
            var efforts = chosen[session.SessionId];
            var fastest = efforts[0];
            var withDropOff = efforts.Where(e => breakdowns.GetValueOrDefault(e.Id)?.DropOff is not null).ToList();
            return new RiderSessionDropOffPointDTO(session.SessionId, Utc(session.SessionStart), withDropOff.Count,
                Median(withDropOff.Select(e => breakdowns[e.Id].DropOff!.Value)),
                breakdowns.GetValueOrDefault(fastest.Id)?.DropOff, fastest.Duration,
                Median(efforts.Select(e => breakdowns.GetValueOrDefault(e.Id)?.Entry?.Speed).OfType<double>()));
        }).ToList();
        return TypedResults.Ok(new RiderDropOffTrendDTO(statisticsItemId, points));
    }

    /// <summary>The longest effort time a drop-off trend accepts as its sprint threshold.</summary>
    internal const double MaxEffortSeconds = 3600;

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>One of the rider's sessions, or null when the rider has no such session.</summary>
    private static Task<RidingSession?> FindAsync(StatisticsDbContext storage, Guid rider, Guid id, CancellationToken cancellationToken) =>
        Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

    /// <summary>The rider's sessions at facilities in <paramref name="scope"/>; lists and trends leave the others out.</summary>
    internal static IQueryable<RidingSession> Owned(StatisticsDbContext storage, Guid rider, FacilityScope scope) =>
        storage.Set<RidingSession>().AsNoTracking().Where(s => s.StatsProfileUserId == rider).Visible(scope);

    internal static async Task<Dictionary<Guid, List<RiderSessionItemDTO>>> ItemsAsync(StatisticsDbContext storage, Guid rider,
        IReadOnlyCollection<RidingSession> sessions, CancellationToken cancellationToken)
    {
        if (sessions.Count == 0) return [];
        var whole = sessions.Where(s => s.OwnedUntil is null).Select(s => s.Id).ToList();
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(e => whole.Contains(e.SessionId) && e.StatsProfileUserId == rider);
        foreach (var session in sessions.Where(s => s.OwnedUntil is not null)) entries = entries.Concat(storage.OwnEntries(session));
        var rows = await entries
            .Select(e => new
            {
                e.SessionId, StatisticsItemId = e.StatisticsItem.Id, e.StatisticsItem.Name, e.StatisticsItem.Distance,
                IsLap = e.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout
            })
            .Distinct()
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.SessionId).ToDictionary(g => g.Key, g => g
            .OrderBy(r => r.Distance).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.StatisticsItemId)
            .Select(r => new RiderSessionItemDTO(r.StatisticsItemId, r.Name, r.IsLap)).ToList());
    }

    internal static RiderSessionSummaryDTO Summary(RidingSession s, IReadOnlyList<RiderSessionItemDTO> items) => new(
        s.Id, s.FacilityId, Utc(s.TimeStart), Utc(s.TimeEnd), s.TimeEnd - s.TimeStart, s.MovingTime, s.DistanceMetres,
        s.MovingTime > TimeSpan.Zero ? s.DistanceMetres / s.MovingTime.TotalSeconds : null,
        s.SampleCount > 0 ? s.MaxSpeed : null, s.ValidEntryCount, items, s.SportType.ToString(), Utc(s.TimeEnd + s.SessionGap));

    /// <summary>Sessions that overlap [<paramref name="from"/>, <paramref name="to"/>); an open end does not limit. A session
    /// that changed hands ended for its owner then.</summary>
    internal static IQueryable<RidingSession> Overlapping(this IQueryable<RidingSession> sessions, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start) { var utc = start.UtcDateTime; sessions = sessions.Where(s => s.TimeEnd >= utc && (s.OwnedUntil == null || s.OwnedUntil >= utc)); }
        if (to is { } end) { var utc = end.UtcDateTime; sessions = sessions.Where(s => s.TimeStart < utc); }
        return sessions;
    }

    internal static Guid? Rider(ClaimsPrincipal user) => AdministrationAuthorization.UserId(user);

    internal static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
