using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;
using Wire = VeloTime.Module.Export.Client;

namespace VeloTime.Platform.Test;

/// <summary>Session export through the BFF (docs/session-export-plan.md phase 2).</summary>
public sealed partial class WebUiBffTests
{
    private static readonly Guid ExportSession = Guid.Parse("e0e0e0e0-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset ExportStart = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Export_BffRoundTripKeepsProblemCodesAndNoStore()
    {
        SendSessionRequest? sent = null;
        var job = new ExportJobDTO(Guid.NewGuid(), ExportSession, ExportProviders.Strava, ExportJobStatus.Queued, null, null, ExportStart, ExportStart);
        var export = PlatformServiceTests.TestProxy.Create<IExportService>((method, args) => method.Name switch
        {
            nameof(IExportService.GetConnectionsAsync) => (IReadOnlyList<ExportConnectionDTO>)
                [new(ExportProviders.Strava, ExportConnectionStatus.Connected, ExportStart, "42")],
            nameof(IExportService.StartConnectAsync) => $"https://www.strava.com/oauth/authorize?return={args[1]}",
            nameof(IExportService.SendSessionAsync) => (sent = (SendSessionRequest)args[1]!).Name == "again"
                ? throw new ExportFailure(HttpStatusCode.Conflict, "already_exported", "This session is already on Strava.")
                : job,
            nameof(IExportService.GetSessionExportsAsync) => (IReadOnlyList<ExportJobDTO>)[job],
            nameof(IExportService.DisconnectAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(export: export);
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var browser = new ExportHttpService(client);

        var connection = Assert.Single(await browser.GetConnectionsAsync());
        Assert.Equal(ExportConnectionStatus.Connected, connection.Status);
        Assert.Equal("https://www.strava.com/oauth/authorize?return=/me/account?tab=security",
            await browser.StartConnectAsync(ExportProviders.Strava, ExportRoutes.AccountPage));
        Assert.Equal(job.Id, (await browser.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session at Arena", "Timed by VeloTime"))).Id);
        Assert.Equal("Timed by VeloTime", sent!.Description);
        Assert.False(sent.Again);
        await browser.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session at Arena", null, Again: true));
        Assert.True(sent.Again);
        Assert.Equal(job.Id, Assert.Single(await browser.GetSessionExportsAsync(ExportSession)).Id);
        await browser.DisconnectAsync(ExportProviders.Strava);

        var failure = await Assert.ThrowsAsync<ExportFailure>(() => browser.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "again", null)));
        Assert.Equal(HttpStatusCode.Conflict, failure.StatusCode);
        Assert.Equal("already_exported", failure.Code);

        using var response = await client.GetAsync(ExportRoutes.Connections);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var blank = await client.PostAsJsonAsync(ExportRoutes.SessionExports(ExportSession), new SendSessionRequest(ExportProviders.Strava, " ", null));
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
    }

    [Theory]
    [InlineData("/sessions/abc", "connected", "/sessions/abc?export=connected")]
    [InlineData("/me/account?tab=security", "declined", "/me/account?tab=security&export=declined")]
    [InlineData("//evil.example/", "connected", "/me/account?tab=security&export=connected")]
    [InlineData("/\\evil.example/", "connected", "/me/account?tab=security&export=connected")]
    [InlineData("https://evil.example/", "connected", "/me/account?tab=security&export=connected")]
    [InlineData(null, "service_failed", "/me/account?tab=security&export=service_failed")]
    public void Export_CallbackReturnsOnlyToLocalPaths(string? returnPath, string result, string expected) =>
        Assert.Equal(expected, ExportEndpoints.WithResult(returnPath, result));

    [Fact]
    public async Task Export_ServiceBuildsTheFitFromTheOwnSessionAndQueuesIt()
    {
        QueueSessionExportRequest? queued = null;
        var client = PlatformServiceTests.TestProxy.Create<Wire.IExportClient>((method, args) => method.Name switch
        {
            nameof(Wire.IExportClient.QueueOwnSessionExportAsync) => Queued(queued = (QueueSessionExportRequest)args[1]!),
            _ => throw new NotSupportedException(method.Name)
        });
        Guid? riderRead = Guid.NewGuid();
        var sessions = PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, args) =>
        {
            riderRead = (Guid?)args[0];
            return method.Name switch
            {
                nameof(IRiderSessionService.GetAsync) => new RiderSessionDetailDTO(ExportSummary(), []),
                nameof(IRiderSessionService.GetSamplesAsync) => new RiderSessionSamplesDTO(Enumerable.Range(1, 8)
                    .Select(i => new RiderSessionSampleDTO(ExportStart.AddSeconds(20 * (i - 1)), ExportStart.AddSeconds(20 * i), TimeSpan.FromSeconds(20), 250, 12.5))
                    .ToList(), Truncated: false),
                _ => throw new NotSupportedException(method.Name)
            };
        });

        var job = await new ExportService(client, sessions).SendSessionAsync(ExportSession,
            new(ExportProviders.Strava, new string('x', 300), "  Timed by VeloTime  "));

        Assert.Null(riderRead); // always the signed-in rider's own session
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        Assert.NotNull(queued);
        Assert.Equal("fit", queued.Format);
        Assert.Equal(".FIT", System.Text.Encoding.ASCII.GetString(queued.File, 8, 4));
        Assert.Equal(ExportLimits.MaximumNameLength, queued.Name.Length);
        Assert.Equal("Timed by VeloTime", queued.Description);
        Assert.Matches("^v2[0-9a-f]{62}$", queued.ContentHash);
    }

    [Fact]
    public async Task Export_ServiceTurnsApiProblemsIntoCodedFailures()
    {
        var client = PlatformServiceTests.TestProxy.Create<Wire.IExportClient>((method, _) => method.Name switch
        {
            nameof(Wire.IExportClient.ListOwnExportConnectionsAsync) => throw new Wire.ApiException("conflict", 409,
                """{"status":409,"detail":"Connect Strava first.","code":"not_connected"}""", new Dictionary<string, IEnumerable<string>>(), null),
            nameof(Wire.IExportClient.DeleteOwnExportConnectionAsync) => throw new Wire.ApiException("no content", 204, "",
                new Dictionary<string, IEnumerable<string>>(), null),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new ExportService(client, PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, _) => throw new NotSupportedException(method.Name)));

        var failure = await Assert.ThrowsAsync<ExportFailure>(() => service.GetConnectionsAsync());
        Assert.Equal("not_connected", failure.Code);
        Assert.Equal("Connect Strava first.", failure.Message);
        await service.DisconnectAsync(ExportProviders.Strava); // 204 is success
    }

    private static ExportJobDTO Queued(QueueSessionExportRequest request) =>
        new(Guid.NewGuid(), ExportSession, request.Provider, ExportJobStatus.Queued, null, null, ExportStart, ExportStart);

    private static RiderSessionSummaryDTO ExportSummary() =>
        new(ExportSession, Guid.NewGuid(), ExportStart, ExportStart.AddSeconds(160), TimeSpan.FromSeconds(160), TimeSpan.FromSeconds(160), 2000, 12.5, 12.5, 0, []);
}
