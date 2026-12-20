using System.Text.Json;
using VeloTime.Module.Conditions.Frost;
using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Module.Conditions.Api.Test;

public class FrostTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 14, 35, 0, TimeSpan.Zero);

    public const string StationsSample = """
        {"data":[
          {"@type":"SensorSystem","id":"SN44560","name":"SOLA","masl":7,"distance":6.25,"validFrom":"1935-01-01T00:00:00.000Z"},
          {"@type":"SensorSystem","id":"SN44640","name":"CLOSED NEARBY","masl":20,"distance":2.1,"validTo":"2001-01-01T00:00:00.000Z"},
          {"@type":"SensorSystem","id":"SN44080","name":"FAR AWAY","masl":160,"distance":61.0}
        ]}
        """;

    /// <summary>Sola has all three hourly series; the far station has no hourly humidity; a closed series does not count.</summary>
    public const string AvailableSample = """
        {"data":[
          {"sourceId":"SN44560:0","elementId":"air_temperature","timeResolution":"PT1H","timeSeriesId":0,"validFrom":"1935-01-01T00:00:00.000Z"},
          {"sourceId":"SN44560:0","elementId":"relative_humidity","timeResolution":"PT1H","timeSeriesId":0,"validFrom":"1935-01-01T00:00:00.000Z"},
          {"sourceId":"SN44560:0","elementId":"air_pressure_at_sea_level","timeResolution":"PT1H","timeSeriesId":0,"validFrom":"1935-01-01T00:00:00.000Z"},
          {"sourceId":"SN44080:0","elementId":"air_temperature","timeResolution":"PT1H","timeSeriesId":0},
          {"sourceId":"SN44080:0","elementId":"air_pressure_at_sea_level","timeResolution":"PT1H","timeSeriesId":0},
          {"sourceId":"SN44080:0","elementId":"relative_humidity","timeResolution":"PT1H","timeSeriesId":0,"validTo":"2010-01-01T00:00:00.000Z"},
          {"sourceId":"SN44080:1","elementId":"relative_humidity","timeResolution":"PT1H","timeSeriesId":0}
        ]}
        """;

    /// <summary>Two complete hours, one without pressure, a bad-quality value, a parallel sensor and a second series.</summary>
    public const string ObservationsSample = """
        {"data":[
          {"sourceId":"SN44560:0","referenceTime":"2026-11-01T10:00:00.000Z","observations":[
            {"elementId":"air_temperature","value":-3,"unit":"degC","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0,"timeSeriesId":1},
            {"elementId":"air_temperature","value":6.5,"unit":"degC","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"relative_humidity","value":81,"unit":"percent","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"air_pressure_at_sea_level","value":1003.4,"unit":"hPa","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"wind_speed","value":7.2,"unit":"m/s","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"wind_from_direction","value":210,"unit":"degrees","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0}]},
          {"sourceId":"SN44560:1","referenceTime":"2026-11-01T10:00:00.000Z","observations":[
            {"elementId":"air_temperature","value":99,"unit":"degC","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0}]},
          {"sourceId":"SN44560:0","referenceTime":"2026-11-01T11:00:00.000Z","observations":[
            {"elementId":"air_temperature","value":40,"unit":"degC","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":7},
            {"elementId":"air_temperature","value":7,"unit":"degC","timeOffset":"PT0H","timeResolution":"PT10M","qualityCode":0},
            {"elementId":"relative_humidity","value":80,"unit":"percent","timeOffset":"PT0H","timeResolution":"PT1H"},
            {"elementId":"air_pressure_at_sea_level","value":1003.9,"unit":"hPa","timeOffset":"PT0H","timeResolution":"PT1H"}]},
          {"sourceId":"SN44560:0","referenceTime":"2026-11-01T12:00:00.000Z","observations":[
            {"elementId":"air_temperature","value":7.5,"unit":"degC","timeOffset":"PT6H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"relative_humidity","value":78,"unit":"percent","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":0},
            {"elementId":"air_pressure_at_sea_level","value":1004.2,"unit":"hPa","timeOffset":"PT0H","timeResolution":"PT1H","qualityCode":2}]}
        ]}
        """;

    [Fact]
    public void Stations_are_nearest_first_in_metres_without_closed_ones()
    {
        using var document = JsonDocument.Parse(StationsSample);
        var stations = FrostClient.Stations(document, Now);
        Assert.Equal(["SN44560", "SN44080"], stations.Select(station => station.Id).ToArray());
        Assert.Equal(6250, stations[0].Distance, 6);
        Assert.Equal(7, stations[0].Elevation);
        Assert.Equal("SOLA", stations[0].Name);
    }

    [Fact]
    public void Hours_need_temperature_humidity_and_pressure_and_are_converted_to_SI()
    {
        using var document = JsonDocument.Parse(ObservationsSample);
        var hours = FrostClient.Hours(document);
        // 11:00 lost its temperature: one failed quality control, the other is a 10-minute series. The time offset on
        // 12:00 is not added (below a day, referenceTime is the observation time), and series 1 at 10:00 is ignored.
        Assert.Equal([10, 12], hours.Select(hour => hour.Time.Hour).ToArray());
        var first = hours[0];
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), first.Time);
        Assert.Equal(6.5 + AirDensity.ZeroCelsius, first.Temperature, 6);
        Assert.Equal(0.81, first.RelativeHumidity, 6);
        Assert.Equal(100340, first.PressureSeaLevel, 6);
        Assert.Equal(7.2, first.WindSpeed);
        Assert.Equal(210, first.WindFromDirection);
        Assert.Null(hours[1].WindSpeed);
    }

    [Fact]
    public void Only_stations_with_every_hourly_series_in_service_count()
    {
        using var document = JsonDocument.Parse(AvailableSample);
        Assert.Equal(["SN44560"], FrostClient.Complete(document, Now).ToArray());
        Assert.Equal("observations/availableTimeSeries/v0.jsonld?sources=SN44560%2CSN44080"
            + "&elements=air_temperature%2Crelative_humidity%2Cair_pressure_at_sea_level&timeresolutions=PT1H",
            FrostClient.AvailableQuery(["SN44560", "SN44080"]));
    }

    [Fact]
    public void Queries_ask_for_hourly_series_in_UTC_with_four_decimal_coordinates()
    {
        Assert.Equal("sources/v0.jsonld?types=SensorSystem&elements=air_pressure_at_sea_level"
            + "&geometry=nearest%28POINT%285.7%2058.8999%29%29&nearestmaxcount=5",
            FrostClient.StationsQuery(58.89999, 5.70001));
        var query = FrostClient.ObservationsQuery("SN44560", new DateTimeOffset(2026, 11, 1, 1, 0, 0, TimeSpan.FromHours(1)),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains("sources=SN44560", query);
        Assert.Contains("referencetime=2026-11-01T00%3A00%3A00Z%2F2026-12-01T00%3A00%3A00Z", query);
        Assert.Contains("timeresolutions=PT1H", query);
    }
}
