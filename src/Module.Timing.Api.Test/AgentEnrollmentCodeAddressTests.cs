using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>A Timing API that puts its address into enrollment codes (docs/agent-remote-configuration-plan.md, section 1).</summary>
public sealed class EnrollmentAddressTimingApiFactory : TimingApiFactory
{
    public const string PublicApi = "https://api.veloti.me/";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agents:EnrollmentApiUrl"] = PublicApi
        }));
    }
}

public sealed class AgentEnrollmentCodeAddressTests(EnrollmentAddressTimingApiFactory factory)
    : IClassFixture<EnrollmentAddressTimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task CodesCarryThePublicAddressAndEnrollWithOrWithoutIt()
    {
        using var admin = factory.CreateClient();
        using var agent = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "address-agent");

        var code = await IssueCodeAsync(admin, installation.Id);
        Assert.StartsWith("VT1.", code.Code);
        Assert.Equal(EnrollmentAddressTimingApiFactory.PublicApi, code.ApiUrl);
        var (root, secret) = AgentEnrollmentCode.Parse(code.Code);
        Assert.Equal(EnrollmentAddressTimingApiFactory.PublicApi, root!.AbsoluteUri);
        Assert.Matches("^[A-Z2-7]{5}(-[A-Z2-7]{5}){3}$", secret);

        // The library sends only the secret; agents that do not split the code may send it whole.
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(agent, secret)).StatusCode);
        var whole = await IssueCodeAsync(admin, installation.Id);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(agent, whole.Code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await EnrollAsync(agent, whole.Code)).StatusCode);
    }

    [Fact]
    public async Task ReactivatedCodesCarryThePublicAddress()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "reactivated-agent");

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/revoke", null)).StatusCode);
        var reactivated = await (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/reactivate", null))
            .Content.ReadFromJsonAsync<EnrollmentCodeDTO>();
        Assert.Equal(EnrollmentAddressTimingApiFactory.PublicApi, reactivated!.ApiUrl);
        Assert.Equal(EnrollmentAddressTimingApiFactory.PublicApi, AgentEnrollmentCode.Parse(reactivated.Code).ApiRoot!.AbsoluteUri);
    }

    private static Task<HttpResponseMessage> EnrollAsync(HttpClient agent, string code) =>
        agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code });

    private static async Task<InstallationDTO> CreateInstallationAsync(HttpClient admin, string agentId)
    {
        var created = await admin.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(null, agentId, "MyLaps_X2", "Enrollment address test"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
    }

    private static async Task<EnrollmentCodeDTO> IssueCodeAsync(HttpClient admin, Guid installationId)
    {
        var response = await admin.PostAsync($"/api/timing/admin/installations/{installationId}/enrollment-code", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EnrollmentCodeDTO>())!;
    }
}
