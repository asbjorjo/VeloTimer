using VeloTime.Module.Facilities.Interface.Course;

namespace VeloTime.Module.Facilities.Test;

public class LayoutOutlineBuilderTests
{
    private const double Longitude = 10.75;
    private const double Latitude = 59.91;

    [Theory]
    [InlineData(250, 25)]
    [InlineData(400, 26)]
    [InlineData(111.12, 8)]
    public void Oval_HasTheLapLength_AndIsAValidOutline(double lap, double radius)
    {
        var oval = LayoutOutlineBuilder.Oval(Longitude, Latitude, 30, radius, lap, 0);

        Assert.Null(LayoutGeometry.Validate(oval));
        Assert.Equal(lap, LayoutGeometry.Length(oval, closed: true), 0);
        Assert.Equal(lap, LayoutOutlineBuilder.PlanarLength(oval, closed: true), 0);
    }

    [Fact]
    public void Oval_StartsOnTheHomeStraight_RightOfTheHeading_AndRunsAnticlockwise()
    {
        var oval = LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 250, 0);

        // Heading north: the home straight is the east side, 25 m from the centre, ridden northwards.
        Assert.Equal(25, LayoutGeometry.Distance([Longitude, Latitude], oval[0]), 1);
        Assert.True(oval[0][0] > Longitude);
        Assert.Equal(Latitude, oval[0][1], 6);
        Assert.True(oval[1][1] > oval[0][1]);
        Assert.True(SignedArea(oval) > 0, "An anticlockwise ring has a positive signed area.");
    }

    [Fact]
    public void Oval_LapLineOffset_MovesTheStartAlongTheRidingDirection()
    {
        var reference = LayoutOutlineBuilder.Oval(Longitude, Latitude, 75, 25, 250, 0);
        var moved = LayoutOutlineBuilder.Oval(Longitude, Latitude, 75, 25, 250, 40);

        Assert.Equal(40, LayoutOutlineBuilder.Project(reference, true, moved[0]), 1);
        // Points generated on the true bend sit a few centimetres off the chords they are projected onto.
        Near(250 - 10, LayoutOutlineBuilder.Project(reference, true,
            LayoutOutlineBuilder.Oval(Longitude, Latitude, 75, 25, 250, -10)[0]));
    }

    [Fact]
    public void Oval_TooShortForItsBends_IsACircle()
    {
        var circle = LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 100, 0);

        Assert.Equal(2 * Math.PI * 25, LayoutGeometry.Length(circle, closed: true), 0);
        Assert.All(circle, point => Assert.Equal(25, LayoutGeometry.Distance([Longitude, Latitude], point), 1));
    }

    [Fact]
    public void Oval_RejectsANonPositiveRadius()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 0, 250, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(123)]
    [InlineData(301)]
    public void OvalHandle_LiesAlongTheHeading(double heading)
    {
        var (lon, lat) = LayoutOutlineBuilder.OvalHandle(Longitude, Latitude, heading, 25, 250);

        Assert.Equal(heading, LayoutOutlineBuilder.Bearing([Longitude, Latitude], [lon, lat]), 3);
        // Half a straight ((250 - 2π·25) / 2 / 2 ≈ 23.2 m) plus the bend radius.
        Assert.Equal((250 - 2 * Math.PI * 25) / 4 + 25, LayoutGeometry.Distance([Longitude, Latitude], [lon, lat]), 1);
    }

    [Fact]
    public void Project_FindsTheNearestPointAlongTheLine()
    {
        IReadOnlyList<double[]> line = [[10.0, 60.0], [10.002, 60.0], [10.002, 60.001]];
        var east = LayoutGeometry.Distance(line[0], line[1]);

        Assert.Equal(east / 2, LayoutOutlineBuilder.Project(line, false, [10.001, 60.00001]), 1);
        Assert.Equal(east, LayoutOutlineBuilder.Project(line, false, [10.003, 59.999]), 1);
    }

    [Fact]
    public void StartAt_OnAClosedOutline_MovesTheLapLine_AndKeepsTheLoop()
    {
        var oval = LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 250, 0);

        var turned = LayoutOutlineBuilder.StartAt(oval, true, 100);

        Assert.Null(LayoutGeometry.Validate(turned));
        Assert.Equal(250, LayoutGeometry.Length(turned, true), 0);
        Assert.Equal(100, LayoutOutlineBuilder.Project(oval, true, turned[0]), 1);
        Assert.Equal(LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 250, 100)[0][0], turned[0][0], 6);
    }

    [Fact]
    public void StartAt_OnAnOpenOutline_DropsWhatComesBefore()
    {
        IReadOnlyList<double[]> line = [[10.0, 60.0], [10.002, 60.0], [10.004, 60.0]];
        var total = LayoutGeometry.Length(line, false);

        var rest = LayoutOutlineBuilder.StartAt(line, false, total * 0.75);

        Assert.Equal(2, rest.Count);
        Assert.Equal(10.003, rest[0][0], 6);
        Assert.Equal(total / 4, LayoutGeometry.Length(rest, false), 1);
    }

    [Fact]
    public void LapFrom_TurnsASingleRecordedLoopRound()
    {
        // A recording of one loop that returns to where it began.
        var loop = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 0);
        var recording = loop.Append(loop[0]).ToList();
        var halfway = recording[recording.Count / 2];

        var lap = LayoutOutlineBuilder.LapFrom(recording, halfway, 250, closed: true);

        Assert.Equal(250, LayoutOutlineBuilder.PlanarLength(lap, false), 0);
        Assert.True(LayoutGeometry.Distance(lap[0], halfway) < 0.5);
    }

    [Fact]
    public void LapFrom_CutsALapOutOfALongerRecording()
    {
        var loop = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 0);
        var recording = loop.Concat(loop).Concat(loop).ToList();
        var pick = loop[loop.Count / 4];

        var lap = LayoutOutlineBuilder.LapFrom(recording, pick, 250, closed: true);

        Assert.Equal(250, LayoutOutlineBuilder.PlanarLength(lap, false), 0);
        Assert.True(LayoutGeometry.Distance(lap[0], pick) < 0.5);
    }

    [Fact]
    public void TrimToLength_CutsAnOpenTrack()
    {
        IReadOnlyList<double[]> line = [[10.0, 60.0], [10.002, 60.0], [10.004, 60.0]];

        var trimmed = LayoutOutlineBuilder.TrimToLength(line, 150);

        Assert.Equal(150, LayoutGeometry.Length(trimmed, false), 1);
        Assert.Same(line[0], trimmed[0]);
    }

    [Fact]
    public void Simplify_DropsNearDuplicates_TheClosingPoint_AndCapsTheCount()
    {
        var circle = LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 100, 0).ToList();
        var recording = circle.Concat([[circle[^1][0] + 1e-7, circle[^1][1]], circle[0]]).ToList();

        Assert.Equal(circle.Count, LayoutOutlineBuilder.Simplify(recording, closed: true).Count);
        var capped = LayoutOutlineBuilder.Simplify(recording, closed: true, maximumVertices: 10);
        Assert.Equal(10, capped.Count);
        Assert.Same(recording[0], capped[0]);
    }

    [Fact]
    public void Slice_ReturnsTheRequestedStretch_AcrossTheLapLine()
    {
        var oval = LayoutOutlineBuilder.Oval(Longitude, Latitude, 0, 25, 250, 0);

        var slice = LayoutOutlineBuilder.Slice(oval, true, 200, 280);

        Assert.Equal(80, LayoutGeometry.Length(slice, false), 1);
        Assert.Equal(200, LayoutOutlineBuilder.Project(oval, true, slice[0]), 1);
        Near(30, LayoutOutlineBuilder.Project(oval, true, slice[^1]));
        Assert.Equal(250, LayoutGeometry.Length(LayoutOutlineBuilder.Slice(oval, true, 0, 250), false), 0);
    }

    [Fact]
    public void Slice_OnAnOpenOutline_StaysInsideIt()
    {
        IReadOnlyList<double[]> line = [[10.0, 60.0], [10.002, 60.0], [10.004, 60.0]];

        var slice = LayoutOutlineBuilder.Slice(line, false, 50, 150);

        Assert.Equal(100, LayoutGeometry.Length(slice, false), 1);
        Assert.Empty(LayoutOutlineBuilder.Slice(line, false, 150, 50));
    }

    private static void Near(double expected, double actual, double tolerance = 0.15) =>
        Assert.InRange(actual, expected - tolerance, expected + tolerance);

    private static double SignedArea(IReadOnlyList<double[]> ring)
    {
        var area = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            area += a[0] * b[1] - b[0] * a[1];
        }
        return area / 2;
    }
}
