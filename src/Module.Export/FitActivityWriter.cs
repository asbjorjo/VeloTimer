using Dynastream.Fit;
using FitDateTime = Dynastream.Fit.DateTime;

namespace VeloTime.Module.Export;

/// <summary>
/// Writes an <see cref="ExportActivity"/> as a FIT activity file (Garmin FIT SDK): file id, timer events around each
/// pause, one record per passing (and per position point when the activity has positions), laps, one session (sport and
/// sub-sport from <see cref="ExportSport"/>) and the activity. Positions are in semicircles on records, with start
/// positions on laps and the session. No heart rate, power or cadence.
/// </summary>
public static class FitActivityWriter
{
    public const string ContentType = "application/vnd.ant.fit";

    public static byte[] Write(ExportActivity activity)
    {
        var sport = ExportSport.For(activity.Sport);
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
        foreach (var record in activity.Records)
        {
            while (pauses.TryPeek(out var pause) && pause.End <= record.Time)
            {
                pauses.Dequeue();
                encoder.Write(TimerEvent(pause.Start, EventType.StopAll));
                encoder.Write(TimerEvent(pause.End, EventType.Start));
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
