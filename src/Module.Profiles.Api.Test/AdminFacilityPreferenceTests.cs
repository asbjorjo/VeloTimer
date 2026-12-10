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

public sealed class AdminFacilityPreferenceValidationTests
{
    [Theory]
    [InlineData("")]
    [InlineData("""{"facilityId":"00000000-0000-0000-0000-000000000000"}""")]
    public async Task Put_RejectsMissingBodyAndEmptyFacility(string body)
    {
        using var factory = new ProfilesApiFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var response = await client.PutAsync(ProfilePreferenceRoutes.AdminFacility,
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(ProfilePreferenceErrorCodes.InvalidFacility, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetAndPut_RequireIdentity()
    {
        using var factory = new ProfilesApiFactory { Principal = ProfilesApiFactory.Identity(null, null) };
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var get = await client.GetAsync(ProfilePreferenceRoutes.AdminFacility);
        Assert.False(get.IsSuccessStatusCode);
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAdminFacilityPreferenceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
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

        Assert.Null((await client.GetFromJsonAsync<AdminFacilityPreferenceDTO>(ProfilePreferenceRoutes.AdminFacility))!.FacilityId);

        using (var saved = await client.PutAsJsonAsync(ProfilePreferenceRoutes.AdminFacility, new UpdateAdminFacilityPreferenceRequest(facility)))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(facility, (await saved.Content.ReadFromJsonAsync<AdminFacilityPreferenceDTO>())!.FacilityId);
        }
        var replacement = Guid.NewGuid();
        using (var replaced = await client.PutAsJsonAsync(ProfilePreferenceRoutes.AdminFacility, new UpdateAdminFacilityPreferenceRequest(replacement)))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(replacement, (await client.GetFromJsonAsync<AdminFacilityPreferenceDTO>(ProfilePreferenceRoutes.AdminFacility))!.FacilityId);

        await using (var verify = database.CreateContext())
        {
            var row = Assert.Single(await verify.AdminFacilityPreferences.Where(p => p.Subject == subject).ToListAsync());
            Assert.Equal("https://issuer.example/A", row.Issuer);
            Assert.Equal(replacement, row.FacilityId);
        }

        root.Principal = ProfilesApiFactory.Identity("https://issuer.example/B", subject);
        Assert.Null((await client.GetFromJsonAsync<AdminFacilityPreferenceDTO>(ProfilePreferenceRoutes.AdminFacility))!.FacilityId);

        root.Principal = ProfilesApiFactory.Identity("https://issuer.example/A", subject);
        using (var cleared = await client.PutAsJsonAsync(ProfilePreferenceRoutes.AdminFacility, new UpdateAdminFacilityPreferenceRequest(null)))
        {
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
            Assert.Null((await cleared.Content.ReadFromJsonAsync<AdminFacilityPreferenceDTO>())!.FacilityId);
        }
        await using (var verify = database.CreateContext())
            Assert.False(await verify.AdminFacilityPreferences.AnyAsync(p => p.Subject == subject));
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
