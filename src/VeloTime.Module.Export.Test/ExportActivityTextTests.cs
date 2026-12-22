using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

public class ExportActivityTextTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 17, 0, 0, TimeSpan.Zero);
    private static readonly ExportTextSettings English = new("en", "en-GB", "m", "km/h");

    /// <summary>Eight 250 m laps at 18 s (50 km/h), then one at 15 s (60 km/h).</summary>
    private static (RiderSessionSummaryDTO Session, RiderSessionSamplesDTO Samples) Session(string sport = "TrackCycling")
    {
        var samples = new List<RiderSessionSampleDTO>();
        var at = 0.0;
        foreach (var seconds in Enumerable.Repeat(18.0, 8).Append(15.0))
        {
            samples.Add(new(Start.AddSeconds(at), Start.AddSeconds(at + seconds), TimeSpan.FromSeconds(seconds), 250, 250 / seconds, 250));
            at += seconds;
        }
        var summary = new RiderSessionSummaryDTO(Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddSeconds(at), TimeSpan.FromSeconds(at),
            TimeSpan.FromSeconds(at), 2250, 2250 / at, 250 / 15.0, 4, [], sport);
        return (summary, new RiderSessionSamplesDTO(samples, false));
    }

    [Fact]
    public void Build_writes_the_session_page_title_and_description_in_english()
    {
        var (session, samples) = Session();

        var text = ExportActivityText.Build(session, samples, " Sola Arena ", English);

        Assert.Equal("Track session at Sola Arena", text.Name);
        Assert.Equal(
            """
            Distance: 2,250 m
            Moving time: 0:02:39
            Average speed: 50.943 km/h
            Top speed: 60.000 km/h
            Fastest flying 500 m: 0:33.000 (54.545 km/h)
            Fastest flying 1,000 m: 1:09.000 (52.174 km/h)

            Timed by VeloTime
            """.ReplaceLineEndings("\n"), text.Description);
    }

    [Fact]
    public void Build_uses_the_riders_language_number_format_and_units()
    {
        var (session, samples) = Session("ShortTrackSkating");

        var text = ExportActivityText.Build(session, samples, null, new("nb-NO", "nb-NO", "ft", "mph"));

        Assert.Equal("Skøyteøkt", text.Name);
        Assert.StartsWith("Distanse: 7 382 ft\nTid i bevegelse: 0:02:39\nSnittfart: 31,655 mph", text.Description);
        Assert.Contains("Raskeste flygende 1 640 ft: 0:33.000 (33,893 mph)", text.Description);
        Assert.EndsWith("Tidtatt av VeloTime", text.Description);
    }

    [Fact]
    public void Build_leaves_out_flying_distances_the_session_never_covered()
    {
        var (session, samples) = Session();
        var short_ = new RiderSessionSamplesDTO(samples.Samples.Take(3).ToList(), false);

        var text = ExportActivityText.Build(session, short_, "Sola", English);

        Assert.Contains("Fastest flying 500 m", text.Description);
        Assert.DoesNotContain("Fastest flying 1,000 m", text.Description);
    }

    private static SessionDeviceDataDTO Device(RiderSessionSummaryDTO session, string? name, int? heartRate, int? power, int? cadence) =>
        new([new DeviceRecordingDTO(Guid.NewGuid(), DeviceRecordingSources.Upload, name, session.TimeStart, session.TimeEnd, Start, false)],
            [new DeviceSampleDTO(Start.AddSeconds(1), null, null, heartRate, power, cadence)], []);

    [Fact]
    public void Rebuild_keeps_the_device_line_as_sent_and_lets_the_timing_follow()
    {
        var (session, samples) = Session();
        var sent = ExportActivityText.Build(session, samples, "Sola", English, Device(session, "Garmin Fenix 8", 150, 300, null));
        var faster = session with { MaxSpeed = 20 };

        var rebuilt = ExportActivityText.Rebuild(faster, samples, "Sola", English, sent.Description);

        Assert.Equal(ExportActivityText.Build(faster, samples, "Sola", English, Device(session, "Garmin Fenix 8", 150, 300, null)), rebuilt);
        Assert.Contains("Top speed: 72.000 km/h", rebuilt.Description);
        Assert.EndsWith("\nHeart rate and power: Garmin Fenix 8\n\nTimed by VeloTime", rebuilt.Description);
    }

    [Fact]
    public void Rebuild_without_a_device_line_sent_adds_none()
    {
        var (session, samples) = Session();
        var sent = ExportActivityText.Build(session, samples, "Sola", English);

        Assert.Equal(sent, ExportActivityText.Rebuild(session, samples, "Sola", English, sent.Description));
        Assert.Equal(sent, ExportActivityText.Rebuild(session, samples, "Sola", English, null));
        Assert.Equal(sent, ExportActivityText.Rebuild(session, samples, "Sola", English, "By hand"));
    }

    [Theory]
    [InlineData("Garmin Fenix 8", 150, 300, 90, "Heart rate, power and cadence: Garmin Fenix 8", "Puls, effekt og tråkkfrekvens: Garmin Fenix 8")]
    [InlineData(null, null, 300, null, "Power: unnamed device", "Effekt: ukjent enhet")]
    [InlineData("Wahoo ELEMNT", 140, null, 85, "Heart rate and cadence: Wahoo ELEMNT", "Puls og tråkkfrekvens: Wahoo ELEMNT")]
    public void Rebuild_writes_the_sent_device_line_in_the_riders_current_language(string? name, int? heartRate, int? power, int? cadence,
        string english, string norwegian)
    {
        var (session, samples) = Session();
        var device = Device(session, name, heartRate, power, cadence);
        var norwegianText = new ExportTextSettings("nb-NO", "nb-NO", "m", "km/h");
        var sentInEnglish = ExportActivityText.Build(session, samples, "Sola", English, device).Description;
        var sentInNorwegian = ExportActivityText.Build(session, samples, "Sola", norwegianText, device).Description;
        Assert.Contains("\n" + english + "\n", sentInEnglish);
        Assert.Contains("\n" + norwegian + "\n", sentInNorwegian);

        Assert.Contains("\n" + norwegian + "\n", ExportActivityText.Rebuild(session, samples, "Sola", norwegianText, sentInEnglish).Description);
        Assert.Contains("\n" + english + "\n", ExportActivityText.Rebuild(session, samples, "Sola", English, sentInNorwegian).Description);
    }

    [Theory]
    [InlineData(9_999, false, "9,999 m")]
    [InlineData(12_345, false, "12.3 km")]
    [InlineData(150_400, false, "150 km")]
    [InlineData(1_609.344, true, "5,280 ft")]
    [InlineData(32_186.88, true, "20.0 mi")]
    public void Distance_switches_to_kilometres_or_miles_above_ten(double metres, bool feet, string expected) =>
        Assert.Equal(expected, ExportActivityText.Distance(metres, feet, System.Globalization.CultureInfo.GetCultureInfo("en-GB")));
}
