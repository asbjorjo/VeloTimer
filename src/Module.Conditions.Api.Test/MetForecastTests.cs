using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Conditions.Interface;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Met;

namespace VeloTime.Module.Conditions.Api.Test;

public class MetForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 14, 35, 0, TimeSpan.Zero);

    internal const string Sample = """
        {
          "type": "Feature",
          "properties": {
            "meta": { "updated_at": "2026-12-20T14:12:00Z" },
            "timeseries": [
              { "time": "2026-12-20T13:00:00Z", "data": { "instant": { "details": {
                  "air_pressure_at_sea_level": 1001.0, "air_temperature": 1.5, "relative_humidity": 80.0,
                  "wind_from_direction": 200.0, "wind_speed": 3.0 } } } },
              { "time": "2026-12-20T14:00:00Z", "data": { "instant": { "details": {
                  "air_pressure_at_sea_level": 1002.4, "air_temperature": 2.1, "relative_humidity": 76.5,
                  "wind_from_direction": 225.0, "wind_speed": 4.2 } } } },
              { "time": "2026-12-20T15:00:00Z", "data": { "instant": { "details": {
                  "air_pressure_at_sea_level": 1003.0, "air_temperature": 2.4, "relative_humidity": 75.0 } } } }
            ]
          }
        }
        """;

    [Theory]
    [InlineData(59.91273, 10.74609, null, "compact?lat=59.9127&lon=10.746")]
    [InlineData(58.89999, 5.70001, 12.6, "compact?lat=58.8999&lon=5.7&altitude=13")]
    [InlineData(-33.86789, -151.20999, 3.0, "compact?lat=-33.8678&lon=-151.2099&altitude=3")]
    public void Query_truncates_coordinates_to_four_decimals(double latitude, double longitude, double? elevation, string expected)
    {
        Assert.Equal(expected, MetForecastClient.Query(latitude, longitude, elevation));
    }

    [Fact]
    public void Current_takes_the_hour_at_or_before_now_in_SI_units()
    {
        using var document = JsonDocument.Parse(Sample);
        var hour = MetForecastClient.Current(document, Now);
        Assert.NotNull(hour);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero), hour.Time);
        Assert.Equal(2.1 + AirDensity.ZeroCelsius, hour.Temperature, 6);
        Assert.Equal(0.765, hour.RelativeHumidity, 6);
        Assert.Equal(100240, hour.PressureSeaLevel, 6);
        Assert.Equal(4.2, hour.WindSpeed);
        Assert.Equal(225.0, hour.WindFromDirection);
    }

    [Fact]
    public void Current_takes_the_first_hour_when_the_series_starts_within_the_hour_ahead()
    {
        using var document = JsonDocument.Parse(Sample);
        Assert.Equal(13, MetForecastClient.Current(document, Now.AddHours(-1).AddMinutes(-10))!.Time.Hour);
        Assert.Null(MetForecastClient.Current(document, Now.AddHours(-3)));
    }

    [Fact]
    public void Upcoming_takes_the_current_hour_and_the_hours_ahead()
    {
        using var document = JsonDocument.Parse(Sample);
        var hours = MetForecastClient.Upcoming(document, Now);
        Assert.Equal([14, 15], hours.Select(hour => hour.Time.Hour).ToArray());
        Assert.Equal(1003.0 * 100, hours[1].PressureSeaLevel, 6);
        Assert.Null(hours[1].WindSpeed);
    }

    [Fact]
    public void Upcoming_stops_after_the_hours_ahead_and_skips_six_hourly_steps_off_the_hour()
    {
        var steps = string.Join(",", Enumerable.Range(0, MetForecastClient.HoursAhead + 6).Select(i => $$"""
            { "time": "{{Now.Date.AddHours(14 + i):yyyy-MM-ddTHH:mm:ssZ}}", "data": { "instant": { "details": {
              "air_pressure_at_sea_level": 1000, "air_temperature": 1, "relative_humidity": 50 } } } }
            """));
        using var document = JsonDocument.Parse($$"""{ "properties": { "timeseries": [ {{steps}} ] } }""");
        Assert.Equal(MetForecastClient.HoursAhead + 1, MetForecastClient.Upcoming(document, Now).Count);
    }

    [Fact]
    public async Task Garbled_body_is_a_failed_result()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{ \"properties\": { \"timeseries\": [", Encoding.UTF8, "application/json"),
        });
        var failed = Assert.IsType<MetForecastResult.Failed>(await Client(handler).FetchAsync("compact?lat=1&lon=1", null, Now, default));
        Assert.StartsWith("MET's response could not be read", failed.Error);
    }

    [Fact]
    public async Task Registered_client_sends_the_contact_and_never_retries_on_its_own()
    {
        var calls = 0;
        var services = new ServiceCollection();
        // As the service defaults do for every client in the hosts.
        services.ConfigureHttpClientDefaults(client => client.AddStandardResilienceHandler());
        services.AddSingleton(Options.Create(new MetForecastOptions { Contact = "ops@example.invalid" }));
        services.AddMetForecastClient().ConfigurePrimaryHttpMessageHandler(() => new StubHandler(request =>
        {
            calls++;
            Assert.Equal("VeloTime", request.Headers.UserAgent.First().Product!.Name);
            Assert.Contains("(ops@example.invalid)", request.Headers.UserAgent.ToString());
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        await using var provider = services.BuildServiceProvider();
        var result = await provider.GetRequiredService<MetForecastClient>().FetchAsync("compact?lat=1&lon=1", null, Now, default);
        Assert.IsType<MetForecastResult.Failed>(result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Current_skips_steps_without_the_needed_values()
    {
        using var document = JsonDocument.Parse("""
            { "properties": { "timeseries": [
              { "time": "2026-12-20T14:00:00Z", "data": { "instant": { "details": { "air_temperature": 2.1 } } } } ] } }
            """);
        Assert.Null(MetForecastClient.Current(document, Now));
    }

    [Fact]
    public async Task Fetch_sends_if_modified_since_and_reads_expires()
    {
        var handler = new StubHandler(request =>
        {
            Assert.Equal("https://api.met.no/weatherapi/locationforecast/2.0/compact?lat=59.9&lon=10.7", request.RequestUri!.ToString());
            Assert.Equal(new DateTimeOffset(2026, 12, 20, 14, 12, 0, TimeSpan.Zero), request.Headers.IfModifiedSince);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample, Encoding.UTF8, "application/json") };
            response.Content.Headers.Expires = new DateTimeOffset(2026, 12, 20, 15, 5, 0, TimeSpan.Zero);
            response.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 20, 14, 30, 0, TimeSpan.Zero);
            return response;
        });
        var result = await Client(handler).FetchAsync("compact?lat=59.9&lon=10.7", "Sun, 20 Dec 2026 14:12:00 GMT", Now, default);
        var updated = Assert.IsType<MetForecastResult.Updated>(result);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 15, 5, 0, TimeSpan.Zero), updated.Expires);
        Assert.Equal("Sun, 20 Dec 2026 14:30:00 GMT", updated.LastModified);
        Assert.Equal(14, updated.Hour.Time.Hour);
    }

    [Fact]
    public async Task Fetch_reports_not_modified()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified) { Content = new ByteArrayContent([]) });
        Assert.IsType<MetForecastResult.NotModified>(await Client(handler).FetchAsync("compact?lat=1&lon=1", null, Now, default));
    }

    [Fact]
    public async Task Too_many_requests_waits_as_told_or_an_hour()
    {
        var told = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(20));
            return response;
        });
        Assert.Equal(TimeSpan.FromMinutes(20),
            Assert.IsType<MetForecastResult.Failed>(await Client(told).FetchAsync("compact?lat=1&lon=1", null, Now, default)).RetryAfter);
        var untold = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        Assert.Equal(TimeSpan.FromHours(1),
            Assert.IsType<MetForecastResult.Failed>(await Client(untold).FetchAsync("compact?lat=1&lon=1", null, Now, default)).RetryAfter);
    }

    [Fact]
    public async Task Network_failure_is_a_failed_result()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("refused"));
        var failed = Assert.IsType<MetForecastResult.Failed>(await Client(handler).FetchAsync("compact?lat=1&lon=1", null, Now, default));
        Assert.Null(failed.RetryAfter);
    }

    private static MetForecastClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = MetForecastClient.BaseAddress });

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
