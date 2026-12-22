using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Steady efforts and CdA on simulated rides with a known CdA (docs/power-analysis-plan.md, as its simulation).</summary>
public sealed class SteadyEffortsTests
{
    private const double Lap = 250, Radius = 23, Height = 1.1, Mass = 85, Density = 1.19, Kmh = 1 / 3.6;
    private const double Straight = Lap / 2 - Math.PI * Radius;
    private static readonly double[] Loops = [0, 50, 110, 150, 235];
    private static readonly Guid[] Points = Loops.Select(_ => Guid.NewGuid()).ToArray();
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    private sealed record Ride(List<SteadyInterval> Intervals, SteadyRecording Recording);

    /// <summary>Rides at the wanted speed and CdA per lap in 0.02 s steps: exact passings of five loops and 1 Hz power with noise.</summary>
    private static Ride Simulate(int laps, Func<double, double> kmh, Func<double, double> cda, double noise = 0.04, Func<double, double>? high = null,
        Func<double, bool>? sheltered = null, int seed = 1, double clock = 0)
    {
        const double step = 0.02;
        var random = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        double Demand(double v, double d, double area)
        {
            var (centre, load) = (v, 1.0);
            if (d % (Lap / 2) >= Straight)
            {
                var angle = Math.Atan(v * v / (Radius * 9.81));
                for (var i = 0; i < 8; i++)
                {
                    var inside = Radius - Height * Math.Sin(angle);
                    centre = v * inside / Radius;
                    angle = Math.Atan(centre * centre / (inside * 9.81));
                }
                load = 1 / Math.Cos(angle);
            }
            return 0.5 * Density * area * centre * centre * centre + SteadyEfforts.RollingResistance * Mass * 9.81 * load * v;
        }

        double t = 0, d = 0, v = kmh(0) * Kmh, sum = 0, wheel = 0;
        var n = 0;
        var records = new List<DeviceRecord>();
        var passings = new List<(double Time, double Metres)> { (0, 0) };
        while (passings.Count <= laps * Loops.Length)
        {
            var at = d / Lap;
            var line = high?.Invoke(at) ?? 1;
            var need = Demand(v, d, cda(at));
            var power = Math.Max(0, need + Mass * v * (kmh(at) * Kmh * line - v) * 0.4);
            v += (power - need) / (Mass * v) * step;
            d += v * step / line;
            wheel += v * step;
            t += step;
            sum += power / SteadyEfforts.DrivetrainEfficiency;
            if (++n == 50)
            {
                records.Add(new(Start.AddSeconds(Math.Round(t) + clock), wheel, null, null, (int)Math.Round(sum / 50 * (1 + noise * Gauss())), null));
                (sum, n) = (0, 0);
            }
            var next = passings.Count / Loops.Length * Lap + Loops[passings.Count % Loops.Length];
            if (d >= next) passings.Add((t - (d - next) * line / v, next));
        }
        var intervals = passings.Zip(passings.Skip(1)).Select((p, i) => new SteadyInterval(Start.AddSeconds(p.First.Time), Start.AddSeconds(p.Second.Time),
            p.Second.Metres - p.First.Metres, Points[i % Loops.Length], Points[(i + 1) % Loops.Length], sheltered?.Invoke(p.First.Metres / Lap) ?? false)).ToList();
        return new(intervals, new SteadyRecording(records, clock));
    }

    private static (IReadOnlyList<SteadyEffort> Efforts, NoSteadyEffort? None) Find(Ride ride, double? mass = Mass, double? density = Density,
        params (DateTime, DateTime)[] dernies) =>
        SteadyEfforts.Find(ride.Intervals, [ride.Recording], Lap, mass, _ => density, dernies);

    [Theory]
    [InlineData(35)]
    [InlineData(45)]
    [InlineData(55)]
    public void Recovers_a_known_drag_area(double kmh)
    {
        var effort = Assert.Single(Find(Simulate(24, _ => kmh, _ => 0.23, clock: 1.4)).Efforts);

        Assert.InRange(effort.DragArea!.Value, 0.23 * 0.99, 0.23 * 1.01);
        Assert.InRange(effort.DragArea.Value, effort.DragAreaLapMin!.Value, effort.DragAreaLapMax!.Value);
        Assert.InRange(effort.Speed, kmh * Kmh * 0.99, kmh * Kmh * 1.01);
        Assert.Equal(effort.Laps * Lap, effort.DistanceMetres, 6);
        Assert.InRange(effort.Laps, 22, 24);
        Assert.False(effort.Drafting);
        Assert.Equal(Density, effort.AirDensity!.Value, 6);
    }

    [Fact]
    public void Drifting_speed_keeps_the_drag_area()
    {
        var efforts = Find(Simulate(24, lap => 45 + lap / 8, _ => 0.23)).Efforts;
        Assert.NotEmpty(efforts);
        Assert.All(efforts, e => Assert.InRange(e.DragArea!.Value, 0.226, 0.234));
    }

    [Fact]
    public void A_new_position_halfway_gives_two_efforts_and_a_new_one_every_third_lap_none()
    {
        var efforts = Find(Simulate(24, _ => 45, lap => lap < 12 ? 0.23 : 0.27)).Efforts;
        Assert.Equal(2, efforts.Count);
        Assert.InRange(efforts[0].DragArea!.Value, 0.227, 0.236);
        Assert.InRange(efforts[1].DragArea!.Value, 0.262, 0.273);

        Assert.Equal(NoSteadyEffort.Uneven, Find(Simulate(24, _ => 45, lap => lap % 6 < 3 ? 0.23 : 0.27)).None);
    }

    [Fact]
    public void On_a_wheel_all_the_way_is_one_drafting_effort()
    {
        var effort = Assert.Single(Find(Simulate(24, _ => 45, _ => 0.14, sheltered: _ => true)).Efforts);
        Assert.True(effort.Drafting);
        Assert.InRange(effort.DragArea!.Value, 0.137, 0.143);
    }

    [Fact]
    public void A_paceline_never_mixes_the_front_and_the_wheel()
    {
        var efforts = Find(Simulate(32, _ => 45, lap => lap % 8 < 2 ? 0.23 : 0.14, sheltered: lap => lap % 8 >= 2)).Efforts;
        Assert.NotEmpty(efforts);
        Assert.All(efforts, e => Assert.True(e.Drafting));
        Assert.All(efforts, e => Assert.InRange(e.DragArea!.Value, 0.13, 0.15));
    }

    [Fact]
    public void Sheltered_laps_leave_the_clear_efforts_as_they_are()
    {
        var clear = Simulate(12, _ => 45, _ => 0.23);
        var mixed = Simulate(24, _ => 45, lap => lap < 12 ? 0.23 : 0.14, sheltered: lap => lap >= 12);
        var alone = Assert.Single(Find(clear).Efforts);
        var efforts = Find(mixed).Efforts;
        Assert.Equal([false, true], efforts.Select(e => e.Drafting));
        Assert.InRange(efforts[0].Laps, alone.Laps - 2, alone.Laps + 1);
        Assert.InRange(efforts[0].DragArea!.Value, 0.227, 0.233);
    }

    [Fact]
    public void Overtaking_somebody_does_not_end_an_effort()
    {
        var effort = Assert.Single(Find(Simulate(24, _ => 45, _ => 0.23, sheltered: lap => (int)lap == 12)).Efforts);
        Assert.False(effort.Drafting);
        Assert.True(effort.Laps >= 22);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    public void Whole_laps_on_a_wheel_do_not_join_the_end_or_start_of_a_clear_effort(int clear)
    {
        // Close enough in CdA that only the passings tell the two apart.
        var after = Find(Simulate(clear + 10, _ => 45, lap => lap < clear ? 0.23 : 0.22, sheltered: lap => lap >= clear)).Efforts;
        Assert.Equal([false, true], after.Select(e => e.Drafting));
        Assert.InRange(after[0].Laps, clear - 1, clear);
        Assert.InRange(after[1].Laps, 9, 10);

        var before = Find(Simulate(clear + 10, _ => 45, lap => lap < 10 ? 0.22 : 0.23, sheltered: lap => lap < 10)).Efforts;
        Assert.Equal([true, false], before.Select(e => e.Drafting));
        Assert.InRange(before[1].Laps, clear - 1, clear);
    }

    [Fact]
    public void Two_rules_broken_at_once_are_not_called_uneven()
    {
        var ride = Simulate(24, lap => lap < 13 ? 25 : 45, _ => 0.23, high: lap => lap < 13 ? 1 : 1.02);
        ride = ride with { Intervals = ride.Intervals.Select((s, i) => s with { Sheltered = i % 2 == 0 }).ToList() };
        Assert.Equal(NoSteadyEffort.HighLine, Find(ride).None);
        Assert.Equal(NoSteadyEffort.Derny, Find(ride, dernies: (Start, Start.AddHours(1))).None);
    }

    [Fact]
    public void Says_which_rule_left_the_steady_laps_out()
    {
        var steady = Simulate(24, _ => 45, _ => 0.23);
        Assert.Equal(NoSteadyEffort.Derny, Find(steady, dernies: (Start, Start.AddHours(1))).None);
        // Slow laps on the line, then steady ones 2 % further up the track.
        Assert.Equal(NoSteadyEffort.HighLine, Find(Simulate(24, lap => lap < 13 ? 25 : 45, _ => 0.23, high: lap => lap < 13 ? 1 : 1.02)).None);
        var alternating = steady with { Intervals = steady.Intervals.Select((s, i) => s with { Sheltered = i % 2 == 0 }).ToList() };
        Assert.Equal(NoSteadyEffort.Traffic, Find(alternating).None);
        Assert.Equal(NoSteadyEffort.Uneven, Find(Simulate(24, _ => 25, _ => 0.23)).None); // too slow
        Assert.Equal(NoSteadyEffort.NoLaps, SteadyEfforts.Find(steady.Intervals, [], Lap, Mass, _ => Density, []).None);
    }

    [Fact]
    public void Weight_and_air_density_change_the_figures_and_not_the_stretches()
    {
        var ride = Simulate(24, _ => 45, _ => 0.23);
        var full = Assert.Single(Find(ride).Efforts);
        var noWeight = Assert.Single(Find(ride, mass: null).Efforts);
        var noDensity = Assert.Single(Find(ride, density: null).Efforts);
        var heavy = Assert.Single(Find(ride, mass: Mass + 30).Efforts);

        Assert.Equal((full.Start, full.End, full.Power), (noWeight.Start, noWeight.End, noWeight.Power));
        Assert.Equal((full.Start, full.End), (noDensity.Start, noDensity.End));
        Assert.Equal((full.Start, full.End), (heavy.Start, heavy.End));
        Assert.Null(noWeight.DragArea);
        Assert.Null(noDensity.DragArea);
        Assert.Null(noDensity.AirDensity);
        Assert.True(heavy.DragArea < full.DragArea);
    }

    [Fact]
    public void A_power_dropout_splits_the_ride_and_no_wheel_distance_is_no_hindrance()
    {
        var ride = Simulate(24, _ => 45, _ => 0.23);
        var broken = ride with
        {
            Recording = ride.Recording with
            {
                Records = ride.Recording.Records.Select((r, i) => r with { DistanceMetres = null, Power = i is > 240 and < 252 ? null : r.Power }).ToList()
            }
        };
        var efforts = Find(broken).Efforts;
        Assert.Equal(2, efforts.Count);
        Assert.All(efforts, e => Assert.InRange(e.DragArea!.Value, 0.227, 0.233));
    }
}
