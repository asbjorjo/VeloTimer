using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;
using VeloTime.WebUI.Mud.Services;
using Contracts = VeloTime.Module.Conditions.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task FacilityConditionsAdmin_BffPassesTheRangeWithTheUsersCallAndNeverCaches()
    {
        var facility = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var conditions = PlatformServiceTests.TestProxy.Create<Contracts.IConditionsClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IConditionsClient.GetFacilityConditionsStatusAsync) when (Guid)args[0]! == facility => new FacilityConditionsStatusDTO
            {
                FacilityId = facility, Enabled = true, HasLocation = true, Elevation = 100,
                Sources = [new() { Kind = ConditionsSourceKind.MetForecast, Readings = 12 }],
            },
            nameof(Contracts.IConditionsClient.GetFacilityConditionsAdminHistoryAsync) when (Guid)args[0]! == facility
                && (string)args[1]! == "day" && (DateTimeOffset?)args[2] == from && args[3] is null => new FacilityConditionsHistoryDTO
            {
                FacilityId = facility, Bucket = "day", Points = [new() { Time = from, Hours = 24, AirDensity = 1.2 }],
            },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(configure: services => services
            .AddSingleton(conditions)
            .AddScoped<IFacilityConditionsAdminService, FacilityConditionsAdminService>());
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role=user&grant={Uri.EscapeDataString($"facility.manage|facility|{facility}")}");
        var transport = new FacilityConditionsAdminHttpService(client);

        var status = await transport.GetStatusAsync(facility);
        Assert.Equal(12, Assert.Single(status.Sources).Readings);
        var history = await transport.GetHistoryAsync(facility, "day", from, null);
        Assert.Equal((24, 1.2), (Assert.Single(history.Points).Hours, history.Points[0].AirDensity));

        using var response = await client.GetAsync($"api/admin/facilities/{facility}/conditions");
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task FacilityConditionsAdmin_NeedsAFacilityPermissionBeforeCallingConditions()
    {
        var conditions = PlatformServiceTests.TestProxy.Create<Contracts.IConditionsClient>((_, _) => throw new InvalidOperationException("must not call upstream"));
        await using var app = await CreateAppAsync(configure: services => services
            .AddSingleton(conditions)
            .AddScoped<IFacilityConditionsAdminService, FacilityConditionsAdminService>());
        var path = $"api/admin/facilities/{Guid.NewGuid()}/conditions";
        using var anonymous = CreateClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var rider = CreateClient(app);
        await rider.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(path + "/history")).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)conditions).Calls);
    }

    [Fact]
    public async Task FacilityConditionsAdmin_StartsObservationsAndShowsWhyConditionsRefused()
    {
        var facility = Guid.NewGuid();
        var refused = Guid.NewGuid();
        var from = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var conditions = PlatformServiceTests.TestProxy.Create<Contracts.IConditionsClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IConditionsClient.StartFacilityObservationsAsync) when (Guid)args[0]! == facility
                && ((ObservationBackfillRequest)args[1]!).From == from => null,
            nameof(Contracts.IConditionsClient.StartFacilityObservationsAsync) when (Guid)args[0]! == refused =>
                throw new Contracts.ApiException("Conflict", 409, "{\"detail\":\"Observations need Frost configured.\"}",
                    new Dictionary<string, IEnumerable<string>>(), null),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(configure: services => services
            .AddSingleton(conditions)
            .AddScoped<IFacilityConditionsAdminService, FacilityConditionsAdminService>());
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role=user&grant={Uri.EscapeDataString($"facility.manage|facility|{facility}")}");
        var transport = new FacilityConditionsAdminHttpService(client);

        await transport.StartObservationsAsync(facility, from);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => transport.StartObservationsAsync(refused, from));
        Assert.Equal(HttpStatusCode.Conflict, failure.StatusCode);
        Assert.Equal("Observations need Frost configured.", failure.Message);
        Assert.Equal(2, ((PlatformServiceTests.TestProxy)(object)conditions).Calls.Count);
    }
}
