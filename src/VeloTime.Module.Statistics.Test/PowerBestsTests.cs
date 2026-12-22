using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Best average power per duration in a session (api/device-recording-contract.md "Power bests").</summary>
public sealed class PowerBestsTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    private static IReadOnlyList<PowerBest> Compute(IEnumerable<(int Second, int Watts)> samples)
    {
        var bests = new PowerBests();
        foreach (var (second, watts) in samples) bests.Add(Start.AddSeconds(second), watts, 0);
        return bests.Compute();
    }

    private static PowerBest Of(IReadOnlyList<PowerBest> bests, int seconds) => bests.Single(b => b.Duration == TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Finds_the_best_stretch_and_when_it_began()
    {
        // A steady 200 W for ten minutes with a 5 s sprint at 1000 W peaking at 1200 W.
        var bests = Compute(Enumerable.Range(0, 600).Select(i => (i, i == 302 ? 1200 : i is >= 300 and < 305 ? 1000 : 200)));

        Assert.Equal([1, 5, 15, 30, 60, 300], bests.Select(b => (int)b.Duration.TotalSeconds)); // too short for 20 minutes
        Assert.Equal((1200, Start.AddSeconds(302)), (Of(bests, 1).Watts, Of(bests, 1).Start));
        Assert.Equal((1040, Start.AddSeconds(300)), (Of(bests, 5).Watts, Of(bests, 5).Start));
        Assert.Equal((5200 + 10 * 200) / 15.0, Of(bests, 15).Watts, 6);
        Assert.Equal((5200 + 295 * 200) / 300.0, Of(bests, 300).Watts, 6);
    }

    [Fact]
    public void A_recording_exactly_as_long_as_a_duration_has_it_and_a_second_less_does_not()
    {
        Assert.Equal(250, Of(Compute(Enumerable.Range(0, 60).Select(i => (i, 250))), 60).Watts);
        Assert.DoesNotContain(Compute(Enumerable.Range(0, 59).Select(i => (i, 250))), b => b.Duration == TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Short_gaps_are_interpolated_and_long_ones_count_as_no_power()
    {
        // Every fourth second recorded: as if all were.
        Assert.Equal(300, Of(Compute(Enumerable.Range(0, 16).Select(i => (i * 4, 300))), 60).Watts, 6);
        // Half a minute missing in a minute and a half: at most 30 s of 400 W in any minute, not 400 W.
        var broken = Compute(Enumerable.Range(0, 90).Where(i => i is < 30 or >= 60).Select(i => (i, 400)));
        Assert.Equal(400, Of(broken, 30).Watts);
        Assert.Equal(200, Of(broken, 60).Watts, 6);
    }

    [Fact]
    public void Coasting_counts_and_no_power_gives_nothing()
    {
        Assert.Equal(150, Of(Compute([(0, 750), (1, 0), (2, 0), (3, 0), (4, 0)]), 5).Watts);
        Assert.Empty(Compute([]));
        Assert.Empty(Compute(Enumerable.Range(0, 60).Select(i => (i, 0))));
    }

    [Fact]
    public void The_latest_upload_wins_whatever_order_the_seconds_come_in()
    {
        var bests = new PowerBests();
        for (var i = 0; i < 10; i++)
        {
            bests.Add(Start.AddSeconds(i), 300, order: 1);
            bests.Add(Start.AddSeconds(i), 900, order: 0);
        }
        Assert.Equal(300, Of(bests.Compute(), 5).Watts);
    }
}
