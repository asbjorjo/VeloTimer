using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// When official statistics start at facilities with an opening date (Facilities' <c>Facility.OpeningDate</c>, carried
/// as <see cref="FacilityVisibilityEntry.OfficialFromUtc"/>). Public and official reads (Hall of Fame, Today, Results,
/// leaderboards, lap totals, info screens) leave out times that end before it, for every caller including platform
/// admins (owner decision 2026-12-11); the rider's own, coach, live and admin reads keep them. Applied at query time,
/// so a changed opening date takes effect without a recompute. Starts are whole UTC hours, so the hourly rollups split
/// exactly at them.
/// </summary>
internal sealed class OfficialStarts
{
    public static OfficialStarts None { get; } = new([]);

    private OfficialStarts(IReadOnlyList<OfficialStart> starts)
    {
        Starts = starts;
        Fingerprint = starts.Count == 0
            ? ""
            : ":official=" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',',
                starts.OrderBy(start => start.FacilityId).Select(start => $"{start.FacilityId:N}@{start.FromUtc.Ticks}")))))[..12];
    }

    /// <summary>The facilities with an official start that Statistics knows (has a facility key for).</summary>
    public IReadOnlyList<OfficialStart> Starts { get; }

    /// <summary>Empty without starts, else a short suffix for cache keys, so a cached board never outlives a change.</summary>
    public string Fingerprint { get; }

    public static OfficialStarts Of(IEnumerable<OfficialStart> starts) => new(starts.ToList());

    /// <summary>The official start at one facility, or null when it has none.</summary>
    public DateTime? At(Guid facilityId) =>
        Starts.FirstOrDefault(start => start.FacilityId == facilityId) is { } found ? found.FromUtc : null;

    /// <summary>Entries that end at or after their facility's official start.</summary>
    public IQueryable<StatisticsEntry> Official(IQueryable<StatisticsEntry> entries) =>
        Starts.Count == 0 ? entries : entries.Where(After<StatisticsEntry, short>(entry => entry.FacilityKey, entry => entry.TimeEnd,
            Starts.Select(start => (start.FacilityKey, start.FromUtc))));

    /// <summary>Rollup hours at or after their facility's official start.</summary>
    public IQueryable<StatisticsEntryHour> Official(IQueryable<StatisticsEntryHour> hours) =>
        Starts.Count == 0 ? hours : hours.Where(After<StatisticsEntryHour, short>(hour => hour.FacilityKey, hour => hour.HourStart,
            Starts.Select(start => (start.FacilityKey, start.FromUtc))));

    /// <summary>Riding sessions that end at or after their facility's official start.</summary>
    public IQueryable<RidingSession> Official(IQueryable<RidingSession> sessions) =>
        Starts.Count == 0 ? sessions : sessions.Where(After<RidingSession, Guid>(session => session.FacilityId, session => session.TimeEnd,
            Starts.Select(start => (start.FacilityId, start.FromUtc))));

    /// <summary>Rollup hours before their facility's official start: what all-time running totals must give back.</summary>
    public IQueryable<StatisticsEntryHour> PreOpening(IQueryable<StatisticsEntryHour> hours)
    {
        if (Starts.Count == 0) return hours.Where(_ => false);
        var parameter = Expression.Parameter(typeof(StatisticsEntryHour), "hour");
        Expression? body = null;
        foreach (var start in Starts)
        {
            var before = Expression.AndAlso(
                Expression.Equal(Expression.Property(parameter, nameof(StatisticsEntryHour.FacilityKey)), Expression.Constant(start.FacilityKey)),
                Expression.LessThan(Expression.Property(parameter, nameof(StatisticsEntryHour.HourStart)), Expression.Constant(start.FromUtc)));
            body = body is null ? before : Expression.OrElse(body, before);
        }
        return hours.Where(Expression.Lambda<Func<StatisticsEntryHour, bool>>(body!, parameter));
    }

    /// <summary>
    /// <c>(key &lt;&gt; k1 OR time &gt;= s1) AND (key &lt;&gt; k2 OR time &gt;= s2) ...</c>: a residual filter that only
    /// touches rows of facilities with a start, so index walks keep their order.
    /// </summary>
    private static Expression<Func<T, bool>> After<T, TKey>(Expression<Func<T, TKey>> key, Expression<Func<T, DateTime>> time,
        IEnumerable<(TKey Key, DateTime From)> starts)
    {
        var parameter = key.Parameters[0];
        var timeBody = new Rebind(time.Parameters[0], parameter).Visit(time.Body);
        Expression? body = null;
        foreach (var (facility, from) in starts)
        {
            var official = Expression.OrElse(
                Expression.NotEqual(key.Body, Expression.Constant(facility, typeof(TKey))),
                Expression.GreaterThanOrEqual(timeBody, Expression.Constant(from)));
            body = body is null ? official : Expression.AndAlso(body, official);
        }
        return Expression.Lambda<Func<T, bool>>(body ?? Expression.Constant(true), parameter);
    }

    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}

/// <param name="FromUtc">A whole UTC hour, <see cref="DateTimeKind.Utc"/>.</param>
internal sealed record OfficialStart(Guid FacilityId, short FacilityKey, DateTime FromUtc);

/// <summary>
/// Resolves the <see cref="OfficialStarts"/> once per request from the shared visibility snapshot (a stale copy while
/// Facilities is down). When no snapshot was ever read there are no starts: the facility scope already hides every
/// facility from everyone but platform admins then.
/// </summary>
internal sealed class OfficialStartGate(IFacilityVisibility visibility, StatisticsKeyCache keys, ILogger<OfficialStartGate> logger)
{
    private OfficialStarts? _starts;

    /// <param name="required">Throw while the opening dates cannot be read, for answers that are stored for good.</param>
    public async Task<OfficialStarts> StartsAsync(StatisticsDbContext storage, CancellationToken cancellationToken, bool required = false)
    {
        if (_starts is not null) return _starts;
        IReadOnlyDictionary<Guid, DateTimeOffset> found;
        try
        {
            found = (await visibility.GetAsync(cancellationToken)).OfficialStarts();
        }
        catch (Exception exception) when (!required && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Facility visibility could not be read; opening dates are not applied until it can.");
            return OfficialStarts.None;
        }
        var starts = new List<OfficialStart>();
        foreach (var (facilityId, from) in found)
        {
            // A facility Statistics has never seen has no entries to leave out.
            if (await keys.FacilityKeyAsync(storage, facilityId, cancellationToken) is { } key)
                starts.Add(new OfficialStart(facilityId, key, from.UtcDateTime));
        }
        return _starts = OfficialStarts.Of(starts);
    }

    /// <summary>
    /// The official start at one facility straight from the snapshot, for reads over riding sessions, which a facility
    /// can have before Statistics keys it. Null without one, or while the snapshot cannot be read (as above).
    /// </summary>
    public async Task<DateTime?> AtAsync(Guid facilityId, CancellationToken cancellationToken)
    {
        try
        {
            return (await visibility.GetAsync(cancellationToken)).OfficialStarts().TryGetValue(facilityId, out var from)
                ? from.UtcDateTime
                : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Facility visibility could not be read; opening dates are not applied until it can.");
            return null;
        }
    }
}
