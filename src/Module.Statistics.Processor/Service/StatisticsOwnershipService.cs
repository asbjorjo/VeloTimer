using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Module.Statistics.Service;

public sealed class StatisticsOwnershipService(StatisticsDbContext storage, ITransponderOwnershipReader ownershipReader)
{
    /// <summary>
    /// The only writer of entry owners (plan §5.5): assigns owners to derived entries inside the recompute's transaction, which already holds the
    /// transponder lock (see <see cref="LockTransponderAsync"/>). Owner profiles are locked in UUID order.
    /// </summary>
    public Task ApplyOwnersAsync(Guid transponderId, IReadOnlyList<StatisticsEntry> entries, CancellationToken cancellationToken) =>
        ApplyOwnersAsync(transponderId, entries, [], cancellationToken);

    /// <summary>
    /// Sets each entry's owner, and each riding session's owner to the transponder's owner at the session's start
    /// (an ownership change inside a session leaves the session with the earlier owner; its entries keep their own).
    /// </summary>
    public async Task ApplyOwnersAsync(Guid transponderId, IReadOnlyList<StatisticsEntry> entries,
        IReadOnlyList<RidingSession> sessions, CancellationToken cancellationToken)
    {
        if (entries.Count == 0 && sessions.Count == 0) return;
        var owners = await ReadOwnersAsync(transponderId, cancellationToken);
        await LockOwnersAsync(owners, cancellationToken);
        await AssignAsync(entries, owners, cancellationToken);
        foreach (var session in sessions)
        {
            var matches = owners.Where(owner => session.TimeStart >= owner.OwnedFrom.UtcDateTime &&
                    (!owner.OwnedTo.HasValue || session.TimeStart < owner.OwnedTo.Value.UtcDateTime))
                .Select(owner => owner.OwnerId).Distinct().ToList();
            if (matches.Count > 1) throw new InvalidOperationException($"Conflicting owners for riding session {session.Id}.");
            session.StatsProfileUserId = matches.Count == 0 ? null : matches[0];
            session.OwnedUntil = matches.Count == 0 ? null : OwnedUntil(session, matches[0], owners);
        }
    }

    /// <summary>When the owner at the session's start lost the transponder, if before its end; adjoining periods of the same
    /// owner count as one.</summary>
    private static DateTime? OwnedUntil(RidingSession session, Guid ownerId, IReadOnlyList<TransponderOwnershipDTO> owners)
    {
        var until = session.TimeStart;
        foreach (var period in owners.Where(owner => owner.OwnerId == ownerId).OrderBy(owner => owner.OwnedFrom))
        {
            if (period.OwnedFrom.UtcDateTime > until) break;
            if (period.OwnedTo is not { } end) return null;
            if (end.UtcDateTime > until) until = end.UtcDateTime;
        }
        // As stored, so that a later recompute does not see a change.
        return until < session.TimeEnd ? StatisticsStoragePrecision.Timestamp(until) : null;
    }

    /// <summary>
    /// Takes the locks of every profile that owns or owned the transponder, in UUID order, only if all are free right
    /// now. A recompute claim calls this after the transponder lock and skips the transponder when it returns false, so
    /// a worker never waits for a long recompute of another transponder of the same owner (2026-12-09: three config
    /// changes on one facility queued every transponder in the same order, and parallel background recomputes of
    /// one owner's transponders timed out on the profile lock). Locks taken before a busy one are released when the
    /// caller rolls back. <see cref="ApplyOwnersAsync(Guid, IReadOnlyList{StatisticsEntry}, IReadOnlyList{RidingSession}, CancellationToken)"/>
    /// takes them again, which PostgreSQL grants at once to the same transaction.
    /// </summary>
    public async Task<bool> TryLockOwnersAsync(Guid transponderId, CancellationToken cancellationToken)
    {
        var owners = await ReadOwnersAsync(transponderId, cancellationToken);
        foreach (var ownerId in owners.Select(owner => owner.OwnerId).Distinct().Order())
            if (!await StatisticsLocks.TryLockProfileAsync(storage, ownerId, cancellationToken)) return false;
        return true;
    }

    /// <summary>Serializes recomputes and ownership reconciliation for one transponder across replicas.</summary>
    public Task LockTransponderAsync(Guid transponderId, CancellationToken cancellationToken) =>
        StatisticsLocks.LockTransponderAsync(storage, transponderId, cancellationToken);

    private async Task<IReadOnlyList<TransponderOwnershipDTO>> ReadOwnersAsync(Guid transponderId, CancellationToken cancellationToken)
    {
        var owners = await ownershipReader.ReadAsync(transponderId, cancellationToken);
        foreach (var owner in owners) Validate(owner, transponderId);
        return owners;
    }

    private static void Validate(TransponderOwnershipDTO owner, Guid transponderId)
    {
        if (owner.TransponderId != transponderId || owner.OwnerId == Guid.Empty ||
            owner.OwnedTo.HasValue && owner.OwnedTo <= owner.OwnedFrom)
            throw new InvalidOperationException("Invalid transponder ownership period.");
    }

    private async Task<int> AssignAsync(IEnumerable<StatisticsEntry> entries,
        IReadOnlyList<TransponderOwnershipDTO> owners, CancellationToken cancellationToken)
    {
        var updated = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = owners.Where(owner => entry.TimeStart >= owner.OwnedFrom.UtcDateTime &&
                (!owner.OwnedTo.HasValue || entry.TimeStart < owner.OwnedTo.Value.UtcDateTime &&
                    entry.TimeEnd <= owner.OwnedTo.Value.UtcDateTime))
                .Select(owner => owner.OwnerId).Distinct().ToList();
            if (matches.Count > 1) throw new InvalidOperationException($"Conflicting owners for statistics entry {entry.Id}.");
            Guid? ownerId = matches.Count == 0 ? null : matches[0];
            if (ownerId.HasValue && await storage.Set<StatsProfile>().FindAsync([ownerId.Value], cancellationToken) is null)
                storage.Add(new StatsProfile { UserId = ownerId.Value, ProfileName = ProfileNames.Placeholder(ownerId.Value), IsPublic = true });
            if (entry.StatsProfileUserId == ownerId) continue;
            entry.StatsProfileUserId = ownerId;
            updated++;
        }
        return updated;
    }

    private async Task LockOwnersAsync(IReadOnlyList<TransponderOwnershipDTO> owners, CancellationToken cancellationToken)
    {
        foreach (var ownerId in owners.Select(owner => owner.OwnerId).Distinct().Order())
            await AdvisoryLockAsync(StatisticsLocks.ProfileKey(ownerId), cancellationToken);
    }

    private Task AdvisoryLockAsync(string key, CancellationToken cancellationToken) =>
        StatisticsLocks.AdvisoryLockAsync(storage, key, cancellationToken);
}
