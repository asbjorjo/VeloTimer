using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>
/// Admin loop health reads (docs/loop-health-plan.md §4). Status series come from the 5-minute rollup; passing series
/// are computed at query time with <c>date_bin</c> over <c>timing.passing</c>, so they need PostgreSQL.
/// </summary>
public class LoopHealthService(TimingDbContext storage, IOptions<TimingOptions>? options = null)
{
    private readonly TimingOptions _options = options?.Value ?? new TimingOptions();

    public static readonly TimeSpan OverviewPassingWindow = TimeSpan.FromHours(1);
    public const int MaxBuckets = 2000;
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(400);
    public const int MaxTransponders = 200;

    private static readonly TimeSpan FiveMinutes = LoopStatusRollup.BucketSize;
    private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);
    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    /// <summary>Picks the bucket size: <c>auto</c> is 5 min up to 2 days, 1 h up to 60 days, then 1 day.</summary>
    public static TimeSpan ResolveBucket(string? bucket, TimeSpan range) => (bucket ?? "auto").Trim().ToLowerInvariant() switch
    {
        "auto" or "" => range <= TimeSpan.FromDays(2) ? FiveMinutes : range <= TimeSpan.FromDays(60) ? OneHour : OneDay,
        "5m" => FiveMinutes,
        "1h" => OneHour,
        "1d" => OneDay,
        _ => throw new ArgumentException("Bucket must be one of auto, 5m, 1h or 1d.", nameof(bucket))
    };

    /// <summary>Aligns a UTC time to the start of its bucket, counted from the Unix epoch (the rollup's alignment).</summary>
    public static DateTime BucketOf(DateTime time, TimeSpan bucket)
    {
        var ticks = time.Ticks - DateTime.UnixEpoch.Ticks;
        return new DateTime(time.Ticks - (ticks % bucket.Ticks + bucket.Ticks) % bucket.Ticks, DateTimeKind.Utc);
    }

    /// <param name="facilityIds">Only installations currently assigned to these facilities; null lists every installation.</param>
    public async Task<LoopHealthOverview> GetOverviewAsync(DateTime nowUtc, CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? facilityIds = null)
    {
        var scoped = storage.Set<Installation>().AsNoTracking();
        if (facilityIds is not null) scoped = scoped.Where(i => facilityIds.Contains(i.Facility));
        var installations = await scoped
            .OrderBy(i => i.Description).ThenBy(i => i.AgentId)
            .Select(i => new
            {
                i.Id, i.AgentId, i.Description, i.LastSeen, i.Facility, i.AgentStatus, i.AgentVersion,
                Points = i.TimingPoints.OrderBy(tp => tp.SystemId).Select(tp => new { tp.Id, tp.SystemId, tp.Description }).ToList()
            })
            .ToListAsync(cancellationToken);

        var ids = installations.Select(i => i.Id).ToList();
        var codes = await storage.Set<AgentCredential>().AsNoTracking()
            .Where(c => ids.Contains(c.InstallationId) && c.Kind == AgentCredentialKind.Enrollment
                && c.RevokedAt == null && c.UsedAt == null && c.ExpiresAt > nowUtc)
            .GroupBy(c => c.InstallationId)
            .Select(g => new { InstallationId = g.Key, ExpiresAt = g.Max(c => c.ExpiresAt) })
            .ToDictionaryAsync(c => c.InstallationId, c => c.ExpiresAt, cancellationToken);
        var tokens = await storage.Set<AgentCredential>().AsNoTracking()
            .Where(c => ids.Contains(c.InstallationId) && c.Kind == AgentCredentialKind.Agent && c.RevokedAt == null && c.UsedAt != null)
            .GroupBy(c => c.InstallationId)
            .Select(g => new { InstallationId = g.Key, UsedAt = g.Max(c => c.UsedAt) })
            .ToDictionaryAsync(c => c.InstallationId, c => c.UsedAt, cancellationToken);

        var passingSince = nowUtc - OverviewPassingWindow;
        var passingQuery = storage.Set<Passing>().AsNoTracking().Where(p => p.Time >= passingSince && p.Time <= nowUtc);
        if (facilityIds is not null)
        {
            var installationIds = installations.Select(i => i.Id).ToList();
            passingQuery = passingQuery.Where(p => installationIds.Contains(p.InstallationId));
        }
        var passings = await passingQuery
            .GroupBy(p => p.TimingPointId)
            .Select(g => new
            {
                TimingPointId = g.Key,
                Count = g.Count(),
                LowStrength = g.Count(p => p.LowStrength),
                LowHits = g.Count(p => p.LowHits),
                LowBattery = g.Count(p => p.LowBattery)
            })
            .ToDictionaryAsync(x => x.TimingPointId, cancellationToken);

        var trendStart = LoopStatusRollup.BucketOf(nowUtc) - 11 * FiveMinutes;
        var trend = (await storage.Set<LoopStatusRollup>().AsNoTracking()
                .Where(r => r.BucketStart >= trendStart)
                .Select(r => new { r.TimingPointId, r.BucketStart, r.Samples, r.NoiseSum })
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.TimingPointId);

        var result = new List<LoopHealthInstallation>(installations.Count);
        foreach (var installation in installations)
        {
            var loops = new List<LoopHealthCurrent>(installation.Points.Count);
            foreach (var point in installation.Points)
            {
                var latest = trend.Contains(point.Id) || await storage.Set<LoopStatusRollup>().AnyAsync(r => r.TimingPointId == point.Id, cancellationToken)
                    ? await storage.Set<LoopStatusSample>().AsNoTracking()
                        .Where(s => s.TimingPointId == point.Id && s.Time <= nowUtc)
                        .OrderByDescending(s => s.Time)
                        .Select(s => new { s.Time, s.Noise, s.TimeSynchronised })
                        .FirstOrDefaultAsync(cancellationToken)
                    : null;
                var buckets = trend[point.Id].ToDictionary(r => r.BucketStart);
                var noiseTrend = Enumerable.Range(0, 12)
                    .Select(i => buckets.TryGetValue(trendStart + i * FiveMinutes, out var b) && b.Samples > 0 ? b.NoiseSum / b.Samples : (double?)null)
                    .ToList();
                passings.TryGetValue(point.Id, out var recent);
                loops.Add(new LoopHealthCurrent(point.Id, point.SystemId, point.Description, Utc(latest?.Time), latest?.Noise,
                    latest?.TimeSynchronised, recent?.Count ?? 0, recent?.LowStrength ?? 0, recent?.LowHits ?? 0, recent?.LowBattery ?? 0,
                    noiseTrend));
            }
            var tokenFetched = tokens.GetValueOrDefault(installation.Id);
            result.Add(new LoopHealthInstallation(installation.Id, installation.AgentId, installation.Description, Utc(installation.LastSeen), loops,
                installation.Facility, installation.AgentStatus.ToString(), installation.AgentVersion, Utc(tokenFetched),
                Utc(codes.GetValueOrDefault(installation.Id)),
                Health(installation.AgentStatus, installation.LastSeen, tokenFetched, nowUtc, _options)));
        }
        return new LoopHealthOverview(new DateTimeOffset(nowUtc, TimeSpan.Zero), (int)OverviewPassingWindow.TotalSeconds, result);
    }

    /// <summary>The derived agent state (<see cref="AgentHealth"/>).</summary>
    public static string Health(AgentStatus status, DateTime? lastSeen, DateTime? tokenFetched, DateTime nowUtc, TimingOptions options) => status switch
    {
        AgentStatus.Pending => AgentHealth.Pending,
        AgentStatus.Revoked => AgentHealth.Revoked,
        _ when lastSeen is { } seen && nowUtc - seen <= options.AgentOnlineWindow => AgentHealth.Online,
        _ when tokenFetched is { } fetched && nowUtc - fetched <= options.AgentIdleWindow => AgentHealth.Idle,
        _ => AgentHealth.Offline
    };

    /// <returns>Null when the installation does not exist.</returns>
    public async Task<LoopHealthSeries?> GetSeriesAsync(Guid installationId, DateTime fromUtc, DateTime toUtc, string? bucket,
        IReadOnlyCollection<Guid>? timingPointIds, CancellationToken cancellationToken = default)
    {
        ValidateRange(fromUtc, toUtc);
        var size = ResolveBucket(bucket, toUtc - fromUtc);
        var first = BucketOf(fromUtc, size);
        if ((toUtc - first).Ticks / size.Ticks + 1 > MaxBuckets)
            throw new ArgumentException($"The range has more than {MaxBuckets} buckets of {size}; pick a coarser bucket or a shorter range.", nameof(bucket));

        var points = await PointsAsync(installationId, timingPointIds, cancellationToken);
        if (points is null) return null;
        var ids = points.Select(p => p.Id).ToList();

        // The rollup is 5-minute aligned, so a coarser bucket contains whole rollup rows.
        var rollupFrom = LoopStatusRollup.BucketOf(fromUtc);
        var status = (await storage.Set<LoopStatusRollup>().AsNoTracking()
                .Where(r => ids.Contains(r.TimingPointId) && r.BucketStart >= rollupFrom && r.BucketStart < toUtc)
                .ToListAsync(cancellationToken))
            .GroupBy(r => (r.TimingPointId, Start: BucketOf(r.BucketStart, size)))
            .ToDictionary(g => g.Key, g => Merge(g.ToList()));

        var passings = (await PassingBucketsAsync(installationId, ids, fromUtc, toUtc, size, cancellationToken))
            .ToDictionary(p => (p.TimingPointId, Start: DateTime.SpecifyKind(p.BucketStart, DateTimeKind.Utc)));

        var loops = points.Select(point =>
        {
            var starts = status.Keys.Where(k => k.TimingPointId == point.Id).Select(k => k.Start)
                .Union(passings.Keys.Where(k => k.TimingPointId == point.Id).Select(k => k.Start))
                .Order();
            var buckets = starts.Select(start =>
            {
                status.TryGetValue((point.Id, start), out var s);
                passings.TryGetValue((point.Id, start), out var p);
                double? noiseMean = s is { Samples: > 0 } ? s.NoiseSum / s.Samples : null;
                double? snr = s is { Samples: > 0 } && s.SharedScaleSamples == s.Samples && p?.MeanStrength is { } strength && noiseMean is > 0
                    ? strength / noiseMean.Value : null;
                return new LoopHealthBucket(
                    new DateTimeOffset(start, TimeSpan.Zero),
                    s?.Samples ?? 0,
                    s is { Samples: > 0 } ? s.NoiseMin : null, noiseMean, s is { Samples: > 0 } ? s.NoiseMax : null,
                    s?.TemperatureMin, s is { TemperatureSamples: > 0 } ? s.TemperatureSum / s.TemperatureSamples : null, s?.TemperatureMax,
                    s?.VoltageMin, s is { VoltageSamples: > 0 } ? s.VoltageSum / s.VoltageSamples : null, s?.VoltageMax,
                    s is { TriggerSamples: > 0 } ? s.TriggersSum : null,
                    s?.SyncSamples ?? 0, s?.UnsynchronisedSamples ?? 0,
                    p?.Passings ?? 0, p?.LowStrength ?? 0, p?.LowHits ?? 0, p?.LowBattery ?? 0,
                    p?.Transponders ?? 0, p?.LowStrengthTransponders ?? 0, p?.LowHitsTransponders ?? 0,
                    p?.MeanStrength, p?.TenthPercentileStrength, p?.MeanHits, snr);
            }).ToList();
            return new LoopHealthLoopSeries(point.Id, point.SystemId, point.Description, buckets);
        }).ToList();

        return new LoopHealthSeries(installationId, new DateTimeOffset(fromUtc, TimeSpan.Zero), new DateTimeOffset(toUtc, TimeSpan.Zero),
            (int)size.TotalSeconds, loops);
    }

    /// <returns>Null when the installation does not exist.</returns>
    public async Task<IReadOnlyList<LoopHealthTransponder>?> GetWeakTranspondersAsync(Guid installationId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        ValidateRange(fromUtc, toUtc);
        if (!await storage.Set<Installation>().AnyAsync(i => i.Id == installationId, cancellationToken)) return null;
        RequirePostgreSql();

        var rows = await storage.Database.SqlQuery<WeakTransponderRow>($"""
            SELECT transponder_id,
                   count(*)::int AS passings,
                   count(*) FILTER (WHERE low_strength)::int AS low_strength,
                   count(*) FILTER (WHERE low_hits)::int AS low_hits,
                   count(*) FILTER (WHERE low_battery)::int AS low_battery,
                   count(*) FILTER (WHERE low_strength OR low_hits)::int AS weak,
                   count(DISTINCT timing_point_id)::int AS loops,
                   count(DISTINCT timing_point_id) FILTER (WHERE low_strength OR low_hits)::int AS weak_loops
            FROM timing.passing
            WHERE installation_id = {installationId} AND time >= {fromUtc} AND time < {toUtc}
            GROUP BY transponder_id
            HAVING count(*) FILTER (WHERE low_strength OR low_hits) > 0
            ORDER BY count(*) FILTER (WHERE low_strength OR low_hits)::double precision / count(*) DESC, count(*) DESC, transponder_id
            LIMIT {MaxTransponders}
            """).ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];

        var ids = rows.Select(r => r.TransponderId).ToList();
        var transponders = (await storage.Set<Transponder>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(cancellationToken))
            .ToDictionary(t => t.Id);
        return rows.Where(r => transponders.ContainsKey(r.TransponderId)).Select(r =>
        {
            var t = transponders[r.TransponderId];
            return new LoopHealthTransponder(t.Id, t.Type.ToString(), t.SystemId, t.DisplayCode, t.Label, r.Passings, r.LowStrength,
                r.LowHits, r.LowBattery, (double)r.Weak / r.Passings, r.Loops, r.WeakLoops);
        }).ToList();
    }

    private static void ValidateRange(DateTime fromUtc, DateTime toUtc)
    {
        if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("The range must be given in UTC.");
        if (fromUtc >= toUtc) throw new ArgumentException("fromUtc must be before toUtc.");
        if (toUtc - fromUtc > MaxRange) throw new ArgumentException($"The range may span at most {MaxRange.TotalDays} days.");
    }

    private void RequirePostgreSql()
    {
        if (!storage.Database.IsNpgsql())
            throw new NotSupportedException("Passing health series need PostgreSQL (date_bin and percentile_cont).");
    }

    private async Task<List<PointRow>?> PointsAsync(Guid installationId, IReadOnlyCollection<Guid>? timingPointIds, CancellationToken cancellationToken)
    {
        if (!await storage.Set<Installation>().AnyAsync(i => i.Id == installationId, cancellationToken)) return null;
        var query = storage.Set<TimingPoint>().AsNoTracking().Where(tp => tp.InstallationId == installationId);
        if (timingPointIds is { Count: > 0 }) query = query.Where(tp => timingPointIds.Contains(tp.Id));
        return await query.OrderBy(tp => tp.SystemId)
            .Select(tp => new PointRow(tp.Id, tp.SystemId, tp.Description))
            .ToListAsync(cancellationToken);
    }

    private async Task<List<PassingBucketRow>> PassingBucketsAsync(Guid installationId, List<Guid> timingPointIds, DateTime fromUtc, DateTime toUtc,
        TimeSpan bucket, CancellationToken cancellationToken)
    {
        if (timingPointIds.Count == 0) return [];
        RequirePostgreSql();
        var ids = timingPointIds.ToArray();
        return await storage.Database.SqlQuery<PassingBucketRow>($"""
            SELECT timing_point_id,
                   date_bin({bucket}, time, TIMESTAMPTZ '1970-01-01 00:00:00+00') AS bucket_start,
                   count(*)::int AS passings,
                   count(*) FILTER (WHERE low_strength)::int AS low_strength,
                   count(*) FILTER (WHERE low_hits)::int AS low_hits,
                   count(*) FILTER (WHERE low_battery)::int AS low_battery,
                   count(DISTINCT transponder_id)::int AS transponders,
                   count(DISTINCT transponder_id) FILTER (WHERE low_strength)::int AS low_strength_transponders,
                   count(DISTINCT transponder_id) FILTER (WHERE low_hits)::int AS low_hits_transponders,
                   avg(strength) AS mean_strength,
                   percentile_cont(0.1) WITHIN GROUP (ORDER BY strength) AS tenth_percentile_strength,
                   avg(hits)::double precision AS mean_hits
            FROM timing.passing
            WHERE installation_id = {installationId} AND timing_point_id = ANY({ids}) AND time >= {fromUtc} AND time < {toUtc}
            GROUP BY 1, 2
            """).ToListAsync(cancellationToken);
    }

    private static Merged Merge(List<LoopStatusRollup> rows) => new(
        rows.Sum(r => r.Samples),
        rows.Sum(r => r.NoiseSum),
        rows.Where(r => r.Samples > 0).Select(r => (double?)r.NoiseMin).Min(),
        rows.Where(r => r.Samples > 0).Select(r => (double?)r.NoiseMax).Max(),
        rows.Sum(r => r.TemperatureSamples), rows.Sum(r => r.TemperatureSum), rows.Min(r => r.TemperatureMin), rows.Max(r => r.TemperatureMax),
        rows.Sum(r => r.VoltageSamples), rows.Sum(r => r.VoltageSum), rows.Min(r => r.VoltageMin), rows.Max(r => r.VoltageMax),
        rows.Sum(r => r.TriggerSamples), rows.Sum(r => r.TriggersSum),
        rows.Sum(r => r.SyncSamples), rows.Sum(r => r.UnsynchronisedSamples), rows.Sum(r => r.SharedScaleSamples));

    private static DateTimeOffset? Utc(DateTime? time) =>
        time is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc), TimeSpan.Zero) : null;

    private sealed record PointRow(Guid Id, string SystemId, string Description);

    private sealed record Merged(int Samples, double NoiseSum, double? NoiseMin, double? NoiseMax,
        int TemperatureSamples, double TemperatureSum, double? TemperatureMin, double? TemperatureMax,
        int VoltageSamples, double VoltageSum, double? VoltageMin, double? VoltageMax,
        int TriggerSamples, long TriggersSum, int SyncSamples, int UnsynchronisedSamples, int SharedScaleSamples);

    private sealed class PassingBucketRow
    {
        public Guid TimingPointId { get; init; }
        public DateTime BucketStart { get; init; }
        public int Passings { get; init; }
        public int LowStrength { get; init; }
        public int LowHits { get; init; }
        public int LowBattery { get; init; }
        public int Transponders { get; init; }
        public int LowStrengthTransponders { get; init; }
        public int LowHitsTransponders { get; init; }
        public double? MeanStrength { get; init; }
        public double? TenthPercentileStrength { get; init; }
        public double? MeanHits { get; init; }
    }

    private sealed class WeakTransponderRow
    {
        public Guid TransponderId { get; init; }
        public int Passings { get; init; }
        public int LowStrength { get; init; }
        public int LowHits { get; init; }
        public int LowBattery { get; init; }
        public int Weak { get; init; }
        public int Loops { get; init; }
        public int WeakLoops { get; init; }
    }
}
