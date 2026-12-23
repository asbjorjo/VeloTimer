using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>A stretch of a rider's time (UTC, both ends included) whose sessions or device records changed.</summary>
public readonly record struct RiderTimeRange(Guid UserId, DateTime Start, DateTime End);

/// <summary>
/// Keeps <see cref="SessionPower"/> in step with the rider's sessions and device recordings. Uploads and deletes refresh inside
/// their own transaction, after writing the records; a recompute refreshes after its commit, so an upload never waits for
/// a long recompute. Every refresh reads sessions and records only once it holds the rider's power lock, and keeps that
/// lock until its transaction ends, so whichever of two concurrent changes comes last sees the other. What a crash, a
/// failed refresh or the release before leaves behind is found by <see cref="StaleAsync"/>.
/// </summary>
public static class SessionPowerBests
{
    /// <summary>The most ranges refreshed in one transaction, which holds the rider's power lock.</summary>
    private const int BatchSize = 50;

    /// <summary>Serializes the writers of one rider's power bests. Not the profile lock: a recompute can hold that for minutes.</summary>
    public static Task LockAsync(StatisticsDbContext storage, Guid rider, CancellationToken cancellationToken) =>
        StatisticsLocks.AdvisoryLockAsync(storage, $"statistics-power:{rider:D}", cancellationToken);

    /// <summary>
    /// Works out the power bests of the rider's sessions overlapping any of <paramref name="ranges"/> again and drops rows
    /// there without a session or recording. Must run in the caller's transaction, after its changes are saved.
    /// Returns false when the rider has no recordings, so nothing of theirs is left to work out.
    /// </summary>
    public static async Task<bool> RefreshAsync(StatisticsDbContext storage, Guid rider, IReadOnlyCollection<RiderTimeRange> ranges,
        DateTime now, CancellationToken cancellationToken)
    {
        if (ranges.Count == 0) return true;
        await LockAsync(storage, rider, cancellationToken);
        var recordings = await storage.Set<DeviceRecording>().AsNoTracking().Where(r => r.UserId == rider)
            // Where recordings overlap, the latest upload with power wins (as on the session page).
            .OrderBy(r => r.UploadedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.TimeStart, r.TimeEnd })
            .ToListAsync(cancellationToken);
        var stored = storage.Set<SessionPower>();
        if (recordings.Count == 0)
        {
            await stored.Where(p => p.UserId == rider).ExecuteDeleteAsync(cancellationToken);
            return false;
        }

        var (from, to) = (ranges.Min(r => r.Start), ranges.Max(r => r.End));
        var sessions = (await storage.Set<RidingSession>().AsNoTracking()
                .Where(s => s.StatsProfileUserId == rider && s.TimeStart <= to && s.TimeEnd >= from)
                .Select(s => new { s.Id, s.TimeStart, s.TimeEnd })
                .ToListAsync(cancellationToken))
            .Where(s => InRange(s.TimeStart, s.TimeEnd)).ToList();
        var replaced = (await stored.AsNoTracking()
                .Where(p => p.UserId == rider && p.TimeStart <= to && p.TimeEnd >= from)
                .Select(p => new { p.SessionId, p.TimeStart, p.TimeEnd })
                .ToListAsync(cancellationToken))
            .Where(p => InRange(p.TimeStart, p.TimeEnd)).Select(p => p.SessionId)
            // By session too: a row from an earlier window or owner may lie outside the ranges.
            .Concat(sessions.Select(s => s.Id)).Distinct().ToList();
        await stored.Where(p => replaced.Contains(p.SessionId)).ExecuteDeleteAsync(cancellationToken);

        var rows = new List<SessionPower>();
        foreach (var session in sessions)
        {
            var bests = new PowerBests();
            var overlapping = false;
            for (var order = 0; order < recordings.Count; order++)
            {
                var recording = recordings[order];
                if (recording.TimeStart > session.TimeEnd || recording.TimeEnd < session.TimeStart) continue;
                overlapping = true;
                await foreach (var (time, watts) in PowerAsync(storage, recording.Id, session.TimeStart, session.TimeEnd, cancellationToken))
                    bests.Add(time, watts, order);
            }
            if (!overlapping) continue;
            var computed = bests.Compute();
            rows.Add(new SessionPower
            {
                SessionId = session.Id, UserId = rider, TimeStart = session.TimeStart, TimeEnd = session.TimeEnd, ComputedAt = now,
                Durations = [.. computed.Select(b => (int)b.Duration.TotalSeconds)],
                Watts = [.. computed.Select(b => b.Watts)],
                Starts = [.. computed.Select(b => b.Start)],
            });
        }
        storage.AddRange(rows);
        await storage.SaveChangesAsync(cancellationToken);
        foreach (var row in rows) storage.Entry(row).State = EntityState.Detached;
        return true;

        bool InRange(DateTime start, DateTime end) => ranges.Any(r => start <= r.End && end >= r.Start);
    }

    /// <summary>
    /// Refreshes each rider's ranges in short transactions of its own; the caller must not have one open.
    /// </summary>
    public static async Task RefreshCommittedAsync(StatisticsDbContext storage, IEnumerable<RiderTimeRange> ranges, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        foreach (var rider in ranges.Distinct().GroupBy(r => r.UserId))
            foreach (var batch in rider.OrderBy(r => r.Start).Chunk(BatchSize))
            {
                await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
                var recorded = await RefreshAsync(storage, rider.Key, batch, clock.GetUtcNow().UtcDateTime, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                if (!recorded) break;
            }
    }

    /// <summary>
    /// Where stored bests are missing or out of date: a session overlapping a recording without a row for its current rider
    /// and window or with an upload since, and a row whose session or recordings are gone.
    /// </summary>
    public static async Task<List<RiderTimeRange>> StaleAsync(StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        var (stored, recordings, sessions) = (storage.Set<SessionPower>().AsNoTracking(), storage.Set<DeviceRecording>().AsNoTracking(),
            storage.Set<RidingSession>().AsNoTracking());
        var missing = await (
            from recording in recordings
            join session in sessions on (Guid?)recording.UserId equals session.StatsProfileUserId
            where recording.TimeStart <= session.TimeEnd && recording.TimeEnd >= session.TimeStart
                && !stored.Any(p => p.SessionId == session.Id && p.UserId == recording.UserId && p.TimeStart == session.TimeStart
                    && p.TimeEnd == session.TimeEnd && p.ComputedAt >= recording.UploadedAt)
            select new { recording.UserId, session.TimeStart, session.TimeEnd }).Distinct().ToListAsync(cancellationToken);
        var orphaned = await stored
            .Where(p => !sessions.Any(s => s.Id == p.SessionId && s.StatsProfileUserId == p.UserId)
                || !recordings.Any(r => r.UserId == p.UserId && r.TimeStart <= p.TimeEnd && r.TimeEnd >= p.TimeStart))
            .Select(p => new { p.UserId, p.TimeStart, p.TimeEnd }).ToListAsync(cancellationToken);
        return missing.Concat(orphaned).Select(r => new RiderTimeRange(r.UserId, r.TimeStart, r.TimeEnd)).Distinct().ToList();
    }

    /// <summary>The recorded seconds with power of one recording inside [<paramref name="from"/>, <paramref name="to"/>].</summary>
    private static async IAsyncEnumerable<(DateTime Time, int Watts)> PowerAsync(StatisticsDbContext storage, Guid recordingId, DateTime from,
        DateTime to, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var samples = storage.Set<DeviceSample>().AsNoTracking()
            .Where(s => s.RecordingId == recordingId && s.Time >= from && s.Time <= to && s.Power != null)
            .Select(s => new { s.Time, s.Power });
        await foreach (var sample in samples.AsAsyncEnumerable().WithCancellation(cancellationToken))
            yield return (sample.Time, sample.Power!.Value);
    }
}
