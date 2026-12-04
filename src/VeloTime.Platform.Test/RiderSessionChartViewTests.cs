using System.Globalization;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public sealed class RiderSessionChartViewTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    private static EffectiveDisplaySettings Oslo(string speedUnit) => EffectiveDisplaySettings.Create(
        new("m", speedUnit, "timeZone", "Europe/Oslo", null), "Europe/Oslo", "en-GB", CultureInfo.GetCultureInfo("en"));

    [Fact]
    public void Speed_UsesLocalSampleEndAndDisplayUnitAndLeavesOutPauses()
    {
        var samples = new[]
        {
            Sample(20, 10, 12.5),
            Sample(0, 10, 10),
            Sample(40, 120, 1), // a pause
            Sample(170, 15, 15)
        };

        var series = RiderSessionChartView.Speed(samples, Oslo("km/h"), "Speed");

        Assert.Equal("Speed", series.Name);
        Assert.Equal([X(new(2026, 11, 28, 18, 0, 0)), X(new(2026, 11, 28, 18, 0, 20)), X(new(2026, 11, 28, 18, 2, 50))],
            series.Data.Points.Select(point => point.X));
        Assert.Equal([36, 45, 54], series.Data.Points.Select(point => Math.Round(point.Y, 6)));
        Assert.Equal(12.5, RiderSessionChartView.Speed(samples, Oslo("m/s"), "Speed").Data.Points[1].Y, 6);
    }

    [Fact]
    public void ItemTimes_ChartsValidAttemptsOfTheItemInSeconds()
    {
        var item = Guid.NewGuid();
        var entries = new[]
        {
            Entry(item, 60, 17.5, true),
            Entry(item, 30, 18.25, true),
            Entry(item, 45, 9, false),
            Entry(Guid.NewGuid(), 50, 40, true)
        };

        var series = RiderSessionChartView.ItemTimes(entries, item, Oslo("km/h"), "Lap");

        Assert.Equal("Lap", series.Name);
        Assert.Equal([18.25, 17.5], series.Data.Points.Select(point => point.Y));
        Assert.Equal(X(new(2026, 11, 28, 18, 0, 30)), series.Data.Points[0].X);
    }

    [Fact]
    public void InvalidSamples_TheShortestResultOverASampleDecides()
    {
        var lap = Guid.NewGuid();
        var kilo = Guid.NewGuid();
        var samples = new[]
        {
            Sample(20, 20, 12.5), // valid lap inside an invalid kilometre
            Sample(23, 3, 80), // double read: too fast lap inside a valid kilometre
            Sample(43, 20, 12.5), // too slow lap, nothing valid covers it
            Sample(60, 17, 14), // no result covers it
        };
        var entries = new[]
        {
            Entry(lap, 20, 20, true),
            Entry(lap, 23, 3, false),
            Entry(lap, 43, 20, false),
            Entry(kilo, 23, 23, true),
            Entry(kilo, 43, 43, false)
        };

        var invalid = RiderSessionChartView.InvalidSamples(samples, entries);

        Assert.Equal([samples[1], samples[2]], invalid.OrderBy(s => s.TimeStart));
    }

    [Fact]
    public void InvalidSamples_AValidResultOfTheSameLengthKeepsTheSample()
    {
        var samples = new[] { Sample(20, 20, 12.5) };
        var entries = new[] { Entry(Guid.NewGuid(), 20, 20, false), Entry(Guid.NewGuid(), 20, 20, true) };

        Assert.Empty(RiderSessionChartView.InvalidSamples(samples, entries));
    }

    [Fact]
    public void SpeedBySet_LeavesOutInvalidSamples()
    {
        var samples = new[] { Sample(20, 20, 12.5), Sample(23, 3, 80), Sample(43, 20, 12.5) };
        var invalid = RiderSessionChartView.InvalidSamples(samples, [Entry(Guid.NewGuid(), 23, 3, false)]);

        var series = Assert.Single(RiderSessionChartView.SpeedBySet(RiderSessionSets.Split(samples), Oslo("m/s"), "Speed",
            number => $"Set {number}", invalid));

        Assert.Equal([12.5, 12.5], series.Data.Points.Select(point => Math.Round(point.Y, 6)));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(40, 7)]
    [InlineData(90, 15)]
    public void Options_SpaceAboutSixLabelsOnWholeMinutes(int sessionMinutes, int spacingMinutes)
    {
        var options = RiderSessionChartView.Options(TimeSpan.FromMinutes(sessionMinutes), markers: true);
        Assert.Equal(TimeSpan.FromMinutes(spacingMinutes), options.TimeLabelSpacing);
        Assert.True(options.ShowDataMarkers);
    }

    private static object? X(DateTime local) =>
        new MudBlazor.ChartSeries<double> { Data = new List<MudBlazor.Charts.TimeValue<double>> { new(local, 0) } }.Data.Points[0].X;

    private static RiderSessionSampleDTO Sample(int endSecond, int seconds, double metresPerSecond) => new(
        Start.AddSeconds(endSecond - seconds), Start.AddSeconds(endSecond), TimeSpan.FromSeconds(seconds),
        metresPerSecond * seconds, metresPerSecond);

    private static RiderSessionEntryDTO Entry(Guid item, int endSecond, double seconds, bool valid) => new(
        Guid.NewGuid(), item, Start.AddSeconds(endSecond - seconds), Start.AddSeconds(endSecond), TimeSpan.FromSeconds(seconds),
        250 / seconds, 250, valid, valid ? null : StatisticsEntryInvalidReason.BelowMinimumDuration);
}
