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
/// <param name="Records">One point per passing, in time order; the first is the session start at distance 0. With device
/// data, also one per device second (<see cref="ExportRecordSource.Device"/>).</param>
/// <param name="Laps">Laps from lap point to lap point (see <see cref="ExportActivityBuilder"/>), split at pauses.</param>
/// <param name="Pauses">Track exits, during which the activity timer is stopped.</param>
/// <param name="Truncated">The session had more samples than Statistics returns; the activity ends early.</param>
/// <param name="Sport">The session's sport (a Facilities <c>SportType</c> name); see <see cref="ExportSport"/>.</param>
/// <param name="Device">Heart rate, power and cadence over the activity's device seconds, or null without device data.</param>
/// <param name="Temperature">Mean temperature during the session in kelvin, or null when it is unknown or only the hall's
/// typical value; the records and totals then carry the device's own (api/export-contract.md "Conditions").</param>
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
    string Sport = "TrackCycling",
    ExportDeviceTotals? Device = null,
    double? Temperature = null)
{
    /// <summary>From the first to the last passing.</summary>
    public TimeSpan ElapsedTime => End - Start;

    /// <summary>The records carry map positions (the layout has an outline); see <see cref="ExportActivityBuilder"/>.</summary>
    public bool HasPositions => Records.Any(record => record.Position is not null);

    /// <summary>The first map position at or after <paramref name="time"/>, for lap and session start positions.</summary>
    public ExportPosition? PositionAt(DateTimeOffset time) =>
        Records.FirstOrDefault(record => record.Time >= time && record.Position is not null)?.Position;

    /// <summary>The activity has device seconds merged in (api/export-contract.md "Device data").</summary>
    public bool HasDeviceData => Records.Any(record => record.Source == ExportRecordSource.Device);

    /// <summary>Distance over moving time, or null when there is no moving time.</summary>
    public double? AverageSpeed => TimerTime > TimeSpan.Zero ? DistanceMetres / TimerTime.TotalSeconds : null;
}

/// <summary>A passing, a point between passings when the activity has positions, or a device second: cumulative distance
/// from the start, the speed (null at the start, after a pause and in pauses) and, when the layout is on the map, where on
/// the track. Heart rate (beats per minute), power (watts), cadence (revolutions per minute) and temperature (kelvin) come from the device: a
/// device second's own, and on a passing the nearest device second's within <see cref="ExportActivityBuilder.DeviceMatch"/>.</summary>
public sealed record ExportRecord(DateTimeOffset Time, double DistanceMetres, double? Speed, ExportPosition? Position = null,
    int? HeartRate = null, int? Power = null, int? Cadence = null, ExportRecordSource Source = ExportRecordSource.Passing,
    double? Temperature = null);

/// <summary>Where an <see cref="ExportRecord"/> comes from: file writers keep a passing over the others on a shared second.</summary>
public enum ExportRecordSource
{
    /// <summary>A passing (or the session start), at its exact time.</summary>
    Passing,
    /// <summary>A 1 Hz map point between passings.</summary>
    Position,
    /// <summary>A device second (api/export-contract.md "Device data").</summary>
    Device,
}

/// <summary>Average and maximum heart rate and power and average cadence and temperature (kelvin) over device seconds with a value; each null when
/// no second has one.</summary>
public sealed record ExportDeviceTotals(double? AverageHeartRate, int? MaxHeartRate, double? AveragePower, int? MaxPower, double? AverageCadence,
    double? AverageTemperature = null)
{
    /// <summary>The totals of the <see cref="ExportRecordSource.Device"/> records among <paramref name="records"/>, or null
    /// when none has a value.</summary>
    public static ExportDeviceTotals? Of(IEnumerable<ExportRecord> records)
    {
        var device = records.Where(record => record.Source == ExportRecordSource.Device).ToList();
        var heart = device.Where(r => r.HeartRate is not null).Select(r => r.HeartRate!.Value).ToList();
        var power = device.Where(r => r.Power is not null).Select(r => r.Power!.Value).ToList();
        var cadence = device.Where(r => r.Cadence is not null).Select(r => r.Cadence!.Value).ToList();
        var temperature = device.Where(r => r.Temperature is not null).Select(r => r.Temperature!.Value).ToList();
        if (heart.Count == 0 && power.Count == 0 && cadence.Count == 0 && temperature.Count == 0) return null;
        return new(heart.Count > 0 ? heart.Average() : null, heart.Count > 0 ? heart.Max() : null,
            power.Count > 0 ? power.Average() : null, power.Count > 0 ? power.Max() : null,
            cadence.Count > 0 ? cadence.Average() : null, temperature.Count > 0 ? temperature.Average() : null);
    }
}

/// <summary>A lap of moving samples. Laps never span a pause, so elapsed time is also timer time.</summary>
/// <param name="Device">Heart rate, power and cadence over the lap's device seconds, or null without any.</param>
public sealed record ExportLap(DateTimeOffset Start, DateTimeOffset End, double DistanceMetres, double MaxSpeed, ExportDeviceTotals? Device = null)
{
    public TimeSpan ElapsedTime => End - Start;

    public double AverageSpeed => ElapsedTime > TimeSpan.Zero ? DistanceMetres / ElapsedTime.TotalSeconds : 0;
}

/// <summary>A track exit: a sample of <see cref="ExportActivityBuilder.MovingPause"/> or longer.</summary>
public sealed record ExportPause(DateTimeOffset Start, DateTimeOffset End, double DistanceMetres);
