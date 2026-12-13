using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Interface.Messages;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;

namespace VeloTime.Module.Facilities.Service;

/// <summary>A facility sport edit. A no-op has no <see cref="ChangeId"/>.</summary>
public sealed record FacilitySportEditResult(Guid? ChangeId, IReadOnlyList<FacilitySportAssignmentDTO> Assignments);

/// <summary>
/// Dated sport assignments of a facility (docs/multi-sport-plan.md): one sport per facility at any instant, edited by
/// setting a sport over an interval, which trims or splits the assignments around it. Time no assignment covers
/// counts as <see cref="SportProfiles.DefaultSport"/>.
/// </summary>
public sealed class FacilitySportService(FacilityDbContext storage)
{
    // Serialises sport edits; separate from the course configuration lock, which guards other tables.
    private const long WriteLockKey = 731905125;

    /// <summary>A new facility's sport: from the beginning of time, with the sport's defaults.</summary>
    public static FacilitySportAssignment Initial(Guid facilityId, SportType sport = SportProfiles.DefaultSport) =>
        new() { Id = Guid.NewGuid(), FacilityId = facilityId, Sport = sport };

    /// <summary>The facility's sport history in start order; empty when it has none (or does not exist).</summary>
    public async Task<IReadOnlyList<FacilitySportAssignmentDTO>> HistoryAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        ToDtos(await storage.Set<FacilitySportAssignment>().AsNoTracking()
            .Where(assignment => assignment.FacilityId == facilityId).ToListAsync(cancellationToken));

    /// <summary>The sport each facility runs at <paramref name="at"/>; facilities with no assignment then get the default sport.</summary>
    public async Task<IReadOnlyDictionary<Guid, SportType>> SportsAtAsync(IReadOnlyCollection<Guid> facilityIds, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var ids = facilityIds.Distinct().ToArray();
        var assignments = storage.Set<FacilitySportAssignment>().AsNoTracking()
            .Where(assignment => ids.Contains(assignment.FacilityId));
        List<(Guid FacilityId, SportType Sport)> found;
        if (storage.Database.IsNpgsql())
            // PostgreSQL returns only the assignment in effect, one row per facility, through the (facility, from, to) index.
            found = (await assignments
                    .Where(assignment => (assignment.ValidFromUtc == null || assignment.ValidFromUtc <= at) &&
                        (assignment.ValidToUtc == null || at < assignment.ValidToUtc))
                    .Select(assignment => new { assignment.FacilityId, assignment.Sport })
                    .ToListAsync(cancellationToken))
                .Select(row => (row.FacilityId, row.Sport)).ToList();
        else
            // SQLite test hosts cannot compare DateTimeOffset in SQL.
            found = (await assignments.ToListAsync(cancellationToken))
                .Where(assignment => assignment.Contains(at)).Select(row => (row.FacilityId, row.Sport)).ToList();
        var sports = ids.ToDictionary(id => id, _ => SportProfiles.DefaultSport);
        foreach (var (facilityId, sport) in found) sports[facilityId] = sport;
        return sports;
    }

    public async Task<SportType> SportAtAsync(Guid facilityId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        (await SportsAtAsync([facilityId], at, cancellationToken))[facilityId];

    /// <summary>
    /// Sets the facility's sport over [ValidFromUtc, ValidToUtc), replacing what it had there, and enqueues one
    /// <see cref="FacilitySportChangedV1"/> in the same transaction. Equal neighbouring assignments are merged.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The facility does not exist.</exception>
    /// <exception cref="CourseConfigurationValidationException">The request is invalid.</exception>
    public async Task<FacilitySportEditResult> SetAsync(Guid facilityId, SetFacilitySportRequest request, DateTimeOffset occurredAtUtc,
        Func<FacilitySportChangedV1, CancellationToken, Task> enqueueEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var window = CourseConfigurationService.NormalizeInterval(request.ValidFromUtc, request.ValidToUtc);
        var requested = Validate(request);

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        if (storage.Database.IsNpgsql())
            await storage.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({WriteLockKey})", cancellationToken);
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken))
            throw new KeyNotFoundException("The facility does not exist.");
        var existing = await storage.Set<FacilitySportAssignment>()
            .Where(assignment => assignment.FacilityId == facilityId).ToListAsync(cancellationToken);

        var desired = Desired(existing, window, requested);
        var unmatched = existing.ToList();
        var additions = new List<Span>();
        foreach (var span in desired)
        {
            var same = unmatched.FirstOrDefault(row => Span.Of(row) == span);
            if (same is not null) unmatched.Remove(same);
            else additions.Add(span);
        }
        if (unmatched.Count == 0 && additions.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(null, ToDtos(existing));
        }

        if (storage.Database.IsNpgsql())
            await storage.Database.ExecuteSqlRawAsync("SET CONSTRAINTS facility.ex_facility_sport_assignment_interval DEFERRED",
                cancellationToken);
        storage.RemoveRange(unmatched);
        var added = additions.Select(span => new FacilitySportAssignment
        {
            Id = Guid.NewGuid(), FacilityId = facilityId, Sport = span.Values.Sport, SessionGap = span.Values.SessionGap,
            PrimaryMetric = span.Values.PrimaryMetric, ValidFromUtc = span.Interval.From, ValidToUtc = span.Interval.To
        }).ToList();
        storage.AddRange(added);
        await storage.SaveChangesAsync(cancellationToken);

        var message = new FacilitySportChangedV1(Guid.NewGuid(), Guid.NewGuid(), occurredAtUtc.ToUniversalTime(), facilityId,
            window.From, window.To);
        await enqueueEvent(message, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(message.ChangeId, ToDtos(existing.Except(unmatched).Concat(added)));
    }

    public static IReadOnlyList<FacilitySportAssignmentDTO> ToDtos(IEnumerable<FacilitySportAssignment> assignments) =>
        assignments.OrderBy(assignment => assignment.ValidFromUtc.HasValue).ThenBy(assignment => assignment.ValidFromUtc)
            .Select(assignment => new FacilitySportAssignmentDTO
            {
                Sport = assignment.Sport,
                ValidFromUtc = assignment.ValidFromUtc,
                ValidToUtc = assignment.ValidToUtc,
                SessionGap = assignment.SessionGap,
                PrimaryMetric = assignment.PrimaryMetric
            }).ToList();

    private static SportValues Validate(SetFacilitySportRequest request)
    {
        if (!SportProfiles.IsKnown(request.Sport))
            throw new CourseConfigurationValidationException("The sport is not a known sport type.");
        if (request.PrimaryMetric is { } metric && !SportProfiles.IsKnown(metric))
            throw new CourseConfigurationValidationException("The primary metric must be Speed, LapTime or Pace.");
        if (request.SessionGap is { } gap && (gap < SportProfiles.MinimumSessionGap || gap > SportProfiles.MaximumSessionGap))
            throw new CourseConfigurationValidationException("The session gap must be from one minute to 24 hours.");
        return new(request.Sport, request.SessionGap, request.PrimaryMetric);
    }

    /// <summary>The facility's assignments after setting <paramref name="values"/> over <paramref name="window"/>, merged and in order.</summary>
    private static List<Span> Desired(IEnumerable<FacilitySportAssignment> existing, Interval window, SportValues values)
    {
        var spans = new List<Span> { new(window, values) };
        foreach (var row in existing)
        {
            var span = Span.Of(row);
            if (!IntervalMath.Overlaps(span.Interval, window))
            {
                spans.Add(span);
                continue;
            }
            var (left, right) = IntervalMath.Remainder(span.Interval, window);
            if (left is { } keep) spans.Add(span with { Interval = keep });
            if (right is { } rest) spans.Add(span with { Interval = rest });
        }
        var merged = new List<Span>();
        foreach (var span in spans.OrderBy(span => span.Interval.From.HasValue).ThenBy(span => span.Interval.From))
        {
            if (merged.Count > 0 && merged[^1] is var previous && previous.Values == span.Values &&
                previous.Interval.To is { } end && span.Interval.From == end)
                merged[^1] = previous with { Interval = new Interval(previous.Interval.From, span.Interval.To) };
            else
                merged.Add(span);
        }
        return merged;
    }

    private readonly record struct SportValues(SportType Sport, TimeSpan? SessionGap, PrimaryMetric? PrimaryMetric);

    private readonly record struct Span(Interval Interval, SportValues Values)
    {
        public static Span Of(FacilitySportAssignment row) =>
            new(new Interval(row.ValidFromUtc, row.ValidToUtc), new SportValues(row.Sport, row.SessionGap, row.PrimaryMetric));
    }
}
