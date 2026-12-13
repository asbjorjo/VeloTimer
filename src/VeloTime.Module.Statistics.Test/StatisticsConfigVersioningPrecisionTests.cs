using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;

namespace VeloTime.Module.Statistics.Test;

public sealed class StatisticsConfigVersioningPrecisionTests
{
    [Fact]
    public void Version_boundary_uses_the_persisted_microsecond()
    {
        // PostgreSQL stores microseconds; a sub-microsecond boundary would classify passings differently
        // in memory than after the version is read back.
        var item = new StatisticsItem { Id = Guid.NewGuid(), Name = "Lap", Description = "" };
        var config = new SimpleStatisticsItemConfig { Id = Guid.NewGuid(), StatisticsItemId = item.Id, StatisticsItem = item };
        var from = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc).AddTicks(7);

        var version = StatisticsConfigVersioning.Initial(item, config, from, DateTime.UtcNow);

        Assert.Equal(from.AddTicks(-7), version.ValidFromUtc);
        Assert.Equal(DateTimeKind.Utc, version.ValidFromUtc!.Value.Kind);
    }
}
