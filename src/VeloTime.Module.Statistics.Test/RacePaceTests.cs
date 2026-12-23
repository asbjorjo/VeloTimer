using VeloTime.Module.Statistics.Service.Pacing;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Moving efforts to other air, the range and the lap schedule (docs/race-pace-plan.md).</summary>
public sealed class RacePaceTests
{
    [Theory]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3000)]
    [InlineData(4000)]
    [InlineData(5000)]
    public void The_same_air_gives_the_same_time_and_thinner_air_is_never_slower(double metres)
    {
        foreach (var standing in new[] { true, false })
        {
            Assert.Equal(300, RacePace.Move(300, 1.2, 1.2, metres, standing), 9);
            Assert.True(RacePace.Move(300, 1.2, 1.1, metres, standing) < 300);
            Assert.True(RacePace.Move(300, 1.2, 1.25, metres, standing) > 300);
            // A standing start spends more on speeding up, which the air has no part in.
            Assert.True(RacePace.Exponent(metres, true) < RacePace.Exponent(metres, false));
        }
    }

    [Fact]
    public void Exponents_run_evenly_between_the_simulated_distances()
    {
        Assert.Equal(0.39, RacePace.Exponent(1000, false), 9);
        Assert.Equal(0.37, RacePace.Exponent(2000, false), 9);
        Assert.Equal(0.315, RacePace.Exponent(5000, true), 9);
    }

    [Fact]
    public void The_range_is_the_riders_own_spread_but_never_narrower_than_the_floor()
    {
        var one = RacePace.Predict([300]);
        Assert.Equal(300, one.Expected);
        Assert.Equal(1.28 * 0.012 * 300, one.To - one.Expected, 9);
        Assert.Equal(one.To - 300, RacePace.Predict([299.9, 300, 300.1]).To - 300, 6);
        // 290, 300 and 310 have a standard deviation of 10.
        Assert.Equal((287.2, 312.8), (Math.Round(RacePace.Predict([290, 300, 310]).From, 6), Math.Round(RacePace.Predict([290, 300, 310]).To, 6)));
    }

    [Fact]
    public void A_standing_start_is_slow_before_and_in_its_first_lap()
    {
        var standing = Marks([24, 20, 20, 20]);
        Assert.True(RacePace.IsStanding(standing, 250, null));
        Assert.True(RacePace.IsStanding(standing, 250, 1.5));
        Assert.False(RacePace.IsStanding(standing, 250, 11)); // rode in at speed and only started slowly
        Assert.False(RacePace.IsStanding(Marks([20, 20, 20, 20]), 250, null));
        Assert.False(RacePace.IsStanding(Marks([24]), 250, null)); // nothing to compare the lap with
    }

    [Theory]
    [InlineData(250, 16)]
    [InlineData(200, 20)]
    [InlineData(333.333, 12)] // twelve laps to within a metre
    [InlineData(400, 10)]
    [InlineData(285.714, 14)]
    [InlineData(300, 14)] // thirteen laps and a part
    public void The_schedule_ends_on_the_time_on_any_track(double lap, int splits)
    {
        foreach (var opening in new[] { null, RacePace.Opening([]) })
        {
            var marks = RacePace.Schedule(4000, lap, 290, opening);
            Assert.Equal(splits, marks.Count);
            Assert.Equal(new PaceMark(4000, 290), marks[^1]);
            Assert.All(marks.Zip(marks.Skip(1)), pair => Assert.True(pair.Second.Seconds > pair.First.Seconds && pair.Second.Metres > pair.First.Metres));
        }
    }

    [Fact]
    public void The_schedule_keeps_the_riders_own_opening()
    {
        // 5 s lost in the first lap and 1 s in the second.
        var opening = RacePace.Opening([Marks([25, 21, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20])]);
        var laps = Laps(RacePace.Schedule(3000, 250, 246, opening));
        Assert.Equal(25, laps[0], 6);
        Assert.Equal(21, laps[1], 6);
        Assert.All(laps.Skip(2), lap => Assert.Equal(20, lap, 6));
        // Without a standing effort to learn from the simulated opening stands in, and a flying start is even.
        Assert.Equal(4.2, Laps(RacePace.Schedule(3000, 250, 246, RacePace.Opening([])))[0] - Laps(RacePace.Schedule(3000, 250, 246, RacePace.Opening([])))[^1], 6);
        Assert.All(Laps(RacePace.Schedule(3000, 250, 240, null)), lap => Assert.Equal(20, lap, 6));
    }

    private static List<PaceMark> Marks(double[] laps)
    {
        var marks = new List<PaceMark> { new(0, 0) };
        foreach (var lap in laps) marks.Add(new PaceMark(marks[^1].Metres + 250, marks[^1].Seconds + lap));
        return marks;
    }

    private static List<double> Laps(IReadOnlyList<PaceMark> marks) =>
        marks.Select((mark, i) => mark.Seconds - (i == 0 ? 0 : marks[i - 1].Seconds)).ToList();
}
