using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>
/// Layout outlines and facility pins (docs/track-map-plan.md phase 1), on PostgreSQL with PostGIS through the real
/// migrations (FACILITIES_TEST_POSTGRES_ADMIN_CONNECTION), like the other layout command tests.
/// </summary>
public sealed class LayoutOutlineEndpointTests(FacilitiesApiFactory factory) : IClassFixture<FacilitiesApiFactory>, IAsyncLifetime
{
    private const double CentreLongitude = 5.6;
    private const double CentreLatitude = 58.9;

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [TimingAssociationPostgresFact]
    public async Task SetOutline_RoundTrips_FillsTheFacilityPin_AndShowsInCourseHistory()
    {
        using var client = factory.CreateClient();
        var (facility, layout) = await CreateLoopAsync(client, "Velodrome");
        var outline = Circle(250);
        var source = new CourseLayoutOutlineSourceDTO(CourseLayoutOutlineSourceDTO.OvalKind,
            new CourseLayoutOvalDTO(CentreLongitude, CentreLatitude, 30, 25, 0));

        using var response = await client.PutAsJsonAsync(Outline(facility.Id, layout.Id), new SetCourseLayoutOutlineRequest(outline, source));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<CourseLayoutDTO>())!;
        AssertSameLine(outline, saved.Outline);
        Assert.Equal(source, saved.OutlineSource);

        var pinned = (await client.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{facility.Id}"))!;
        Assert.Equal(CentreLatitude, pinned.Latitude!.Value, 4);
        Assert.Equal(CentreLongitude, pinned.Longitude!.Value, 4);
        var listed = (await client.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility"))!.Single(candidate => candidate.Id == facility.Id);
        Assert.Equal(pinned.Latitude, listed.Latitude);

        var history = (await client.GetFromJsonAsync<FacilityCourseHistoryDTO>($"/api/facilities/facility/{facility.Id}/course-history"))!;
        AssertSameLine(outline, Assert.Single(history.Layouts).Outline);
        var layouts = (await client.GetFromJsonAsync<List<CourseLayoutDTO>>($"/api/facilities/facility/{facility.Id}/layouts"))!;
        AssertSameLine(outline, Assert.Single(layouts).Outline);
    }

    [TimingAssociationPostgresFact]
    public async Task SetOutline_KeepsAPinTheAdminSet()
    {
        using var client = factory.CreateClient();
        var (facility, layout) = await CreateLoopAsync(client, "Pinned hall");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}/location",
            new SetFacilityLocationRequest(59.0, 10.0))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Outline(facility.Id, layout.Id),
            new SetCourseLayoutOutlineRequest(Circle(250)))).StatusCode);

        var pinned = (await client.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{facility.Id}"))!;
        Assert.Equal(59.0, pinned.Latitude);
        Assert.Equal(10.0, pinned.Longitude);
    }

    [TimingAssociationPostgresFact]
    public async Task SetOutline_Null_ClearsOutlineAndSource()
    {
        using var client = factory.CreateClient();
        var (facility, layout) = await CreateLoopAsync(client, "Cleared track");
        await client.PutAsJsonAsync(Outline(facility.Id, layout.Id),
            new SetCourseLayoutOutlineRequest(Circle(250), new CourseLayoutOutlineSourceDTO(CourseLayoutOutlineSourceDTO.DrawnKind)));

        using var response = await client.PutAsJsonAsync(Outline(facility.Id, layout.Id), new SetCourseLayoutOutlineRequest(null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cleared = (await response.Content.ReadFromJsonAsync<CourseLayoutDTO>())!;
        Assert.Null(cleared.Outline);
        Assert.Null(cleared.OutlineSource);
    }

    [TimingAssociationPostgresFact]
    public async Task SetOutline_RejectsALineFarFromTheLapLength()
    {
        using var client = factory.CreateClient();
        var (facility, layout) = await CreateLoopAsync(client, "Strict track");

        foreach (var circumference in new[] { 400.0, 150.0 })
        {
            using var response = await client.PutAsJsonAsync(Outline(facility.Id, layout.Id),
                new SetCourseLayoutOutlineRequest(Circle(circumference)));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [TimingAssociationPostgresFact]
    public async Task SetOutline_RejectsMalformedOutlinesAndSources()
    {
        using var client = factory.CreateClient();
        var (facility, layout) = await CreateLoopAsync(client, "Picky track");
        var url = Outline(facility.Id, layout.Id);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest([[5.6, 58.9], [5.601, 58.9]]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest([[5.6, 58.9], [5.601, 91], [5.602, 58.9]]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest(Circle(250), new CourseLayoutOutlineSourceDTO("Sketch")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest(Circle(250), new CourseLayoutOutlineSourceDTO(CourseLayoutOutlineSourceDTO.OvalKind)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest(Circle(250), new CourseLayoutOutlineSourceDTO(CourseLayoutOutlineSourceDTO.OvalKind,
                new CourseLayoutOvalDTO(CentreLongitude, 100, 30, 25, 0))))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SetCourseLayoutOutlineRequest(Circle(250), new CourseLayoutOutlineSourceDTO(CourseLayoutOutlineSourceDTO.OvalKind,
                new CourseLayoutOvalDTO(CentreLongitude, CentreLatitude, 30, -1, 0))))).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task SetOutline_UnknownLayoutOrOtherFacility_IsNotFound()
    {
        using var client = factory.CreateClient();
        var (_, layout) = await CreateLoopAsync(client, "First");
        var (other, _) = await CreateLoopAsync(client, "Second");

        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(Outline(other.Id, layout.Id),
            new SetCourseLayoutOutlineRequest(Circle(250)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(Outline(other.Id, Guid.NewGuid()),
            new SetCourseLayoutOutlineRequest(Circle(250)))).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task SetLocation_SetsAndClears_AndNeedsBothCoordinates()
    {
        using var client = factory.CreateClient();
        var (facility, _) = await CreateLoopAsync(client, "Located");
        var url = $"/api/facilities/facility/{facility.Id}/location";

        using (var set = await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(58.95, 5.72)))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
            var located = (await set.Content.ReadFromJsonAsync<FacilityDTO>())!;
            Assert.Equal(58.95, located.Latitude);
            Assert.Equal(5.72, located.Longitude);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(58.95, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(95, 5))).StatusCode);
        using var cleared = await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(null, null));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<FacilityDTO>())!.Latitude);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/facilities/facility/{Guid.NewGuid()}/location",
            new SetFacilityLocationRequest(58, 5))).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task Location_CarriesTheElevation_AndClearingThePinClearsIt()
    {
        using var client = factory.CreateClient();
        var (facility, _) = await CreateLoopAsync(client, "High track");
        var url = $"/api/facilities/facility/{facility.Id}/location";

        using (var set = await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(60.79, 11.08, 124)))
            Assert.Equal(124, (await set.Content.ReadFromJsonAsync<FacilityDTO>())!.Elevation);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(60.79, 11.08, 12000))).StatusCode);
        using var cleared = await client.PutAsJsonAsync(url, new SetFacilityLocationRequest(null, null, 124));
        Assert.Null((await cleared.Content.ReadFromJsonAsync<FacilityDTO>())!.Elevation);
    }

    /// <summary>Atmospheric conditions settings (docs/atmospheric-conditions-plan.md): defaults, round trip, kept when left out.</summary>
    [TimingAssociationPostgresFact]
    public async Task Facility_ConditionsSettings_DefaultRoundTripAndKeepWhenLeftOut()
    {
        using var client = factory.CreateClient();
        var (facility, _) = await CreateLoopAsync(client, "Conditions hall");
        Assert.Equal(FacilityEnvironment.Indoor, facility.Environment);
        Assert.True(facility.AtmosphericConditions);
        Assert.Null(facility.IndoorTemperature);
        var url = $"/api/facilities/facility/{facility.Id}";

        using (var saved = await client.PutAsJsonAsync(url, new SaveFacilityRequest("Conditions hall", "Europe/Oslo",
                   Environment: FacilityEnvironment.Indoor, AtmosphericConditions: false, IndoorTemperature: 294.15, IndoorRelativeHumidity: 0.45)))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var dto = (await saved.Content.ReadFromJsonAsync<FacilityDTO>())!;
            Assert.False(dto.AtmosphericConditions);
            Assert.Equal(294.15, dto.IndoorTemperature);
            Assert.Equal(0.45, dto.IndoorRelativeHumidity);
        }

        // An older client leaves the environment and switch out: both stay; the indoor values follow the request.
        using (var renamed = await client.PutAsJsonAsync(url, new SaveFacilityRequest("Renamed hall", "Europe/Oslo")))
        {
            var dto = (await renamed.Content.ReadFromJsonAsync<FacilityDTO>())!;
            Assert.Equal(FacilityEnvironment.Indoor, dto.Environment);
            Assert.False(dto.AtmosphericConditions);
            Assert.Null(dto.IndoorTemperature);
        }

        using (var outdoor = await client.PutAsJsonAsync(url, new SaveFacilityRequest("Renamed hall", "Europe/Oslo",
                   Environment: FacilityEnvironment.Outdoor, AtmosphericConditions: true)))
        {
            var dto = (await outdoor.Content.ReadFromJsonAsync<FacilityDTO>())!;
            Assert.Equal(FacilityEnvironment.Outdoor, dto.Environment);
            Assert.True(dto.AtmosphericConditions);
        }
        var listed = (await client.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility"))!.Single(candidate => candidate.Id == facility.Id);
        Assert.Equal(FacilityEnvironment.Outdoor, listed.Environment);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SaveFacilityRequest("Renamed hall", "Europe/Oslo", IndoorTemperature: 400))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url,
            new SaveFacilityRequest("Renamed hall", "Europe/Oslo", IndoorRelativeHumidity: 1.5))).StatusCode);
    }

    private static string Outline(Guid facilityId, Guid layoutId) => $"/api/facilities/facility/{facilityId}/layouts/{layoutId}/outline";

    /// <summary>A facility with a 250 m loop: start to back straight (125 m) and back to start (125 m).</summary>
    private static async Task<(FacilityDTO Facility, CourseLayoutDTO Layout)> CreateLoopAsync(HttpClient client, string name)
    {
        using var created = await client.PostAsJsonAsync("/api/facilities/facility", new SaveFacilityRequest(name, "Europe/Oslo"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var facility = (await created.Content.ReadFromJsonAsync<FacilityDTO>())!;
        var start = new SaveCoursePointRequest(Guid.NewGuid(), "Start");
        var back = new SaveCoursePointRequest(Guid.NewGuid(), "Back straight");
        using var layoutResponse = await client.PostAsJsonAsync($"/api/facilities/facility/{facility.Id}/layouts",
            new SaveCourseLayoutRequest([start, back],
                [new(Guid.NewGuid(), start.Id, back.Id, 125), new(Guid.NewGuid(), back.Id, start.Id, 125)]));
        Assert.Equal(HttpStatusCode.Created, layoutResponse.StatusCode);
        return (facility, (await layoutResponse.Content.ReadFromJsonAsync<CourseLayoutDTO>())!);
    }

    /// <summary>A circle of the given circumference around the test centre, 64 vertices, not closed.</summary>
    internal static IReadOnlyList<double[]> Circle(double circumference, int vertices = 64)
    {
        var radius = circumference / (2 * Math.PI);
        const double metresPerDegree = 111_320;
        return Enumerable.Range(0, vertices).Select(i =>
        {
            var angle = 2 * Math.PI * i / vertices;
            return new[]
            {
                CentreLongitude + radius * Math.Sin(angle) / (metresPerDegree * Math.Cos(CentreLatitude * Math.PI / 180)),
                CentreLatitude + radius * Math.Cos(angle) / metresPerDegree
            };
        }).ToList();
    }

    private static void AssertSameLine(IReadOnlyList<double[]> expected, IReadOnlyList<double[]>? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        Assert.True(LayoutGeometry.Length(actual, closed: true) > 0);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i][0], actual[i][0], 9);
            Assert.Equal(expected[i][1], actual[i][1], 9);
        }
    }
}
