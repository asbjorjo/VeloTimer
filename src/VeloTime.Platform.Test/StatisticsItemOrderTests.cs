using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public class StatisticsItemOrderTests
{
    [Fact]
    public void Sort_PutsTheLapFirstThenIncreasingDistanceFromTheName()
    {
        string[] names = ["4000m", "Pursuit", "200m", "1 km", "Lap", "500 m", "3000m"];
        Assert.Equal(["Lap", "200m", "500 m", "1 km", "3000m", "4000m", "Pursuit"], StatisticsItemOrder.Sort(names, name => name).ToArray());
    }

    [Fact]
    public void Sort_PrefersTheKnownDistanceAndCourseLayoutItemsCountAsTheLap()
    {
        StatisticsItemDTO Item(string name, float distance, StatisticsDistanceMode mode = StatisticsDistanceMode.Fixed) =>
            new(Guid.NewGuid(), name, "", distance) { DistanceMode = mode };
        var items = new[] { Item("Kilo", 1000), Item("Flying", 200), Item("Round", 0, StatisticsDistanceMode.CourseLayout), Item("Team 4000m", 4000) };
        Assert.Equal(["Round", "Flying", "Kilo", "Team 4000m"], StatisticsItemOrder.Sort(items).Select(item => item.Name));
    }

    [Fact]
    public void BestResults_UseTheItemDistanceAndLapFlagFromTheBff()
    {
        BestStatisticsResultView Result(string item, double? distance = null, bool lap = false) =>
            new(Guid.NewGuid(), item, "Rider", "Arena", TimeSpan.FromSeconds(20), 12, distance, lap);
        var sorted = BestStatisticsResultView.Sort([Result("Kilo", 1000), Result("Pursuit", 4000), Result("Runde", null, lap: true), Result("Flying", 200)]);
        Assert.Equal(["Runde", "Flying", "Kilo", "Pursuit"], sorted.Select(result => result.StatisticsItemName));
    }

    [Theory]
    [InlineData("200m", 200d)]
    [InlineData("Flying 500 m", 500d)]
    [InlineData("1,5 km", 1500d)]
    [InlineData("Lap", null)]
    public void Distance_ReadsTheDistanceFromTheName(string name, double? expected) =>
        Assert.Equal(expected, StatisticsItemOrder.Distance(name));
}
