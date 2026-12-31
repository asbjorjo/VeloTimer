using Dynastream.Fit;
using FitDateTime = Dynastream.Fit.DateTime;

namespace VeloTime.Module.Export;

/// <summary>
/// Writes an <see cref="ExportActivity"/> as a FIT activity file (Garmin FIT SDK): file id, timer events around each
/// pause, one record per passing (and per position point when the activity has positions), laps, one session (sport and
/// sub-sport from <see cref="ExportSport"/>) and the activity. Positions are in semicircles on records, with start
/// positions on laps and the session. With device data (api/export-contract.md "Device data") records carry heart rate,
/// power and cadence, and laps and the session their average and maximum heart rate and power and average cadence. FIT
/// record timestamps are whole seconds: with device data, one record per second, a passing winning over a device second
/// or a position point on the same second (without, every record is written as before). Lap times keep milliseconds. The track's temperature
/// (api/export-contract.md "Conditions") is on every record, lap and the session; without one, the device's own on the records
/// that have it and its average on laps and the session. Whole degrees Celsius, as FIT has.
/// </summary>
public static class FitActivityWriter
{
    public const string ContentType = "application/vnd.ant.fit";

    public static byte[] Write(ExportActivity activity)
    {
        var sport = ExportSport.For(activity.Sport);
        var temperature = Celsius(activity.Temperature);
        using var stream = new MemoryStream();
        var encoder = new Encode(ProtocolVersion.V20);
        encoder.Open(stream);

        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Development);
        fileId.SetProduct(0);
        fileId.SetTimeCreated(Time(activity.Start));
        // A stable serial per session, so re-downloads of one session read as the same recording.
        fileId.SetSerialNumber(BitConverter.ToUInt32(activity.SessionId.ToByteArray(), 0));
        encoder.Write(fileId);

        encoder.Write(TimerEvent(activity.Start, EventType.Start));
        var pauses = new Queue<ExportPause>(activity.Pauses.OrderBy(p => p.Start));
        var stopped = false;
        foreach (var record in activity.HasDeviceData ? OnePerSecond(activity.Records) : activity.Records)
        {
            // The timer stops at a pause's start (device seconds in a pause come between) and starts again at its end.
            while (pauses.TryPeek(out var pause) && pause.Start < record.Time)
            {
                if (!stopped)
                {
                    encoder.Write(TimerEvent(pause.Start, EventType.StopAll));
                    stopped = true;
                }
                if (pause.End > record.Time) break;
                pauses.Dequeue();
                encoder.Write(TimerEvent(pause.End, EventType.Start));
                stopped = false;
            }

            var mesg = new RecordMesg();
            mesg.SetTimestamp(Time(record.Time));
            mesg.SetDistance((float)record.DistanceMetres);
            if (record.Position is { } position)
            {
                mesg.SetPositionLat(Semicircles(position.Latitude));
                mesg.SetPositionLong(Semicircles(position.Longitude));
            }
            if (record.Speed is { } speed)
            {
                mesg.SetSpeed((float)speed);
                mesg.SetEnhancedSpeed((float)speed);
            }
            if (Byte(record.HeartRate) is { } heartRate) mesg.SetHeartRate(heartRate);
            if (UShort(record.Power) is { } power) mesg.SetPower(power);
            if (Byte(record.Cadence) is { } cadence) mesg.SetCadence(cadence);
            if ((temperature ?? Celsius(record.Temperature)) is { } degrees) mesg.SetTemperature(degrees);
            encoder.Write(mesg);
        }
        encoder.Write(TimerEvent(activity.End, EventType.StopAll));

        ushort index = 0;
        foreach (var lap in activity.Laps)
        {
            var mesg = new LapMesg();
            mesg.SetMessageIndex(index++);
            mesg.SetTimestamp(Time(lap.End));
            mesg.SetStartTime(Time(lap.Start));
            mesg.SetEvent(Event.Lap);
            mesg.SetEventType(EventType.Stop);
            mesg.SetLapTrigger(LapTrigger.Distance);
            mesg.SetSport(sport.Sport);
            mesg.SetSubSport(sport.SubSport);
            mesg.SetIntensity(Intensity.Active);
            mesg.SetTotalElapsedTime((float)lap.ElapsedTime.TotalSeconds);
            mesg.SetTotalTimerTime((float)lap.ElapsedTime.TotalSeconds);
            mesg.SetTotalDistance((float)lap.DistanceMetres);
            mesg.SetAvgSpeed((float)lap.AverageSpeed);
            mesg.SetEnhancedAvgSpeed((float)lap.AverageSpeed);
            mesg.SetMaxSpeed((float)lap.MaxSpeed);
            mesg.SetEnhancedMaxSpeed((float)lap.MaxSpeed);
            if (activity.PositionAt(lap.Start) is { } lapStart)
            {
                mesg.SetStartPositionLat(Semicircles(lapStart.Latitude));
                mesg.SetStartPositionLong(Semicircles(lapStart.Longitude));
            }
            if ((temperature ?? Celsius(lap.Device?.AverageTemperature)) is { } degrees) mesg.SetAvgTemperature(degrees);
            if (lap.Device is { } device)
            {
                if (Byte(device.AverageHeartRate) is { } avgHeartRate) mesg.SetAvgHeartRate(avgHeartRate);
                if (Byte(device.MaxHeartRate) is { } maxHeartRate) mesg.SetMaxHeartRate(maxHeartRate);
                if (UShort(device.AveragePower) is { } avgPower) mesg.SetAvgPower(avgPower);
                if (UShort(device.MaxPower) is { } maxPower) mesg.SetMaxPower(maxPower);
                if (Byte(device.AverageCadence) is { } avgCadence) mesg.SetAvgCadence(avgCadence);
            }
            encoder.Write(mesg);
        }

        var session = new SessionMesg();
        session.SetMessageIndex(0);
        session.SetTimestamp(Time(activity.End));
        session.SetStartTime(Time(activity.Start));
        session.SetEvent(Event.Session);
        session.SetEventType(EventType.Stop);
        session.SetTrigger(SessionTrigger.ActivityEnd);
        session.SetSport(sport.Sport);
        session.SetSubSport(sport.SubSport);
        session.SetTotalElapsedTime((float)activity.ElapsedTime.TotalSeconds);
        session.SetTotalTimerTime((float)activity.TimerTime.TotalSeconds);
        session.SetTotalDistance((float)activity.DistanceMetres);
        if (activity.AverageSpeed is { } average)
        {
            session.SetAvgSpeed((float)average);
            session.SetEnhancedAvgSpeed((float)average);
        }
        if (activity.MaxSpeed is { } max)
        {
            session.SetMaxSpeed((float)max);
            session.SetEnhancedMaxSpeed((float)max);
        }
        if (activity.PositionAt(activity.Start) is { } sessionStart)
        {
            session.SetStartPositionLat(Semicircles(sessionStart.Latitude));
            session.SetStartPositionLong(Semicircles(sessionStart.Longitude));
        }
        if ((temperature ?? Celsius(activity.Device?.AverageTemperature)) is { } mean) session.SetAvgTemperature(mean);
        if (activity.Device is { } totals)
        {
            if (Byte(totals.AverageHeartRate) is { } avgHeartRate) session.SetAvgHeartRate(avgHeartRate);
            if (Byte(totals.MaxHeartRate) is { } maxHeartRate) session.SetMaxHeartRate(maxHeartRate);
            if (UShort(totals.AveragePower) is { } avgPower) session.SetAvgPower(avgPower);
            if (UShort(totals.MaxPower) is { } maxPower) session.SetMaxPower(maxPower);
            if (Byte(totals.AverageCadence) is { } avgCadence) session.SetAvgCadence(avgCadence);
        }
        session.SetFirstLapIndex(0);
        session.SetNumLaps(index);
        encoder.Write(session);

        var mesgActivity = new ActivityMesg();
        mesgActivity.SetTimestamp(Time(activity.End));
        mesgActivity.SetTotalTimerTime((float)activity.TimerTime.TotalSeconds);
        mesgActivity.SetNumSessions(1);
        mesgActivity.SetType(Activity.Manual);
        mesgActivity.SetEvent(Event.Activity);
        mesgActivity.SetEventType(EventType.Stop);
        // UTC: the backend has no rider time zone; readers show the time in the viewer's zone.
        mesgActivity.SetLocalTimestamp(Time(activity.End).GetTimeStamp());
        encoder.Write(mesgActivity);

        encoder.Close();
        return stream.ToArray();
    }

    private static FitDateTime Time(DateTimeOffset time) => new(time.UtcDateTime);

    /// <summary>
    /// One record per whole second (the FIT timestamp): every passing is kept; a second without one keeps its device
    /// second, else its first position point.
    /// </summary>
    private static IEnumerable<ExportRecord> OnePerSecond(IReadOnlyList<ExportRecord> records) =>
        records.GroupBy(record => Time(record.Time).GetTimeStamp())
            .SelectMany(second => second.Any(r => r.Source == ExportRecordSource.Passing)
                ? second.Where(r => r.Source == ExportRecordSource.Passing)
                : [second.FirstOrDefault(r => r.Source == ExportRecordSource.Device) ?? second.First()]);

    /// <summary>A FIT uint8 value (255 is invalid), rounded, or null outside its range.</summary>
    private static byte? Byte(double? value) =>
        value is { } v && double.IsFinite(v) && Math.Round(v) is >= 0 and < byte.MaxValue ? (byte)Math.Round(v) : null;

    /// <summary>A FIT uint16 value (65535 is invalid), rounded, or null outside its range.</summary>
    private static ushort? UShort(double? value) =>
        value is { } v && double.IsFinite(v) && Math.Round(v) is >= 0 and < ushort.MaxValue ? (ushort)Math.Round(v) : null;

    /// <summary>Kelvin as a FIT sint8 in degrees Celsius (127 is invalid), or null outside its range.</summary>
    private static sbyte? Celsius(double? kelvin) =>
        kelvin is { } k && Math.Round(k - 273.15, MidpointRounding.AwayFromZero) is > sbyte.MinValue and < sbyte.MaxValue and var celsius
            ? (sbyte)celsius : null;

    /// <summary>FIT positions are semicircles: 2^31 per 180 degrees.</summary>
    internal static int Semicircles(double degrees) => (int)Math.Round(degrees * (2147483648.0 / 180.0));

    private static EventMesg TimerEvent(DateTimeOffset time, EventType type)
    {
        var mesg = new EventMesg();
        mesg.SetTimestamp(Time(time));
        mesg.SetEvent(Event.Timer);
        mesg.SetEventType(type);
        mesg.SetEventGroup(0);
        return mesg;
    }
}
