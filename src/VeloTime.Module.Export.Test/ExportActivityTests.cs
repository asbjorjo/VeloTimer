using System.Xml.Linq;
using Dynastream.Fit;
using VeloTime.Module.Export;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

public class ExportActivityTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid SessionId = Guid.Parse("6f1c9a2e-3b4d-4e5f-8a9b-0c1d2e3f4a5b");

    /// <summary>A 250 m track with two timing points (finish and 100 m before it): 150 m then 100 m per lap.</summary>
    private static RiderSessionSampleDTO Sample(double startSeconds, double seconds, double metres, double? loop = 250) =>
        new(Start.AddSeconds(startSeconds), Start.AddSeconds(startSeconds + seconds), TimeSpan.FromSeconds(seconds), metres,
            metres / seconds, loop);

    /// <summary>Two laps, a 5 minute track exit, then one more lap.</summary>
    private static (RiderSessionSummaryDTO Session, RiderSessionSamplesDTO Samples) Session()
    {
        var samples = new List<RiderSessionSampleDTO>
        {
            Sample(0, 12, 150), Sample(12, 8, 100),
            Sample(20, 11, 150), Sample(31, 7, 100),
            Sample(38, 300, 250),
            Sample(338, 10, 150), Sample(348, 6, 100),
        };
        var summary = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(354), TimeSpan.FromSeconds(354),
            TimeSpan.FromSeconds(54), samples.Sum(s => s.DistanceMetres), null, null, 3, []);
        return (summary, new RiderSessionSamplesDTO(samples, false));
    }

    [Fact]
    public void Build_groups_samples_into_full_laps_and_splits_at_pauses()
    {
        var (session, samples) = Session();

        var activity = ExportActivityBuilder.Build(session, samples);

        Assert.Equal(3, activity.Laps.Count);
        Assert.All(activity.Laps, lap => Assert.Equal(250, lap.DistanceMetres, 3));
        Assert.Equal([20d, 18d, 16d], activity.Laps.Select(l => l.ElapsedTime.TotalSeconds));
        var pause = Assert.Single(activity.Pauses);
        Assert.Equal(Start.AddSeconds(38), pause.Start);
        Assert.Equal(Start.AddSeconds(338), pause.End);
        Assert.Equal(TimeSpan.FromSeconds(54), activity.TimerTime);
        Assert.Equal(TimeSpan.FromSeconds(354), activity.ElapsedTime);
        Assert.Equal(1000, activity.DistanceMetres, 3);
        Assert.Equal(8, activity.Records.Count);
        Assert.Equal(0, activity.Records[0].DistanceMetres);
        Assert.Null(activity.Records[5].Speed);
        Assert.Equal(1000, activity.Records[^1].DistanceMetres, 3);
        Assert.Equal(100d / 6, activity.MaxSpeed!.Value, 6);
    }

    [Fact]
    public void Build_makes_one_lap_per_sample_when_the_lap_length_is_unknown()
    {
        var samples = new RiderSessionSamplesDTO([Sample(0, 12, 150, null), Sample(12, 8, 100, null)], false);
        var session = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(20), TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(20), 250, null, null, 1, []);

        var activity = ExportActivityBuilder.Build(session, samples);

        Assert.Equal([150d, 100d], activity.Laps.Select(l => l.DistanceMetres));
    }

    [Fact]
    public void Build_closes_a_partial_lap_before_a_pause_and_at_the_end()
    {
        var samples = new RiderSessionSamplesDTO([Sample(0, 12, 150), Sample(12, 300, 100), Sample(312, 12, 150)], false);
        var session = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(324), TimeSpan.FromSeconds(324),
            TimeSpan.FromSeconds(24), 400, null, null, 1, []);

        var activity = ExportActivityBuilder.Build(session, samples);

        Assert.Equal([150d, 150d], activity.Laps.Select(l => l.DistanceMetres));
    }

    [Fact]
    public void Fit_file_decodes_with_session_laps_records_and_timer_pauses()
    {
        var (session, samples) = Session();
        var activity = ExportActivityBuilder.Build(session, samples);

        var bytes = FitActivityWriter.Write(activity);

        var decode = new Decode();
        using var stream = new MemoryStream(bytes);
        Assert.True(decode.IsFIT(stream));
        Assert.True(decode.CheckIntegrity(stream));
        var records = new List<RecordMesg>();
        var laps = new List<LapMesg>();
        var events = new List<EventMesg>();
        var sessions = new List<SessionMesg>();
        var activities = new List<ActivityMesg>();
        var broadcaster = new MesgBroadcaster();
        broadcaster.RecordMesgEvent += (_, e) => records.Add((RecordMesg)e.mesg);
        broadcaster.LapMesgEvent += (_, e) => laps.Add((LapMesg)e.mesg);
        broadcaster.EventMesgEvent += (_, e) => events.Add((EventMesg)e.mesg);
        broadcaster.SessionMesgEvent += (_, e) => sessions.Add((SessionMesg)e.mesg);
        broadcaster.ActivityMesgEvent += (_, e) => activities.Add((ActivityMesg)e.mesg);
        decode.MesgEvent += broadcaster.OnMesg;
        stream.Position = 0;
        Assert.True(decode.Read(stream));

        Assert.Equal(8, records.Count);
        Assert.Equal(1000, records[^1].GetDistance()!.Value, 1);
        Assert.Equal(3, laps.Count);
        Assert.Equal(20, laps[0].GetTotalTimerTime()!.Value, 2);
        Assert.Equal(
            [EventType.Start, EventType.StopAll, EventType.Start, EventType.StopAll],
            events.Select(e => e.GetEventType()!.Value));
        var fitSession = Assert.Single(sessions);
        Assert.Equal(Sport.Cycling, fitSession.GetSport());
        Assert.Equal(SubSport.TrackCycling, fitSession.GetSubSport());
        Assert.Equal(54, fitSession.GetTotalTimerTime()!.Value, 2);
        Assert.Equal(354, fitSession.GetTotalElapsedTime()!.Value, 2);
        Assert.Equal(1000, fitSession.GetTotalDistance()!.Value, 1);
        Assert.Equal((ushort)3, fitSession.GetNumLaps());
        Assert.Single(activities);
    }

    [Fact]
    public void Tcx_file_has_one_lap_per_lap_with_trackpoints()
    {
        var (session, samples) = Session();
        var activity = ExportActivityBuilder.Build(session, samples);

        var document = XDocument.Load(new MemoryStream(TcxActivityWriter.Write(activity)));

        XNamespace tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
        var xmlActivity = Assert.Single(document.Descendants(tcx + "Activity"));
        Assert.Equal("Biking", xmlActivity.Attribute("Sport")!.Value);
        Assert.Equal("2026-11-30T17:00:00.000Z", xmlActivity.Element(tcx + "Id")!.Value);
        var laps = xmlActivity.Elements(tcx + "Lap").ToList();
        Assert.Equal(3, laps.Count);
        Assert.Equal(["20", "18", "16"], laps.Select(l => l.Element(tcx + "TotalTimeSeconds")!.Value));
        Assert.Equal(["250", "250", "250"], laps.Select(l => l.Element(tcx + "DistanceMeters")!.Value));
        Assert.Equal([3, 2, 3], laps.Select(l => l.Descendants(tcx + "Trackpoint").Count()));
        Assert.Equal("1000", laps[^1].Descendants(tcx + "Trackpoint").Last().Element(tcx + "DistanceMeters")!.Value);
    }

    [Fact]
    public void Skating_session_exports_as_ice_skating_in_fit_and_other_in_tcx()
    {
        var (session, samples) = Session();
        var activity = ExportActivityBuilder.Build(session with { Sport = "LongTrackSkating" }, samples);

        Assert.Equal("LongTrackSkating", activity.Sport);
        var decode = new Decode();
        var sessions = new List<SessionMesg>();
        var laps = new List<LapMesg>();
        var broadcaster = new MesgBroadcaster();
        broadcaster.SessionMesgEvent += (_, e) => sessions.Add((SessionMesg)e.mesg);
        broadcaster.LapMesgEvent += (_, e) => laps.Add((LapMesg)e.mesg);
        decode.MesgEvent += broadcaster.OnMesg;
        using (var stream = new MemoryStream(FitActivityWriter.Write(activity)))
            Assert.True(decode.Read(stream));
        var fitSession = Assert.Single(sessions);
        Assert.Equal(Sport.IceSkating, fitSession.GetSport());
        Assert.Equal(SubSport.Generic, fitSession.GetSubSport());
        Assert.All(laps, lap => Assert.Equal(Sport.IceSkating, lap.GetSport()));

        XNamespace tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
        var document = XDocument.Load(new MemoryStream(TcxActivityWriter.Write(activity)));
        Assert.Equal("Other", Assert.Single(document.Descendants(tcx + "Activity")).Attribute("Sport")!.Value);
    }

    [Theory]
    [InlineData("TrackCycling", Sport.Cycling, SubSport.TrackCycling, "Biking")]
    [InlineData("RoadCircuitCycling", Sport.Cycling, SubSport.Road, "Biking")]
    [InlineData("Bmx", Sport.Cycling, SubSport.Bmx, "Biking")]
    [InlineData("MountainBike", Sport.Cycling, SubSport.Mountain, "Biking")]
    [InlineData("ShortTrackSkating", Sport.IceSkating, SubSport.Generic, "Other")]
    [InlineData("InlineSkating", Sport.InlineSkating, SubSport.Generic, "Other")]
    [InlineData("Running", Sport.Running, SubSport.Track, "Running")]
    [InlineData("Other", Sport.Generic, SubSport.Generic, "Other")]
    [InlineData("Curling", Sport.Generic, SubSport.Generic, "Other")]
    [InlineData(null, Sport.Generic, SubSport.Generic, "Other")]
    public void Export_sport_maps_every_facility_sport(string? sport, Sport fit, SubSport subSport, string tcx) =>
        Assert.Equal(new ExportSport(fit, subSport, tcx), ExportSport.For(sport));
}
