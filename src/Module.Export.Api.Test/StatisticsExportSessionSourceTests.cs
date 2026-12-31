using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Client;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Api.Test;

/// <summary>Auto-export reads the session's device data with the session (api/export-contract.md "Device data").</summary>
public sealed class StatisticsExportSessionSourceTests
{
    private static readonly Guid RiderId = Guid.Parse("0b6f5d1e-6a52-4d2c-9a39-2a9b5d1e0c11");
    private static readonly Guid SessionId = Guid.Parse("5e0c1b2a-3d4e-4f50-8a61-7b8c9d0e1f20");
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string Root = $"/api/statistics/export/riders/{RiderId}/riding-sessions/{SessionId}";

    private static Contracts.RiderSessionDetailDTO Detail() => new(new Contracts.RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), Start,
        Start.AddSeconds(36), TimeSpan.FromSeconds(36), TimeSpan.FromSeconds(36), 500, 500 / 36.0, 250 / 17.0, 1, [], "TrackCycling",
        Start.AddHours(1)), []);

    private static Contracts.RiderSessionSamplesDTO Samples() => new(
    [
        new(Start, Start.AddSeconds(19), TimeSpan.FromSeconds(19), 250, 250 / 19.0, 250),
        new(Start.AddSeconds(19), Start.AddSeconds(36), TimeSpan.FromSeconds(17), 250, 250 / 17.0, 250),
    ], false);

    private static readonly Contracts.SessionDeviceDataDTO Device = new(
        [new Contracts.DeviceRecordingDTO(Guid.Parse("de000000-0000-4000-8000-000000000003"), "upload", "Garmin Fenix 8", Start.AddMinutes(-1),
            Start.AddMinutes(1), Start.AddHours(2), true)],
        [new Contracts.DeviceSampleDTO(Start.AddSeconds(10.25), 131.5, 13.2, 151, 320, 96, 297.15), new Contracts.DeviceSampleDTO(Start.AddSeconds(11.25), null, null, 152, null, null)],
        [new Contracts.DeviceSetDTO(Start, Start.AddSeconds(36), 0.012)]);

    private static readonly Contracts.RiderSessionConditionsDTO Conditions = new(SessionId, Guid.NewGuid(), "Indoor", 1, 1.184, 1.183, 1.185,
        false, 1.19, 101_325, 294.55, 0.45, "FacilitySensor", 275.15, 0.8);

    /// <summary>Statistics answering the session reads, and the device data read with <paramref name="device"/>
    /// and the conditions read with <paramref name="conditions"/> (none by default).</summary>
    private static StatisticsExportSessionSource Source(Func<HttpResponseMessage> device, bool sessionGone = false,
        Func<HttpResponseMessage>? conditions = null)
    {
        var statistics = new HttpClient(new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            _ when sessionGone => new HttpResponseMessage(HttpStatusCode.NotFound),
            var path when path == Root => Ok(Detail()),
            var path when path == Root + "/samples" => Ok(Samples()),
            var path when path == Root + "/device-data" => device(),
            var path when path == Root + "/conditions" => conditions?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        })) { BaseAddress = new Uri("http://statistics") };
        // Facilities is down: the title leaves the facility out and the file its positions.
        var facilities = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))) { BaseAddress = new Uri("http://facilities") };
        return new StatisticsExportSessionSource(new StatisticsClient(statistics), new FacilitiesClient(facilities),
            NullLogger<StatisticsExportSessionSource>.Instance);
    }

    private static HttpResponseMessage Ok<T>(T value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json") };

    [Fact]
    public async Task The_device_data_comes_with_the_session()
    {
        var data = await Source(() => Ok(Device)).GetAsync(RiderId, SessionId, false, CancellationToken.None);

        Assert.NotNull(data);
        Assert.Equal(2, data.Samples.Samples.Count);
        var device = data.Device!;
        Assert.Equal(Device.Recordings, device.Recordings);
        Assert.Equal(Device.Samples, device.Samples);
        Assert.Equal(Device.Sets, device.Sets);
    }

    [Fact]
    public async Task No_device_data_for_the_session_reads_as_none()
    {
        var data = await Source(() => new HttpResponseMessage(HttpStatusCode.NotFound)).GetAsync(RiderId, SessionId, false, CancellationToken.None);

        Assert.NotNull(data);
        Assert.Null(data.Device);
        Assert.Null(await Source(() => Ok(Device), sessionGone: true).GetAsync(RiderId, SessionId, false, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Other_device_data_failures_throw_so_the_worker_retries(HttpStatusCode status)
    {
        var source = Source(() => new HttpResponseMessage(status));

        await Assert.ThrowsAsync<VeloTime.Module.Statistics.Client.ApiException>(() => source.GetAsync(RiderId, SessionId, false, CancellationToken.None));
    }

    [Fact]
    public async Task The_conditions_come_with_the_session_when_there_are_any()
    {
        var none = () => new HttpResponseMessage(HttpStatusCode.NotFound);

        Assert.Equal(Conditions, (await Source(none, conditions: () => Ok(Conditions)).GetAsync(RiderId, SessionId, false, CancellationToken.None))!.Conditions);
        Assert.Null((await Source(none).GetAsync(RiderId, SessionId, false, CancellationToken.None))!.Conditions);
        await Assert.ThrowsAsync<VeloTime.Module.Statistics.Client.ApiException>(() =>
            Source(none, conditions: () => new HttpResponseMessage(HttpStatusCode.InternalServerError)).GetAsync(RiderId, SessionId, false, CancellationToken.None));
    }

    [Fact]
    public async Task The_last_attempt_goes_without_conditions_that_cannot_be_read()
    {
        var data = await Source(() => Ok(Device), conditions: () => new HttpResponseMessage(HttpStatusCode.InternalServerError))
            .GetAsync(RiderId, SessionId, true, CancellationToken.None);

        Assert.True(data!.ConditionsUnread);
        Assert.Null(data.Conditions);
        await Assert.ThrowsAsync<VeloTime.Module.Statistics.Client.ApiException>(() =>
            Source(() => new HttpResponseMessage(HttpStatusCode.InternalServerError)).GetAsync(RiderId, SessionId, true, CancellationToken.None));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request));
    }
}
