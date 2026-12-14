using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Test;

public class LayoutGeometryTests
{
    private static readonly Guid Start = Guid.NewGuid();
    private static readonly Guid Back = Guid.NewGuid();
    private static readonly Guid Finish = Guid.NewGuid();

    /// <summary>A 250 m loop: start, back straight at 125 m, back to start.</summary>
    private static readonly IReadOnlyList<CourseSegmentHistoryDTO> Loop =
    [
        new() { Order = 1, StartPointId = Start, EndPointId = Back, Length = 125 },
        new() { Order = 2, StartPointId = Back, EndPointId = Start, Length = 125 }
    ];

    /// <summary>A 200 m point-to-point course.</summary>
    private static readonly IReadOnlyList<CourseSegmentHistoryDTO> Sprint =
    [
        new() { Order = 1, StartPointId = Start, EndPointId = Finish, Length = 200 }
    ];

    [Fact]
    public void Centre_AcrossTheAntimeridian_StaysAtTheTrack()
    {
        IReadOnlyList<double[]> outline = [[179.9995, -17.0], [-179.9995, -17.0], [-179.9995, -16.999], [179.9995, -16.999]];
        var (longitude, latitude) = LayoutGeometry.Centre(outline);
        Assert.True(Math.Abs(longitude) > 179.99, $"Centre longitude {longitude} should be near ±180.");
        Assert.Equal(-16.9995, latitude, 6);
    }

    [Fact]
    public void PointAt_AcrossTheAntimeridian_InterpolatesTheShortWay()
    {
        IReadOnlyList<double[]> outline = [[179.9995, -17.0], [-179.9995, -17.0]];
        var (longitude, _) = LayoutGeometry.PointAt(outline, closed: false, 0.25);
        Assert.Equal(179.99975, longitude, 6);
    }

    [Fact]
    public void Length_OfACircle_IsItsCircumference()
    {
        Assert.Equal(250, LayoutGeometry.Length(Circle(250, 256), closed: true), 0);
    }

    [Fact]
    public void IsClosed_WhenTheLastSegmentEndsAtTheFirstStart()
    {
        Assert.True(LayoutGeometry.IsClosed(Loop));
        Assert.False(LayoutGeometry.IsClosed(Sprint));
        Assert.Equal(250, LayoutGeometry.LapLength(Loop));
    }

    [Fact]
    public void PointOffsets_KeepTheFirstAppearance()
    {
        var offsets = LayoutGeometry.PointOffsets(Loop);
        Assert.Equal(0, offsets[Start]);
        Assert.Equal(125, offsets[Back]);
    }

    [Fact]
    public void Locate_ScalesSegmentDistancesToTheDrawnLine_AndWrapsALoop()
    {
        // Drawn 10% long: positions still follow the layout's own lengths.
        var outline = Circle(275, 256);

        AssertNear(LayoutGeometry.PointAt(outline, true, 0.5), LayoutGeometry.Locate(outline, Loop, Back, 0)!.Value);
        AssertNear(LayoutGeometry.PointAt(outline, true, 0.25), LayoutGeometry.Locate(outline, Loop, Start, 62.5)!.Value);
        AssertNear(LayoutGeometry.PointAt(outline, true, 0.2), LayoutGeometry.Locate(outline, Loop, Start, 300)!.Value);
        AssertNear(LayoutGeometry.PointAt(outline, true, 0.75), LayoutGeometry.Locate(outline, Loop, Back, 62.5)!.Value);
        Assert.Null(LayoutGeometry.Locate(outline, Loop, Guid.NewGuid(), 0));
    }

    [Fact]
    public void Locate_StopsAtTheEndsOfAnOpenCourse()
    {
        IReadOnlyList<double[]> line = [[5.0, 59.0], [5.001, 59.0], [5.002, 59.0]];

        AssertNear((5.002, 59.0), LayoutGeometry.Locate(line, Sprint, Start, 500)!.Value);
        AssertNear((5.001, 59.0), LayoutGeometry.Locate(line, Sprint, Start, 100)!.Value);
        AssertNear((5.0, 59.0), LayoutGeometry.Locate(line, Sprint, Start, -10)!.Value);
    }

    [Fact]
    public void PointAt_StartsAtTheLapLine_AndMovesInRidingDirection()
    {
        var outline = Circle(250, 64);
        AssertNear((outline[0][0], outline[0][1]), LayoutGeometry.PointAt(outline, true, 0));
        AssertNear((outline[16][0], outline[16][1]), LayoutGeometry.PointAt(outline, true, 0.25));
        AssertNear((outline[0][0], outline[0][1]), LayoutGeometry.PointAt(outline, true, 1));
    }

    [Fact]
    public void Validate_RejectsMalformedOutlines()
    {
        Assert.Null(LayoutGeometry.Validate(Circle(250, 64)));
        Assert.NotNull(LayoutGeometry.Validate(null));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [5.001, 59]]));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [5.001, 59], [181, 59]]));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [5.001, -91], [5.002, 59]]));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [5, 59], [5.002, 59]]));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [5.001], [5.002, 59]]));
        Assert.NotNull(LayoutGeometry.Validate([[5, 59], [double.NaN, 59], [5.002, 59]]));
        Assert.NotNull(LayoutGeometry.Validate(Enumerable.Range(0, 2001).Select(i => new[] { 5 + i * 1e-4, 59.0 }).ToList()));
    }

    [Theory]
    [InlineData(250, true)]
    [InlineData(300, true)]
    [InlineData(330, false)]
    [InlineData(180, false)]
    public void ValidateLength_AllowsAQuarterOff(double circumference, bool accepted)
    {
        Assert.Equal(accepted, LayoutGeometry.ValidateLength(Circle(circumference, 256), true, 250) is null);
    }

    [Fact]
    public void Centre_IsTheMeanOfTheVertices()
    {
        var (longitude, latitude) = LayoutGeometry.Centre(Circle(250, 64));
        Assert.Equal(5.6, longitude, 6);
        Assert.Equal(58.9, latitude, 6);
    }

    private static IReadOnlyList<double[]> Circle(double circumference, int vertices)
    {
        var radius = circumference / (2 * Math.PI);
        const double metresPerDegree = 111_195; // matches the haversine radius
        return Enumerable.Range(0, vertices).Select(i =>
        {
            var angle = 2 * Math.PI * i / vertices;
            return new[]
            {
                5.6 + radius * Math.Sin(angle) / (metresPerDegree * Math.Cos(58.9 * Math.PI / 180)),
                58.9 + radius * Math.Cos(angle) / metresPerDegree
            };
        }).ToList();
    }

    private static void AssertNear((double Longitude, double Latitude) expected, (double Longitude, double Latitude) actual)
    {
        Assert.True(LayoutGeometry.Distance([expected.Longitude, expected.Latitude], [actual.Longitude, actual.Latitude]) < 0.05,
            $"Expected {expected} but was {actual}.");
    }
}
