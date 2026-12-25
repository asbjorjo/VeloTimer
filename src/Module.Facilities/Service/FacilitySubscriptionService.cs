using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;

namespace VeloTime.Module.Facilities.Service;

/// <summary>Why a subscription change was refused.</summary>
public enum FacilitySubscriptionChangeError
{
    None,
    FacilityNotFound,
    UnknownFeature,
    /// <summary>Info screens can only be switched on while Website is in effect.</summary>
    WebsiteRequired,
    /// <summary>The end date is not in the future.</summary>
    ValidUntilInPast,
    NoteTooLong,
    /// <summary>The version sent is not the stored one.</summary>
    VersionConflict,
}

/// <summary>
/// Manual facility subscriptions (docs/facility-subscription-plan.md). Facilities owns the record; readers cache the
/// visibility snapshot under <see cref="FacilitySubscriptionCacheKeys.Visibility"/>, which every change evicts.
/// </summary>
public sealed class FacilitySubscriptionService(FacilityDbContext storage, HybridCache cache, TimeProvider clock,
    ILogger<FacilitySubscriptionService> logger)
{
    /// <summary>Both features and their history; null when the facility does not exist.</summary>
    public async Task<FacilitySubscriptionDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken)) return null;
        var rows = await storage.Set<FacilitySubscription>().AsNoTracking()
            .Where(row => row.FacilityId == facilityId).ToListAsync(cancellationToken);
        var history = await storage.Set<FacilitySubscriptionChange>().AsNoTracking()
            .Where(change => change.FacilityId == facilityId)
            .OrderByDescending(change => change.ChangedAtUtc).Take(100).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var websiteInEffect = rows.SingleOrDefault(row => row.Feature == FacilityFeatures.Website)?.IsActiveAt(now) == true;
        return new FacilitySubscriptionDTO
        {
            FacilityId = facilityId,
            Features = FacilityFeatures.All.Select(feature =>
            {
                var row = rows.SingleOrDefault(candidate => candidate.Feature == feature);
                var active = row?.IsActiveAt(now) == true;
                return new FacilitySubscriptionFeatureDTO
                {
                    Feature = feature,
                    Active = row?.Active == true,
                    InEffect = feature == FacilityFeatures.Displays ? active && websiteInEffect : active,
                    ValidUntilUtc = row?.ValidUntilUtc,
                    Note = row?.Note,
                    ChangedBy = row?.ChangedBy,
                    ChangedAtUtc = row?.ChangedAtUtc,
                    Version = row?.Version ?? 0,
                };
            }).ToList(),
            History = history.Select(change => new FacilitySubscriptionChangeDTO
            {
                Feature = change.Feature,
                Active = change.Active,
                ValidUntilUtc = change.ValidUntilUtc,
                Note = change.Note,
                ChangedBy = change.ChangedBy,
                ChangedAtUtc = change.ChangedAtUtc,
            }).ToList(),
        };
    }

    /// <summary>Switches one feature, records the change, then evicts the shared visibility snapshot.</summary>
    public async Task<FacilitySubscriptionChangeError> SetAsync(Guid facilityId, string feature, SetFacilitySubscriptionRequest request,
        string changedBy, CancellationToken cancellationToken = default)
    {
        if (!FacilityFeatures.IsKnown(feature)) return FacilitySubscriptionChangeError.UnknownFeature;
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken))
            return FacilitySubscriptionChangeError.FacilityNotFound;
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note?.Length > FacilitySubscription.NoteMaxLength) return FacilitySubscriptionChangeError.NoteTooLong;
        var now = clock.GetUtcNow();
        var validUntil = request.ValidUntilUtc?.ToUniversalTime();
        if (request.Active && validUntil is { } until && until <= now) return FacilitySubscriptionChangeError.ValidUntilInPast;

        var rows = await storage.Set<FacilitySubscription>().Where(row => row.FacilityId == facilityId).ToListAsync(cancellationToken);
        if (feature == FacilityFeatures.Displays && request.Active &&
            rows.SingleOrDefault(row => row.Feature == FacilityFeatures.Website)?.IsActiveAt(now) != true)
            return FacilitySubscriptionChangeError.WebsiteRequired;

        var row = rows.SingleOrDefault(candidate => candidate.Feature == feature);
        if ((row?.Version ?? 0) != request.Version) return FacilitySubscriptionChangeError.VersionConflict;
        if (row is null)
        {
            row = new FacilitySubscription { FacilityId = facilityId, Feature = feature };
            storage.Add(row);
        }
        row.Active = request.Active;
        row.Source = FacilitySubscription.ManualSource;
        row.ValidUntilUtc = validUntil;
        row.Note = note;
        row.ChangedBy = changedBy;
        row.ChangedAtUtc = now;
        row.Version = request.Version + 1;
        storage.Add(new FacilitySubscriptionChange
        {
            Id = Guid.NewGuid(), FacilityId = facilityId, Feature = feature, Active = request.Active, ValidUntilUtc = validUntil,
            Note = note, ChangedBy = changedBy, ChangedAtUtc = now,
        });
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException || IsUniqueViolation(exception))
        {
            return FacilitySubscriptionChangeError.VersionConflict;
        }
        await EvictAsync();
        return FacilitySubscriptionChangeError.None;
    }

    /// <summary>The features in effect per facility; end dates travel along so cached copies expire them locally.</summary>
    public async Task<FacilityVisibilitySnapshot> VisibilityAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var rows = await storage.Set<FacilitySubscription>().AsNoTracking()
            .Where(row => row.Active && (row.ValidUntilUtc == null || row.ValidUntilUtc > now)).ToListAsync(cancellationToken);
        var liveTimingOff = (await storage.Set<Facility>().AsNoTracking().Where(facility => !facility.LiveTiming)
            .Select(facility => facility.Id).ToListAsync(cancellationToken)).ToHashSet();
        // Official starts of facilities with an opening date, so public statistics leave out earlier times.
        var openings = (await storage.Set<Facility>().AsNoTracking().Where(facility => facility.OpeningDate != null)
                .Select(facility => new { facility.Id, facility.OpeningDate, facility.TimeZone }).ToListAsync(cancellationToken))
            .ToDictionary(facility => facility.Id, facility => FacilityOpening.OfficialFromUtc(facility.OpeningDate!.Value, facility.TimeZone));
        var timeZones = await storage.Set<Facility>().AsNoTracking()
            .ToDictionaryAsync(facility => facility.Id, facility => facility.TimeZone, cancellationToken);
        // Facilities with live timing switched off or an opening date are listed even without Website.
        var groups = rows.GroupBy(row => row.FacilityId).ToDictionary(group => group.Key, group => group.ToList());
        return new FacilityVisibilitySnapshot
        {
            Facilities = groups.Keys.Union(liveTimingOff).Union(openings.Keys).Select(facilityId =>
            {
                var group = groups.GetValueOrDefault(facilityId, []);
                var website = group.SingleOrDefault(row => row.Feature == FacilityFeatures.Website);
                var displays = group.SingleOrDefault(row => row.Feature == FacilityFeatures.Displays);
                return new FacilityVisibilityEntry
                {
                    FacilityId = facilityId,
                    Website = website is not null,
                    WebsiteUntilUtc = website?.ValidUntilUtc,
                    Displays = displays is not null,
                    DisplaysUntilUtc = displays?.ValidUntilUtc,
                    LiveTimingOff = liveTimingOff.Contains(facilityId),
                    OfficialFromUtc = openings.TryGetValue(facilityId, out var officialFrom) ? officialFrom : null,
                    TimeZone = timeZones.GetValueOrDefault(facilityId),
                };
            }).Where(entry => entry.Website || entry.LiveTimingOff || entry.OfficialFromUtc is not null).OrderBy(entry => entry.FacilityId).ToList(),
        };
    }

    private Task EvictAsync() => FacilityVisibilityCache.EvictAsync(cache, logger);

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException?.GetType().GetProperty("SqlState")?.GetValue(exception.InnerException) as string == "23505";
}

/// <summary>Removes the shared visibility snapshot after a subscription or live timing change.</summary>
public static class FacilityVisibilityCache
{
    public static async Task EvictAsync(HybridCache cache, ILogger logger)
    {
        // The change is committed; a failed eviction heals within the readers' 60 second lifetime.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await cache.RemoveAsync(FacilitySubscriptionCacheKeys.Visibility, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Evicting the facility visibility snapshot failed; readers refresh within {Lifetime}.",
                FacilitySubscriptionCacheKeys.Lifetime);
        }
    }
}
