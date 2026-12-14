using System.Xml.Linq;
using Dynastream.Fit;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

/// <summary>Exports placed on the layout's map outline (docs/track-map-plan.md "Export with positions").</summary>
public class ExportPositionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid SessionId = Guid.Parse("6f1c9a2e-3b4d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid LayoutId = Guid.Parse("1a700000-0000-4000-8000-000000000001");
    private static readonly Guid Finish = Guid.Parse("00000000-0000-4000-8000-0000000000f1");
    private static readonly Guid Back = Guid.Parse("00000000-0000-4000-8000-0000000000b1");

    /// <summary>A 250 m oval in Oslo: finish to the back point is 150 m, back to finish 100 m.</summary>
    private static readonly IReadOnlyList<double[]> Outline = LayoutOutlineBuilder.Oval(10.76, 59.9178, 35, 25, 250, 18);

    private static readonly CourseSegmentHistoryDTO[] Segments =
    [
        new() { Order = 0, StartPointId = Finish, EndPointId = Back, Length = 150 },
        new() { Order = 1, StartPointId = Back, EndPointId = Finish, Length = 100 }
    ];

    private static ExportCourse Course(DateTimeOffset? validFrom = null) =>
        new([new ExportCourseLayout(LayoutId, Outline, [new ExportCourseRevision(validFrom, null, Segments)])]);

    private static RiderSessionSampleDTO Sample(double startSeconds, double seconds, double metres, Guid from, Guid to, Guid? layout = null) =>
        new(Start.AddSeconds(startSeconds), Start.AddSeconds(startSeconds + seconds), TimeSpan.FromSeconds(seconds), metres,
            metres / seconds, 250, layout ?? LayoutId, from, to);

    /// <summary>Two laps, a 5 minute track exit, then one more lap (as in <see cref="ExportActivityTests"/>).</summary>
    private static (RiderSessionSummaryDTO Session, RiderSessionSamplesDTO Samples) Session(Guid? layoutOfLastSample = null)
    {
        var samples = new List<RiderSessionSampleDTO>
        {
            Sample(0, 12, 150, Finish, Back), Sample(12, 8, 100, Back, Finish),
            Sample(20, 11, 150, Finish, Back), Sample(31, 7, 100, Back, Finish),
            Sample(38, 300, 250, Finish, Finish),
            Sample(338, 10, 150, Finish, Back), Sample(348, 6, 100, Back, Finish, layoutOfLastSample),
        };
        var summary = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(354), TimeSpan.FromSeconds(354),
            TimeSpan.FromSeconds(54), samples.Sum(s => s.DistanceMetres), null, null, 3, []);
        return (summary, new RiderSessionSamplesDTO(samples, false));
    }

    private static double Metres(ExportPosition position, (double Longitude, double Latitude) expected) =>
        LayoutGeometry.Distance([position.Longitude, position.Latitude], [expected.Longitude, expected.Latitude]);

    [Fact]
    public void Build_places_a_point_every_second_and_each_passing_on_its_course_point()
    {
        var (session, samples) = Session();

        var activity = ExportActivityBuilder.Build(session, samples, Course());

        Assert.True(activity.HasPositions);
        // Start, 11+7+10+6+9+5 points inside the moving samples, 6 passings and the end of the track exit.
        Assert.Equal(1 + 48 + 6 + 1, activity.Records.Count);
        Assert.All(activity.Records, record => Assert.NotNull(record.Position));
        var finish = LayoutGeometry.Locate(Outline, Segments, Finish, 0)!.Value;
        var back = LayoutGeometry.Locate(Outline, Segments, Back, 0)!.Value;
        Assert.True(Metres(activity.Records[0].Position!.Value, finish) < 0.01);
        var firstPassing = activity.Records.Single(record => record.Time == Start.AddSeconds(12));
        Assert.True(Metres(firstPassing.Position!.Value, back) < 0.01);
        // Six seconds into the first 150 m sample of 12 s the rider is 75 m past the finish.
        var halfway = activity.Records.Single(record => record.Time == Start.AddSeconds(6));
        Assert.Equal(75, halfway.DistanceMetres, 6);
        Assert.True(Metres(halfway.Position!.Value, LayoutGeometry.Locate(Outline, Segments, Finish, 75)!.Value) < 0.01);
        // Distances stay the samples' and only grow; the passings keep the session totals.
        Assert.Equal(activity.Records.Select(record => record.DistanceMetres).Order(), activity.Records.Select(record => record.DistanceMetres));
        Assert.Equal(1000, activity.Records[^1].DistanceMetres, 6);
        Assert.Equal(3, activity.Laps.Count);
        // Nothing between the passings of the track exit.
        Assert.DoesNotContain(activity.Records, record => record.Time > Start.AddSeconds(38) && record.Time < Start.AddSeconds(338));
    }

    [Fact]
    public void Build_leaves_out_positions_when_any_moving_sample_is_off_the_map()
    {
        var (session, samples) = Session(layoutOfLastSample: Guid.NewGuid());

        var activity = ExportActivityBuilder.Build(session, samples, Course());

        Assert.False(activity.HasPositions);
        Assert.Equal(8, activity.Records.Count);
    }

    [Fact]
    public void Build_uses_the_revision_in_effect_when_each_sample_started()
    {
        var (session, samples) = Session();

        var activity = ExportActivityBuilder.Build(session, samples, Course(validFrom: Start.AddDays(1)));

        Assert.False(activity.HasPositions);
    }

    [Fact]
    public void Fit_records_laps_and_session_carry_positions_in_semicircles()
    {
        var (session, samples) = Session();
        var activity = ExportActivityBuilder.Build(session, samples, Course());

        var decode = new Decode();
        using var stream = new MemoryStream(FitActivityWriter.Write(activity));
        Assert.True(decode.CheckIntegrity(stream));
        var records = new List<RecordMesg>();
        var laps = new List<LapMesg>();
        var sessions = new List<SessionMesg>();
        var broadcaster = new MesgBroadcaster();
        broadcaster.RecordMesgEvent += (_, e) => records.Add((RecordMesg)e.mesg);
        broadcaster.LapMesgEvent += (_, e) => laps.Add((LapMesg)e.mesg);
        broadcaster.SessionMesgEvent += (_, e) => sessions.Add((SessionMesg)e.mesg);
        decode.MesgEvent += broadcaster.OnMesg;
        stream.Position = 0;
        Assert.True(decode.Read(stream));

        Assert.Equal(activity.Records.Count, records.Count);
        const double degreesPerSemicircle = 180.0 / 2147483648.0;
        var first = activity.Records[0].Position!.Value;
        Assert.Equal(first.Latitude, records[0].GetPositionLat()!.Value * degreesPerSemicircle, 6);
        Assert.Equal(first.Longitude, records[0].GetPositionLong()!.Value * degreesPerSemicircle, 6);
        Assert.All(laps, lap => Assert.NotNull(lap.GetStartPositionLat()));
        var fitSession = Assert.Single(sessions);
        Assert.Equal(first.Latitude, fitSession.GetStartPositionLat()!.Value * degreesPerSemicircle, 6);
        Assert.Equal(1000, fitSession.GetTotalDistance()!.Value, 1);
    }

    [Fact]
    public void Tcx_trackpoints_carry_positions_before_their_distance()
    {
        var (session, samples) = Session();
        var activity = ExportActivityBuilder.Build(session, samples, Course());

        var document = XDocument.Load(new MemoryStream(TcxActivityWriter.Write(activity)));

        XNamespace tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
        var points = document.Descendants(tcx + "Trackpoint").ToList();
        Assert.Equal(activity.Records.Count, points.Count);
        Assert.All(points, point =>
        {
            var names = point.Elements().Select(element => element.Name.LocalName).ToList();
            Assert.Equal(["Time", "Position", "DistanceMeters"], names.Take(3));
            Assert.NotNull(point.Element(tcx + "Position")!.Element(tcx + "LatitudeDegrees"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Locate_matches_the_layout_geometry_anywhere_on_the_outline(bool closed)
    {
        var segments = closed ? Segments : [Segments[0]];
        var course = new ExportCourse([new ExportCourseLayout(LayoutId, Outline, [new ExportCourseRevision(null, null, segments)])]);

        for (var metres = -40.0; metres <= 400; metres += 7.3)
        {
            var expected = LayoutGeometry.Locate(Outline, segments, Finish, metres)!.Value;
            Assert.True(Metres(course.Locate(LayoutId, Start, Finish, metres)!.Value, expected) < 0.001, $"{metres} m");
        }
    }

    [Fact]
    public void Build_places_open_layouts_that_statistics_does_not_name()
    {
        var mid = Guid.NewGuid();
        var open = new CourseSegmentHistoryDTO[]
        {
            new() { Order = 0, StartPointId = Finish, EndPointId = mid, Length = 100 },
            new() { Order = 1, StartPointId = mid, EndPointId = Back, Length = 100 }
        };
        var course = new ExportCourse([new ExportCourseLayout(LayoutId, Outline.Take(30).ToList(), [new ExportCourseRevision(null, null, open)])]);
        var samples = new List<RiderSessionSampleDTO>
        {
            new(Start, Start.AddSeconds(8), TimeSpan.FromSeconds(8), 100, 12.5, null, null, Finish, mid),
            new(Start.AddSeconds(8), Start.AddSeconds(16), TimeSpan.FromSeconds(8), 100, 12.5, null, null, mid, Back),
        };
        var session = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(16), TimeSpan.FromSeconds(16),
            TimeSpan.FromSeconds(16), 200, null, null, 0, []);

        var activity = ExportActivityBuilder.Build(session, new RiderSessionSamplesDTO(samples, false), course);

        Assert.True(activity.HasPositions);
        // A second layout through the same points makes the guess ambiguous: no positions rather than a wrong map.
        var twice = new ExportCourse([
            new ExportCourseLayout(LayoutId, Outline.Take(30).ToList(), [new ExportCourseRevision(null, null, open)]),
            new ExportCourseLayout(Guid.NewGuid(), Outline.Take(30).ToList(), [new ExportCourseRevision(null, null, open)])]);
        Assert.False(ExportActivityBuilder.Build(session, new RiderSessionSamplesDTO(samples, false), twice).HasPositions);
    }

    [Fact]
    public void Build_starts_riding_again_on_the_start_point_after_an_unmapped_pause()
    {
        var (session, samples) = Session();
        var list = samples.Samples.ToList();
        list[4] = list[4] with { CourseLayoutId = Guid.NewGuid() }; // the track exit is on no outline

        var activity = ExportActivityBuilder.Build(session, new RiderSessionSamplesDTO(list, false), Course());

        Assert.True(activity.HasPositions);
        var resumed = activity.Records.Single(record => record.Time == Start.AddSeconds(338));
        var finish = LayoutGeometry.Locate(Outline, Segments, Finish, 0)!.Value;
        Assert.True(Metres(resumed.Position!.Value, finish) < 0.01);
        Assert.True(Metres(activity.PositionAt(activity.Laps[^1].Start)!.Value, finish) < 0.01);
    }

    [Fact]
    public void Build_rides_open_layouts_backwards_and_skips_layouts_not_run_then()
    {
        var open = new CourseSegmentHistoryDTO[] { new() { Order = 0, StartPointId = Finish, EndPointId = Back, Length = 150 } };
        var track = Outline.Take(30).ToList();
        // The same points on a retired layout do not make the guess ambiguous.
        var course = new ExportCourse([
            new ExportCourseLayout(LayoutId, track, [new ExportCourseRevision(null, null, open)], [new ExportCourseAssignment(Start.AddDays(-1), null)]),
            new ExportCourseLayout(Guid.NewGuid(), track, [new ExportCourseRevision(null, null, open)], [new ExportCourseAssignment(null, Start.AddDays(-1))])]);
        var samples = new List<RiderSessionSampleDTO>
        {
            new(Start, Start.AddSeconds(10), TimeSpan.FromSeconds(10), 150, 15, null, null, Back, Finish),
        };
        var session = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start, Start.AddSeconds(10), TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10), 150, null, null, 0, []);

        var activity = ExportActivityBuilder.Build(session, new RiderSessionSamplesDTO(samples, false), course);

        Assert.True(activity.HasPositions);
        // Halfway the rider is 75 m back from Back, towards Finish; the distance still grows.
        var halfway = activity.Records.Single(record => record.Time == Start.AddSeconds(5));
        Assert.Equal(75, halfway.DistanceMetres, 6);
        Assert.True(Metres(halfway.Position!.Value, LayoutGeometry.Locate(track, open, Back, -75)!.Value) < 0.01);
    }
}
