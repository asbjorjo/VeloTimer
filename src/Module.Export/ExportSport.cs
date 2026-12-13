using Dynastream.Fit;

namespace VeloTime.Module.Export;

/// <summary>
/// The activity type a session exports as, from its facility's sport (docs/multi-sport-plan.md "Session export").
/// TCX knows only Running, Biking and Other. Unknown names export as generic activities.
/// </summary>
/// <param name="Sport">FIT sport.</param>
/// <param name="SubSport">FIT sub-sport.</param>
/// <param name="Tcx">TCX <c>Activity/@Sport</c>.</param>
public sealed record ExportSport(Sport Sport, SubSport SubSport, string Tcx)
{
    public static ExportSport For(string? sport) => sport switch
    {
        "TrackCycling" => new(Sport.Cycling, SubSport.TrackCycling, "Biking"),
        "RoadCircuitCycling" => new(Sport.Cycling, SubSport.Road, "Biking"),
        "Bmx" => new(Sport.Cycling, SubSport.Bmx, "Biking"),
        "MountainBike" => new(Sport.Cycling, SubSport.Mountain, "Biking"),
        "LongTrackSkating" or "ShortTrackSkating" => new(Sport.IceSkating, SubSport.Generic, "Other"),
        "InlineSkating" => new(Sport.InlineSkating, SubSport.Generic, "Other"),
        "Running" => new(Sport.Running, SubSport.Track, "Running"),
        _ => new(Sport.Generic, SubSport.Generic, "Other")
    };
}
