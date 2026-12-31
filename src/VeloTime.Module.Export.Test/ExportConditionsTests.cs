using Dynastream.Fit;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

/// <summary>The conditions during the session in the file and the description (api/export-contract.md "Conditions").</summary>
public class ExportConditionsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly ExportTextSettings English = new("en", "en-GB", "m", "km/h");
    private static readonly RiderSessionSamplesDTO Samples = new(Enumerable.Range(0, 4).Select(i => new RiderSessionSampleDTO(
        Start.AddSeconds(18 * i), Start.AddSeconds(18 * (i + 1)), TimeSpan.FromSeconds(18), 250, 250 / 18.0, 250)).ToList(), false);
    private static readonly RiderSessionSummaryDTO Session = new(Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddSeconds(72),
        TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(72), 1000, 1000 / 72.0, 250 / 18.0, 1, []);

    private static RiderSessionConditionsDTO Conditions(double? temperature = 294.55, string? source = "FacilitySensor", double? humidity = 0.452,
        double? pressure = 101_325, double? density = 1.1842, bool estimated = false) =>
        new(Session.Id, Session.FacilityId, "Indoor", 1, density, density, density, estimated, null, pressure, temperature, humidity, source, 275, 0.9);

    private static (List<sbyte?> Records, List<sbyte?> Laps, List<sbyte?> Sessions) Temperatures(RiderSessionConditionsDTO? conditions)
    {
        using var stream = new MemoryStream(FitActivityWriter.Write(ExportActivityBuilder.Build(Session, Samples, conditions: conditions)));
        var decode = new Decode();
        var broadcaster = new MesgBroadcaster();
        List<sbyte?> records = [], laps = [], sessions = [];
        broadcaster.RecordMesgEvent += (_, e) => records.Add(((RecordMesg)e.mesg).GetTemperature());
        broadcaster.LapMesgEvent += (_, e) => laps.Add(((LapMesg)e.mesg).GetAvgTemperature());
        broadcaster.SessionMesgEvent += (_, e) => sessions.Add(((SessionMesg)e.mesg).GetAvgTemperature());
        decode.MesgEvent += broadcaster.OnMesg;
        Assert.True(decode.Read(stream));
        Assert.Equal((5, 4, 1), (records.Count, laps.Count, sessions.Count));
        return (records, laps, sessions);
    }

    [Theory]
    [InlineData(294.55, "FacilitySensor", 21)]
    [InlineData(266.4, "MetForecast", -7)]
    [InlineData(273.15, "MetObservation", 0)]
    public void The_file_carries_the_temperature_on_every_record_lap_and_the_session(double kelvin, string source, int celsius)
    {
        var (records, laps, sessions) = Temperatures(Conditions(kelvin, source));

        Assert.All(records.Concat(laps).Concat(sessions), value => Assert.Equal((sbyte)celsius, value));
    }

    [Fact]
    public void The_file_has_no_temperature_when_it_is_unknown_typical_or_out_of_range()
    {
        foreach (var conditions in new[] { null, Conditions(source: "Typical"), Conditions(temperature: null, source: null), Conditions(temperature: 500), Conditions(temperature: double.NaN) })
        {
            var (records, laps, sessions) = Temperatures(conditions);
            Assert.All(records.Concat(laps).Concat(sessions), value => Assert.Null(value));
        }
    }

    [Fact]
    public void The_description_names_the_conditions_before_the_closing_line()
    {
        var text = ExportActivityText.Build(Session, Samples, "Sola", English, conditions: Conditions()).Description;

        Assert.EndsWith("\nConditions: 21.4 °C, humidity 45 %, 1,013 hPa, air density 1.184 kg/m³. Weather data: MET Norway (CC BY 4.0)\n\nTimed by VeloTime", text);
    }

    [Fact]
    public void Only_known_conditions_are_named_and_no_line_without_any()
    {
        var plain = ExportActivityText.Build(Session, Samples, "Sola", English);

        Assert.Contains("\nConditions: 1,013 hPa. Weather data",
            ExportActivityText.Build(Session, Samples, "Sola", English, conditions: Conditions(null, null, 0.5, density: null)).Description);
        Assert.Equal(plain, ExportActivityText.Build(Session, Samples, "Sola", English, conditions: Conditions(null, null, null, null, null)));
    }

    [Fact]
    public void Rebuild_lets_the_conditions_follow_the_session()
    {
        var sent = ExportActivityText.Build(Session, Samples, "Sola", English, conditions: Conditions());

        Assert.Equal(ExportActivityText.Build(Session, Samples, "Sola", English, conditions: Conditions(temperature: 295.15)),
            ExportActivityText.Rebuild(Session, Samples, "Sola", English, sent.Description, Conditions(temperature: 295.15)));
    }
}
