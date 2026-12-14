namespace VeloTime.Module.Export;

/// <summary>
/// One riding session as an activity of its sport (docs/session-export-plan.md "Activity mapping"). Every
/// file format and service target is written from this model, so they all show the same numbers. Times are UTC;
/// distances are metres; speeds are metres per second.
/// </summary>
/// <param name="SessionId">The riding session exported.</param>
/// <param name="Start">The first passing.</param>
/// <param name="End">The last passing.</param>
/// <param name="TimerTime">Moving time: the session without pauses of <see cref="ExportActivityBuilder.MovingPause"/> or more.</param>
/// <param name="DistanceMetres">Total distance, the same as the session's (pauses included).</param>
/// <param name="MaxSpeed">Fastest moving sample, or null when the session has none.</param>
/// <param name="Records">One point per passing, in time order; the first is the session start at distance 0.</param>
/// <param name="Laps">Full laps of the track (or one per sample when the lap length is unknown), split at pauses.</param>
/// <param name="Pauses">Track exits, during which the activity timer is stopped.</param>
/// <param name="Truncated">The session had more samples than Statistics returns; the activity ends early.</param>
/// <param name="Sport">The session's sport (a Facilities <c>SportType</c> name); see <see cref="ExportSport"/>.</param>
public sealed record ExportActivity(
    Guid SessionId,
    DateTimeOffset Start,
    DateTimeOffset End,
    TimeSpan TimerTime,
    double DistanceMetres,
    double? MaxSpeed,
    IReadOnlyList<ExportRecord> Records,
    IReadOnlyList<ExportLap> Laps,
    IReadOnlyList<ExportPause> Pauses,
    bool Truncated,
    string Sport = "TrackCycling")
{
    /// <summary>From the first to the last passing.</summary>
    public TimeSpan ElapsedTime => End - Start;

    /// <summary>The records carry map positions (the layout has an outline); see <see cref="ExportActivityBuilder"/>.</summary>
    public bool HasPositions => Records.Any(record => record.Position is not null);

    /// <summary>The first map position at or after <paramref name="time"/>, for lap and session start positions.</summary>
    public ExportPosition? PositionAt(DateTimeOffset time) =>
        Records.FirstOrDefault(record => record.Time >= time && record.Position is not null)?.Position;

    /// <summary>Distance over moving time, or null when there is no moving time.</summary>
    public double? AverageSpeed => TimerTime > TimeSpan.Zero ? DistanceMetres / TimerTime.TotalSeconds : null;
}

/// <summary>A passing, or a point between passings when the activity has positions: cumulative distance from the start,
/// the speed of the sample (null at the start and after a pause) and, when the layout is on the map, where on the track.</summary>
public sealed record ExportRecord(DateTimeOffset Time, double DistanceMetres, double? Speed, ExportPosition? Position = null);

/// <summary>A lap of moving samples. Laps never span a pause, so elapsed time is also timer time.</summary>
public sealed record ExportLap(DateTimeOffset Start, DateTimeOffset End, double DistanceMetres, double MaxSpeed)
{
    public TimeSpan ElapsedTime => End - Start;

    public double AverageSpeed => ElapsedTime > TimeSpan.Zero ? DistanceMetres / ElapsedTime.TotalSeconds : 0;
}

/// <summary>A track exit: a sample of <see cref="ExportActivityBuilder.MovingPause"/> or longer.</summary>
public sealed record ExportPause(DateTimeOffset Start, DateTimeOffset End, double DistanceMetres);
