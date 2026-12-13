using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;

namespace VeloTime.Module.Statistics.Test;

/// <summary>The pure rules behind transponder battery warnings (docs/transponder-battery-warning.md).</summary>
public sealed class BatteryWarningTests
{
    private static readonly BatteryWarningOptions Defaults = new();

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    public void AnyDecoderFlagMakesAReadPoor(bool strength, bool hits, bool battery, bool poor) =>
        Assert.Equal(poor, BatteryWarnings.IsPoor(new PassingFact { LowStrength = strength, LowHits = hits, LowBattery = battery }));

    [Theory]
    [InlineData(10, 6, true)]   // more than half
    [InlineData(10, 5, false)]  // exactly half is not more than half
    [InlineData(9, 9, false)]   // too few passings to judge
    [InlineData(40, 21, true)]
    public void WarnsWhenMoreThanHalfOfEnoughPassingsReadPoorly(int passings, int poor, bool warns) =>
        Assert.Equal(warns, BatteryWarnings.Warns(new SessionSignal(passings, poor, poor, 0, 0), Defaults));

    [Fact]
    public void CountsEachFlagAndPoorReadsOnce()
    {
        var signal = BatteryWarnings.Count(
        [
            new PassingFact { LowStrength = true, LowHits = true },
            new PassingFact { LowBattery = true },
            new PassingFact()
        ]);
        Assert.Equal(new SessionSignal(3, 2, 1, 1, 1), signal);
    }

    [Fact]
    public void TheNoticeExplainsTheShareOfPoorReadsInBothLanguages()
    {
        var (english, norwegian) = BatteryWarnings.Text(new TransponderBatteryWarning
        {
            Passings = 3, PoorPassings = 2, LowStrengthPassings = 2, LowHitsPassings = 1, LowBatteryPassings = 0
        });
        Assert.Contains("2 of 3 passings (66 %)", english.Body);
        Assert.Contains("low signal strength on 2, too few hits on 1 and a low battery on 0", english.Body);
        Assert.Contains("2 av 3 passeringer (66 %)", norwegian.Body);
        Assert.True(english.Title.Length <= 200 && english.Body.Length <= 4000);
        Assert.True(norwegian.Title.Length <= 200 && norwegian.Body.Length <= 4000);
    }
}
