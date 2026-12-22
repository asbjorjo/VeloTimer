namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>The stretches of steady speed and power in a session with a device recording, and the drag area (CdA) worked out
/// for each (docs/power-analysis-plan.md). A calculation on assumed constants, not a measurement.</summary>
/// <param name="Efforts">In time order; empty without power or without a steady stretch.</param>
/// <param name="NoneReason"><see cref="NoSteadyEffortReasons"/> when the session has power and no steady stretch; null when
/// there is one, or no power to look at.</param>
/// <param name="DragAreaMissing"><see cref="DragAreaMissingReasons"/>: why no effort has a drag area; null when at least one can have it.</param>
/// <param name="TotalMass">Rider, bike and kit in kilograms as the rider entered it; null when unset, and always for a coach,
/// whose drag areas are worked out with the weight rounded to 10 kg.</param>
/// <param name="RollingResistance">The rolling resistance coefficient assumed.</param>
/// <param name="DrivetrainEfficiency">The share of the measured power assumed to reach the wheel.</param>
public sealed record SessionSteadyEffortsDTO(
    IReadOnlyList<SteadyEffortDTO> Efforts,
    string? NoneReason,
    string? DragAreaMissing,
    double? TotalMass,
    double RollingResistance,
    double DrivetrainEfficiency);

/// <summary>One steady stretch of whole laps.</summary>
/// <param name="Start">Its first passing.</param>
/// <param name="End">Its last passing.</param>
/// <param name="Laps">Whole laps.</param>
/// <param name="DistanceMetres">Distance along the measuring line.</param>
/// <param name="Speed">Average speed in metres per second.</param>
/// <param name="Power">Average measured power in watts.</param>
/// <param name="Drafting">Somebody was timed just ahead all the way, so the drag area is the rider's behind them. False: nobody was.</param>
/// <param name="OtherRiders">Other transponders timed on the track during it.</param>
/// <param name="AirDensity">Average air density in kg/m³; null when unknown.</param>
/// <param name="AirDensityEstimated">The density rests on typical hall values rather than a measurement.</param>
/// <param name="DragArea">CdA in m², rounded to 0.001; null when <see cref="SessionSteadyEffortsDTO.DragAreaMissing"/> says why, or
/// without <paramref name="AirDensity"/> for this effort.</param>
/// <param name="DragAreaLapMin">The lowest single lap's CdA.</param>
/// <param name="DragAreaLapMax">The highest single lap's CdA.</param>
public sealed record SteadyEffortDTO(
    DateTimeOffset Start,
    DateTimeOffset End,
    int Laps,
    double DistanceMetres,
    double Speed,
    double Power,
    bool Drafting,
    int OtherRiders,
    double? AirDensity,
    bool AirDensityEstimated,
    double? DragArea,
    double? DragAreaLapMin,
    double? DragAreaLapMax);

/// <summary>Why a session with power has no steady stretch.</summary>
public static class NoSteadyEffortReasons
{
    /// <summary>No whole laps with power.</summary>
    public const string NoLaps = "no-laps";
    /// <summary>Speed or power varied too much, or was too low.</summary>
    public const string Uneven = "uneven";
    /// <summary>Somebody was just ahead some of the time.</summary>
    public const string Traffic = "traffic";
    /// <summary>The steady laps were ridden higher on the track than the session's other laps.</summary>
    public const string HighLine = "high-line";
    /// <summary>A derny was on track.</summary>
    public const string Derny = "derny";
}

/// <summary>Why a session's steady stretches have no drag area.</summary>
public static class DragAreaMissingReasons
{
    /// <summary>The rider has not entered their weight.</summary>
    public const string TotalMass = "total-mass";
    /// <summary>The air density is not known for the session.</summary>
    public const string AirDensity = "air-density";
    /// <summary>Outdoors the wind changes too much around a lap.</summary>
    public const string Outdoor = "outdoor";
}

/// <summary>What the rider weighs with bike and kit, from a session on.</summary>
/// <param name="TotalMass">Kilograms, <see cref="Min"/> to <see cref="Max"/>; null removes every weight the rider entered.</param>
public sealed record SaveTotalMassRequest(double? TotalMass)
{
    public const double Min = 30;
    public const double Max = 250;

    public static bool IsValid(double? mass) => mass is null or (>= Min and <= Max);
}
