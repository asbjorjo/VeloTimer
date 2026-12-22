using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

/// <summary>Laps split at lap points (api/export-contract.md "Laps") on a 250 m track.</summary>
public class ExportLapPointTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid LayoutId = Guid.NewGuid();
    private static readonly Guid Finish = Guid.NewGuid();
    private static readonly Guid Sprint = Guid.NewGuid();
    private static readonly Guid Red = Guid.NewGuid();

    // Finish, the 200 m line 50 m later, Red 75 m after that, and 125 m back to the finish.
    private static readonly (Guid From, Guid To, double Metres)[] Route = [(Finish, Sprint, 50), (Sprint, Red, 75), (Red, Finish, 125)];

    private static readonly CourseSegmentHistoryDTO[] Segments = Route.Select((leg, order) =>
        new CourseSegmentHistoryDTO { Order = order, StartPointId = leg.From, EndPointId = leg.To, Length = leg.Metres }).ToArray();

    /// <summary>The layout without an outline: laps need no map.</summary>
    private static ExportCourse Course() => new([new ExportCourseLayout(LayoutId, null, [new ExportCourseRevision(null, null, Segments)])]);

    /// <summary>Rides <paramref name="legs"/> legs of the route at 12.5 m/s from leg <paramref name="first"/>; a pause of
    /// five minutes before leg number <paramref name="pauseBefore"/>.</summary>
    private static (RiderSessionSummaryDTO, RiderSessionSamplesDTO) Ride(int first, int legs, int? pauseBefore = null)
    {
        var samples = new List<RiderSessionSampleDTO>();
        var at = Start;
        for (var i = 0; i < legs; i++)
        {
            var (from, to, metres) = Route[(first + i) % Route.Length];
            if (i == pauseBefore) Add(from, from, 250, TimeSpan.FromMinutes(5));
            Add(from, to, metres, TimeSpan.FromSeconds(metres / 12.5));
        }
        return (new RiderSessionSummaryDTO(Guid.NewGuid(), Guid.NewGuid(), Start, at, at - Start, at - Start, samples.Sum(s => s.DistanceMetres),
            null, null, 0, []), new RiderSessionSamplesDTO(samples, false));

        void Add(Guid from, Guid to, double metres, TimeSpan duration)
        {
            samples.Add(new(at, at + duration, duration, metres, metres / duration.TotalSeconds, 250, LayoutId, from, to));
            at += duration;
        }
    }

    private static double[] Laps((RiderSessionSummaryDTO Session, RiderSessionSamplesDTO Samples) ride, ExportCourse? course, params Guid[] points) =>
        ExportActivityBuilder.Build(ride.Session, ride.Samples, course, lapPoints: points).Laps.Select(lap => lap.DistanceMetres).ToArray();

    [Fact]
    public void Laps_start_at_the_lap_line_by_default_wherever_the_ride_started() =>
        // On at Red: 125 m to the finish, two full laps, then off at Red.
        Assert.Equal([125, 250, 250, 125], Laps(Ride(first: 2, legs: 9), Course()));

    [Fact]
    public void Laps_split_at_every_chosen_point()
    {
        var ride = Ride(first: 0, legs: 9);

        Assert.Equal([50, 200, 50, 200, 50, 200], Laps(ride, Course(), Sprint, Finish));
        Assert.Equal([125, 250, 250, 125], Laps(ride, Course(), Red));
        // The chosen points need no course.
        Assert.Equal([125, 250, 250, 125], Laps(ride, null, Red));
    }

    [Fact]
    public void A_pause_ends_the_lap_at_any_point() =>
        Assert.Equal([250, 50, 200, 250], Laps(Ride(first: 0, legs: 9, pauseBefore: 4), Course()));

    [Fact]
    public void A_missed_lap_point_runs_the_lap_on_to_the_next_passing()
    {
        var (session, samples) = Ride(first: 0, legs: 9);
        var list = samples.Samples.ToList();
        // The finish after the first lap was not read: Red to the 200 m line in one sample.
        var joined = list[2] with { TimeEnd = list[3].TimeEnd, Duration = list[2].Duration + list[3].Duration, DistanceMetres = 175, CoursePointEndId = Sprint };
        list.RemoveRange(2, 2);
        list.Insert(2, joined);

        Assert.Equal([500, 250], Laps((session, new RiderSessionSamplesDTO(list, false)), Course()));
    }

    [Fact]
    public void Without_a_passed_lap_line_laps_are_full_lengths_from_the_first_passing()
    {
        var ride = Ride(first: 2, legs: 6);
        Assert.Equal([250, 250], Laps(ride, null));
        Assert.Equal([250, 250], Laps(ride, ExportCourse.Empty));

        // The finish has no loop: only the 200 m line and Red are read.
        var samples = Enumerable.Range(0, 4).Select(i => new RiderSessionSampleDTO(Start.AddSeconds(10 * i), Start.AddSeconds(10 * (i + 1)),
            TimeSpan.FromSeconds(10), i % 2 == 0 ? 175 : 75, 12, 250, LayoutId, i % 2 == 0 ? Red : Sprint, i % 2 == 0 ? Sprint : Red)).ToList();
        Assert.Equal([250, 250], Laps((ride.Item1, new RiderSessionSamplesDTO(samples, false)), Course()));
    }

    [Fact]
    public void The_lap_line_follows_the_revision_in_effect()
    {
        var moved = Segments.Select(segment => new CourseSegmentHistoryDTO
        {
            Order = (segment.Order + 1) % 3, StartPointId = segment.StartPointId, EndPointId = segment.EndPointId, Length = segment.Length
        }).ToArray(); // the lap now starts at Red
        var course = new ExportCourse([new ExportCourseLayout(LayoutId, null,
            [new ExportCourseRevision(null, Start.AddDays(1), Segments), new ExportCourseRevision(Start.AddDays(1), null, moved)])]);

        Assert.Equal(Finish, course.LapLine(LayoutId, Start));
        Assert.Equal(Red, course.LapLine(LayoutId, Start.AddDays(1)));
        Assert.Null(course.LapLine(Guid.NewGuid(), Start));
    }

    [Fact]
    public void Lap_points_leave_records_and_totals_alone()
    {
        var (session, samples) = Ride(first: 0, legs: 9);
        var standard = ExportActivityBuilder.Build(session, samples, Course());
        var chosen = ExportActivityBuilder.Build(session, samples, Course(), lapPoints: [Sprint, Finish]);

        Assert.Equal(standard.Records, chosen.Records);
        Assert.Equal((standard.DistanceMetres, standard.TimerTime), (chosen.DistanceMetres, chosen.TimerTime));
        Assert.Equal(chosen.DistanceMetres, chosen.Laps.Sum(lap => lap.DistanceMetres), 6);
    }
}
