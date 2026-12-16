using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

public static class TransponderStatusQuery
{
    /// <summary>How many of the latest visible passings the low signal indicator looks at.</summary>
    public const int LowSignalSampleSize = 1000;

    /// <summary>
    /// The share of those passings that must carry the decoder's low signal flag before the indicator shows,
    /// so a few weak reads do not mark a healthy transponder.
    /// </summary>
    public const int LowSignalMinimumPercent = 5;

    public static async Task<TransponderStatus?> GetAsync(TimingDbContext storage, Guid id, Guid? ownerId,
        DateTimeOffset now, int ownershipPage, int warningPage, int pageSize, CancellationToken cancellationToken)
    {
        TransponderQuery.Validate(ownershipPage, pageSize);
        TransponderQuery.Validate(warningPage, pageSize);
        var utcNow = now.UtcDateTime;
        var transponder = await storage.Set<Transponder>().AsNoTracking()
            .Where(item => item.Id == id && (!ownerId.HasValue || item.Owners.Any(owner =>
                owner.OwnerId == ownerId && owner.OwnedFrom <= utcNow &&
                (!owner.OwnedTo.HasValue || owner.OwnedTo > utcNow))))
            .SingleOrDefaultAsync(cancellationToken);
        if (transponder is null) return null;

        var ownerships = storage.Set<TransponderOwner>().AsNoTracking()
            .Where(owner => owner.TransponderId == id && (!ownerId.HasValue || owner.OwnerId == ownerId));
        var ownershipCount = await ownerships.CountAsync(cancellationToken);
        var owners = await ownerships.OrderByDescending(owner => owner.OwnedFrom).ThenBy(owner => owner.Id)
            .Skip(ownershipPage * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var passings = storage.Set<Passing>().AsNoTracking()
            .Where(passing => passing.TransponderId == id && passing.Time <= utcNow);
        if (ownerId.HasValue)
            passings = passings.Where(passing => ownerships.Any(owner =>
                owner.OwnedFrom <= passing.Time && (!owner.OwnedTo.HasValue || passing.Time < owner.OwnedTo)));

        var lastSeen = await Sightings(passings.OrderByDescending(passing => passing.Time).ThenBy(passing => passing.Id))
            .FirstOrDefaultAsync(cancellationToken);
        var cutoff = utcNow.AddDays(-7);
        var warnings = passings.Where(passing => passing.Time >= cutoff &&
            (passing.LowBattery || passing.LowStrength || passing.LowHits));
        var count = await warnings.CountAsync(cancellationToken);
        var lowBattery = await warnings.AnyAsync(passing => passing.LowBattery, cancellationToken);
        var lowStrength = await HasLowSignalAsync(passings, cancellationToken);
        var lowHits = await warnings.AnyAsync(passing => passing.LowHits, cancellationToken);
        var warningPageItems = await Sightings(warnings.OrderByDescending(passing => passing.Time).ThenBy(passing => passing.Id)
            .Skip(warningPage * pageSize).Take(pageSize)).ToListAsync(cancellationToken);
        return new(transponder.Id, transponder.Label,
            transponder.DisplayCode,
            transponder.SystemId, transponder.Type.ToString(), !ownerId.HasValue, lastSeen,
            new DateTimeOffset(cutoff, TimeSpan.Zero), now.ToUniversalTime(),
            lowBattery, lowStrength, lowHits, owners.Select(TransponderOwnershipService.ToDto).ToList(),
            ownershipCount, warningPageItems, count);
    }

    private static async Task<bool> HasLowSignalAsync(IQueryable<Passing> passings, CancellationToken cancellationToken)
    {
        var recent = passings.OrderByDescending(passing => passing.Time).ThenBy(passing => passing.Id)
            .Take(LowSignalSampleSize);
        var low = await recent.CountAsync(passing => passing.LowStrength, cancellationToken);
        if (low == 0) return false;
        var total = await recent.CountAsync(cancellationToken);
        return low * 100 >= LowSignalMinimumPercent * total;
    }

    private static IQueryable<TransponderSighting> Sightings(IQueryable<Passing> query) =>
        query.Select(passing => new TransponderSighting(passing.Id,
            new DateTimeOffset(passing.Time, TimeSpan.Zero),
            // The facility the installation served when the passing happened.
                passing.TimingPoint.Installation.FacilityAssignments
                    .Where(a => (a.ValidFromUtc == null || a.ValidFromUtc <= passing.Time) && (a.ValidToUtc == null || passing.Time < a.ValidToUtc))
                    .Select(a => (Guid?)a.FacilityId).FirstOrDefault() ?? Guid.Empty, passing.TimingPoint.InstallationId,
            passing.TimingPoint.Installation.Description, passing.TimingPointId, passing.TimingPoint.Description,
            passing.LowBattery, passing.LowStrength, passing.LowHits));
}
