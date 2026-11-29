using System.Globalization;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class TimeFormatTests
{
    [Theory]
    [InlineData(0L, "en", "0.000")]
    [InlineData(171234567L, "en", "17.123")]
    [InlineData(171239999L, "en", "17.123")]
    [InlineData(645120000L, "en", "1:04.512")]
    [InlineData(599999999L, "en", "59.999")]
    [InlineData(37234120000L, "en", "1:02:03.412")]
    [InlineData(937840000000L, "en", "26:03:04.000")]
    [InlineData(171234567L, "nb-NO", "17,123")]
    [InlineData(645120000L, "nb-NO", "1:04,512")]
    public void Duration_DropsLeadingZeroGroupsAndTruncates(long ticks, string culture, string expected) =>
        Assert.Equal(expected, TimeFormat.Duration(TimeSpan.FromTicks(ticks), CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Duration_HonoursRequestedPrecisionAndSign()
    {
        var en = CultureInfo.GetCultureInfo("en");
        Assert.Equal("1:02:03.4", TimeFormat.Duration(TimeSpan.FromTicks(37234120000L), en, 1));
        Assert.Equal("17", TimeFormat.Duration(TimeSpan.FromSeconds(17.9), en, 0));
        Assert.Equal("-1.500", TimeFormat.Duration(TimeSpan.FromSeconds(-1.5), en));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimeFormat.Duration(TimeSpan.Zero, en, 8));
    }
}
