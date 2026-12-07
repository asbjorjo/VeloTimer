using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;

namespace VeloTime.Module.Facilities.Api.Test;

public sealed class FacilitySportEndpointTests(FacilitiesApiFactory factory) : IClassFixture<FacilitiesApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset Winter = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Spring = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [TimingAssociationPostgresFact]
    public async Task NewFacility_RunsTrackCyclingForAllTime()
    {
        using var client = factory.CreateClient();
        var facility = await CreateFacilityAsync(client, "Velodrome");

        Assert.Equal(SportType.TrackCycling, facility.CurrentSport);
        var sport = Assert.Single((await client.GetFromJsonAsync<List<FacilitySportAssignmentDTO>>(Sports(facility.Id)))!);
        Assert.Equal(SportType.TrackCycling, sport.Sport);
        Assert.Null(sport.ValidFromUtc);
        Assert.Null(sport.ValidToUtc);
        Assert.Null(sport.SessionGap);
        Assert.Null(sport.PrimaryMetric);
    }

    [TimingAssociationPostgresFact]
    public async Task SetSport_SplitsTheHistory_PublishesTheWindow_AndShowsOnFacilityReads()
    {
        using var client = factory.CreateClient();
        var facility = await CreateFacilityAsync(client, "Ice oval");
        factory.Events.Reset();

        using var response = await client.PutAsJsonAsync(Sports(facility.Id), new SetFacilitySportRequest
        {
            Sport = SportType.LongTrackSkating, ValidFromUtc = Winter, ValidToUtc = null, SessionGap = TimeSpan.FromMinutes(30)
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var edit = (await response.Content.ReadFromJsonAsync<SetFacilitySportResponse>())!;
        Assert.NotNull(edit.ChangeId);
        Assert.Collection(edit.Assignments,
            cycling => { Assert.Equal(SportType.TrackCycling, cycling.Sport); Assert.Null(cycling.ValidFromUtc); Assert.Equal(Winter, cycling.ValidToUtc); },
            skating =>
            {
                Assert.Equal(SportType.LongTrackSkating, skating.Sport);
                Assert.Equal(Winter, skating.ValidFromUtc);
                Assert.Null(skating.ValidToUtc);
                Assert.Equal(TimeSpan.FromMinutes(30), skating.SessionGap);
            });
        var change = Assert.Single(factory.Events.SportChanges);
        Assert.Equal(edit.ChangeId, change.ChangeId);
        Assert.Equal(facility.Id, change.FacilityId);
        Assert.Equal(Winter, change.AffectedFromUtc);
        Assert.Null(change.AffectedToUtc);
        Assert.Empty(factory.Events.Enqueued);

        Assert.Equal(SportType.LongTrackSkating, (await client.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{facility.Id}"))!.CurrentSport);
        Assert.Equal(SportType.LongTrackSkating, (await client.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility"))!
            .Single(candidate => candidate.Id == facility.Id).CurrentSport);
        var history = (await client.GetFromJsonAsync<FacilityCourseHistoryDTO>($"/api/facilities/facility/{facility.Id}/course-history"))!;
        Assert.Equal([SportType.TrackCycling, SportType.LongTrackSkating], history.Sports.Select(sport => sport.Sport));
    }

    [TimingAssociationPostgresFact]
    public async Task SetSport_InsideAnAssignment_SplitsIt_AndSettingItBackMergesTheNeighbours()
    {
        using var client = factory.CreateClient();
        var facility = await CreateFacilityAsync(client, "Shared hall");

        var skating = await SetAsync(client, facility.Id, SportType.InlineSkating, Winter, Spring);
        Assert.Equal([SportType.TrackCycling, SportType.InlineSkating, SportType.TrackCycling], skating.Assignments.Select(sport => sport.Sport));
        Assert.Equal(Spring, skating.Assignments[2].ValidFromUtc);

        factory.Events.Reset();
        var back = await SetAsync(client, facility.Id, SportType.TrackCycling, Winter, Spring);
        Assert.NotNull(back.ChangeId);
        var merged = Assert.Single(back.Assignments);
        Assert.Null(merged.ValidFromUtc);
        Assert.Null(merged.ValidToUtc);
        var change = Assert.Single(factory.Events.SportChanges);
        Assert.Equal(Winter, change.AffectedFromUtc);
        Assert.Equal(Spring, change.AffectedToUtc);

        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
        Assert.Equal(1, await storage.Set<FacilitySportAssignment>().CountAsync(row => row.FacilityId == facility.Id));
    }

    [TimingAssociationPostgresFact]
    public async Task SetSport_ThatChangesNothing_IsANoOpWithoutAnEvent()
    {
        using var client = factory.CreateClient();
        var facility = await CreateFacilityAsync(client, "Steady track");
        factory.Events.Reset();

        var edit = await SetAsync(client, facility.Id, SportType.TrackCycling, Winter, Spring);

        Assert.Null(edit.ChangeId);
        Assert.Single(edit.Assignments);
        Assert.Empty(factory.Events.SportChanges);
    }

    [TimingAssociationPostgresFact]
    public async Task SetSport_RejectsInvalidRequests_AndUnknownFacilities()
    {
        using var client = factory.CreateClient();
        var facility = await CreateFacilityAsync(client, "Strict track");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Sports(facility.Id), new SetFacilitySportRequest
        {
            Sport = SportType.Running, ValidFromUtc = Spring, ValidToUtc = Winter
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Sports(facility.Id), new SetFacilitySportRequest
        {
            Sport = SportType.Running, ValidFromUtc = Winter, ValidToUtc = null, SessionGap = TimeSpan.Zero
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Sports(facility.Id), new SetFacilitySportRequest
        {
            Sport = (SportType)99, ValidFromUtc = Winter, ValidToUtc = null
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(Sports(Guid.NewGuid()), new SetFacilitySportRequest
        {
            Sport = SportType.Running, ValidFromUtc = Winter, ValidToUtc = null
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Sports(Guid.NewGuid()))).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<List<FacilitySportAssignmentDTO>>(Sports(facility.Id)))!);
    }

    [TimingAssociationPostgresFact]
    public async Task FacilitiesWithoutAssignments_ReadAsTrackCycling_AndDeleteRemovesAssignments()
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
            storage.Add(new Facility { Id = Guid.NewGuid(), Name = "Seeded by hand" });
            await storage.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        Assert.All((await client.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility"))!,
            facility => Assert.Equal(SportType.TrackCycling, facility.CurrentSport));

        var facility = await CreateFacilityAsync(client, "Short lived");
        await SetAsync(client, facility.Id, SportType.Running, Winter, null);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/facilities/facility/{facility.Id}")).StatusCode);
        await using var check = factory.Services.CreateAsyncScope();
        Assert.False(await check.ServiceProvider.GetRequiredService<FacilityDbContext>().Set<FacilitySportAssignment>()
            .AnyAsync(row => row.FacilityId == facility.Id));
    }

    private static string Sports(Guid facilityId) => $"/api/facilities/facility/{facilityId}/sports";

    private static async Task<FacilityDTO> CreateFacilityAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/facilities/facility", new SaveFacilityRequest(name, "Europe/Oslo"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FacilityDTO>())!;
    }

    private static async Task<SetFacilitySportResponse> SetAsync(HttpClient client, Guid facilityId, SportType sport,
        DateTimeOffset? from, DateTimeOffset? to)
    {
        using var response = await client.PutAsJsonAsync(Sports(facilityId),
            new SetFacilitySportRequest { Sport = sport, ValidFromUtc = from, ValidToUtc = to });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SetFacilitySportResponse>())!;
    }
}
