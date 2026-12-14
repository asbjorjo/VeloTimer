using Microsoft.Extensions.Configuration;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.WebUI.Mud.Client.Maps;
using VeloTime.WebUI.Mud.Services;
using FacilitiesClient = VeloTime.Module.Facilities.Client;

namespace VeloTime.Platform.Test;

/// <summary>The admin map editor's parsing, overlays, basemaps and BFF payloads (docs/track-map-plan.md phase 2).</summary>
public sealed class TrackMapTests
{
    [Fact]
    public void Import_ReadsGpxTrackPoints()
    {
        const string gpx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <trk><trkseg>
                <trkpt lat="59.9100" lon="10.7500"><ele>12</ele></trkpt>
                <trkpt lat="59.9101" lon="10.7502"></trkpt>
                <trkpt lat="59.9102" lon="10.7501"></trkpt>
              </trkseg></trk>
            </gpx>
            """;

        var points = OutlineImport.Parse(gpx, out var error);

        Assert.Null(error);
        Assert.Equal(3, points!.Count);
        Assert.Equal([10.7502, 59.9101], points[1]);
    }

    [Fact]
    public void Import_FallsBackToGpxRoutePoints()
    {
        const string gpx = """<gpx><rte><rtept lat="1" lon="2"/><rtept lat="1.001" lon="2"/></rte></gpx>""";

        Assert.Equal(2, OutlineImport.Parse(gpx, out _)!.Count);
    }

    [Theory]
    [InlineData("""{"type":"LineString","coordinates":[[10.75,59.91],[10.751,59.91,4]]}""")]
    [InlineData("""{"type":"Feature","properties":{},"geometry":{"type":"LineString","coordinates":[[10.75,59.91],[10.751,59.91]]}}""")]
    [InlineData("""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[1,2]}},{"type":"Feature","geometry":{"type":"MultiLineString","coordinates":[[[10.75,59.91],[10.751,59.91]]]}}]}""")]
    public void Import_ReadsTheFirstGeoJsonLine(string json)
    {
        var points = OutlineImport.Parse(json, out var error);

        Assert.Null(error);
        Assert.Equal(2, points!.Count);
        Assert.Equal([10.751, 59.91], points[1]);
    }

    [Theory]
    [InlineData("not a file", "OutlineImportUnreadable")]
    [InlineData("""{"type":"Point","coordinates":[1,2]}""", "OutlineImportNoTrack")]
    [InlineData("""{"type":"LineString","coordinates":[[1,2],[200,2]]}""", "OutlineImportBadCoordinates")]
    [InlineData("""<!DOCTYPE gpx [<!ENTITY x "y">]><gpx/>""", "OutlineImportUnreadable")]
    [InlineData("""{"type":"LineString"}""", "OutlineImportUnreadable")]
    [InlineData("""{"type":"LineString","coordinates":[[10.75],[10.751,59.91]]}""", "OutlineImportUnreadable")]
    public void Import_RejectsWhatIsNotATrack(string text, string expected)
    {
        Assert.Null(OutlineImport.Parse(text, out var error));
        Assert.Equal(expected, error);
    }

    [Fact]
    public void Overlay_ColoursEachSegment_AndPlacesPointsArrowsAndTheLapLine()
    {
        var oval = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 0);
        TrackMapSegment[] segments =
        [
            new("Finish", "Back", 125, true, false),
            new("Back", "Finish", 125, false, true)
        ];

        var overlay = TrackMapOverlays.ForLayout(oval, segments, closed: true);

        Assert.Equal(2, overlay.Lines.Count);
        Assert.NotEqual(overlay.Lines[0].Color, overlay.Lines[1].Color);
        Assert.All(overlay.Lines, line => Assert.Equal(125, LayoutGeometry.Length(line.Coordinates, false), 0));
        Assert.Equal(["Finish", "Back"], overlay.Points.Select(point => point.Label));
        Assert.True(overlay.Points[0].Timed);
        // The back point is half a lap round: on the far straight, 50 m west of the home straight.
        Assert.Equal(50, LayoutGeometry.Distance(oval[0], [overlay.Points[1].Longitude, overlay.Points[1].Latitude]), 0);
        Assert.Equal(2, overlay.Arrows.Count);
        Assert.Same(oval[0], overlay.LapLine);
    }

    [Fact]
    public void Overlay_PointsLieOnTheOutline_WhereTheirSegmentsMeet()
    {
        var oval = LayoutOutlineBuilder.Oval(10.76, 59.9178, 35, 25, 250, 18);
        TrackMapSegment[] segments =
        [
            new("Finish", "Pursuit B", 125, true, false),
            new("Pursuit B", "200 m", 75, false, true),
            new("200 m", "Finish", 50, true, true)
        ];

        var overlay = TrackMapOverlays.ForLayout(oval, segments, closed: true);

        for (var i = 0; i < segments.Length; i++)
        {
            var point = overlay.Points.Single(candidate => candidate.Label == segments[i].EndLabel);
            Assert.True(LayoutGeometry.Distance(overlay.Lines[i].Coordinates[^1], [point.Longitude, point.Latitude]) < 0.2,
                $"{point.Label} should sit where segment {i + 1} ends.");
        }
    }

    [Fact]
    public void Overlay_KeepsCoursePointsThatShareAName()
    {
        var oval = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 0);
        Guid finish = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid();
        TrackMapSegment[] segments =
        [
            new("Finish", "Split", 100, true, false, finish, first),
            new("Split", "Split", 50, false, true, first, second),
            new("Split", "Finish", 100, true, true, second, finish)
        ];

        var overlay = TrackMapOverlays.ForLayout(oval, segments, closed: true);

        Assert.Equal(["Finish", "Split", "Split"], overlay.Points.Select(point => point.Label));
        Assert.True(overlay.Points[2].Timed);
    }

    [Fact]
    public void Overlay_TurnsTheLapLineAcrossTheTrackWhereItStarts()
    {
        // Heading 0: the home straight runs north on the east side, so riders cross the lap line heading north.
        var straight = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 0);
        // A few metres before the home straight (46.5 m long) ends the track still runs north; the first segment's middle is in the bend.
        var beforeBend = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 250, 20);

        foreach (var oval in new[] { straight, beforeBend })
        {
            var overlay = TrackMapOverlays.ForLayout(oval, [new("A", "B", 100, false, false), new("B", "A", 150, false, false)], closed: true);
            var bearing = overlay.LapLineBearing;
            Assert.True(Math.Min(bearing, 360 - bearing) < 2, $"Lap line bearing {bearing} should be about north.");
        }
    }

    [Fact]
    public void Overlay_ScalesSegmentsToTheDrawnLength()
    {
        var oval = LayoutOutlineBuilder.Oval(10.75, 59.91, 0, 25, 240, 0);

        var overlay = TrackMapOverlays.ForLayout(oval, [new("A", "B", 100, false, false), new("B", "A", 150, false, false)], closed: true);

        Assert.Equal(96, LayoutGeometry.Length(overlay.Lines[0].Coordinates, false), 0);
        Assert.Equal(144, LayoutGeometry.Length(overlay.Lines[1].Coordinates, false), 0);
    }

    [Fact]
    public void Basemaps_PickKartverketInNorway_AndOpenFreeMapElsewhere()
    {
        var basemaps = MapBasemaps.Load(null);

        Assert.Equal("kartverket", MapBasemaps.PickFor(basemaps, 10.75, 59.91).Id);
        Assert.Equal("openfreemap", MapBasemaps.PickFor(basemaps, 2.35, 48.85).Id);
    }

    [Fact]
    public void Basemaps_ForSeveralPlaces_PickARegionalMapOnlyWhenItCoversThemAll()
    {
        var basemaps = MapBasemaps.Load(null);

        Assert.Equal("kartverket", MapBasemaps.PickFor(basemaps, [[10.75, 59.91], [11.09, 60.79]]).Id);
        Assert.Equal("openfreemap", MapBasemaps.PickFor(basemaps, [[10.75, 59.91], [2.35, 48.85]]).Id);
    }

    [Fact]
    public void Basemaps_ComeFromConfigurationWhenSet()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maps:Basemaps:0:Id"] = "self",
            ["Maps:Basemaps:0:Name"] = "Our tiles",
            ["Maps:Basemaps:0:Kind"] = "style",
            ["Maps:Basemaps:0:Url"] = "https://tiles.example/style.json"
        }).Build();

        var basemaps = MapBasemaps.Load(configuration);

        Assert.Equal("self", Assert.Single(basemaps).Id);
    }

    [Fact]
    public void LayoutSnapshot_CarriesTheOutlineAndOvalThroughTheCacheSerializer()
    {
        var start = new FacilitiesClient.CoursePointDTO { Id = Guid.NewGuid(), Name = "Finish" };
        var back = new FacilitiesClient.CoursePointDTO { Id = Guid.NewGuid(), Name = "Back" };
        var oval = LayoutOutlineBuilder.Oval(10.75, 59.91, 30, 25, 250, 0);
        var layout = new FacilitiesClient.CourseLayoutDTO
        {
            Id = Guid.NewGuid(),
            FacilityId = Guid.NewGuid(),
            Segments =
            [
                new() { Id = Guid.NewGuid(), Order = 1, Length = 125, Start = start, End = back },
                new() { Id = Guid.NewGuid(), Order = 2, Length = 125, Start = back, End = start }
            ],
            Outline = oval.Select(point => (ICollection<double>)point.ToList()).ToList(),
            OutlineSource = new()
            {
                Kind = "Oval",
                Oval = new() { CentreLongitude = 10.75, CentreLatitude = 59.91, HeadingDegrees = 30, BendRadiusMetres = 25, LapLineOffsetMetres = 0 }
            }
        };
        var serializer = Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer();

        var cached = serializer.Deserialize<LayoutLookupSnapshot>(serializer.Serialize(FacilityLookupSnapshots.From(layout)));
        var contract = FacilityLookupSnapshots.ToContract(cached!);

        Assert.Equal(oval.Count, contract.Outline!.Count);
        Assert.Equal(oval[3], contract.Outline[3]);
        Assert.Equal("Oval", contract.OutlineSource!.Kind);
        Assert.Equal(30, contract.OutlineSource.Oval!.HeadingDegrees);
    }

    [Fact]
    public void FacilitySnapshot_CarriesThePin()
    {
        var facility = new FacilitiesClient.FacilityDTO
        {
            Id = Guid.NewGuid(), Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [], LiveTiming = true,
            Latitude = 59.91, Longitude = 10.75
        };
        var serializer = Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer();

        var contract = FacilityLookupSnapshots.ToContract(
            serializer.Deserialize<FacilityLookupSnapshot>(serializer.Serialize(FacilityLookupSnapshots.From(facility)))!);

        Assert.Equal(59.91, contract.Latitude);
        Assert.Equal(10.75, contract.Longitude);
    }

    [Fact]
    public void FacilitySnapshot_RejectsHalfAPin()
    {
        var facility = new FacilitiesClient.FacilityDTO
        {
            Id = Guid.NewGuid(), Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [], LiveTiming = true, Latitude = 59.91
        };

        Assert.Throws<InvalidDataException>(() => FacilityLookupSnapshots.From(facility));
    }
}
