namespace VeloTime.Platform.Test;

public sealed class BootstrapDisplaysDataTests
{
    [Theory]
    // From July the window is this year's Christmas; before July, last year's.
    [InlineData("2026-11-30T12:00:00Z", "2026-12-23T23:00:00Z", "2026-12-31T23:00:00Z")]
    [InlineData("2026-12-31T23:30:00Z", "2026-12-23T23:00:00Z", "2026-12-31T23:00:00Z")]
    [InlineData("2027-03-01T12:00:00Z", "2026-12-23T23:00:00Z", "2026-12-31T23:00:00Z")]
    [InlineData("2026-06-30T12:00:00Z", "2025-12-23T23:00:00Z", "2025-12-31T23:00:00Z")]
    public void LapChallengeSeedCountsTheChristmasWindowInOslo(string now, string from, string to)
    {
        var window = DisplaysData.ChristmasWindow(DateTimeOffset.Parse(now));
        Assert.Equal((DateTimeOffset.Parse(from), DateTimeOffset.Parse(to)), (window.FromUtc, window.ToUtc));
    }
}
