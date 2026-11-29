using System.Net;
using System.Net.Http.Json;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Profiles.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task HomeFacility_BffAndUiTransport_RoundTripAndSendNoStore()
    {
        var facility = Guid.NewGuid();
        Guid? stored = null;
        var profiles = PlatformServiceTests.TestProxy.Create<Contracts.IProfilesClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IProfilesClient.GetHomeFacilityPreferenceAsync) => new Contracts.HomeFacilityPreferenceDTO { FacilityId = stored },
            nameof(Contracts.IProfilesClient.UpdateHomeFacilityPreferenceAsync) =>
                new Contracts.HomeFacilityPreferenceDTO { FacilityId = stored = Assert.IsType<Contracts.UpdateHomeFacilityPreferenceRequest>(args[0]).FacilityId },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(profiles: profiles); using var client = CreateClient(app); await client.GetAsync("signin?role=user");
        var transport = new HomeFacilityHttpService(client);

        Assert.Null(await transport.GetAsync());
        Assert.Equal(facility, await transport.SaveAsync(facility));
        Assert.Equal(facility, await transport.GetAsync());
        Assert.Null(await transport.SaveAsync(null));
        Assert.Null(stored);
        using var response = await client.GetAsync(HomeFacilityHttpService.Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task HomeFacility_RejectsEmptyIdUnauthenticatedAndMissingCsrfWithoutCallingProfiles()
    {
        var profiles = PlatformServiceTests.TestProxy.Create<Contracts.IProfilesClient>((_, _) => throw new InvalidOperationException("must not call upstream"));
        await using var app = await CreateAppAsync(profiles: profiles);
        using var anonymous = CreateClient(app, antiforgery: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(HomeFacilityHttpService.Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(HomeFacilityHttpService.Route, new { facilityId = Guid.NewGuid() })).StatusCode);
        await anonymous.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PutAsJsonAsync(HomeFacilityHttpService.Route, new { facilityId = Guid.NewGuid() })).StatusCode);

        using var client = CreateClient(app); await client.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(HomeFacilityHttpService.Route, new { facilityId = Guid.Empty })).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)profiles).Calls);
    }
}
