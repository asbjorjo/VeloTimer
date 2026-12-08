using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Facilities.Interface.Data;

/// <summary>
/// The facility runs <see cref="Sport"/> over [ValidFromUtc, ValidToUtc); null bounds are unbounded. Assignments of one
/// facility never overlap. Unset overrides fall back to the sport's defaults (<see cref="SportProfiles.For"/>).
/// </summary>
public sealed class FacilitySportAssignmentDTO
{
    public required SportType Sport { get; init; }
    public required DateTimeOffset? ValidFromUtc { get; init; }
    public required DateTimeOffset? ValidToUtc { get; init; }
    /// <summary>Optional override of the sport's session gap.</summary>
    public TimeSpan? SessionGap { get; init; }
    /// <summary>Optional override of the sport's primary metric.</summary>
    public PrimaryMetric? PrimaryMetric { get; init; }
}

/// <summary>
/// Sets the facility's sport over [ValidFromUtc, ValidToUtc), replacing whatever sport it had in that interval; the
/// assignments around it are trimmed or split. To end a sport, set the next one from that date.
/// </summary>
public sealed record SetFacilitySportRequest
{
    public required SportType Sport { get; init; }
    public required DateTimeOffset? ValidFromUtc { get; init; }
    public required DateTimeOffset? ValidToUtc { get; init; }
    /// <summary>Optional session gap override, from one minute to 24 hours.</summary>
    public TimeSpan? SessionGap { get; init; }
    public PrimaryMetric? PrimaryMetric { get; init; }
}

/// <summary>Result of a sport edit: the facility's whole sport history afterwards. A no-op has no ChangeId.</summary>
public sealed record SetFacilitySportResponse(Guid? ChangeId, IReadOnlyList<FacilitySportAssignmentDTO> Assignments);
