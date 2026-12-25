using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Manual invalidations a recompute could not keep (docs/replay-safe-statistics-plan.md §5.4). Same entry gate and
/// facility scope as the entries they belong to.
/// </summary>
internal static class ManualDecisionReviewEndpoints
{
    internal static void MapManualDecisionReviewEndpoints(this RouteGroupBuilder entries)
    {
        entries.MapGet("reviews", List)
            .WithName("ListManualDecisionReviews")
            .WithSummary("List manual invalidations a recompute could not keep, newest first")
            .WithDescription("Open reviews only. from (inclusive) and to (exclusive) are UTC bounds on the reviewed entry's completion time. Pass next as cursor for the following page. Quantities use SI units. Responses are no-store.")
            .Produces<ManualDecisionReviewsPageDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        entries.MapPut("reviews/{id:guid}/resolution", Resolve)
            .WithName("ResolveManualDecisionReview")
            .WithSummary("Dismiss a manual decision review or re-apply its invalidation to the current entry")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<Results<Ok<ManualDecisionReviewsPageDTO>, ValidationProblem>> List(
        HttpContext http, StatisticsDbContext storage, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken cancellationToken,
        Guid? facilityId = null, Guid? statisticsItemId = null, Guid? statisticsItemConfigId = null, Guid? transponderId = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, string? cursor = null,
        int pageSize = GetManualDecisionReviewsRequest.DefaultPageSize)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (pageSize is < 1 or > GetManualDecisionReviewsRequest.MaximumPageSize)
            return Invalid("pageSize", $"Use a page size of 1-{GetManualDecisionReviewsRequest.MaximumPageSize}.");
        if (from >= to) return Invalid("to", "Use from before to.");
        (DateTime CreatedAtUtc, Guid Id)? after = null;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out var parsed)) return Invalid("cursor", "Use the next value of the previous page.");
            after = parsed;
        }

        var moderated = await AdminStatisticsEntryEndpoints.ModeratedFacilities(user, access, cancellationToken);
        var query =
            from review in storage.Set<ManualDecisionReview>().AsNoTracking().Where(review => review.ResolvedAtUtc == null)
            join facility in storage.Set<StatisticsFacility>() on review.FacilityKey equals facility.Key
            // An unused item or configuration can be deleted while a review of it is still open.
            join item in storage.Set<StatisticsItem>() on review.StatisticsItemKey equals item.Key into items
            from item in items.DefaultIfEmpty()
            join config in storage.Set<StatisticsItemConfig>() on review.StatisticsItemConfigKey equals config.Key into configs
            from config in configs.DefaultIfEmpty()
            select new { Review = review, FacilityId = facility.Id, Item = item, Config = config };
        if (moderated is not null) query = query.Where(row => moderated.Contains(row.FacilityId));
        if (facilityId is { } atFacility) query = query.Where(row => row.FacilityId == atFacility);
        if (statisticsItemId is { } ofItem) query = query.Where(row => row.Item != null && row.Item.Id == ofItem);
        if (statisticsItemConfigId is { } ofConfig) query = query.Where(row => row.Config != null && row.Config.Id == ofConfig);
        if (transponderId is { } ofTransponder) query = query.Where(row => row.Review.TransponderId == ofTransponder);
        if (from is { } start) { var bound = start.UtcDateTime; query = query.Where(row => row.Review.TimeEnd >= bound); }
        if (to is { } end) { var bound = end.UtcDateTime; query = query.Where(row => row.Review.TimeEnd < bound); }
        if (after is var (createdAt, id))
            query = query.Where(row => EF.Functions.LessThan(
                ValueTuple.Create(row.Review.CreatedAtUtc, row.Review.Id), ValueTuple.Create(createdAt, id)));

        var rows = await query
            .OrderByDescending(row => row.Review.CreatedAtUtc).ThenByDescending(row => row.Review.Id)
            .Take(pageSize + 1)
            .Select(row => new
            {
                row.Review, row.FacilityId,
                ItemId = row.Item == null ? (Guid?)null : row.Item.Id,
                ItemName = row.Item == null ? null : row.Item.Name,
                ConfigId = row.Config == null ? (Guid?)null : row.Config.Id,
                IsMulti = row.Config is MultiStatisticsItemConfig
            })
            .ToListAsync(cancellationToken);
        var more = rows.Count > pageSize;
        if (more) rows.RemoveAt(pageSize);
        var current = await CurrentEntriesAsync(storage, rows.Select(row => row.Review).ToList(), moderated, cancellationToken);

        return TypedResults.Ok(new ManualDecisionReviewsPageDTO(rows.Select(row => new ManualDecisionReviewDTO(
            row.Review.Id, row.Review.Outcome, row.Review.EntryId, row.ItemId, row.ItemName, row.ConfigId,
            row.ConfigId is null ? null : row.IsMulti ? StatisticsConfigurationType.Multi : StatisticsConfigurationType.Simple,
            row.FacilityId, row.Review.TransponderId, AdminStatisticsEntryEndpoints.Utc(row.Review.TimeStart),
            AdminStatisticsEntryEndpoints.Utc(row.Review.TimeEnd), row.Review.Duration, Finite(row.Review.DistanceMetres),
            row.Review.ChangedByUserId, row.Review.ChangedAtUtc, row.Review.Note,
            AdminStatisticsEntryEndpoints.Utc(row.Review.CreatedAtUtc), current.GetValueOrDefault(row.Review.Id))).ToList(),
            more ? Cursor(rows[^1].Review) : null));
    }

    /// <summary>
    /// The entry that replaced each reviewed one, by review ID. Entries at facilities the caller does not moderate are
    /// left out: an installation can have moved to another facility since.
    /// </summary>
    private static async Task<Dictionary<Guid, ManualDecisionReviewEntryDTO>> CurrentEntriesAsync(StatisticsDbContext storage,
        IReadOnlyList<ManualDecisionReview> reviews, IReadOnlyList<Guid>? moderated, CancellationToken cancellationToken)
    {
        if (reviews.Count == 0) return [];
        var ids = reviews.Select(review => review.Id).ToArray();
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().AsQueryable();
        if (moderated is not null) entries = entries.Where(entry => moderated.Contains(entry.Facility.Id));
        var open = storage.Set<ManualDecisionReview>().AsNoTracking().Where(review => ids.Contains(review.Id));
        // Two queries, so that each one can use its index: by entry ID, and by item, transponder and time.
        var same = await (from review in open
                          join entry in entries on review.EntryId equals entry.Id
                          select new { ReviewId = review.Id, Entry = entry, FacilityId = entry.Facility.Id })
            .ToListAsync(cancellationToken);
        var overlapping = await (from review in open
                                 from entry in entries.Where(entry => entry.StatisticsItemKey == review.StatisticsItemKey
                                     && entry.StatisticsItemConfigKey == review.StatisticsItemConfigKey
                                     && entry.TransponderId == review.TransponderId
                                     && entry.TimeStart < review.TimeEnd && entry.TimeEnd > review.TimeStart)
                                 select new { ReviewId = review.Id, Entry = entry, FacilityId = entry.Facility.Id })
            .ToListAsync(cancellationToken);
        var candidates = same.Concat(overlapping).ToLookup(row => row.ReviewId);
        var current = new Dictionary<Guid, ManualDecisionReviewEntryDTO>();
        foreach (var review in reviews)
        {
            var best = candidates[review.Id]
                .OrderByDescending(row => row.Entry.Id == review.EntryId)
                .ThenByDescending(row => Overlap(review, row.Entry))
                .ThenBy(row => row.Entry.TimeEnd - row.Entry.TimeStart)
                .ThenBy(row => row.Entry.TimeStart).ThenBy(row => row.Entry.Id)
                .FirstOrDefault();
            if (best is not null)
                current[review.Id] = new(best.Entry.Id, best.FacilityId, AdminStatisticsEntryEndpoints.Utc(best.Entry.TimeStart),
                    AdminStatisticsEntryEndpoints.Utc(best.Entry.TimeEnd), best.Entry.Duration, Finite(best.Entry.DistanceMetres),
                    best.Entry.IsValid, best.Entry.InvalidReason);
        }
        return current;
    }

    private static TimeSpan Overlap(ManualDecisionReview review, StatisticsEntry entry) =>
        (entry.TimeEnd < review.TimeEnd ? entry.TimeEnd : review.TimeEnd)
        - (entry.TimeStart > review.TimeStart ? entry.TimeStart : review.TimeStart);

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> Resolve(
        Guid id, ResolveManualDecisionReviewRequest request, ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (request is null) return Invalid("body", "A request body is required.");
        if (!Enum.IsDefined(request.Resolution)) return Invalid("resolution", "Use a known resolution.");
        var reapply = request.Resolution == ManualDecisionReviewResolution.Reapplied;
        if (reapply != request.EntryId is not null)
            return Invalid("entryId", reapply ? "Name the entry to invalidate." : "Dismissing a review takes no entry.");
        if (AdminStatisticsEntryEndpoints.ActorId(user) is not { } actorId) return TypedResults.Forbid();
        var moderated = await AdminStatisticsEntryEndpoints.ModeratedFacilities(user, access, cancellationToken);

        return await StatisticsDefinitionTransaction.RunAsync<Results<NoContent, NotFound, ValidationProblem, ForbidHttpResult, ProblemHttpResult>>(
            storage, async () =>
            {
                var target = await (from row in storage.Set<ManualDecisionReview>().AsNoTracking()
                                    join facility in storage.Set<StatisticsFacility>() on row.FacilityKey equals facility.Key
                                    where row.Id == id
                                    select new { row.TransponderId, FacilityId = facility.Id })
                    .SingleOrDefaultAsync(cancellationToken);
                if (target is null) return TypedResults.NotFound();
                if (!AdminStatisticsEntryEndpoints.Moderates(moderated, target.FacilityId)) return TypedResults.Forbid();

                // Serializes with the recompute worker and with another moderator resolving the same review.
                await StatisticsLocks.LockTransponderAsync(storage, target.TransponderId, cancellationToken);
                var review = await storage.Set<ManualDecisionReview>().SingleAsync(row => row.Id == id, cancellationToken);
                if (review.ResolvedAtUtc is not null) return Conflict("This review is already resolved.");

                if (request.EntryId is { } entryId)
                {
                    var entry = await storage.Set<StatisticsEntry>()
                        .Include(value => value.StatisticsItemConfig)
                        .Include(value => value.Facility)
                        .SingleOrDefaultAsync(value => value.Id == entryId, cancellationToken);
                    if (entry is null || !Replaces(entry, review))
                        return Conflict("The entry no longer replaces the reviewed one.");
                    if (!AdminStatisticsEntryEndpoints.Moderates(moderated, entry.Facility.Id)) return TypedResults.Forbid();
                    // Applying again would replace the newer decision's audit; dismiss the review instead.
                    if (entry.InvalidReason == StatisticsEntryInvalidReason.ManuallyInvalidated)
                        return Conflict("The entry is already manually invalidated.");
                    AdminStatisticsEntryEndpoints.Invalidate(storage, entry, actorId, review.Note);
                }

                review.Resolution = request.Resolution;
                review.ResolvedByUserId = actorId;
                review.ResolvedAtUtc = DateTime.UtcNow;
                review.ResolvedEntryId = request.EntryId;
                await storage.SaveChangesAsync(cancellationToken);
                await storage.Database.CurrentTransaction!.CommitAsync(cancellationToken);
                return TypedResults.NoContent();
            }, cancellationToken);
    }

    private static bool Replaces(StatisticsEntry entry, ManualDecisionReview review) =>
        entry.Id == review.EntryId ||
        entry.StatisticsItemConfigKey == review.StatisticsItemConfigKey && entry.TransponderId == review.TransponderId
        && entry.TimeStart < review.TimeEnd && entry.TimeEnd > review.TimeStart;

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    private static string Cursor(ManualDecisionReview review) =>
        $"{DateTime.SpecifyKind(review.CreatedAtUtc, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)}|{review.Id:D}";

    private static bool TryParseCursor(string value, out (DateTime CreatedAtUtc, Guid Id) cursor)
    {
        cursor = default;
        var parts = value.Split('|');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[1], "D", out var id)
            || !DateTime.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt)
            || createdAt.Kind != DateTimeKind.Utc)
            return false;
        cursor = (createdAt, id);
        return true;
    }

    private static ValidationProblem Invalid(string key, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });

    private static ProblemHttpResult Conflict(string detail) =>
        TypedResults.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
}
