namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// A transponder a facility admin marked as a derny (pacing motorbike) at a facility (docs/derny-paced-plan.md).
/// While it is on track there (<see cref="DernyPresence"/>), every time at the facility that overlaps is derny-paced:
/// excluded from Hall of Fame times and optionally hidden on info screens. Undated: marking or unmarking applies to
/// the transponder's whole history at the facility, through a recompute.
/// </summary>
public class DernyTransponder
{
    public Guid FacilityId { get; init; }
    public Guid TransponderId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
}

/// <summary>
/// A period a derny transponder was on track at a facility: from one of its passings to its last passing before a gap
/// longer than <c>Statistics:Recompute:DernyGap</c>. Derived by the derny's own recompute and diff-applied there; a
/// change queues a facility-wide recompute over the changed span so the overlapping entries are re-marked.
/// Identity is (transponder, facility, start).
/// </summary>
public class DernyPresence
{
    public Guid TransponderId { get; init; }
    public Guid FacilityId { get; init; }
    public DateTime TimeStart { get; init; }
    public DateTime TimeEnd { get; set; }
}
