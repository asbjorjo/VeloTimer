using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Conditions;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using ExportWire = VeloTime.Module.Export.Client;

namespace VeloTime.Platform.Test;

/// <summary>The session's temperature in FIT files through the BFF (api/export-contract.md "Conditions").</summary>
public sealed partial class WebUiBffTests
{
    private static RiderSessionConditionsDTO SensorConditions() => new(ExportSession, Guid.NewGuid(), "Indoor", 1, 1.184, 1.184, 1.184, false, null,
        101_325, 294.55, 0.45, "FacilitySensor", null, null);

    [Fact]
    public async Task ExportConditions_FitDownloadsAndSendsCarryTheTemperatureAndWorkWithoutIt()
    {
        var conditions = new FakeRiderConditionsService();
        conditions.Sessions[ExportSession] = SensorConditions();
        var with = FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples(), conditions: SensorConditions()));
        var without = FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples()));
        Assert.NotEqual(with, without);
        await using var app = await CreateAppAsync(configure: services =>
        {
            services.AddSingleton(ExportSessions());
            services.AddSingleton<IRiderConditionsService>(conditions);
        });
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var queued = new List<QueueSessionExportRequest>();
        var export = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.QueueOwnSessionExportAsync) => Queued(Add(queued, (QueueSessionExportRequest)args[1]!)),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new ExportService(export, ExportSessions(), conditions: conditions);

        Assert.Equal(with, await client.GetByteArrayAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit")));
        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null));
        conditions.ReadFailure = new HttpRequestException("Statistics is down", null, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(without, await client.GetByteArrayAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit")));
        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null, Again: true));

        Assert.Equal([with, without], queued.Select(request => request.File));
        Assert.Equal(queued[0].ContentHash, queued[1].ContentHash);
    }
}
