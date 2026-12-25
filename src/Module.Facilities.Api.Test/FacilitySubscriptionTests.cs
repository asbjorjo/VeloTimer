using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>Manual facility subscriptions (docs/facility-subscription-plan.md phase 1).</summary>
public sealed class FacilitySubscriptionTests(FacilitiesApiFactory factory) : IClassFixture<FacilitiesApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient PlatformAdmin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "velotime-admin");
        return client;
    }

    private HttpClient FacilityAdmin(Guid facilityId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{AccessPermissions.FacilityManage}|{AccessObjectTypes.Facility}|{facilityId:D}");
        return client;
    }

    private static async Task<FacilityDTO> CreateFacility(HttpClient client, string name) =>
        (await (await client.PostAsJsonAsync("/api/facilities/facility", new SaveFacilityRequest(name, "Europe/Oslo"))).Content.ReadFromJsonAsync<FacilityDTO>())!;

    private static Task<HttpResponseMessage> Set(HttpClient client, Guid facilityId, string feature, bool active, int version,
        DateTimeOffset? until = null, string? note = null) =>
        client.PutAsJsonAsync($"/api/facilities/facility/{facilityId}/subscription/{feature}",
            new SetFacilitySubscriptionRequest(active, until, note, version));

    private static async Task<FacilitySubscriptionDTO> Get(HttpClient client, Guid facilityId) =>
        (await client.GetFromJsonAsync<FacilitySubscriptionDTO>($"/api/facilities/facility/{facilityId}/subscription"))!;

    private static FacilitySubscriptionFeatureDTO Feature(FacilitySubscriptionDTO subscription, string feature) =>
        subscription.Features.Single(candidate => candidate.Feature == feature);

    private async Task<FacilityVisibilitySnapshot> Visibility()
    {
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        return (await anonymous.GetFromJsonAsync<FacilityVisibilitySnapshot>("/api/facilities/subscriptions"))!;
    }

    private static async Task<string?> Code(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [TimingAssociationPostgresFact]
    public async Task NewFacility_StartsWithBothFeaturesOff()
    {
        using var admin = PlatformAdmin();
        var facility = await CreateFacility(admin, "New track");

        var subscription = await Get(admin, facility.Id);
        Assert.All(subscription.Features, feature => Assert.False(feature.Active || feature.InEffect));
        Assert.Equal(FacilityFeatures.All.Order(), subscription.Features.Select(feature => feature.Feature).Order());
        Assert.Empty(subscription.History);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
    }

    [TimingAssociationPostgresFact]
    public async Task FacilityAdmin_SwitchesLiveTimingOff_AndTheSnapshotCarriesIt()
    {
        using var platform = PlatformAdmin();
        var facility = await CreateFacility(platform, "Velodrome");
        var other = await CreateFacility(platform, "Other velodrome");
        Assert.True(facility.LiveTiming);

        using var admin = FacilityAdmin(facility.Id);
        var saved = await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}", new SaveFacilityRequest("Velodrome", "Europe/Oslo", LiveTiming: false));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.False((await saved.Content.ReadFromJsonAsync<FacilityDTO>())!.LiveTiming);
        Assert.False((await platform.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{facility.Id}"))!.LiveTiming);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync($"/api/facilities/facility/{other.Id}",
            new SaveFacilityRequest("Other velodrome", "Europe/Oslo", LiveTiming: false))).StatusCode);

        // Listed without Website so platform admins' live streams skip it too; Website stays off.
        var entry = Assert.Single((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
        Assert.True(entry.LiveTimingOff);
        Assert.False(entry.Website);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == other.Id);

        // A save that leaves the switch out keeps it; switching it on takes the facility out of the snapshot again.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new { name = "Renamed velodrome", timeZone = "Europe/Oslo" })).StatusCode);
        Assert.True(Assert.Single((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id).LiveTimingOff);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new SaveFacilityRequest("Velodrome", "Europe/Oslo", LiveTiming: true))).StatusCode);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
    }

    [TimingAssociationPostgresFact]
    public async Task FacilityAdmin_SetsOpeningDate_AndTheSnapshotCarriesItsOfficialStart()
    {
        using var platform = PlatformAdmin();
        var facility = await CreateFacility(platform, "New velodrome");
        Assert.Null(facility.OpeningDate);

        using var admin = FacilityAdmin(facility.Id);
        var opening = new DateOnly(2027, 3, 1);
        var saved = await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new SaveFacilityRequest("New velodrome", "Europe/Oslo", OpeningDate: opening));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(opening, (await saved.Content.ReadFromJsonAsync<FacilityDTO>())!.OpeningDate);
        Assert.Equal(opening, (await platform.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{facility.Id}"))!.OpeningDate);

        // Listed without Website: local midnight in Oslo (UTC+1 in March) is 23:00 UTC the day before.
        var entry = Assert.Single((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
        Assert.Equal(new DateTimeOffset(2027, 2, 28, 23, 0, 0, TimeSpan.Zero), entry.OfficialFromUtc);
        Assert.Equal("Europe/Oslo", entry.TimeZone);
        Assert.False(entry.Website);

        // The start follows the time zone; a save without a date clears it.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new SaveFacilityRequest("New velodrome", "America/New_York", OpeningDate: opening))).StatusCode);
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 5, 0, 0, TimeSpan.Zero),
            Assert.Single((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id).OfficialFromUtc);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new SaveFacilityRequest("New velodrome", "Europe/Oslo", OpeningDate: new DateOnly(1999, 12, 31)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/facility/{facility.Id}",
            new { name = "New velodrome", timeZone = "Europe/Oslo" })).StatusCode);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
    }

    [Theory]
    [InlineData("Europe/Oslo", 2027, 1, 1, "2026-12-31T23:00:00Z")]
    [InlineData("UTC", 2027, 1, 1, "2027-01-01T00:00:00Z")]
    // A half-hour zone rounds up to the next whole UTC hour, so the hourly rollups split exactly.
    [InlineData("Asia/Kolkata", 2027, 1, 1, "2026-12-31T19:00:00Z")]
    // Midnight skipped by daylight saving (Santiago, 2026-09-06) moves to the first valid time, 01:00 local.
    [InlineData("America/Santiago", 2026, 9, 6, "2026-09-06T04:00:00Z")]
    public void OfficialStart_IsLocalMidnightOnAWholeUtcHour(string zone, int year, int month, int day, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            VeloTime.Module.Facilities.Interface.FacilityOpening.OfficialFromUtc(new DateOnly(year, month, day), zone));

    [TimingAssociationPostgresFact]
    public async Task FacilityList_WithFeature_ListsOnlyFacilitiesWithItInEffect_Anonymously()
    {
        using var admin = PlatformAdmin();
        var shown = await CreateFacility(admin, "Shown track");
        var hidden = await CreateFacility(admin, "Hidden track");
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, shown.Id, FacilityFeatures.Website, true, 0)).StatusCode);

        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        var website = (await anonymous.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility?feature=website"))!;
        Assert.Contains(website, facility => facility.Id == shown.Id);
        Assert.DoesNotContain(website, facility => facility.Id == hidden.Id);
        Assert.DoesNotContain((await anonymous.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility?feature=displays"))!,
            facility => facility.Id == shown.Id);

        var all = (await anonymous.GetFromJsonAsync<List<FacilityDTO>>("/api/facilities/facility"))!;
        Assert.Contains(all, facility => facility.Id == hidden.Id);

        var unknown = await anonymous.GetAsync("/api/facilities/facility?feature=live");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal("unknown_feature", await Code(unknown));
    }

    [TimingAssociationPostgresFact]
    public async Task PlatformAdmin_SwitchesFeatures_AndInfoScreensNeedWebsite()
    {
        using var admin = PlatformAdmin();
        var facility = await CreateFacility(admin, "Arena");

        var refused = await Set(admin, facility.Id, FacilityFeatures.Displays, true, 0);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("website_required", await Code(refused));

        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, true, 0, note: "Trial")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Displays, true, 0)).StatusCode);
        var now = DateTimeOffset.UtcNow;
        var visibility = await Visibility();
        Assert.True(visibility.IsVisible(facility.Id, FacilityFeatures.Website, now));
        Assert.True(visibility.IsVisible(facility.Id, FacilityFeatures.Displays, now));

        // Website off hides the screens too, but keeps their switch, so Website on again restores both.
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, false, 1)).StatusCode);
        var off = await Get(admin, facility.Id);
        Assert.True(Feature(off, FacilityFeatures.Displays).Active);
        Assert.False(Feature(off, FacilityFeatures.Displays).InEffect);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);

        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, true, 2)).StatusCode);
        Assert.True((await Visibility()).IsVisible(facility.Id, FacilityFeatures.Displays, DateTimeOffset.UtcNow));

        var history = (await Get(admin, facility.Id)).History;
        Assert.Equal(4, history.Count);
        Assert.Equal(history.OrderByDescending(change => change.ChangedAtUtc).Select(change => change.ChangedAtUtc), history.Select(change => change.ChangedAtUtc));
        Assert.Contains(history, change => change.Note == "Trial" && change.Feature == FacilityFeatures.Website && change.Active);
        Assert.All(history, change => Assert.False(string.IsNullOrWhiteSpace(change.ChangedBy)));
    }

    [TimingAssociationPostgresFact]
    public async Task StaleVersion_UnknownFeature_AndPastEndDate_AreRefused()
    {
        using var admin = PlatformAdmin();
        var facility = await CreateFacility(admin, "Velodrome");
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, true, 0)).StatusCode);

        var stale = await Set(admin, facility.Id, FacilityFeatures.Website, false, 0);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("version_conflict", await Code(stale));
        Assert.Equal(HttpStatusCode.BadRequest, (await Set(admin, facility.Id, "screens", true, 0)).StatusCode);
        var past = await Set(admin, facility.Id, FacilityFeatures.Website, true, 1, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        Assert.Equal("valid_until_in_past", await Code(past));
        Assert.Equal(HttpStatusCode.NotFound, (await Set(admin, Guid.NewGuid(), FacilityFeatures.Website, true, 0)).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task EndDate_TravelsWithTheSnapshot()
    {
        using var admin = PlatformAdmin();
        var facility = await CreateFacility(admin, "Trial track");
        var until = DateTimeOffset.UtcNow.AddDays(14);
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, true, 0, until)).StatusCode);

        var visibility = await Visibility();
        var entry = Assert.Single(visibility.Facilities, candidate => candidate.FacilityId == facility.Id);
        Assert.NotNull(entry.WebsiteUntilUtc);
        Assert.True(visibility.IsVisible(facility.Id, FacilityFeatures.Website, DateTimeOffset.UtcNow));
        // A cached copy stops showing the facility once the end date passes, without asking Facilities again.
        Assert.False(visibility.IsVisible(facility.Id, FacilityFeatures.Website, until.AddSeconds(1)));
    }

    [TimingAssociationPostgresFact]
    public async Task FacilityAdmin_ReadsOwnSubscription_ButCannotChangeIt()
    {
        using var admin = PlatformAdmin();
        var own = await CreateFacility(admin, "Own track");
        var other = await CreateFacility(admin, "Other track");

        using var facilityAdmin = FacilityAdmin(own.Id);
        Assert.Equal(HttpStatusCode.OK, (await facilityAdmin.GetAsync($"/api/facilities/facility/{own.Id}/subscription")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityAdmin.GetAsync($"/api/facilities/facility/{other.Id}/subscription")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Set(facilityAdmin, own.Id, FacilityFeatures.Website, true, 0)).StatusCode);

        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/facilities/facility/{own.Id}/subscription")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/facilities/subscriptions")).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task DeletingAFacility_RemovesItsSubscription()
    {
        using var admin = PlatformAdmin();
        var facility = await CreateFacility(admin, "Closing track");
        Assert.Equal(HttpStatusCode.OK, (await Set(admin, facility.Id, FacilityFeatures.Website, true, 0)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/facilities/facility/{facility.Id}")).StatusCode);
        Assert.DoesNotContain((await Visibility()).Facilities, entry => entry.FacilityId == facility.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/facilities/facility/{facility.Id}/subscription")).StatusCode);
    }

    [Fact]
    public void Snapshot_InfoScreensNeedWebsite_AndEndDatesExpireLocally()
    {
        var facility = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = new FacilityVisibilitySnapshot
        {
            Facilities =
            [
                new() { FacilityId = facility, Website = true, WebsiteUntilUtc = now.AddHours(1), Displays = true },
            ],
        };
        Assert.True(snapshot.IsVisible(facility, FacilityFeatures.Displays, now));
        Assert.False(snapshot.IsVisible(facility, FacilityFeatures.Displays, now.AddHours(2)));
        Assert.False(snapshot.IsVisible(facility, FacilityFeatures.Website, now.AddHours(1)));
        Assert.False(snapshot.IsVisible(Guid.NewGuid(), FacilityFeatures.Website, now));
        Assert.False(snapshot.IsVisible(facility, "unknown", now));
        Assert.Equal([facility], snapshot.VisibleFacilities(FacilityFeatures.Website, now));
    }
}
