using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class AdminStatisticsEntryEndpoints
{
    internal static void MapAdminStatisticsEntryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Statistics.Entries.Moderate is an entry gate (entries.moderate on any facility); each handler checks the
        // entry's facility, and the list is filtered to the facilities the caller moderates.
        var entries = endpoints.MapGroup("/admin/entries")
            .RequireAuthorization(AccessPolicies.EntriesModerate)
            .WithTags(["StatisticsEntries"]);

        entries.MapGet("", List)
            .WithName("ListAdminStatisticsEntries")
            .WithSummary("List recorded Statistics entries with keyset pagination")
            .Produces<AdminStatisticsEntriesPageDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        entries.MapGet("{id:guid}/samples", GetSamples)
            .WithName("GetAdminStatisticsEntrySamples")
            .WithSummary("Get up to 500 Statistics samples contained in an entry window")
            .WithDescription("Uses the entry transponder and inclusive UTC bounds. Orders by TimeStart, TimeEnd, then Id; Truncated indicates additional matches. Quantities use SI units. Responses are no-store. A nonfinite stored distance returns 409.")
            .Produces<AdminStatisticsEntrySamplesDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        entries.MapPut("{id:guid}/manual-invalidation", SetManualInvalidation)
            .WithName("SetStatisticsEntryManualInvalidation")
            .WithSummary("Mark a Statistics entry manually invalid or restore automatic validity")
            .Produces<AdminStatisticsEntryDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        entries.MapManualDecisionReviewEndpoints();
    }

    /// <summary>The facilities the caller moderates entries at; null means every facility (the platform).</summary>
    internal static async Task<IReadOnlyList<Guid>?> ModeratedFacilities(ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken cancellationToken) =>
        (await access.GetAsync(user, cancellationToken)).ObjectsWith(AccessPermissions.EntriesModerate, AccessObjectTypes.Facility);

    internal static bool Moderates(IReadOnlyList<Guid>? facilities, Guid facilityId) => facilities is null || facilities.Contains(facilityId);

    /// <summary>The caller's user ID for the audit; null when the token carries none.</summary>
    internal static Guid? ActorId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id != Guid.Empty
            ? id : null;

    private static ForbidHttpResult NotModerated() => TypedResults.Forbid();

    private static async Task<Results<Ok<AdminStatisticsEntrySamplesDTO>, NotFound, ForbidHttpResult, ProblemHttpResult>> GetSamples(
        Guid id, HttpContext http, StatisticsDbContext storage, ILoggerFactory loggerFactory, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var entry = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(value => value.Id == id)
            .Select(value => new { value.Id, value.TransponderId, value.TimeStart, value.TimeEnd, FacilityId = value.Facility.Id })
            .SingleOrDefaultAsync(cancellationToken);
        if (entry is null) return TypedResults.NotFound();
        if (!Moderates(await ModeratedFacilities(user, access, cancellationToken), entry.FacilityId)) return NotModerated();

        const int limit = 500;
        var facilities = storage.Set<StatisticsFacility>();
        var samples = await storage.Set<Sample>().AsNoTracking()
            .Where(sample => sample.TransponderId == entry.TransponderId &&
                sample.TimeStart >= entry.TimeStart && sample.TimeEnd <= entry.TimeEnd)
            .OrderBy(sample => sample.TimeStart).ThenBy(sample => sample.TimeEnd).ThenBy(sample => sample.Id)
            .Take(limit + 1)
            .Select(sample => new
            {
                sample.Id, sample.TimeStart, sample.TimeEnd, sample.CoursePointStartId, sample.CoursePointEndId,
                sample.Distance, sample.Duration, sample.Speed,
                FacilityId = facilities.Where(f => f.Key == sample.FacilityKey).Select(f => f.Id).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        var truncated = samples.Count > limit;
        if (truncated) samples.RemoveAt(limit);
        if (samples.Any(sample => !double.IsFinite(sample.Distance)))
        {
            loggerFactory.CreateLogger("VeloTime.Module.Statistics.Api.StatisticsEntrySamples").LogWarning(
                "Statistics entry {EntryId} has a sample with nonfinite distance in its window.", id);
            return TypedResults.Problem(
                detail: "A sample has an invalid stored distance and must be corrected before these samples can be loaded.",
                statusCode: StatusCodes.Status409Conflict);
        }
        return TypedResults.Ok(new AdminStatisticsEntrySamplesDTO(entry.Id, entry.TransponderId,
            Utc(entry.TimeStart), Utc(entry.TimeEnd), samples.Select(sample => new AdminStatisticsSampleDTO(
                sample.Id, Utc(sample.TimeStart), Utc(sample.TimeEnd), sample.CoursePointStartId,
                sample.CoursePointEndId, sample.Distance, sample.Duration,
                double.IsFinite(sample.Speed) ? sample.Speed : null, sample.FacilityId)).ToList(), truncated));
    }

    // Raw single-valued query parsing ensures API and BFF reject the same malformed values.
    // Named parameters preserve OpenAPI/NSwag query discovery; the shared parser is authoritative.
    private static async Task<Results<Ok<AdminStatisticsEntriesPageDTO>, ValidationProblem>> List(
        HttpContext http, StatisticsDbContext storage, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken cancellationToken,
        Guid? facilityId = null, Guid? statisticsItemId = null, Guid? statisticsItemConfigId = null,
        Guid? transponderId = null, bool? isValid = null, string? cursor = null,
        string? direction = null, int pageSize = 50,
        string? minDuration = null, string? maxDuration = null,
        string? minSpeed = null, string? maxSpeed = null, string? sort = null, string? order = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply this query parameter exactly once." });
        if (duplicates.Count != 0) return TypedResults.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        if (!AdminStatisticsEntriesQuery.TryParse(values, out var request, out var errors))
            return TypedResults.ValidationProblem(errors);
        return TypedResults.Ok(await QueryPage(storage, request, await ModeratedFacilities(user, access, cancellationToken),
            cancellationToken));
    }

    /// <summary>
    /// <paramref name="moderated"/> limits the page to those facilities (null: every facility). Such callers do not
    /// see who rode private riders' entries (decision 2 in docs/access-control-plan.md): only platform moderators do.
    /// </summary>
    private static async Task<AdminStatisticsEntriesPageDTO> QueryPage(
        StatisticsDbContext storage, GetAdminStatisticsEntriesRequest request, IReadOnlyList<Guid>? moderated,
        CancellationToken cancellationToken)
    {
        var filtered = storage.Set<StatisticsEntry>().AsNoTracking().AsQueryable();
        if (moderated is not null) filtered = filtered.Where(entry => moderated.Contains(entry.Facility.Id));
        if (request.FacilityId is { } facilityId) filtered = filtered.Where(entry => entry.Facility.Id == facilityId);
        if (request.StatisticsItemId is { } itemId) filtered = filtered.Where(entry => entry.StatisticsItem.Id == itemId);
        if (request.StatisticsItemConfigId is { } configId) filtered = filtered.Where(entry => entry.StatisticsItemConfig.Id == configId);
        if (request.TransponderId is { } transponderId) filtered = filtered.Where(entry => entry.TransponderId == transponderId);
        if (request.IsValid is { } isValid) filtered = filtered.Where(entry => entry.IsValid == isValid);

        if (request.MinDuration is { } minDuration) filtered = DurationBound(filtered, minDuration, minimum: true);
        if (request.MaxDuration is { } maxDuration) filtered = DurationBound(filtered, maxDuration, minimum: false);
        // PostgreSQL considers NaN greater than all other doubles, and NaN = NaN. Explicitly
        // exclude all non-finite rows whenever either speed bound is present.
        if (request.MinSpeedMetresPerSecond.HasValue || request.MaxSpeedMetresPerSecond.HasValue)
            filtered = filtered.Where(entry => entry.Speed > double.NegativeInfinity && entry.Speed < double.PositiveInfinity);
        if (request.MinSpeedMetresPerSecond is { } minSpeed) filtered = filtered.Where(entry => entry.Speed >= minSpeed);
        if (request.MaxSpeedMetresPerSecond is { } maxSpeed) filtered = filtered.Where(entry => entry.Speed <= maxSpeed);

        var previousDirection = request.Direction == AdminStatisticsEntriesPageDirection.Previous;
        var descending = request.Order == AdminStatisticsEntriesSortOrder.Descending;
        var pageQuery = request.Cursor is { } anchor ? Boundary(filtered, anchor, previousDirection == descending) : filtered;
        var ordered = Order(pageQuery, request.Sort, descending != previousDirection);
        var rows = await ordered.Take(request.PageSize + 1)
            .Select(entry => new EntryPageRow(entry.Id, entry.TimeStart, entry.TimeEnd,
                entry.StatisticsItem.Id, entry.StatisticsItem.Name, entry.StatisticsItemConfig.Id,
                entry.StatisticsItemConfig is MultiStatisticsItemConfig,
                entry.Facility.Id, entry.TransponderId, entry.StatsProfileUserId,
                entry.StatsProfile == null ? null : entry.StatsProfile.ProfileName,
                entry.Duration, entry.Speed, entry.IsValid, entry.InvalidReason,
                entry.InvalidReason == StatisticsEntryInvalidReason.ManuallyInvalidated,
                entry.ManualInvalidationChangedByUserId, entry.ManualInvalidationChangedAtUtc,
                entry.ManualInvalidationNote, entry.StatsProfile != null && !entry.StatsProfile.IsPublic, entry.DernyPaced, entry.LeaderboardExclusion))
            .ToListAsync(cancellationToken);
        var lookahead = rows.Count > request.PageSize;
        if (lookahead) rows.RemoveAt(request.PageSize);
        if (previousDirection) rows.Reverse();

        if (rows.Count == 0)
        {
            if (request.Cursor is not null)
                return await QueryPage(storage, request with { Cursor = null, Direction = null }, moderated, cancellationToken);
            return new([], null, null);
        }

        var first = Cursor(rows[0], request);
        var last = Cursor(rows[^1], request);
        var previous = previousDirection && lookahead || await Boundary(filtered, first, descending).AnyAsync(cancellationToken);
        var next = !previousDirection && lookahead || await Boundary(filtered, last, !descending).AnyAsync(cancellationToken);
        return new(rows.Select(row => ToDto(row, hidePrivateRiders: moderated is not null)).ToList(),
            previous ? first : null, next ? last : null);
    }

    private static IQueryable<StatisticsEntry> DurationBound(IQueryable<StatisticsEntry> query, TimeSpan bound, bool minimum)
    {
        // PostgreSQL intervals have microsecond precision. Round inward so binding a sub-
        // microsecond bound cannot truncate it and accidentally include an out-of-range row.
        var ticks = (minimum ? decimal.Ceiling(bound.Ticks / 10m) : decimal.Floor(bound.Ticks / 10m)) * 10;
        if (ticks > long.MaxValue || ticks < long.MinValue) return query.Where(_ => false);
        var aligned = TimeSpan.FromTicks((long)ticks);
        return minimum ? query.Where(entry => entry.Duration >= aligned) : query.Where(entry => entry.Duration <= aligned);
    }

    private static IOrderedQueryable<StatisticsEntry> Order(IQueryable<StatisticsEntry> query,
        AdminStatisticsEntriesSort sort, bool descending) => (sort, descending) switch
    {
        (AdminStatisticsEntriesSort.Duration, true) => query.OrderByDescending(entry => entry.Duration).ThenByDescending(entry => entry.Id),
        (AdminStatisticsEntriesSort.Duration, false) => query.OrderBy(entry => entry.Duration).ThenBy(entry => entry.Id),
        (AdminStatisticsEntriesSort.Speed, true) => query.OrderByDescending(entry => entry.Speed).ThenByDescending(entry => entry.Id),
        (AdminStatisticsEntriesSort.Speed, false) => query.OrderBy(entry => entry.Speed).ThenBy(entry => entry.Id),
        (_, true) => query.OrderByDescending(entry => entry.TimeEnd).ThenByDescending(entry => entry.Id),
        _ => query.OrderBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
    };

    private static IQueryable<StatisticsEntry> Boundary(IQueryable<StatisticsEntry> query,
        AdminStatisticsEntryCursorDTO cursor, bool greater)
    {
        if (cursor.Sort == AdminStatisticsEntriesSort.Duration)
        {
            var duration = cursor.Duration!.Value;
            return greater
                ? query.Where(entry => EF.Functions.GreaterThan(
                    ValueTuple.Create(entry.Duration, entry.Id), ValueTuple.Create(duration, cursor.Id)))
                : query.Where(entry => EF.Functions.LessThan(
                    ValueTuple.Create(entry.Duration, entry.Id), ValueTuple.Create(duration, cursor.Id)));
        }
        if (cursor.Sort == AdminStatisticsEntriesSort.Speed)
        {
            var speed = double.Parse(cursor.Speed!, CultureInfo.InvariantCulture);
            // Row comparisons run in PostgreSQL, including its native NaN equality/ordering.
            return greater
                ? query.Where(entry => EF.Functions.GreaterThan(
                    ValueTuple.Create(entry.Speed, entry.Id), ValueTuple.Create(speed, cursor.Id)))
                : query.Where(entry => EF.Functions.LessThan(
                    ValueTuple.Create(entry.Speed, entry.Id), ValueTuple.Create(speed, cursor.Id)));
        }
        var timeEnd = cursor.TimeEnd.UtcDateTime;
        return greater
            ? query.Where(entry => EF.Functions.GreaterThan(
                ValueTuple.Create(entry.TimeEnd, entry.Id), ValueTuple.Create(timeEnd, cursor.Id)))
            : query.Where(entry => EF.Functions.LessThan(
                ValueTuple.Create(entry.TimeEnd, entry.Id), ValueTuple.Create(timeEnd, cursor.Id)));
    }

    private static AdminStatisticsEntryCursorDTO Cursor(EntryPageRow row, GetAdminStatisticsEntriesRequest request) =>
        new(request.Sort == AdminStatisticsEntriesSort.TimeEnd ? Utc(row.TimeEnd) : default, row.Id,
            request.Sort, request.Order,
            request.Sort == AdminStatisticsEntriesSort.Duration ? row.Duration : null,
            request.Sort == AdminStatisticsEntriesSort.Speed ? row.Speed.ToString("R", CultureInfo.InvariantCulture) : null);

    private static AdminStatisticsEntryDTO ToDto(EntryPageRow row, bool hidePrivateRiders)
    {
        var hidden = hidePrivateRiders && row.RiderPrivate;
        return new(
            row.Id, Utc(row.TimeStart), Utc(row.TimeEnd), row.StatisticsItemId, row.StatisticsItemName,
            row.StatisticsItemConfigId,
            row.IsMulti ? StatisticsConfigurationType.Multi : StatisticsConfigurationType.Simple,
            row.FacilityId, row.TransponderId, hidden ? null : row.StatsProfileUserId, hidden ? null : row.ProfileName, row.Duration,
            double.IsFinite(row.Speed) ? row.Speed : null, row.IsValid, row.InvalidReason,
            row.IsManuallyInvalidated, row.ManualInvalidationChangedByUserId,
            row.ManualInvalidationChangedAtUtc, row.ManualInvalidationNote, hidden, row.DernyPaced, row.LeaderboardExclusion.Shown());
    }

    internal static DateTimeOffset Utc(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static async Task<Results<Ok<AdminStatisticsEntryDTO>, NotFound, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> SetManualInvalidation(
        Guid id, StatisticsEntryManualInvalidationRequest request, ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (request is null)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["A request body is required."] });
        if (request.Note is { Length: > StatisticsEntryManualInvalidationRequest.MaximumNoteLength })
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = [$"Note must be at most {StatisticsEntryManualInvalidationRequest.MaximumNoteLength} characters."]
            });
        if (ActorId(user) is not { } actorId) return TypedResults.Forbid();
        var moderated = await ModeratedFacilities(user, access, cancellationToken);

        return await StatisticsDefinitionTransaction.RunAsync<Results<Ok<AdminStatisticsEntryDTO>, NotFound, ValidationProblem, ForbidHttpResult, ProblemHttpResult>>(
            storage, async () =>
            {
                var target = await storage.Set<StatisticsEntry>().AsNoTracking()
                    .Where(entry => entry.Id == id)
                    .Select(entry => new
                    {
                        entry.StatisticsItemKey, entry.StatisticsItemConfigKey, entry.TransponderId, entry.FacilityKey,
                        FacilityId = entry.Facility.Id
                    })
                    .SingleOrDefaultAsync(cancellationToken);
                if (target is null) return TypedResults.NotFound();
                if (!Moderates(moderated, target.FacilityId)) return NotModerated();

                // The recompute worker is the other writer of this transponder's entries; serialize with it.
                await StatisticsLocks.LockTransponderAsync(storage, target.TransponderId, cancellationToken);

                var entry = await storage.Set<StatisticsEntry>()
                    .Include(value => value.StatisticsItem)
                    .Include(value => value.StatisticsItemConfig)
                    .Include(value => value.StatsProfile)
                    .Include(value => value.Facility)
                    .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
                if (entry is null) return TypedResults.NotFound();
                if (entry.StatisticsItemKey != target.StatisticsItemKey || entry.StatisticsItemConfigKey != target.StatisticsItemConfigKey ||
                    entry.FacilityKey != target.FacilityKey)
                    throw new InvalidOperationException($"Statistics entry {id} changed identity while acquiring its transponder lock.");

                if (!request.IsManuallyInvalidated &&
                    entry.InvalidReason != StatisticsEntryInvalidReason.ManuallyInvalidated)
                    return TypedResults.Problem(
                        detail: "Only a manually invalidated entry can be restored.",
                        statusCode: StatusCodes.Status409Conflict);

                if (request.IsManuallyInvalidated) Invalidate(storage, entry, actorId, request.Note);
                else
                {
                    var wasValid = entry.IsValid;
                    var contributorsValid = true;
                    if (entry.StatisticsItemConfig is MultiStatisticsItemConfig)
                    {
                        var contributorValidity = await StatisticsService.ReadMultiContributorValidityAsync(
                            storage, [entry.Id], cancellationToken);
                        contributorsValid = contributorValidity[entry.Id];
                    }
                    // Bounds of the configuration version the entry was derived with (dated limits, plan §6.1).
                    var version = await storage.Set<StatisticsConfigVersion>().AsNoTracking()
                        .SingleOrDefaultAsync(value => value.Key == entry.StatisticsConfigVersionKey, cancellationToken);
                    var bounds = version?.Bounds() ?? StatisticsDurationBounds.Effective(entry.StatisticsItem, entry.StatisticsItemConfig);
                    var reason = StatisticsValidityEvaluator.Evaluate(entry.Duration, contributorsValid, bounds,
                        entry.RequiredCoursePointsSatisfied);
                    StatisticsValidityEvaluator.Apply(entry, reason, allowManualInvalidationOverride: true);
                    RecordDecision(storage, entry, wasValid, actorId, request.Note);
                }
                await storage.SaveChangesAsync(cancellationToken);

                await storage.Database.CurrentTransaction!.CommitAsync(cancellationToken);
                return TypedResults.Ok(ToDto(entry, hidePrivateRiders: moderated is not null));
            }, cancellationToken);
    }

    /// <summary>
    /// Marks a tracked entry manually invalid. The caller holds the transponder lock, has loaded
    /// <see cref="StatisticsEntry.StatisticsItemConfig"/> and saves.
    /// </summary>
    internal static void Invalidate(StatisticsDbContext storage, StatisticsEntry entry, Guid actorId, string? note)
    {
        var wasValid = entry.IsValid;
        entry.IsValid = false;
        entry.InvalidReason = StatisticsEntryInvalidReason.ManuallyInvalidated;
        RecordDecision(storage, entry, wasValid, actorId, note);
    }

    private static void RecordDecision(StatisticsDbContext storage, StatisticsEntry entry, bool wasValid, Guid actorId, string? note)
    {
        entry.ManualInvalidationChangedByUserId = actorId;
        entry.ManualInvalidationChangedAtUtc = DateTimeOffset.UtcNow;
        entry.ManualInvalidationNote = note;
        // Multi entries built on this one re-derive their contributor validity in the recompute worker.
        if (wasValid != entry.IsValid && entry.StatisticsItemConfig is SimpleStatisticsItemConfig)
            StatisticsRecomputeScheduler.TransponderJob(storage, entry.TransponderId, entry.TimeStart, entry.TimeEnd,
                RecomputeReason.Manual, new RecomputeCause(RecomputeJobTrigger.EntryDecision, entry.Id,
                    RequestedByUserId: actorId));
    }

    private static AdminStatisticsEntryDTO ToDto(StatisticsEntry entry, bool hidePrivateRiders)
    {
        var hidden = hidePrivateRiders && entry.StatsProfile is { IsPublic: false };
        return new(
            entry.Id, Utc(entry.TimeStart), Utc(entry.TimeEnd), entry.StatisticsItem.Id, entry.StatisticsItem.Name,
            entry.StatisticsItemConfig.Id,
            entry.StatisticsItemConfig is MultiStatisticsItemConfig ? StatisticsConfigurationType.Multi : StatisticsConfigurationType.Simple,
            entry.Facility.Id, entry.TransponderId, hidden ? null : entry.StatsProfileUserId, hidden ? null : entry.StatsProfile?.ProfileName,
            entry.Duration, double.IsFinite(entry.Speed) ? entry.Speed : null, entry.IsValid, entry.InvalidReason,
            entry.InvalidReason == StatisticsEntryInvalidReason.ManuallyInvalidated,
            entry.ManualInvalidationChangedByUserId, entry.ManualInvalidationChangedAtUtc, entry.ManualInvalidationNote, hidden,
            entry.DernyPaced, entry.LeaderboardExclusion.Shown());
    }

    private sealed record EntryPageRow(
        Guid Id, DateTime TimeStart, DateTime TimeEnd, Guid StatisticsItemId, string StatisticsItemName,
        Guid StatisticsItemConfigId, bool IsMulti, Guid FacilityId, Guid TransponderId,
        Guid? StatsProfileUserId, string? ProfileName, TimeSpan Duration, double Speed, bool IsValid,
        StatisticsEntryInvalidReason? InvalidReason, bool IsManuallyInvalidated,
        Guid? ManualInvalidationChangedByUserId, DateTimeOffset? ManualInvalidationChangedAtUtc,
        string? ManualInvalidationNote, bool RiderPrivate, bool DernyPaced,
        LeaderboardExclusionKind LeaderboardExclusion);
}
