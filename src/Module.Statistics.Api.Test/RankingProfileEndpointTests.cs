using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>The rider's own ranking details (docs/ranking-groups-plan.md): only the rider reads or writes them.</summary>
public sealed class RankingProfileEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Path = "/api/statistics/me/ranking-profile";

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Save_CreatesAMissingProfileAndOnlyTheRiderReadsIt()
    {
        var rider = Guid.NewGuid();
        using var client = Client(rider);
        Assert.Equal(new RankingProfileDTO(null, null), await client.GetFromJsonAsync<RankingProfileDTO>(Path));

        using var saved = await client.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1980, 5, 17), RankingGroups.Female));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var read = await client.GetAsync(Path);
        Assert.Equal("no-store", read.Headers.CacheControl?.ToString());
        Assert.Equal(new RankingProfileDTO(new DateOnly(1980, 5, 17), RankingGroups.Female), await read.Content.ReadFromJsonAsync<RankingProfileDTO>());

        // A new profile gets what the processor gives a new owner: public, placeholder name.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var profile = await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
                .Set<StatsProfile>().AsNoTracking().SingleAsync(profile => profile.UserId == rider);
            Assert.True(profile.IsPublic);
            Assert.Equal((new DateOnly(1980, 5, 17), RankingGroups.Female), (profile.BirthDate!.Value, profile.Gender));
        }

        using var other = Client(Guid.NewGuid());
        Assert.Equal(new RankingProfileDTO(null, null), await other.GetFromJsonAsync<RankingProfileDTO>(Path));

        // Null clears a value; the name and visibility stay.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new RankingProfileDTO(null, RankingGroups.Female))).StatusCode);
        Assert.Equal(new RankingProfileDTO(null, RankingGroups.Female), await client.GetFromJsonAsync<RankingProfileDTO>(Path));
    }

    [Fact]
    public async Task Save_KeepsAnExistingProfilesNameAndVisibility()
    {
        var rider = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = rider, ProfileName = "Kept", IsPublic = false });
            await storage.SaveChangesAsync();
        }
        using var client = Client(rider);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1990, 12, 31), RankingGroups.Male))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var profile = await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
                .Set<StatsProfile>().AsNoTracking().SingleAsync(profile => profile.UserId == rider);
            Assert.Equal(("Kept", false, new DateOnly(1990, 12, 31), RankingGroups.Male), (profile.ProfileName, profile.IsPublic, profile.BirthDate!.Value, profile.Gender));
        }
    }

    [Fact]
    public async Task ShowBirthday_IsOnByDefaultAndTheRiderCanTurnItOff()
    {
        var rider = Guid.NewGuid();
        using var client = Client(rider);
        Assert.True((await client.GetFromJsonAsync<RankingProfileDTO>(Path))!.ShowBirthday);
        // An older client that does not send the switch keeps the default.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new { birthDate = "1990-06-16", gender = (string?)null })).StatusCode);
        Assert.Equal(new RankingProfileDTO(new DateOnly(1990, 6, 16), null, true), await client.GetFromJsonAsync<RankingProfileDTO>(Path));

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1990, 6, 16), null, false))).StatusCode);
        Assert.Equal(new RankingProfileDTO(new DateOnly(1990, 6, 16), null, false), await client.GetFromJsonAsync<RankingProfileDTO>(Path));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False((await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
            .Set<StatsProfile>().AsNoTracking().SingleAsync(profile => profile.UserId == rider)).ShowBirthday);
    }

    [Fact]
    public async Task PostgreSql_RejectsAnUnknownGenderInTheDatabase()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        if (!storage.Database.IsNpgsql()) return;
        storage.Add(new StatsProfile { UserId = Guid.NewGuid(), ProfileName = "Unchecked", Gender = "Other" });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => storage.SaveChangesAsync());
        Assert.Contains("ck_stats_profile_gender", exception.InnerException?.Message);
    }

    [Theory]
    [InlineData("1899-12-31", null)]
    [InlineData("3000-01-01", null)]
    [InlineData(null, "Other")]
    [InlineData(null, "female")]
    [InlineData(null, "")]
    public async Task Save_RejectsInvalidValues(string? birthDate, string? gender)
    {
        using var client = Client(Guid.NewGuid());
        using var response = await client.PutAsJsonAsync(Path,
            new RankingProfileDTO(birthDate is null ? null : DateOnly.Parse(birthDate, System.Globalization.CultureInfo.InvariantCulture), gender));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RequiresARiderSubject()
    {
        // The test handler signs in a non-UUID subject without the header, like a service account.
        using var service = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1980, 1, 1), null))).StatusCode);
    }

    [Fact]
    public async Task Visibility_DefaultsToPublicAndOnlyTheRiderChangesIt()
    {
        const string visibility = "/api/statistics/me/profile-visibility";
        var rider = Guid.NewGuid();
        using var client = Client(rider);
        using (var read = await client.GetAsync(visibility))
        {
            Assert.Equal("no-store", read.Headers.CacheControl?.ToString());
            Assert.Equal(new ProfileVisibilityDTO(true), await read.Content.ReadFromJsonAsync<ProfileVisibilityDTO>());
        }

        // Going private before the first lap creates the profile private.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(visibility, new ProfileVisibilityDTO(false))).StatusCode);
        Assert.Equal(new ProfileVisibilityDTO(false), await client.GetFromJsonAsync<ProfileVisibilityDTO>(visibility));
        using var other = Client(Guid.NewGuid());
        Assert.Equal(new ProfileVisibilityDTO(true), await other.GetFromJsonAsync<ProfileVisibilityDTO>(visibility));

        // Ranking details keep the visibility; turning public again keeps the ranking details.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1985, 1, 2), RankingGroups.Male))).StatusCode);
        Assert.Equal(new ProfileVisibilityDTO(false), await client.GetFromJsonAsync<ProfileVisibilityDTO>(visibility));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(visibility, new ProfileVisibilityDTO(true))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var profile = await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
            .Set<StatsProfile>().AsNoTracking().SingleAsync(profile => profile.UserId == rider);
        Assert.Equal((true, new DateOnly(1985, 1, 2), RankingGroups.Male), (profile.IsPublic, profile.BirthDate!.Value, profile.Gender));
    }

    [Fact]
    public async Task Name_StartsAsThePlaceholderAndOnlyTheRiderChangesIt()
    {
        const string name = "/api/statistics/me/profile-name";
        var rider = Guid.NewGuid();
        using var client = Client(rider);
        using (var read = await client.GetAsync(name))
        {
            Assert.Equal("no-store", read.Headers.CacheControl?.ToString());
            Assert.Equal(new ProfileNameDTO(ProfileNames.Placeholder(rider), IsDefault: true), await read.Content.ReadFromJsonAsync<ProfileNameDTO>());
        }

        // Naming before the first lap creates the profile public with that name; whitespace is tidied.
        using (var saved = await client.PutAsJsonAsync(name, new ProfileNameDTO("  Ada \t Lovelace ")))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(new ProfileNameDTO("Ada Lovelace"), await saved.Content.ReadFromJsonAsync<ProfileNameDTO>());
        }
        Assert.Equal(new ProfileNameDTO("Ada Lovelace"), await client.GetFromJsonAsync<ProfileNameDTO>(name));
        using var other = Client(Guid.NewGuid());
        Assert.True((await other.GetFromJsonAsync<ProfileNameDTO>(name))!.IsDefault);

        // Renaming keeps the visibility and ranking details.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/statistics/me/profile-visibility", new ProfileVisibilityDTO(false))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Path, new RankingProfileDTO(new DateOnly(1985, 1, 2), RankingGroups.Female))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(name, new ProfileNameDTO("Ada"))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var profile = await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>()
            .Set<StatsProfile>().AsNoTracking().SingleAsync(profile => profile.UserId == rider);
        Assert.Equal(("Ada", false, RankingGroups.Female), (profile.ProfileName, profile.IsPublic, profile.Gender));
    }

    [Fact]
    public async Task Name_RenamesAnExistingProfileAndShowsInPublicNames()
    {
        var rider = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = rider, ProfileName = ProfileNames.Placeholder(rider) });
            await storage.SaveChangesAsync();
        }
        using var client = Client(rider);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/statistics/me/profile-name", new ProfileNameDTO("Grace Hopper"))).StatusCode);
        using var names = await client.PostAsJsonAsync("/api/statistics/profiles/public-names", new ResolvePublicProfileNamesRequest([rider]));
        Assert.Equal(HttpStatusCode.OK, names.StatusCode);
        Assert.Equal([new PublicProfileNameDTO(rider, "Grace Hopper")], await names.Content.ReadFromJsonAsync<List<PublicProfileNameDTO>>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A")]
    [InlineData("12345678901234567890123456789012345678901")]
    [InlineData("Bad\u0007name")]
    [InlineData("Zero\u200Bwidth")]
    [InlineData("Rider 6f9619ff-8b86-d011-b42d-00cf4fc964ff")]
    public async Task Name_RejectsInvalidValues(string value)
    {
        var rider = Guid.NewGuid();
        using var client = Client(rider);
        using var response = await client.PutAsJsonAsync("/api/statistics/me/profile-name", new ProfileNameDTO(value));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await client.GetFromJsonAsync<ProfileNameDTO>("/api/statistics/me/profile-name"))!.IsDefault);
    }

    [Fact]
    public async Task Name_RequiresARiderSubject()
    {
        using var service = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync("/api/statistics/me/profile-name")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.PutAsJsonAsync("/api/statistics/me/profile-name", new ProfileNameDTO("Service"))).StatusCode);
    }

    private HttpClient Client(Guid subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject.ToString());
        return client;
    }
}
