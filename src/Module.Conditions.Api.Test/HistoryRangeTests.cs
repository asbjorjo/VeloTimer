using VeloTime.Module.Conditions.Api.Endpoints;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Service;

namespace VeloTime.Module.Conditions.Api.Test;

/// <summary>History query rules (api/conditions-contract.md, "History") and day boundaries.</summary>
public sealed class HistoryRangeTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Defaults_are_thirty_days_of_hours_and_a_year_of_days()
    {
        var hours = ConditionsEndpoints.Range(null, null, null, Clock)!.Value;
        Assert.Equal(ConditionsBucket.Hour, hours.Bucket);
        Assert.Equal(TimeSpan.FromDays(30), hours.To - hours.From);
        var days = ConditionsEndpoints.Range("DAY", null, null, Clock)!.Value;
        Assert.Equal(ConditionsBucket.Day, days.Bucket);
        Assert.Equal(TimeSpan.FromDays(365), days.To - days.From);
    }

    [Theory]
    [InlineData("week", 1)]
    [InlineData("hour", 94)]
    [InlineData("day", 732)]
    [InlineData("hour", -1)]
    public void Unknown_buckets_and_too_long_or_empty_ranges_are_refused(string bucket, int days)
    {
        var to = Clock.GetUtcNow();
        Assert.Null(ConditionsEndpoints.Range(bucket, to.AddDays(-days), to, Clock));
    }

    [Fact]
    public void Days_start_at_local_midnight_also_across_daylight_saving()
    {
        var oslo = FacilityConditionsHistory.Zone("Europe/Oslo");
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero),
            FacilityConditionsHistory.DayStart(new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.Zero), oslo));
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 22, 0, 0, TimeSpan.Zero),
            FacilityConditionsHistory.DayStart(new DateTimeOffset(2026, 3, 30, 1, 0, 0, TimeSpan.Zero), oslo));
        Assert.Equal(TimeZoneInfo.Utc, FacilityConditionsHistory.Zone("Not/AZone"));
    }
}
