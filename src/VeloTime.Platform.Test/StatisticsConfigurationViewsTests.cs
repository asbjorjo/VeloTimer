using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class StatisticsConfigurationViewsTests
{
    private static Guid Id(int value) => new($"00000000-0000-0000-0000-{value:D12}");

    private static CourseReferenceSnapshot Row(int layout, int point, string name) => new()
    {
        FacilityId = Id(900), FacilityName = "Arena", LayoutId = Id(layout), PointId = Id(point), PointName = name
    };

    private static readonly CourseReferenceSnapshot[] References =
        [Row(100, 1, "Finish"), Row(100, 2, "100 m"), Row(100, 3, "Pursuit A"), Row(101, 1, "Finish"), Row(101, 4, "200 m")];

    [Fact]
    public void SimpleConfigurationCarriesFacilityLayoutAndPointNames()
    {
        var config = new StatisticsConfigurationDTO(Id(500), Id(400), StatisticsConfigurationType.Simple, Id(1), Id(1), null, null)
        { RequiredCoursePoints = new(Id(100), [Id(2), Id(3), Id(7)]) };

        var view = Assert.Single(StatisticsConfigurationViews.Resolve([config], References));

        Assert.Same(config, view.Configuration);
        Assert.Equal(Id(900), view.FacilityId);
        Assert.Equal("Arena", view.FacilityName);
        Assert.Equal(Id(100), view.CourseLayoutId);
        Assert.Equal("Finish", view.StartName);
        Assert.Equal("Finish", view.EndName);
        // A point that no longer resolves has no name rather than an ID.
        Assert.Equal(new Dictionary<Guid, string> { [Id(2)] = "100 m", [Id(3)] = "Pursuit A" }, view.RequiredPointNames);
    }

    [Fact]
    public void LegacyEndpointOnlyConfigurationGetsTheLayoutHoldingBothEndpoints()
    {
        var config = new StatisticsConfigurationDTO(Id(500), Id(400), StatisticsConfigurationType.Simple, Id(1), Id(4), null, null);

        var view = Assert.Single(StatisticsConfigurationViews.Resolve([config], References));

        Assert.Equal(Id(101), view.CourseLayoutId);
        Assert.Equal("200 m", view.EndName);
    }

    [Fact]
    public void MultiAndUnresolvableConfigurationsCarryNoNames()
    {
        var multi = new StatisticsConfigurationDTO(Id(501), Id(400), StatisticsConfigurationType.Multi, null, null, Id(500), 4);
        var missing = new StatisticsConfigurationDTO(Id(502), Id(400), StatisticsConfigurationType.Simple, Id(8), Id(9), null, null);

        var views = StatisticsConfigurationViews.Resolve([multi, missing], References);

        Assert.All(views, view => Assert.Null(view.FacilityId));
        Assert.All(views, view => Assert.Null(view.StartName));
        Assert.All(views, view => Assert.Empty(view.RequiredPointNames));
    }
}
