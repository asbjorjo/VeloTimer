using System.Globalization;
using System.Net;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public sealed class DeviceDataChartViewTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 17, 0, 0, TimeSpan.Zero);

    private static EffectiveDisplaySettings Oslo(string speedUnit) => EffectiveDisplaySettings.Create(
        new("m", speedUnit, "timeZone", "Europe/Oslo", null), "Europe/Oslo", "en-GB", CultureInfo.GetCultureInfo("en"));

    [Fact]
    public void Speed_IsInTheDisplayUnitPerSetAndLeavesOutPauses()
    {
        var samples = new[] { Sample(0.4, 10), Sample(1.4, 12), Sample(2.4, null), Sample(100.4, 15), Sample(101.4, 15) };
        var sets = new DeviceSetDTO[] { new(Start, Start.AddSeconds(2), 0.01), new(Start.AddSeconds(100), Start.AddSeconds(102), null) };

        var series = DeviceDataChartView.Speed(samples, sets, Oslo("km/h"), "Speed", number => $"Set {number}");

        Assert.Equal(["Set 1", "Set 2"], series.Select(s => s.Name));
        Assert.Equal([36, 43.2], series[0].Data.Points.Select(p => Math.Round(p.Y, 6)));
        Assert.Equal([54, 54], series[1].Data.Points.Select(p => Math.Round(p.Y, 6)));
        // One set: one series named for the chart.
        var single = Assert.Single(DeviceDataChartView.Speed(samples, sets[..1], Oslo("m/s"), "Speed", number => $"Set {number}"));
        Assert.Equal("Speed", single.Name);
        Assert.Equal([10, 12, 15, 15], single.Data.Points.Select(p => p.Y));
        Assert.True(DeviceDataChartView.HasDeviceSpeed(samples));
        Assert.False(DeviceDataChartView.HasDeviceSpeed([Sample(0.4, null)]));
    }

    [Fact]
    public void Metrics_SkipMissingValuesAndAverageLongSessions()
    {
        var samples = Enumerable.Range(0, 3 * DeviceDataChartView.MaxPoints)
            .Select(i => new DeviceSampleDTO(Start.AddSeconds(i + 0.4), null, null, i % 3 == 0 ? null : 150, 200 + i % 3, null)).ToList();

        var heartRate = DeviceDataChartView.HeartRate(samples, Oslo("km/h"), "Heart rate");
        var power = DeviceDataChartView.Power(samples, Oslo("km/h"), "Power");

        Assert.Equal(3, DeviceDataChartView.Stride(samples.Count));
        Assert.Equal(DeviceDataChartView.MaxPoints, power.Data.Count);
        Assert.All(power.Data.Points, point => Assert.Equal(201, point.Y)); // 200, 201 and 202 averaged
        Assert.All(heartRate.Data.Points, point => Assert.Equal(150, point.Y));
        Assert.Empty(DeviceDataChartView.Cadence(samples, Oslo("km/h"), "Cadence").Data.Points);
    }

    [Theory]
    [InlineData(0.013, "en", "+1.3 %")]
    [InlineData(0.013, "nb-NO", "+1,3 %")]
    [InlineData(-0.0049, "en", "−0.5 %")]
    [InlineData(0.0004, "en", "0.0 %")]
    public void ExtraDistance_IsSignedWithOneDecimal(double ratio, string culture, string expected) =>
        Assert.Equal(expected, DeviceDataChartView.ExtraDistance(ratio, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void ExtraDistanceFor_MatchesTheSetByStartOrOverlap()
    {
        var set = new RiderSessionSetDTO(1, Start, Start.AddMinutes(10), 4000, 15, null, 16, []);
        Assert.Equal(0.02, DeviceDataChartView.ExtraDistanceFor(set, [new(Start.AddMinutes(-30), Start.AddMinutes(-20), 0.5), new(Start, Start.AddMinutes(10), 0.02)]));
        Assert.Equal(0.03, DeviceDataChartView.ExtraDistanceFor(set, [new(Start.AddSeconds(1), Start.AddMinutes(10), 0.03)]));
        Assert.Null(DeviceDataChartView.ExtraDistanceFor(set, [new(Start, Start.AddMinutes(10), null)]));
        Assert.Null(DeviceDataChartView.ExtraDistanceFor(set, []));
    }

    [Fact]
    public void DevelopmentFor_IsTheGearOfTheSetRidden()
    {
        DeviceSetDTO[] sets = [new(Start, Start.AddMinutes(10), null, 7.39), new(Start.AddMinutes(20), Start.AddMinutes(30), 0.01, 8.31), new(Start.AddMinutes(40), Start.AddMinutes(50), null)];
        Assert.Equal(8.31, DeviceDataChartView.DevelopmentFor(Start.AddMinutes(25), Start.AddMinutes(25.2), sets));
        Assert.Null(DeviceDataChartView.DevelopmentFor(Start.AddMinutes(41), Start.AddMinutes(42), sets));
        Assert.Null(DeviceDataChartView.DevelopmentFor(Start.AddMinutes(12), Start.AddMinutes(13), sets));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, DeviceRecordingProblems.Unreadable, "DeviceUploadUnreadable")]
    [InlineData(HttpStatusCode.UnprocessableEntity, DeviceRecordingProblems.NoOverlap, "DeviceUploadNoOverlap")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, DeviceRecordingProblems.TooLarge, "DeviceUploadTooLarge")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, null, "DeviceUploadTooLarge")]
    [InlineData(HttpStatusCode.UnprocessableEntity, DeviceRecordingProblems.TooMany, "DeviceUploadTooMany")]
    [InlineData(HttpStatusCode.NotFound, null, "SessionNotFound")]
    [InlineData(HttpStatusCode.BadGateway, null, "DeviceUploadFailed")]
    public void ErrorKey_NamesEachRefusal(HttpStatusCode status, string? code, string key) =>
        Assert.Equal(key, DeviceRecordingRoutes.ErrorKey(new DeviceRecordingFailure(status, code, "refused")));

    private static DeviceSampleDTO Sample(double second, double? speed) => new(Start.AddSeconds(second), null, speed, null, null, null);
}
