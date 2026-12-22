using System.Xml.Linq;
using Dynastream.Fit;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

/// <summary>The merged export: device seconds between the passings (api/export-contract.md "Device data").</summary>
public class ExportDeviceDataTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid LayoutId = Guid.Parse("1a700000-0000-4000-8000-000000000001");
    private static readonly Guid Finish = Guid.Parse("00000000-0000-4000-8000-0000000000f1");
    private static readonly Guid Back = Guid.Parse("00000000-0000-4000-8000-0000000000b1");
    private static readonly Guid RecordingId = Guid.Parse("de000000-0000-4000-8000-000000000001");

    /// <summary><paramref name="seconds"/> after <see cref="Start"/>, to the millisecond.</summary>
    private static DateTimeOffset At(double seconds) => Start.AddMilliseconds(Math.Round(seconds * 1000));

    private static ExportCourse Course() => new([new ExportCourseLayout(LayoutId, LayoutOutlineBuilder.Oval(10.76, 59.9178, 35, 25, 250, 18),
        [new ExportCourseRevision(null, null,
        [
            new CourseSegmentHistoryDTO { Order = 0, StartPointId = Finish, EndPointId = Back, Length = 150 },
            new CourseSegmentHistoryDTO { Order = 1, StartPointId = Back, EndPointId = Finish, Length = 100 }
        ])])]);

    /// <summary>The session distance at <paramref name="time"/>, interpolated between the passings (pauses hold it).</summary>
    private static double Interpolated(RiderSessionSamplesDTO samples, DateTimeOffset time)
    {
        var before = 0d;
        foreach (var sample in samples.Samples)
        {
            if (time < sample.TimeEnd)
                return sample.Duration >= ExportActivityBuilder.MovingPause
                    ? before
                    : before + sample.DistanceMetres * ((time - sample.TimeStart) / sample.Duration);
            before += sample.DistanceMetres;
        }
        return before;
    }

    private static bool InPause(RiderSessionSamplesDTO samples, DateTimeOffset time) =>
        samples.Samples.Any(s => s.Duration >= ExportActivityBuilder.MovingPause && s.TimeStart <= time && time < s.TimeEnd);

    /// <summary>
    /// One device second at k + 0.3 s from <see cref="Start"/> for k from -5 to 360: heart rate 100 + k mod 50, power
    /// 200 + k, cadence 90. With accepted speed, the pinned distance runs 0.25 m ahead of the passings' interpolation at
    /// 15 m/s; pauses have neither.
    /// </summary>
    private static SessionDeviceDataDTO Device(RiderSessionSamplesDTO samples, bool speedAvailable = true, string? name = "Garmin Fenix 8",
        bool power = true)
    {
        var seconds = Enumerable.Range(-5, 366).Select(k =>
        {
            var time = At(k + 0.3);
            var pinned = speedAvailable && !InPause(samples, time);
            return new DeviceSampleDTO(time, pinned ? Interpolated(samples, time) + 0.25 : null, pinned ? 15 : null,
                100 + ((k % 50) + 50) % 50, power ? 200 + k : null, 90);
        }).ToList();
        return new SessionDeviceDataDTO(
            [new DeviceRecordingDTO(RecordingId, DeviceRecordingSources.Upload, name, At(-5), At(360),
                new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), speedAvailable)],
            seconds, []);
    }

    [Fact]
    public void Device_seconds_go_between_the_exact_passings_at_the_pinned_distance()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var device = Device(samples);
        var without = ExportActivityBuilder.Build(session, samples);

        var activity = ExportActivityBuilder.Build(session, samples, device: device);

        // Timing stays the source of truth.
        Assert.Equal(without.Laps.Select(l => (l.Start, l.End, l.DistanceMetres, l.MaxSpeed)), activity.Laps.Select(l => (l.Start, l.End, l.DistanceMetres, l.MaxSpeed)));
        Assert.Equal((without.DistanceMetres, without.TimerTime, without.MaxSpeed), (activity.DistanceMetres, activity.TimerTime, activity.MaxSpeed));
        Assert.Equal(without.Pauses, activity.Pauses);
        var passings = activity.Records.Where(r => r.Source == ExportRecordSource.Passing).ToList();
        Assert.Equal(without.Records.Select(r => (r.Time, r.DistanceMetres, r.Speed)), passings.Select(r => (r.Time, r.DistanceMetres, r.Speed)));
        Assert.Equal(activity.Records.OrderBy(r => r.Time).Select(r => r.Time), activity.Records.Select(r => r.Time));
        Assert.True(activity.HasDeviceData);

        // Every device second strictly inside the session: 0.3 s to 354.3 s.
        var seconds = activity.Records.Where(r => r.Source == ExportRecordSource.Device).ToList();
        Assert.Equal(355, seconds.Count);
        Assert.Equal(At(0.3), seconds[0].Time);
        Assert.Equal(At(354.3), seconds[^1].Time);
        var moving = seconds.Single(r => r.Time == At(5.3));
        Assert.Equal(Interpolated(samples, moving.Time) + 0.25, moving.DistanceMetres, 9);
        Assert.Equal(15, moving.Speed);
        Assert.Equal((105, 205, 90), (moving.HeartRate, moving.Power, moving.Cadence));
        // A pause second keeps heart rate, at the distance where the rider left the track and without speed.
        var paused = seconds.Single(r => r.Time == At(120.3));
        Assert.Equal((500d, (double?)null, (ExportPosition?)null), (paused.DistanceMetres, paused.Speed, paused.Position));
        Assert.Equal((120, 320, 90), (paused.HeartRate, paused.Power, paused.Cadence));

        // A passing takes the nearest device second's values: 12.387 s from 12.3 s.
        var passing = passings.Single(r => r.Time == At(12.387));
        Assert.Equal((112, 212, 90), (passing.HeartRate, passing.Power, passing.Cadence));
        Assert.Equal(150, passing.DistanceMetres, 9);
    }

    [Fact]
    public void Without_accepted_speed_the_device_seconds_are_interpolated_between_the_passings()
    {
        var (session, samples) = ExportRegressionTests.Session();

        var activity = ExportActivityBuilder.Build(session, samples, device: Device(samples, speedAvailable: false));

        var second = activity.Records.Single(r => r.Source == ExportRecordSource.Device && r.Time == At(5.3));
        Assert.Equal(150 * (5.3 - 0.137) / 12.25, second.DistanceMetres, 5);
        Assert.Equal(150 / 12.25, second.Speed!.Value, 9);
        Assert.Equal(105, second.HeartRate);
    }

    [Fact]
    public void A_passing_takes_device_values_only_within_two_seconds()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var device = Device(samples);
        // Nothing within 2 s of the passing at 12.387 s: drop 10.3 s to 14.3 s.
        device = device with { Samples = device.Samples.Where(s => s.Time < At(10) || s.Time > At(14.5)).ToList() };

        var activity = ExportActivityBuilder.Build(session, samples, device: device);

        var passing = activity.Records.Single(r => r.Time == At(12.387));
        Assert.Equal(((int?)null, (int?)null, (int?)null), (passing.HeartRate, passing.Power, passing.Cadence));
        // 20.887 s: 21.3 s is nearer than 20.3 s.
        var next = activity.Records.Single(r => r.Time == At(20.887));
        Assert.Equal(121, next.HeartRate);
    }

    [Fact]
    public void Device_seconds_replace_the_position_points_they_cover_and_are_placed_on_the_track()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var placedWithout = ExportActivityBuilder.Build(session, samples, Course());
        Assert.Contains(placedWithout.Records, r => r.Source == ExportRecordSource.Position);

        var activity = ExportActivityBuilder.Build(session, samples, Course(), Device(samples));

        Assert.True(activity.HasPositions);
        // Only the last point, 355.012 s, is more than half a second from a device second inside the session (354.3 s).
        Assert.Equal([At(355.012)], activity.Records.Where(r => r.Source == ExportRecordSource.Position).Select(r => r.Time));
        Assert.All(activity.Records.Where(r => r.Source == ExportRecordSource.Device && !InPause(samples, r.Time)),
            r => Assert.NotNull(r.Position));
        Assert.All(activity.Records.Where(r => r.Source == ExportRecordSource.Device && InPause(samples, r.Time)),
            r => Assert.Null(r.Position));

        // Where the device has a gap, the position points stay.
        var device = Device(samples);
        device = device with { Samples = device.Samples.Where(s => s.Time < At(3) || s.Time > At(8)).ToList() };
        var gap = ExportActivityBuilder.Build(session, samples, Course(), device);
        Assert.Equal([3.137, 4.137, 5.137, 6.137, 7.137, 355.012],
            gap.Records.Where(r => r.Source == ExportRecordSource.Position).Select(r => Math.Round((r.Time - Start).TotalSeconds, 3)));
    }

    [Fact]
    public void Laps_and_the_activity_total_heart_rate_power_and_cadence_over_the_device_seconds()
    {
        var (session, samples) = ExportRegressionTests.Session();

        var activity = ExportActivityBuilder.Build(session, samples, device: Device(samples));

        // The first lap, 0.137 s to 20.887 s, has the device seconds 0.3 to 20.3.
        var lap = activity.Laps[0].Device!;
        Assert.Equal(110, lap.AverageHeartRate!.Value, 9);
        Assert.Equal((120, 220), (lap.MaxHeartRate, lap.MaxPower));
        Assert.Equal(210, lap.AveragePower!.Value, 9);
        Assert.Equal(90, lap.AverageCadence!.Value, 9);
        var all = Enumerable.Range(0, 355).ToList();
        Assert.Equal(all.Average(k => 100 + k % 50), activity.Device!.AverageHeartRate!.Value, 9);
        Assert.Equal((149, 554), (activity.Device.MaxHeartRate, activity.Device.MaxPower));
        Assert.Null(ExportActivityBuilder.Build(session, samples, device: Device(samples) with { Samples = [] }).Device);
    }

    [Fact]
    public void Fit_records_carry_device_values_one_per_second_with_the_passing_winning()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var activity = ExportActivityBuilder.Build(session, samples, Course(), Device(samples));

        var bytes = FitActivityWriter.Write(activity);

        var decode = new Decode();
        using var stream = new MemoryStream(bytes);
        Assert.True(decode.CheckIntegrity(stream));
        var messages = new List<Mesg>();
        decode.MesgEvent += (_, e) => messages.Add(e.mesg);
        stream.Position = 0;
        Assert.True(decode.Read(stream));
        var records = messages.Where(m => m.Num == MesgNum.Record).Select(m => new RecordMesg(m)).ToList();
        var seconds = records.Select(r => r.GetTimestamp().GetTimeStamp()).ToList();
        Assert.Equal(seconds.Distinct().Count(), seconds.Count);
        var start = new Dynastream.Fit.DateTime(Start.UtcDateTime).GetTimeStamp();
        // 0 to 355 s, one record each.
        Assert.Equal(356, records.Count);
        // Second 12 has the passing at 12.387 s (150 m) and the device second at 12.3 s: the passing is written.
        var shared = records.Single(r => r.GetTimestamp().GetTimeStamp() == start + 12);
        Assert.Equal(150, shared.GetDistance()!.Value, 2);
        Assert.Equal((byte)112, shared.GetHeartRate());
        var device = records.Single(r => r.GetTimestamp().GetTimeStamp() == start + 5);
        Assert.Equal((byte)105, device.GetHeartRate());
        Assert.Equal((ushort)205, device.GetPower());
        Assert.Equal((byte)90, device.GetCadence());
        Assert.Equal(15, device.GetSpeed()!.Value, 3);
        Assert.NotNull(device.GetPositionLat());

        // The timer stops at the pause's start, before its device seconds, and starts at its end.
        var order = messages.Select(m => m.Num == MesgNum.Event ? $"{new EventMesg(m).GetEventType()}@{new EventMesg(m).GetTimestamp().GetTimeStamp() - start}"
            : m.Num == MesgNum.Record ? $"record@{new RecordMesg(m).GetTimestamp().GetTimeStamp() - start}" : null).OfType<string>().ToList();
        Assert.True(order.IndexOf("StopAll@39") < order.IndexOf("record@40"));
        Assert.True(order.IndexOf("record@338") < order.IndexOf("Start@339"));
        Assert.Equal(["Start@0", "StopAll@39", "Start@339", "StopAll@355"], order.Where(o => !o.StartsWith("record", StringComparison.Ordinal)));
        var paused = records.Single(r => r.GetTimestamp().GetTimeStamp() == start + 120);
        Assert.Equal((byte)120, paused.GetHeartRate());
        Assert.Null(paused.GetSpeed());

        var laps = messages.Where(m => m.Num == MesgNum.Lap).Select(m => new LapMesg(m)).ToList();
        Assert.Equal((byte)110, laps[0].GetAvgHeartRate());
        Assert.Equal((byte)120, laps[0].GetMaxHeartRate());
        Assert.Equal((ushort)210, laps[0].GetAvgPower());
        Assert.Equal((ushort)220, laps[0].GetMaxPower());
        Assert.Equal((byte)90, laps[0].GetAvgCadence());
        // Lap times keep milliseconds.
        Assert.Equal(20.75, laps[0].GetTotalElapsedTime()!.Value, 3);
        var fitSession = new SessionMesg(messages.Single(m => m.Num == MesgNum.Session));
        Assert.Equal((byte)149, fitSession.GetMaxHeartRate());
        Assert.Equal((ushort)554, fitSession.GetMaxPower());
        Assert.Equal((byte)Math.Round(Enumerable.Range(0, 355).Average(k => 100 + k % 50)), fitSession.GetAvgHeartRate());
        Assert.Equal((byte)90, fitSession.GetAvgCadence());
    }

    [Fact]
    public void Tcx_trackpoints_carry_heart_rate_cadence_and_watts_and_laps_their_heart_rate()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var activity = ExportActivityBuilder.Build(session, samples, device: Device(samples));

        var document = XDocument.Load(new MemoryStream(TcxActivityWriter.Write(activity)));

        XNamespace tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
        XNamespace ax = "http://www.garmin.com/xmlschemas/ActivityExtension/v2";
        Assert.Equal(ax.NamespaceName, document.Root!.Attribute(XNamespace.Xmlns + "ns3")!.Value);
        var points = document.Descendants(tcx + "Trackpoint").ToList();
        var passing = points.Single(p => p.Element(tcx + "Time")!.Value == "2026-11-30T17:00:12.387Z");
        Assert.Equal("112", passing.Element(tcx + "HeartRateBpm")!.Element(tcx + "Value")!.Value);
        Assert.Equal("90", passing.Element(tcx + "Cadence")!.Value);
        Assert.Equal("212", passing.Descendants(ax + "Watts").Single().Value);
        var device = points.Single(p => p.Element(tcx + "Time")!.Value == "2026-11-30T17:00:05.300Z");
        Assert.Equal("15", device.Descendants(ax + "Speed").Single().Value);
        Assert.Equal("205", device.Descendants(ax + "Watts").Single().Value);
        // Schema order: Time, Position, DistanceMeters, HeartRateBpm, Cadence, Extensions; Speed before Watts.
        Assert.Equal(["Time", "DistanceMeters", "HeartRateBpm", "Cadence", "Extensions"], device.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(["Speed", "Watts"], device.Descendants(ax + "TPX").Single().Elements().Select(e => e.Name.LocalName));

        var laps = document.Descendants(tcx + "Lap").ToList();
        Assert.Equal("110", laps[0].Element(tcx + "AverageHeartRateBpm")!.Element(tcx + "Value")!.Value);
        Assert.Equal("120", laps[0].Element(tcx + "MaximumHeartRateBpm")!.Element(tcx + "Value")!.Value);
        Assert.Equal(["TotalTimeSeconds", "DistanceMeters", "MaximumSpeed", "Calories", "AverageHeartRateBpm", "MaximumHeartRateBpm",
            "Intensity", "TriggerMethod", "Track", "Extensions"], laps[0].Elements().Select(e => e.Name.LocalName));
        // The pause's device seconds (39.3 s to 338.3 s) are a second track of the lap before it, with heart rate only.
        var tracks = laps[1].Elements(tcx + "Track").ToList();
        Assert.Equal(2, tracks.Count);
        var pause = tracks[1].Elements(tcx + "Trackpoint").ToList();
        Assert.Equal(300, pause.Count);
        Assert.Equal("2026-11-30T17:00:39.300Z", pause[0].Element(tcx + "Time")!.Value);
        Assert.Empty(pause.Descendants(ax + "Speed"));
        Assert.Equal("139", pause[0].Element(tcx + "HeartRateBpm")!.Element(tcx + "Value")!.Value);
        Assert.Equal("2026-11-30T17:05:39.012Z", laps[2].Descendants(tcx + "Time").First().Value);
    }

    [Fact]
    public void The_fingerprint_follows_the_recordings_and_flags_older_fingerprints()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var device = Device(samples);
        var plain = ExportContentHash.Of(session, samples);

        var merged = ExportContentHash.Of(session, samples, device);

        Assert.Matches("^v2[0-9a-f]{62}$", merged);
        Assert.NotEqual(plain, merged);
        Assert.True(ExportContentHash.Matches(merged, session, samples, device));
        Assert.False(ExportContentHash.Matches(plain, session, samples, device));
        Assert.False(ExportContentHash.Matches(merged, session, samples));
        var recording = device.Recordings[0];
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Recordings = [recording with { UploadedAt = recording.UploadedAt.AddSeconds(1) }] }));
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Recordings = [recording with { SpeedAvailable = false }] }));
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Recordings = [recording with { Id = Guid.NewGuid() }] }));
        // A re-upload adding samples keeps the recording's id and upload time: the session's sample count and span move.
        var last = device.Samples[^1];
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Samples = [.. device.Samples, last with { Time = last.Time.AddSeconds(1) }] }));
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Samples = [device.Samples[0] with { Time = device.Samples[0].Time.AddSeconds(-1) }, .. device.Samples] }));
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Samples = [.. device.Samples.Where((_, index) => index != 1)] }));
        Assert.NotEqual(merged, ExportContentHash.Of(session, samples, device with { Samples = [] }));
        // The sample values themselves are re-read on every build and not fingerprinted.
        Assert.Equal(merged, ExportContentHash.Of(session, samples, device with { Samples = [.. device.Samples.Select(s => s with { HeartRate = 99 })] }));
        // Without recordings the fingerprint is the one from before device data.
        Assert.Equal(plain, ExportContentHash.Of(session, samples, new SessionDeviceDataDTO([], device.Samples, [])));
        Assert.Equal(plain, ExportContentHash.Of(session, samples, null));
        // A samples-only fingerprint is from before device recordings.
        Assert.False(ExportContentHash.Matches(ExportContentHash.SamplesOnly(samples), session, samples, device));
        Assert.True(ExportContentHash.Matches(ExportContentHash.SamplesOnly(samples), session, samples, new SessionDeviceDataDTO([], [], [])));
    }

    [Fact]
    public void The_description_names_the_device_and_the_channels_it_recorded()
    {
        var (session, samples) = ExportRegressionTests.Session();
        var english = new ExportTextSettings("en", "en-GB", "m", "km/h");
        var norwegian = new ExportTextSettings("nb-NO", "nb-NO", "m", "km/h");

        var text = ExportActivityText.Build(session, samples, "Sola Arena", english, Device(samples));

        var lines = text.Description.Split('\n');
        Assert.Equal(["Heart rate, power and cadence: Garmin Fenix 8", "", "Timed by VeloTime"], lines[^3..]);
        Assert.Equal("Puls, effekt og tråkkfrekvens: Garmin Fenix 8",
            ExportActivityText.Build(session, samples, null, norwegian, Device(samples)).Description.Split('\n')[^3]);
        Assert.Equal("Heart rate and cadence: unnamed device",
            ExportActivityText.Build(session, samples, null, english, Device(samples, name: null, power: false)).Description.Split('\n')[^3]);
        Assert.Equal("Puls og tråkkfrekvens: ukjent enhet",
            ExportActivityText.Build(session, samples, null, norwegian, Device(samples, name: null, power: false)).Description.Split('\n')[^3]);
        // Recordings without heart rate, power or cadence inside the session get no line.
        Assert.Equal(ExportActivityText.Build(session, samples, null, english),
            ExportActivityText.Build(session, samples, null, english, Device(samples) with { Samples = [] }));
    }
}
