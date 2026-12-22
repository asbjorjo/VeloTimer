using Microsoft.EntityFrameworkCore;
using SlimMessageBus;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Interface.Messages;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>
/// Edits an installation's dated facility assignments (plan §4.2, C2). An edit sets the facility from an
/// effective instant onward: assignments starting at or after it are replaced, the one spanning it is closed
/// there, and a new open-ended assignment starts there. Earlier history is never touched.
/// </summary>
public static class InstallationFacilityService
{
    /// <summary>
    /// Sets <paramref name="installation"/>'s facility from <paramref name="fromUtc"/> (null: its whole history)
    /// onward; a null <paramref name="facilityId"/> leaves it unassigned from then. Changes are tracked on
    /// <paramref name="storage"/> and <see cref="InstallationFacilityChangedV1"/> is published on
    /// <paramref name="bus"/>, which must be the outbox bus of the caller's open transaction. The caller saves
    /// and commits. Returns false when the edit changes nothing.
    /// </summary>
    public static async Task<bool> AssignAsync(TimingDbContext storage, IMessageBus? bus, Installation installation,
        Guid? facilityId, DateTime? fromUtc, CancellationToken cancellationToken)
    {
        if (facilityId == Guid.Empty) facilityId = null;
        if (fromUtc is { } from) fromUtc = Utc(from);
        var assignments = await storage.Set<InstallationFacilityAssignment>()
            .Where(a => a.InstallationId == installation.Id).ToListAsync(cancellationToken);
        var affected = assignments.Where(a => Overlaps(a, fromUtc)).ToList();
        var unchanged = facilityId is { } target
            ? affected.Count == 1 && affected[0].FacilityId == target && affected[0].ValidToUtc is null && Covers(affected[0], fromUtc)
            : affected.Count == 0;
        if (unchanged) return false;

        foreach (var assignment in affected)
        {
            if (Starts(assignment, fromUtc)) storage.Remove(assignment);
            else assignment.ValidToUtc = fromUtc;
        }
        if (facilityId is { } facility)
            storage.Add(new InstallationFacilityAssignment
            {
                Id = Guid.NewGuid(), InstallationId = installation.Id, FacilityId = facility, ValidFromUtc = fromUtc
            });
        installation.Facility = facilityId ?? Guid.Empty;
        if (bus is null)
            throw new InvalidOperationException("Changing an installation's facility requires the Timing outbox bus.");
        await bus.Publish(new InstallationFacilityChangedV1(Guid.NewGuid(), installation.Id, fromUtc, null),
            cancellationToken: cancellationToken);
        return true;
    }

    /// <summary>
    /// Serializes facility edits of one installation across API replicas until the transaction ends, so an edit always
    /// reads the assignments the one before it left. Take it before reading the installation or its assignments.
    /// </summary>
    public static async Task LockAsync(TimingDbContext storage, Guid installationId, CancellationToken cancellationToken)
    {
        if (!storage.Database.IsNpgsql()) return;
        var key = $"installation-facility:{installationId:D}";
        await storage.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    /// <summary>The assignments at another facility that an edit from <paramref name="fromUtc"/> (null: all history) replaces, wholly or in part.</summary>
    public static async Task<IReadOnlyList<Guid>> ReplacedAsync(TimingDbContext storage, Guid installationId, Guid facilityId,
        DateTime? fromUtc, CancellationToken cancellationToken)
    {
        var from = fromUtc is { } value ? Utc(value) : (DateTime?)null;
        return await storage.Set<InstallationFacilityAssignment>().AsNoTracking()
            .Where(a => a.InstallationId == installationId && a.FacilityId != facilityId &&
                (from == null || a.ValidToUtc == null || a.ValidToUtc > from))
            .Select(a => a.Id).ToListAsync(cancellationToken);
    }

    /// <summary>The instant as UTC; one without a kind is already UTC.</summary>
    public static DateTime Utc(DateTime value) =>
        DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc);

    public static InstallationFacilityAssignmentDTO ToDto(this InstallationFacilityAssignment assignment) =>
        new(assignment.Id, assignment.InstallationId, assignment.FacilityId, assignment.ValidFromUtc, assignment.ValidToUtc);

    /// <summary>True when the assignment covers any instant at or after <paramref name="from"/>.</summary>
    private static bool Overlaps(InstallationFacilityAssignment assignment, DateTime? from) =>
        from is not { } start || assignment.ValidToUtc is not { } end || end > start;

    /// <summary>True when the assignment already holds at <paramref name="from"/> (null: from the beginning).</summary>
    private static bool Covers(InstallationFacilityAssignment assignment, DateTime? from) =>
        assignment.ValidFromUtc is not { } begin || from is { } start && begin <= start;

    /// <summary>True when the assignment starts at or after <paramref name="from"/> (so the edit replaces all of it).</summary>
    private static bool Starts(InstallationFacilityAssignment assignment, DateTime? from) =>
        from is not { } start ? true : assignment.ValidFromUtc is { } begin && begin >= start;
}
