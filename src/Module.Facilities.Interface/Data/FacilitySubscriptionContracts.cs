namespace VeloTime.Module.Facilities.Interface.Data;

/// <summary>One feature at one facility as stored, and whether it is in effect now.</summary>
public sealed class FacilitySubscriptionFeatureDTO
{
    public string Feature { get; set; } = "";
    /// <summary>The switch as a platform admin left it.</summary>
    public bool Active { get; set; }
    /// <summary>Active, not past <see cref="ValidUntilUtc"/>, and (for Info screens) Website in effect.</summary>
    public bool InEffect { get; set; }
    public DateTimeOffset? ValidUntilUtc { get; set; }
    public string? Note { get; set; }
    public string? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAtUtc { get; set; }
    /// <summary>Optimistic concurrency token; 0 when the feature was never set.</summary>
    public int Version { get; set; }
}

/// <summary>One change of one feature, newest first in <see cref="FacilitySubscriptionDTO.History"/>.</summary>
public sealed class FacilitySubscriptionChangeDTO
{
    public string Feature { get; set; } = "";
    public bool Active { get; set; }
    public DateTimeOffset? ValidUntilUtc { get; set; }
    public string? Note { get; set; }
    public string ChangedBy { get; set; } = "";
    public DateTimeOffset ChangedAtUtc { get; set; }
}

/// <summary>A facility's subscription: both features and their change history.</summary>
public sealed class FacilitySubscriptionDTO
{
    public Guid FacilityId { get; set; }
    public List<FacilitySubscriptionFeatureDTO> Features { get; set; } = [];
    public List<FacilitySubscriptionChangeDTO> History { get; set; } = [];
}

/// <param name="Active">Switch the feature on or off.</param>
/// <param name="ValidUntilUtc">Optional end of the paid period or trial; the feature stops by itself then.</param>
/// <param name="Note">Optional reason shown in the history (at most 500 characters).</param>
/// <param name="Version">The version last read; a stale version is refused with 409.</param>
public sealed record SetFacilitySubscriptionRequest(bool Active, DateTimeOffset? ValidUntilUtc, string? Note, int Version);

/// <summary>The features in effect at one facility, with the earliest moment one of them ends by itself.</summary>
public sealed class FacilityVisibilityEntry
{
    public Guid FacilityId { get; set; }
    public bool Website { get; set; }
    public bool Displays { get; set; }
    public DateTimeOffset? WebsiteUntilUtc { get; set; }
    public DateTimeOffset? DisplaysUntilUtc { get; set; }
    /// <summary>
    /// A facility admin switched live timing off here: live streams show nothing from this facility to anyone but
    /// platform admins. Not a paid feature, so it is listed even without Website.
    /// </summary>
    public bool LiveTimingOff { get; set; }
    /// <summary>
    /// When official statistics start: the facility's opening date at local midnight, as UTC on a whole hour (see
    /// <see cref="FacilityOpening.OfficialFromUtc"/>). Public and official views leave out times that end before it;
    /// the rider's own views keep them. Null: no opening date. Listed even without Website.
    /// </summary>
    public DateTimeOffset? OfficialFromUtc { get; set; }
    /// <summary>The facility's IANA time zone, in which its days start. Null from a Facilities release before it was sent.</summary>
    public string? TimeZone { get; set; }
}

/// <summary>
/// Which facilities have which features in effect, and which have live timing switched off. Readers cache it under
/// <see cref="FacilitySubscriptionCacheKeys.Visibility"/> and evaluate end dates against the clock, so a cached copy
/// never shows a feature past its end. A facility that is not listed has nothing in effect. Kept as a flat class with
/// settable properties so the module cache serializer can round-trip it.
/// </summary>
public sealed class FacilityVisibilitySnapshot
{
    public List<FacilityVisibilityEntry> Facilities { get; set; } = [];

    public bool IsVisible(Guid facilityId, string feature, DateTimeOffset now) =>
        Facilities.Any(entry => entry.FacilityId == facilityId && entry.Has(feature, now));

    /// <summary>The facilities with <paramref name="feature"/> in effect at <paramref name="now"/>.</summary>
    public IReadOnlyList<Guid> VisibleFacilities(string feature, DateTimeOffset now) =>
        Facilities.Where(entry => entry.Has(feature, now)).Select(entry => entry.FacilityId).Distinct().ToList();

    /// <summary>The facilities whose live timing a facility admin switched off.</summary>
    public IReadOnlyList<Guid> LiveTimingOffFacilities() =>
        Facilities.Where(entry => entry.LiveTimingOff).Select(entry => entry.FacilityId).Distinct().ToList();

    /// <summary>The official start of every facility with an opening date.</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> OfficialStarts() =>
        Facilities.Where(entry => entry.OfficialFromUtc is not null).GroupBy(entry => entry.FacilityId)
            .ToDictionary(group => group.Key, group => group.Max(entry => entry.OfficialFromUtc!.Value));
}

public static class FacilityVisibilityEntryExtensions
{
    public static bool Has(this FacilityVisibilityEntry entry, string feature, DateTimeOffset now)
    {
        var website = entry.Website && (entry.WebsiteUntilUtc is not { } until || now < until);
        return feature switch
        {
            FacilityFeatures.Website => website,
            FacilityFeatures.Displays => website && entry.Displays && (entry.DisplaysUntilUtc is not { } displaysUntil || now < displaysUntil),
            _ => false
        };
    }
}

/// <summary>Reads the cached visibility snapshot. APIs that expose facility data check it; ingestion never does.</summary>
public interface IFacilityVisibility
{
    Task<FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default);
}

public static class FacilityVisibilityExtensions
{
    public static async Task<bool> IsVisibleAsync(this IFacilityVisibility visibility, Guid facilityId, string feature,
        TimeProvider? clock = null, CancellationToken cancellationToken = default) =>
        (await visibility.GetAsync(cancellationToken)).IsVisible(facilityId, feature, (clock ?? TimeProvider.System).GetUtcNow());

    public static async Task<IReadOnlyList<Guid>> VisibleFacilitiesAsync(this IFacilityVisibility visibility, string feature,
        TimeProvider? clock = null, CancellationToken cancellationToken = default) =>
        (await visibility.GetAsync(cancellationToken)).VisibleFacilities(feature, (clock ?? TimeProvider.System).GetUtcNow());
}
