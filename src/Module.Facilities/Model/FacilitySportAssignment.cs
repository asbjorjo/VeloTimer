using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Facilities.Model;

/// <summary>
/// The facility runs <see cref="Sport"/> over [ValidFromUtc, ValidToUtc) (docs/multi-sport-plan.md). Assignments of
/// one facility never overlap (an exclusion constraint); time none covers counts as <see cref="SportProfiles.DefaultSport"/>.
/// </summary>
public class FacilitySportAssignment : IEffectiveInterval
{
    private DateTimeOffset? validFromUtc;
    private DateTimeOffset? validToUtc;

    public Guid Id { get; init; }
    public Guid FacilityId { get; init; }
    public SportType Sport { get; set; } = SportProfiles.DefaultSport;
    /// <summary>Optional override of the sport's default session gap.</summary>
    public TimeSpan? SessionGap { get; set; }
    /// <summary>Optional override of the sport's primary metric.</summary>
    public PrimaryMetric? PrimaryMetric { get; set; }

    public DateTimeOffset? ValidFromUtc
    {
        get => validFromUtc;
        set => validFromUtc = value?.ToUniversalTime();
    }

    public DateTimeOffset? ValidToUtc
    {
        get => validToUtc;
        set => validToUtc = value?.ToUniversalTime();
    }

    public bool Contains(DateTimeOffset at) =>
        (!ValidFromUtc.HasValue || ValidFromUtc.Value <= at) && (!ValidToUtc.HasValue || at < ValidToUtc.Value);
}
