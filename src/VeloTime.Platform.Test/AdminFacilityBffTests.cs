using System.Net;
using System.Net.Http.Json;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Profiles.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task AdminFacility_BffAndUiTransport_RoundTripAndSendNoStore()
    {
        var facility = Guid.NewGuid();
        Guid? stored = null;
        var profiles = PlatformServiceTests.TestProxy.Create<Contracts.IProfilesClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IProfilesClient.GetAdminFacilityPreferenceAsync) => new Contracts.AdminFacilityPreferenceDTO { FacilityId = stored },
            nameof(Contracts.IProfilesClient.UpdateAdminFacilityPreferenceAsync) =>
                new Contracts.AdminFacilityPreferenceDTO { FacilityId = stored = Assert.IsType<Contracts.UpdateAdminFacilityPreferenceRequest>(args[0]).FacilityId },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(profiles: profiles); using var client = CreateClient(app); await client.GetAsync("signin?role=user");
        var transport = new AdminFacilityHttpService(client);

        Assert.Null(await transport.GetAsync());
        Assert.Equal(facility, await transport.SaveAsync(facility));
        Assert.Equal(facility, await transport.GetAsync());
        Assert.Null(await transport.SaveAsync(null));
        Assert.Null(stored);
        using var response = await client.GetAsync(AdminFacilityHttpService.Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task AdminFacility_RejectsEmptyIdUnauthenticatedAndMissingCsrfWithoutCallingProfiles()
    {
        var profiles = PlatformServiceTests.TestProxy.Create<Contracts.IProfilesClient>((_, _) => throw new InvalidOperationException("must not call upstream"));
        await using var app = await CreateAppAsync(profiles: profiles);
        using var anonymous = CreateClient(app, antiforgery: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(AdminFacilityHttpService.Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(AdminFacilityHttpService.Route, new { facilityId = Guid.NewGuid() })).StatusCode);
        await anonymous.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PutAsJsonAsync(AdminFacilityHttpService.Route, new { facilityId = Guid.NewGuid() })).StatusCode);

        using var client = CreateClient(app); await client.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(AdminFacilityHttpService.Route, new { facilityId = Guid.Empty })).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)profiles).Calls);
    }
}
