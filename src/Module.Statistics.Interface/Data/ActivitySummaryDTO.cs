namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Riding activity of public profiles in a time range, from riding sessions. Sessions count when they overlap the range;
/// <see cref="ActiveNow"/> counts riders whose latest passing is at most <see cref="ActiveWindow"/> before
/// <see cref="AsOfUtc"/>. Distance is in metres.
/// </summary>
public sealed record ActivitySummaryDTO(
    int Sessions,
    int Riders,
    int ActiveNow,
    double DistanceMetres,
    TimeSpan ActiveWindow,
    DateTimeOffset AsOfUtc);
