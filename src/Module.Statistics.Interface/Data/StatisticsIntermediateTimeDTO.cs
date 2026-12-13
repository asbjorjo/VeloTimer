namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// The time from a result's start to a passing of one of its configuration's intermediate course points inside it
/// (the 100 m split of a 200 m). Elapsed is cumulative from the start; DistanceMetres is the distance ridden from the
/// start to that passing, or null when the samples in between do not join up.
/// </summary>
public sealed record StatisticsIntermediateTimeDTO(Guid CoursePointId, double? DistanceMetres, TimeSpan Elapsed);
