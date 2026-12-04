using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

public static class TransponderQuery
{
    public static void Validate(int page, int pageSize)
    {
        if (page < 0 || pageSize is < 1 or > 100 || page > int.MaxValue / pageSize)
            throw new ArgumentException("Page must be nonnegative and page size must be between 1 and 100, without offset overflow.");
    }

    public static async Task<TransponderPage> ListAsync(TimingDbContext storage, TransponderPageRequest request,
        Guid? ownerId, CancellationToken cancellationToken, bool statusAdministration = false)
    {
        Validate(request.Page, request.PageSize);
        ValidateSort(request.SortBy);
        var filters = request.Filters ?? new TransponderColumnFilters();
        if (filters.Status.HasValue && !Enum.IsDefined(filters.Status.Value))
            throw new ArgumentException("The transponder status filter is invalid.");
        ValidateUtcRange(filters.LastSeenUtcRange, filters.LastSeen.HasValue, "LastSeen");
        ValidateUtcRange(filters.OwnedFromUtcRange, filters.OwnedFrom.HasValue, "OwnedFrom");
        ValidateUtcRange(filters.OwnedToUtcRange, filters.OwnedTo.HasValue, "OwnedTo");

        var transponders = Visible(storage, ownerId);
        if (request.MatchingTransponderIds is { } ids)
            transponders = transponders.Where(transponder => ids.Contains(transponder.Id));
        else if (!string.IsNullOrEmpty(request.Search))
        {
            var search = request.Search.ToUpperInvariant();
            transponders = transponders.Where(transponder =>
                transponder.Label.ToUpper().Contains(search) || transponder.SystemId.ToUpper().Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(filters.Label))
        {
            var label = filters.Label.Trim().ToUpperInvariant();
            transponders = transponders.Where(transponder => transponder.Label.ToUpper().Contains(label));
        }
        if (!string.IsNullOrWhiteSpace(filters.Type))
        {
            var type = filters.Type.Trim();
            var matchingTypes = Enum.GetNames<TransponderType>()
                .Where(name => name.Contains(type, StringComparison.OrdinalIgnoreCase))
                .Select(name => Enum.Parse<TransponderType>(name))
                .ToArray();
            transponders = transponders.Where(transponder => matchingTypes.Contains(transponder.Type));
        }

        var now = DateTime.UtcNow;
        var owners = storage.Set<TransponderOwner>().AsNoTracking()
            .Where(owner => !ownerId.HasValue || owner.OwnerId == ownerId);
        // Keep unassigned rows, but do not turn filtered historical ownerships into unassigned rows.
        var rows = from transponder in transponders
                   join owner in owners on transponder.Id equals owner.TransponderId into ownerships
                   from owner in ownerships.DefaultIfEmpty()
                   where request.IncludeHistory || owner == null ||
                       owner.OwnedFrom <= now && (!owner.OwnedTo.HasValue || owner.OwnedTo > now)
                   select new { Transponder = transponder, Owner = owner,
                       CanViewStatus = statusAdministration || !ownerId.HasValue || transponder.Owners.Any(period => period.OwnerId == ownerId &&
                           period.OwnedFrom <= now && (!period.OwnedTo.HasValue || period.OwnedTo > now)) };
        if (request.MatchingOwnerIds is { } matchingOwnerIds)
            rows = rows.Where(row => row.Owner != null && matchingOwnerIds.Contains(row.Owner.OwnerId));

        var sightings = storage.Set<Passing>().AsNoTracking().Where(passing => passing.Time <= now);
        if (ownerId.HasValue && !statusAdministration)
        {
            var callerOwnerships = storage.Set<TransponderOwner>().AsNoTracking()
                .Where(owner => owner.OwnerId == ownerId);
            sightings = sightings.Where(passing => callerOwnerships.Any(owner =>
                owner.TransponderId == passing.TransponderId && owner.OwnedFrom <= passing.Time &&
                (!owner.OwnedTo.HasValue || passing.Time < owner.OwnedTo)));
        }

        var rowsWithLastSeen = rows.Select(row => new
        {
            row.Transponder,
            row.Owner,
            row.CanViewStatus,
            LastSeen = row.CanViewStatus
                ? sightings.Where(passing => passing.TransponderId == row.Transponder.Id)
                    .Select(passing => (DateTime?)passing.Time).Max()
                : (DateTime?)null
        });

        var ownedFromStart = filters.OwnedFrom?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var ownedToStart = filters.OwnedTo?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (ownedFromStart.HasValue)
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedFrom >= ownedFromStart &&
                row.Owner.OwnedFrom < ownedFromStart.Value.AddDays(1));
        if (ownedToStart.HasValue)
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedTo >= ownedToStart &&
                row.Owner.OwnedTo < ownedToStart.Value.AddDays(1));
        if (filters.OwnedFromUtcRange is { } ownedFromRange)
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.Owner != null &&
                row.Owner.OwnedFrom >= ownedFromRange.StartInclusive.UtcDateTime &&
                row.Owner.OwnedFrom < ownedFromRange.EndExclusive.UtcDateTime);
        if (filters.OwnedToUtcRange is { } ownedToRange)
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedTo >= ownedToRange.StartInclusive.UtcDateTime &&
                row.Owner.OwnedTo < ownedToRange.EndExclusive.UtcDateTime);
        if (filters.Status is { } status)
            rowsWithLastSeen = status switch
            {
                TransponderOwnershipStatus.Unassigned => rowsWithLastSeen.Where(row => row.Owner == null),
                TransponderOwnershipStatus.Scheduled => rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedFrom > now),
                TransponderOwnershipStatus.Ended => rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedFrom <= now &&
                    row.Owner.OwnedTo.HasValue && row.Owner.OwnedTo <= now),
                TransponderOwnershipStatus.Active => rowsWithLastSeen.Where(row => row.Owner != null && row.Owner.OwnedFrom <= now &&
                    (!row.Owner.OwnedTo.HasValue || row.Owner.OwnedTo > now)),
                _ => rowsWithLastSeen
            };
        if (filters.LastSeen.HasValue)
        {
            var start = filters.LastSeen.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var end = start.AddDays(1);
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.LastSeen >= start && row.LastSeen < end);
        }
        if (filters.LastSeenUtcRange is { } lastSeenRange)
            rowsWithLastSeen = rowsWithLastSeen.Where(row => row.LastSeen >= lastSeenRange.StartInclusive.UtcDateTime &&
                row.LastSeen < lastSeenRange.EndExclusive.UtcDateTime);

        var total = await rowsWithLastSeen.CountAsync(cancellationToken);
        var orderedRows = (request.SortBy, request.SortDescending) switch
        {
            ("type", false) => rowsWithLastSeen.OrderBy(row => row.Transponder.Type).ThenBy(row => row.Transponder.SystemId),
            ("type", true) => rowsWithLastSeen.OrderByDescending(row => row.Transponder.Type).ThenByDescending(row => row.Transponder.SystemId),
            ("lastSeen", false) => rowsWithLastSeen.OrderBy(row => row.LastSeen == null).ThenBy(row => row.LastSeen),
            ("lastSeen", true) => rowsWithLastSeen.OrderBy(row => row.LastSeen == null).ThenByDescending(row => row.LastSeen),
            ("ownedLastSeen", _) => rowsWithLastSeen
                .OrderByDescending(row => ownerId.HasValue && row.Transponder.Owners.Any(owner =>
                    owner.OwnerId == ownerId.Value && owner.OwnedFrom <= now &&
                    (!owner.OwnedTo.HasValue || owner.OwnedTo > now)))
                .ThenBy(row => row.LastSeen == null)
                .ThenByDescending(row => row.LastSeen),
            ("ownedFrom", false) => rowsWithLastSeen.OrderBy(row => row.Owner == null ? (DateTime?)null : row.Owner.OwnedFrom),
            ("ownedFrom", true) => rowsWithLastSeen.OrderByDescending(row => row.Owner == null ? (DateTime?)null : row.Owner.OwnedFrom),
            ("ownedTo", false) => rowsWithLastSeen.OrderBy(row => row.Owner == null ? (DateTime?)null : row.Owner.OwnedTo),
            ("ownedTo", true) => rowsWithLastSeen.OrderByDescending(row => row.Owner == null ? (DateTime?)null : row.Owner.OwnedTo),
            ("status", false) => rowsWithLastSeen.OrderBy(row => row.Owner == null ? "Unassigned" : row.Owner.OwnedFrom > now ? "Scheduled" :
                row.Owner.OwnedTo.HasValue && row.Owner.OwnedTo <= now ? "Ended" : "Active"),
            ("status", true) => rowsWithLastSeen.OrderByDescending(row => row.Owner == null ? "Unassigned" : row.Owner.OwnedFrom > now ? "Scheduled" :
                row.Owner.OwnedTo.HasValue && row.Owner.OwnedTo <= now ? "Ended" : "Active"),
            ("label", false) => rowsWithLastSeen.OrderBy(row => row.Transponder.Label),
            ("label", true) => rowsWithLastSeen.OrderByDescending(row => row.Transponder.Label),
            (null or "", false) => rowsWithLastSeen.OrderBy(row => row.Transponder.Label),
            (null or "", true) => rowsWithLastSeen.OrderByDescending(row => row.Transponder.Label),
            _ => rowsWithLastSeen.OrderBy(row => row.Transponder.Label)
        };
        var page = await orderedRows.ThenBy(row => row.Transponder.Label).ThenBy(row => row.Transponder.Id)
            .ThenBy(row => row.Owner == null ? (DateTime?)null : row.Owner.OwnedFrom)
            .ThenBy(row => row.Owner == null ? (Guid?)null : row.Owner.Id)
            .Skip(request.Page * request.PageSize).Take(request.PageSize).ToListAsync(cancellationToken);
        return new(page.Select(row => new TransponderRow(
            new(row.Transponder.Id, row.Transponder.Type.ToString(), row.Transponder.SystemId, row.Transponder.Label, [],
                row.LastSeen is { } time
                    ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null, row.CanViewStatus),
            row.Owner is null ? null : TransponderOwnershipService.ToDto(row.Owner))).ToList(), total);
    }

    public static async Task<TransponderLookupPage> LookupAsync(TimingDbContext storage, int page, int pageSize,
        string? search, bool includeOwners, Guid? ownerId, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? matchingOwnerIds = null)
    {
        Validate(page, pageSize);
        if (matchingOwnerIds is { Count: > 100 })
            throw new ArgumentException("At most 100 matching owner IDs are allowed.");
        var query = Visible(storage, ownerId);
        if (!string.IsNullOrEmpty(search))
        {
            var text = search.ToUpperInvariant();
            // A printed code such as HT-24422 is stored as its decoder system ID.
            var codeSystemId = TransponderFactory.TryParseCode(TransponderType.MylapsProChip, search, out var parsed) ? parsed : null;
            var owners = matchingOwnerIds?.Distinct().ToArray() ?? [];
            query = query.Where(transponder => transponder.Label.ToUpper().Contains(text) || transponder.SystemId.ToUpper().Contains(text) ||
                (codeSystemId != null && transponder is MylapsProChipTransponder && transponder.SystemId == codeSystemId) ||
                transponder.Owners.Any(owner => owners.Contains(owner.OwnerId)));
        }
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(transponder => transponder.Label).ThenBy(transponder => transponder.Id)
            .Skip(page * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new(await ToLookupItemsAsync(storage, items, includeOwners, ownerId, cancellationToken), total);
    }

    /// <summary>Resolves transponder IDs to lookup items, skipping unknown IDs.</summary>
    public static async Task<IReadOnlyList<TransponderLookupItem>> ResolveAsync(TimingDbContext storage,
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids is null || ids.Count > 100 || ids.Contains(Guid.Empty))
            throw new ArgumentException("Provide at most 100 nonempty transponder IDs.");
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0) return [];
        var items = await storage.Set<Transponder>().AsNoTracking().Where(transponder => distinct.Contains(transponder.Id))
            .OrderBy(transponder => transponder.Label).ThenBy(transponder => transponder.Id).ToListAsync(cancellationToken);
        return await ToLookupItemsAsync(storage, items, false, null, cancellationToken);
    }

    private static async Task<IReadOnlyList<TransponderLookupItem>> ToLookupItemsAsync(TimingDbContext storage,
        IReadOnlyList<Transponder> items, bool includeOwners, Guid? ownerId, CancellationToken cancellationToken)
    {
        var ids = items.Select(item => item.Id).ToArray();
        var owners = ids.Length > 0
            ? await storage.Set<TransponderOwner>().AsNoTracking()
                .Where(owner => ids.Contains(owner.TransponderId) && (!ownerId.HasValue || owner.OwnerId == ownerId))
                .OrderBy(owner => owner.Id)
                .Select(owner => new { owner.TransponderId, owner.OwnerId, owner.OwnedFrom, owner.OwnedTo }).ToListAsync(cancellationToken)
            : [];
        var now = DateTime.UtcNow;
        return items.Select(item =>
        {
            var history = owners.Where(owner => owner.TransponderId == item.Id).ToList();
            var current = history.Where(owner => owner.OwnedFrom <= now && (!owner.OwnedTo.HasValue || owner.OwnedTo > now))
                .OrderByDescending(owner => owner.OwnedFrom).FirstOrDefault();
            return new TransponderLookupItem(item.Id, item.Label, item.SystemId,
                includeOwners ? history.Select(owner => owner.OwnerId).ToList() : [],
                item.Type.ToString(), item.DisplayCode, current?.OwnerId);
        }).ToList();
    }

    private static IQueryable<Transponder> Visible(TimingDbContext storage, Guid? ownerId) =>
        storage.Set<Transponder>().AsNoTracking()
            .Where(transponder => !ownerId.HasValue || transponder.Owners.Any(owner => owner.OwnerId == ownerId));

    private static void ValidateUtcRange(UtcInstantRange? range, bool hasLegacyDate, string field)
    {
        if (range is null)
            return;

        if (hasLegacyDate)
            throw new ArgumentException($"{field} cannot be filtered by both a UTC instant range and a calendar day.");
        if (range.StartInclusive == default || range.EndExclusive == default)
            throw new ArgumentException($"The {field} UTC instant range must include both bounds.");
        if (range.StartInclusive.Offset != TimeSpan.Zero || range.EndExclusive.Offset != TimeSpan.Zero)
            throw new ArgumentException($"Both {field} UTC instant range bounds must have a zero UTC offset.");
        if (range.StartInclusive >= range.EndExclusive)
            throw new ArgumentException($"The {field} UTC instant range start must precede its exclusive end.");
    }

    private static void ValidateSort(string? sortBy)
    {
        if (sortBy is not (null or "" or "label" or "type" or "lastSeen" or "ownedLastSeen" or "ownedFrom" or "ownedTo" or "status"))
            throw new ArgumentException("The transponder sort column is invalid.");
    }
}
