using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// A statistics configuration with the names of the facility, course layout and course points it references,
/// resolved by the BFF from its cached Facilities data so admin pages never show raw IDs or fan out per facility.
/// Names are null when a reference no longer resolves; Multi configurations carry no references of their own.
/// </summary>
public sealed record StatisticsConfigurationView
{
    public StatisticsConfigurationDTO Configuration { get; init; } = default!;
    public Guid? FacilityId { get; init; }
    public string? FacilityName { get; init; }
    /// <summary>The saved required-points layout, or for a legacy endpoint-only definition the facility layout holding both endpoints.</summary>
    public Guid? CourseLayoutId { get; init; }
    public string? StartName { get; init; }
    public string? EndName { get; init; }
    /// <summary>Names of the required and intermediate course points that are still known.</summary>
    public IReadOnlyDictionary<Guid, string> RequiredPointNames { get; init; } = new Dictionary<Guid, string>();
}
