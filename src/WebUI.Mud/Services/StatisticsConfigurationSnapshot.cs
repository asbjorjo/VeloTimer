using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Cache representation of a statistics configuration. The shared cache serializer preserves
/// references, and System.Text.Json cannot read reference metadata for objects nested inside a
/// type deserialized through a parameterized constructor (such as the contract record's
/// <see cref="Contracts.StatisticsRequiredCoursePoints"/>). Keep this type flat, with a
/// parameterless constructor and settable members, so it round-trips through Redis.
/// </summary>
internal sealed class StatisticsConfigurationSnapshot
{
    public Guid Id { get; set; }
    public Guid StatisticsItemId { get; set; }
    public Contracts.StatisticsConfigurationType Type { get; set; }
    public Guid? CoursePointStart { get; set; }
    public Guid? CoursePointEnd { get; set; }
    public Guid? ParentConfigId { get; set; }
    public int? Repetitions { get; set; }
    public bool? SetBestOnly { get; set; }
    public TimeSpan? MinDuration { get; set; }
    public TimeSpan? MaxDuration { get; set; }
    public bool HasRequiredCoursePoints { get; set; }
    public Guid? RequiredCourseLayoutId { get; set; }
    public Guid[]? RequiredCoursePointIds { get; set; }
    public Contracts.StatisticsRequiredPointsMatch RequiredCoursePointsMatch { get; set; }
    public Guid[]? IntermediateCoursePointIds { get; set; }
    public bool? SprintBreakdown { get; set; }

    public static StatisticsConfigurationSnapshot From(Contracts.StatisticsConfigurationDTO config) => new()
    {
        Id = config.Id, StatisticsItemId = config.StatisticsItemId, Type = config.Type,
        CoursePointStart = config.CoursePointStart, CoursePointEnd = config.CoursePointEnd,
        ParentConfigId = config.ParentConfigId, Repetitions = config.Repetitions, SetBestOnly = config.SetBestOnly,
        MinDuration = config.MinDuration, MaxDuration = config.MaxDuration,
        HasRequiredCoursePoints = config.RequiredCoursePoints is not null,
        RequiredCourseLayoutId = config.RequiredCoursePoints?.CourseLayoutId,
        RequiredCoursePointIds = config.RequiredCoursePoints?.CoursePointIds?.ToArray(),
        RequiredCoursePointsMatch = config.RequiredCoursePoints?.Match ?? Contracts.StatisticsRequiredPointsMatch.All,
        IntermediateCoursePointIds = config.IntermediateCoursePointIds?.ToArray(),
        SprintBreakdown = config.SprintBreakdown
    };

    public Contracts.StatisticsConfigurationDTO ToContract()
    {
        if (HasRequiredCoursePoints && RequiredCoursePointIds is null)
            throw new InvalidDataException("The cached statistics requirements are incomplete.");
        return new(Id, StatisticsItemId, Type, CoursePointStart, CoursePointEnd, ParentConfigId, Repetitions,
            MinDuration, MaxDuration)
        {
            RequiredCoursePoints = HasRequiredCoursePoints
                ? new(RequiredCourseLayoutId, RequiredCoursePointIds!.ToArray()) { Match = RequiredCoursePointsMatch }
                : null,
            SetBestOnly = SetBestOnly,
            IntermediateCoursePointIds = IntermediateCoursePointIds?.ToArray(),
            SprintBreakdown = SprintBreakdown
        };
    }
}
