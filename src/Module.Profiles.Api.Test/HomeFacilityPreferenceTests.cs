using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Profiles.Interface;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Profiles.Storage;

namespace VeloTime.Module.Profiles.Api.Test;

public sealed class HomeFacilityPreferenceValidationTests
{
    [Theory]
    [InlineData("")]
    [InlineData("""{"facilityId":"00000000-0000-0000-0000-000000000000"}""")]
    public async Task Put_RejectsMissingBodyAndEmptyFacility(string body)
    {
        using var factory = new ProfilesApiFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var response = await client.PutAsync(ProfilePreferenceRoutes.HomeFacility,
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(ProfilePreferenceErrorCodes.InvalidFacility, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetAndPut_RequireIdentity()
    {
        using var factory = new ProfilesApiFactory { Principal = ProfilesApiFactory.Identity(null, null) };
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var get = await client.GetAsync(ProfilePreferenceRoutes.HomeFacility);
        Assert.False(get.IsSuccessStatusCode);
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class PostgresHomeFacilityPreferenceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task SetReadAndClear_AreScopedToTheCaller()
    {
        var subject = Guid.NewGuid().ToString();
        var facility = Guid.NewGuid();
        var root = new ProfilesApiFactory
        {
            UseRealPreferences = true,
            Principal = ProfilesApiFactory.Identity("https://issuer.example/A", subject)
        };
        using var _ = root;
        using var factory = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(ConfigureStorage));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        Assert.Null((await client.GetFromJsonAsync<HomeFacilityPreferenceDTO>(ProfilePreferenceRoutes.HomeFacility))!.FacilityId);

        using (var saved = await client.PutAsJsonAsync(ProfilePreferenceRoutes.HomeFacility, new UpdateHomeFacilityPreferenceRequest(facility)))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(facility, (await saved.Content.ReadFromJsonAsync<HomeFacilityPreferenceDTO>())!.FacilityId);
        }
        var replacement = Guid.NewGuid();
        using (var replaced = await client.PutAsJsonAsync(ProfilePreferenceRoutes.HomeFacility, new UpdateHomeFacilityPreferenceRequest(replacement)))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(replacement, (await client.GetFromJsonAsync<HomeFacilityPreferenceDTO>(ProfilePreferenceRoutes.HomeFacility))!.FacilityId);

        await using (var verify = database.CreateContext())
        {
            var row = Assert.Single(await verify.HomeFacilityPreferences.Where(p => p.Subject == subject).ToListAsync());
            Assert.Equal("https://issuer.example/A", row.Issuer);
            Assert.Equal(replacement, row.FacilityId);
        }

        root.Principal = ProfilesApiFactory.Identity("https://issuer.example/B", subject);
        Assert.Null((await client.GetFromJsonAsync<HomeFacilityPreferenceDTO>(ProfilePreferenceRoutes.HomeFacility))!.FacilityId);

        root.Principal = ProfilesApiFactory.Identity("https://issuer.example/A", subject);
        using (var cleared = await client.PutAsJsonAsync(ProfilePreferenceRoutes.HomeFacility, new UpdateHomeFacilityPreferenceRequest(null)))
        {
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
            Assert.Null((await cleared.Content.ReadFromJsonAsync<HomeFacilityPreferenceDTO>())!.FacilityId);
        }
        await using (var verify = database.CreateContext())
            Assert.False(await verify.HomeFacilityPreferences.AnyAsync(p => p.Subject == subject));
    }

    private void ConfigureStorage(IServiceCollection services)
    {
        var types = new[]
        {
            typeof(ProfilesDbContext), typeof(DbContextOptions<ProfilesDbContext>),
            typeof(IDbContextOptionsConfiguration<ProfilesDbContext>)
        };
        foreach (var registration in services.Where(s => types.Contains(s.ServiceType)).ToArray())
            services.Remove(registration);
        services.AddDbContext<ProfilesDbContext>(options => options
            .UseNpgsql(database.ConnectionString, pg => pg.MigrationsHistoryTable("__ef_migrations_history", "ef"))
            .UseSnakeCaseNamingConvention());
    }
}
