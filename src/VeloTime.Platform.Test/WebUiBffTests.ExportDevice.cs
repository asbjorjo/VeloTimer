using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using ExportWire = VeloTime.Module.Export.Client;
using StatisticsWire = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

/// <summary>The merged export through the BFF (api/export-contract.md "Device data", docs/garmin-connect-plan.md phase 2):
/// downloads and manual sends include the session's device data; downloads still work without it when it can't be read,
/// sends fail retryably before queueing.</summary>
public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task ExportDevice_DownloadsIncludeTheDeviceData()
    {
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[ExportSession] = FakeDeviceRecordingService.Sample(ExportStart, ExportStart.AddSeconds(160));
        await using var app = await CreateAppAsync(configure: services =>
        {
            services.AddSingleton(ExportSessions());
            services.AddSingleton<IDeviceRecordingService>(devices);
        });
        using var client = CreateClient(app);
        await client.GetAsync("signin");

        using var tcx = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "tcx"));
        Assert.Equal(HttpStatusCode.OK, tcx.StatusCode);
        var text = await tcx.Content.ReadAsStringAsync();
        Assert.Contains("<HeartRateBpm>", text);
        Assert.Contains("Watts>", text);
        Assert.Contains("<Cadence>", text);
        using var fit = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit"));
        Assert.Equal(HttpStatusCode.OK, fit.StatusCode);
        var device = devices.Sessions[ExportSession];
        Assert.Equal(FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples(), null, device)),
            await fit.Content.ReadAsByteArrayAsync());
        Assert.All(devices.Calls, call => Assert.Equal(((Guid?)null, ExportSession), call)); // the own session
    }

    [Fact]
    public async Task ExportDevice_DownloadsWorkWithoutTheDeviceDataWhenItCannotBeRead()
    {
        var devices = new FakeDeviceRecordingService { ReadFailure = new HttpRequestException("Statistics is down", null, HttpStatusCode.ServiceUnavailable) };
        await using var app = await CreateAppAsync(configure: services =>
        {
            services.AddSingleton(ExportSessions());
            services.AddSingleton<IDeviceRecordingService>(devices);
        });
        using var client = CreateClient(app);
        await client.GetAsync("signin");

        using var tcx = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "tcx"));
        Assert.Equal(HttpStatusCode.OK, tcx.StatusCode);
        Assert.Equal(TcxActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples())), await tcx.Content.ReadAsByteArrayAsync());
        using var fit = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit"));
        Assert.Equal(HttpStatusCode.OK, fit.StatusCode);
        Assert.NotEmpty(devices.Calls);
    }

    [Fact]
    public async Task ExportDevice_CoachDownloadsReadTheRidersDeviceData()
    {
        Guid? riderRead = null;
        var statistics = PlatformServiceTests.TestProxy.Create<StatisticsWire.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(StatisticsWire.IStatisticsClient.GetRiderRidingSessionAsync) => new StatisticsWire.RiderSessionDetailDTO { Session = WireSession(), Bests = [] },
            nameof(StatisticsWire.IStatisticsClient.ListRiderRidingSessionSamplesAsync) => new StatisticsWire.RiderSessionSamplesDTO
            {
                Samples = Enumerable.Range(0, 60).Select(i => new StatisticsWire.RiderSessionSampleDTO
                {
                    TimeStart = CoachStart.AddSeconds(20 * i), TimeEnd = CoachStart.AddSeconds(20 * (i + 1)), Duration = "00:00:20", DistanceMetres = 250, Speed = 12.5
                }).ToList(),
                Truncated = false
            },
            nameof(StatisticsWire.IStatisticsClient.GetRiderSessionDeviceDataAsync) => CoachDeviceData(riderRead = (Guid)args[0]!),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateCoachAppAsync(statistics: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");

        using var tcx = await client.GetAsync(RiderSessionRoutes.ActivityUrl(CoachSession, "tcx", CoachRider));
        Assert.Equal(HttpStatusCode.OK, tcx.StatusCode);
        Assert.Contains("<HeartRateBpm>", await tcx.Content.ReadAsStringAsync());
        Assert.Equal(CoachRider, riderRead);
    }

    [Fact]
    public async Task ExportDevice_SendIncludesTheDeviceDataInTheFileAndTheHash()
    {
        var queued = new List<QueueSessionExportRequest>();
        var export = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.QueueOwnSessionExportAsync) => Queued(Add(queued, (QueueSessionExportRequest)args[1]!)),
            _ => throw new NotSupportedException(method.Name)
        });
        var devices = new FakeDeviceRecordingService();
        var device = devices.Sessions[ExportSession] = FakeDeviceRecordingService.Sample(ExportStart, ExportStart.AddSeconds(160));
        var service = new ExportService(export, ExportSessions(), devices: devices);

        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null));
        // No recordings: the file and its hash are the session's alone, so they still agree.
        devices.Sessions[ExportSession] = new SessionDeviceDataDTO([], [], []);
        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null, Again: true));

        Assert.Equal(2, queued.Count);
        Assert.Equal(FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples(), null, device)), queued[0].File);
        Assert.Equal(ExportContentHash.Of(ExportSummary(), ExportSamples(), device), queued[0].ContentHash);
        Assert.NotEqual(ExportContentHash.Of(ExportSummary(), ExportSamples()), queued[0].ContentHash);
        Assert.Equal(FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), ExportSamples())), queued[1].File);
        Assert.Equal(ExportContentHash.Of(ExportSummary(), ExportSamples()), queued[1].ContentHash);
        Assert.Equal([(null, ExportSession), (null, ExportSession)], devices.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(null)]
    public async Task ExportDevice_SendFailsRetryablyWithoutQueueingWhenTheDeviceDataCannotBeRead(HttpStatusCode? status)
    {
        var queued = new List<QueueSessionExportRequest>();
        var export = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.QueueOwnSessionExportAsync) => Queued(Add(queued, (QueueSessionExportRequest)args[1]!)),
            _ => throw new NotSupportedException(method.Name)
        });
        var devices = new FakeDeviceRecordingService { ReadFailure = new HttpRequestException("Statistics is down", null, status) };
        var service = new ExportService(export, ExportSessions(), devices: devices);

        var failure = await Assert.ThrowsAsync<ExportFailure>(() =>
            service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null)));

        Assert.Equal("device_data_unavailable", failure.Code);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        Assert.Empty(queued);
        Assert.Equal([(null, ExportSession)], devices.Calls);
    }

    [Fact]
    public async Task ExportDevice_SendAnswersTheDeviceDataFailureCodeThroughTheBff()
    {
        var queued = new List<QueueSessionExportRequest>();
        var export = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.QueueOwnSessionExportAsync) => Queued(Add(queued, (QueueSessionExportRequest)args[1]!)),
            _ => throw new NotSupportedException(method.Name)
        });
        var devices = new FakeDeviceRecordingService { ReadFailure = new HttpRequestException("Statistics is down", null, HttpStatusCode.ServiceUnavailable) };
        await using var app = await CreateAppAsync(export: new ExportService(export, ExportSessions(), devices: devices));
        using var client = CreateClient(app);
        await client.GetAsync("signin");

        var failure = await Assert.ThrowsAsync<ExportFailure>(() => new ExportHttpService(client)
            .SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null)));

        Assert.Equal("device_data_unavailable", failure.Code);
        Assert.Equal(HttpStatusCode.BadGateway, failure.StatusCode);
        Assert.Empty(queued);
    }

    private static T Add<T>(List<T> list, T item)
    {
        list.Add(item);
        return item;
    }

    private static RiderSessionSamplesDTO ExportSamples() => new(Enumerable.Range(1, 8)
        .Select(i => new RiderSessionSampleDTO(ExportStart.AddSeconds(20 * (i - 1)), ExportStart.AddSeconds(20 * i), TimeSpan.FromSeconds(20), 250, 12.5))
        .ToList(), Truncated: false);

    /// <summary>The signed-in rider's own <see cref="ExportSession"/>.</summary>
    private static IRiderSessionService ExportSessions() => PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, args) => method.Name switch
    {
        nameof(IRiderSessionService.GetAsync) when (Guid)args[1]! == ExportSession => new RiderSessionDetailDTO(ExportSummary(), []),
        nameof(IRiderSessionService.GetSamplesAsync) when (Guid)args[1]! == ExportSession => ExportSamples(),
        _ => throw new NotSupportedException(method.Name)
    });

    private static StatisticsWire.SessionDeviceDataDTO CoachDeviceData(Guid? _) => new()
    {
        Recordings = [new StatisticsWire.DeviceRecordingDTO
        {
            Id = Guid.NewGuid(), Source = DeviceRecordingSources.Upload, DeviceName = "Garmin Edge 1050", TimeStart = CoachStart,
            TimeEnd = CoachStart.AddMinutes(30), UploadedAt = CoachStart.AddHours(1), SpeedAvailable = false
        }],
        Samples = Enumerable.Range(0, 600).Select(i => new StatisticsWire.DeviceSampleDTO
        {
            Time = CoachStart.AddSeconds(i + 0.37), HeartRate = 140 + i % 20, Power = 280, Cadence = 96
        }).ToList(),
        Sets = []
    };
}
