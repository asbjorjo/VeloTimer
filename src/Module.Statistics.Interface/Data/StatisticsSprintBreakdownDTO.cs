namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// A sprint breakdown of one result (docs/sprint-breakdown-plan.md), read from the passings around it. Every part is
/// null when its passings are missing, do not join end to start, or include a stop of two minutes or more.
/// </summary>
/// <param name="LeadIn">The lap ending where <paramref name="Entry"/> begins (finish to finish before a flying 200 m),
/// when the passings in between add up to one closed loop of the layout.</param>
/// <param name="Entry">The passing pair ending at the result's start (Finish to the 200m line on a flying 200 m).</param>
/// <param name="Segments">Every passing pair inside the result, in order.</param>
/// <param name="FirstPart">From the start to the configuration's last intermediate point (the drop-off point).</param>
/// <param name="FinalPart">From the drop-off point to the finish.</param>
/// <param name="DropOff">Speed lost in <paramref name="FinalPart"/> as a fraction of <paramref name="FirstPart"/>'s
/// speed: <c>1 - final / first</c>. Positive is slower at the end.</param>
/// <param name="DropOffTime">The final part's time minus the first part's, only when both parts have the same distance
/// (within a metre).</param>
public sealed record StatisticsSprintBreakdownDTO(
    StatisticsSprintSegmentDTO? LeadIn,
    StatisticsSprintSegmentDTO? Entry,
    IReadOnlyList<StatisticsSprintSegmentDTO> Segments,
    StatisticsSprintSegmentDTO? FirstPart,
    StatisticsSprintSegmentDTO? FinalPart,
    double? DropOff,
    TimeSpan? DropOffTime);

/// <summary>A stretch between two course points: distance in metres, speed in metres per second.</summary>
public sealed record StatisticsSprintSegmentDTO(Guid FromCoursePointId, Guid ToCoursePointId, double DistanceMetres, TimeSpan Duration, double Speed);
