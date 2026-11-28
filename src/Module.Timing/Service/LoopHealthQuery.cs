using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>Current health of one timing loop, as sampled by <see cref="LoopHealthQuery"/>.</summary>
/// <param name="LastStatusAt">Decoder time of the latest status sample; null when the loop never sent one.</param>
/// <param name="TimeSynchronised">Time-sync state of the latest sample; null when not reported.</param>
/// <param name="RecentNoise">Mean noise over <see cref="LoopHealthQuery.NoiseWindow"/>; null without samples in it.</param>
/// <param name="RecentPassings">Passings in <see cref="LoopHealthQuery.PassingWindow"/>.</param>
public sealed record LoopHealthSnapshot(
    Guid InstallationId,
    string AgentId,
    Guid TimingPointId,
    string LoopId,
    DateTime? LastStatusAt,
    bool? TimeSynchronised,
    double? RecentNoise,
    int RecentPassings,
    int RecentLowStrength,
    int RecentLowHits,
    int RecentLowBattery);

/// <summary>
/// Reads the current state of every active loop: loops with a status sample in <see cref="ActiveWindow"/> or a
/// passing in <see cref="PassingWindow"/>. Status reads go through the 5-minute rollup and the
/// (timing point, time) indexes, so the cost does not grow with the raw history.
/// </summary>
public class LoopHealthQuery(TimingDbContext storage)
{
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromDays(7);
    public static readonly TimeSpan NoiseWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan PassingWindow = TimeSpan.FromMinutes(15);

    public async Task<IReadOnlyList<LoopHealthSnapshot>> ReadAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var activeSince = LoopStatusRollup.BucketOf(nowUtc - ActiveWindow);
        var noiseSince = nowUtc - NoiseWindow;
        var passingSince = nowUtc - PassingWindow;

        var statusPoints = await storage.Set<LoopStatusRollup>().AsNoTracking()
            .Where(r => r.BucketStart >= activeSince)
            .Select(r => r.TimingPointId).Distinct()
            .ToListAsync(cancellationToken);

        var passings = await storage.Set<Passing>().AsNoTracking()
            .Where(p => p.Time >= passingSince && p.Time <= nowUtc)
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

        var pointIds = statusPoints.Union(passings.Keys).ToList();
        if (pointIds.Count == 0) return [];

        var points = await storage.Set<TimingPoint>().AsNoTracking()
            .Where(tp => pointIds.Contains(tp.Id))
            .Select(tp => new { tp.Id, tp.SystemId, tp.InstallationId, tp.Installation.AgentId })
            .ToListAsync(cancellationToken);

        var result = new List<LoopHealthSnapshot>(points.Count);
        foreach (var point in points.OrderBy(p => p.AgentId).ThenBy(p => p.SystemId))
        {
            DateTime? lastAt = null;
            bool? synchronised = null;
            double? noise = null;
            if (statusPoints.Contains(point.Id))
            {
                var latest = await storage.Set<LoopStatusSample>().AsNoTracking()
                    .Where(s => s.TimingPointId == point.Id && s.Time <= nowUtc)
                    .OrderByDescending(s => s.Time)
                    .Select(s => new { s.Time, s.TimeSynchronised })
                    .FirstOrDefaultAsync(cancellationToken);
                lastAt = latest?.Time;
                synchronised = latest?.TimeSynchronised;
                noise = await storage.Set<LoopStatusSample>().AsNoTracking()
                    .Where(s => s.TimingPointId == point.Id && s.Time >= noiseSince && s.Time <= nowUtc)
                    .Select(s => (double?)s.Noise)
                    .AverageAsync(cancellationToken);
            }
            passings.TryGetValue(point.Id, out var recent);
            result.Add(new LoopHealthSnapshot(point.InstallationId, point.AgentId, point.Id, point.SystemId, lastAt, synchronised, noise,
                recent?.Count ?? 0, recent?.LowStrength ?? 0, recent?.LowHits ?? 0, recent?.LowBattery ?? 0));
        }
        return result;
    }
}
