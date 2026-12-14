using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Service;

namespace VeloTime.Module.Facilities.Test;

/// <summary>Cached facilities and layouts carry geometry; the production cache serializer must round-trip it.</summary>
public class GeometryCacheSerializationTests
{
    private static readonly ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson.FusionCacheSystemTextJsonSerializer Serializer =
        Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer();

    [Fact]
    public void Facility_WithAPin_RoundTrips()
    {
        var facility = new Facility { Id = Guid.NewGuid(), Name = "Arena", Location = LayoutOutlineMapping.ToPoint(10.7522, 59.9139) };

        var copy = Serializer.Deserialize<Facility>(Serializer.Serialize(facility));

        Assert.NotNull(copy?.Location);
        Assert.Equal(10.7522, copy.Location.X);
        Assert.Equal(59.9139, copy.Location.Y);
        Assert.Equal(4326, copy.Location.SRID);
    }

    [Fact]
    public void Facility_WithoutAPin_RoundTrips()
    {
        var copy = Serializer.Deserialize<Facility>(Serializer.Serialize(new Facility { Id = Guid.NewGuid(), Name = "Arena" }));

        Assert.NotNull(copy);
        Assert.Null(copy.Location);
    }

    [Fact]
    public void Layout_WithAnOutline_RoundTrips()
    {
        var layout = new CourseLayout
        {
            Outline = LayoutOutlineMapping.ToLineString([[10.0, 59.0], [10.001, 59.0], [10.001, 59.001], [10.0, 59.0]])
        };

        var copy = Serializer.Deserialize<CourseLayout>(Serializer.Serialize(layout));

        Assert.NotNull(copy?.Outline);
        Assert.Equal(4, copy.Outline.NumPoints);
        Assert.Equal(10.001, copy.Outline.GetCoordinateN(2).X);
        Assert.Equal(59.001, copy.Outline.GetCoordinateN(2).Y);
        Assert.Equal(4326, copy.Outline.SRID);
    }
}
