using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Test;

/// <summary>
/// The device recording calibration (api/device-recording-contract.md "Calibration") on synthetic rides with a known clock
/// offset and wheel scale, as the phase 0 prototype's self-test.
/// </summary>
public sealed class DeviceCalibrationTests
{
    private const double Lap = 250;
    private static readonly double[] Points = [0, 50, 125, 175];
    private static readonly DateTime Origin = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    /// <summary>A ride: true distance by time (seconds from <see cref="Origin"/>), the passings and its sets.</summary>
    private sealed class Ride
    {
        public required double[] Track { get; init; }
        public required List<(double Time, double Distance)> Passings { get; init; }
        public required List<SessionSet> Sets { get; init; }
        /// <summary>When the rider sets off again after the stop.</summary>
        public required double Restart { get; init; }
        public double End => (Track.Length - 1) * Step;

        /// <summary>Metres from the first passing at <paramref name="t"/> seconds.</summary>
        public double Distance(double t)
        {
            var x = Math.Clamp(t, 0, End) / Step;
            var i = Math.Min((int)x, Track.Length - 2);
            return Track[i] + (Track[i + 1] - Track[i]) * (x - i);
        }

        public List<TimingInterval> Samples() => Passings.Zip(Passings.Skip(1))
            .Select(p => new TimingInterval(At(p.First.Time), At(p.Second.Time), p.Second.Distance - p.First.Distance)).ToList();
    }

    private const double Step = 0.001;

    private static DateTime At(double seconds) => Origin.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    /// <summary>
    /// Two sets of <paramref name="laps"/> laps with a three-minute stop between them: the first rolling at about 11 m/s,
    /// the second at about 15 m/s. The rider rolls up from a standstill 40 m before the line, rolls 30 m or so past the last
    /// passing of a set before stopping, and speeds vary over time so the clock offset is well defined.
    /// </summary>
    private static Ride TwoSets(int laps = 20)
    {
        const double pause = 180, rampUp = 8, rampDown = 5;
        var track = new List<double> { -40 };
        double position = -40, t = 0;
        double Smooth(double x) => x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x);

        void Set(Func<double, double> speed, double endMetres)
        {
            var start = t;
            double? stopping = null;
            double stopSpeed = 0;
            while (true)
            {
                double v;
                if (stopping is { } since)
                {
                    v = stopSpeed * (1 - (t - since) / rampDown);
                    if (v <= 0) break;
                }
                else
                {
                    v = speed(t) * Smooth((t - start) / rampUp);
                    if (position >= endMetres) { stopping = t; stopSpeed = v; }
                }
                position += v * Step;
                t += Step;
                track.Add(position);
            }
        }

        Set(time => 11 + 2 * Math.Sin(time / 40), laps * Lap);
        for (var i = 0; i < (int)(pause / Step); i++) { t += Step; track.Add(position); }
        var restart = t;
        Set(time => 15 + 2 * Math.Sin(time / 30), laps * Lap * 2);

        var points = new List<double>();
        for (var n = 0; n <= 4 * laps * 2 + 4; n++) points.Add(n / 4 * Lap + Points[n % 4]);
        var passings = new List<(double Time, double Distance)>();
        var next = 0;
        for (var i = 1; i < track.Count && next < points.Count; i++)
        {
            if (track[i - 1] < points[next] && track[i] >= points[next])
            {
                var time = (i - 1 + (points[next] - track[i - 1]) / (track[i] - track[i - 1])) * Step;
                passings.Add((Math.Round(time, 3), points[next]));
                next++;
            }
        }
        var lastOfFirst = passings.FindLastIndex(p => p.Time < restart);
        return new Ride
        {
            Track = [.. track],
            Passings = passings,
            Restart = restart,
            Sets =
            [
                new SessionSet(At(passings[0].Time), At(passings[lastOfFirst].Time)),
                new SessionSet(At(passings[lastOfFirst + 1].Time), At(passings[^1].Time)),
            ],
        };
    }

    /// <summary>
    /// The device's whole seconds: its clock runs <paramref name="offset"/> seconds ahead, its wheel reads
    /// 1/<paramref name="scale"/> of the measuring line, and <paramref name="wheel"/> can bend the reading by true time.
    /// </summary>
    private static List<DeviceRecord> Device(Ride ride, double offset, double scale, Func<double, double, double>? wheel = null,
        bool distance = true, int seed = 1)
    {
        var random = new Random(seed);
        var records = new List<DeviceRecord>();
        for (var second = -30; second <= (int)ride.End + 30; second++)
        {
            var truth = second - offset;
            var metres = ride.Distance(truth);
            var reading = (wheel?.Invoke(truth, metres) ?? metres) / scale + Gaussian(random) * 0.05;
            records.Add(new DeviceRecord(At(second), distance ? reading : null, null, 150, 300, 100));
        }
        return records;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    [Fact]
    public void Recovers_a_known_clock_offset_and_wheel_scale()
    {
        var ride = TwoSets();

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 2.37, scale: 1.031), ride.Sets);

        Assert.True(result.SpeedAvailable);
        Assert.InRange(result.OffsetSeconds, 2.37 - 0.05, 2.37 + 0.05);
        Assert.InRange(result.Scale!.Value, 1.031 - 0.003, 1.031 + 0.003);
        Assert.True(result.MedianLapError < DeviceCalibration.MaxMedianLapError);
        // The pinned distance follows the true distance on the session's clock.
        var moving = result.Samples.Where(s => s.DistanceMetres is not null).ToList();
        Assert.NotEmpty(moving);
        var error = moving.Max(s => Math.Abs(s.DistanceMetres!.Value - ride.Distance((s.Time - Origin).TotalSeconds)));
        Assert.True(error < 1.0, $"max pinned distance error {error:F3} m");
        Assert.All(result.Samples, s => Assert.Equal((150, 300, 100), (s.HeartRate, s.Power, s.Cadence)));
    }

    [Fact]
    public void Pinned_distance_brackets_every_passing_and_never_rounds_times()
    {
        var ride = TwoSets(laps: 8);

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: -1.72, scale: 0.976), ride.Sets);

        Assert.True(result.SpeedAvailable);
        // Samples sit on the device's seconds shifted by the offset, not on whole seconds of the timing clock.
        var shift = TimeSpan.FromTicks((long)Math.Round(result.OffsetSeconds * TimeSpan.TicksPerSecond));
        Assert.All(result.Samples, s => Assert.Equal(0, (s.Time + shift).Ticks % TimeSpan.TicksPerSecond));
        // Inside every moving interval the pinned distance stays between the interval's passings, so the curve passes
        // through each passing exactly between the device seconds either side of it.
        var times = ride.Passings.Select(p => At(p.Time)).ToArray();
        foreach (var sample in result.Samples.Where(s => s.DistanceMetres is not null))
        {
            var i = Array.FindLastIndex(times, t => t <= sample.Time);
            i = Math.Min(i, times.Length - 2);
            Assert.InRange(sample.DistanceMetres!.Value, ride.Passings[i].Distance, ride.Passings[i + 1].Distance);
        }
        var pinned = result.Samples.Where(s => s.DistanceMetres is not null).ToList();
        Assert.True(pinned.Zip(pinned.Skip(1)).All(p => p.Second.DistanceMetres >= p.First.DistanceMetres));
        // The stop between the sets carries no distance or speed.
        var stop = result.Samples.Where(s => s.Time > ride.Sets[0].End && s.Time < ride.Sets[1].Start).ToList();
        Assert.NotEmpty(stop);
        Assert.All(stop, s => Assert.Null(s.DistanceMetres));
        Assert.All(stop, s => Assert.Null(s.Speed));
        Assert.All(stop, s => Assert.Equal(150, s.HeartRate));
        // Speed is the derivative of the pinned distance, close to the true speed.
        var fast = result.Samples.Where(s => s.Time > ride.Sets[1].Start.AddSeconds(5) && s.Time < ride.Sets[1].End.AddSeconds(-5)).ToList();
        Assert.All(fast, s => Assert.InRange(s.Speed!.Value, 12.5, 17.5));
    }

    [Fact]
    public void Rejects_a_scale_out_of_range_and_keeps_heart_rate_power_and_cadence()
    {
        var ride = TwoSets(laps: 8);

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 0.5, scale: 1.2), ride.Sets);

        Assert.False(result.SpeedAvailable);
        Assert.InRange(result.Scale!.Value, 1.19, 1.21);
        // Rejected, the fitted offset is not applied: the samples stay on the device's whole seconds.
        Assert.Equal(0, result.OffsetSeconds);
        Assert.NotEmpty(result.Samples);
        Assert.All(result.Samples, s => Assert.Equal(0, s.Time.Ticks % TimeSpan.TicksPerSecond));
        Assert.All(result.Samples, s => Assert.Null(s.DistanceMetres));
        Assert.All(result.Samples, s => Assert.Null(s.Speed));
        Assert.All(result.Samples, s => Assert.Equal((150, 300, 100), (s.HeartRate, s.Power, s.Cadence)));
        Assert.All(result.ExtraDistanceRatios, Assert.Null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1.4)]
    public void A_rejected_calibration_keeps_the_device_clock(double offset)
    {
        // A watch without a speed sensor: its distance is GPS, tens of metres off every second, so no lap lines up within 2 %.
        var ride = TwoSets(laps: 8);
        var noise = new Random(7);
        double Gps(double t, double metres) => metres + (noise.NextDouble() - 0.5) * 100;

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset, scale: 1.0, Gps), ride.Sets);

        Assert.False(result.SpeedAvailable);
        Assert.Equal(0, result.OffsetSeconds);
        Assert.NotEmpty(result.Samples);
        Assert.All(result.Samples, s => Assert.Equal(0, s.Time.Ticks % TimeSpan.TicksPerSecond));
        Assert.All(result.Samples, s => Assert.Null(s.Speed));
        Assert.All(result.Samples, s => Assert.Equal((150, 300, 100), (s.HeartRate, s.Power, s.Cadence)));
    }

    [Fact]
    public void Without_device_distance_only_heart_rate_power_and_cadence_are_carried()
    {
        var ride = TwoSets(laps: 4);

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 0, scale: 1, distance: false), ride.Sets);

        Assert.False(result.SpeedAvailable);
        Assert.Equal(0, result.OffsetSeconds);
        Assert.Null(result.Scale);
        Assert.All(result.Samples, s => Assert.Null(s.DistanceMetres));
        Assert.Equal(150, result.Samples[0].HeartRate);
    }

    [Fact]
    public void A_lap_far_off_its_local_scale_falls_back_to_constant_speed_between_its_passings()
    {
        var ride = TwoSets();
        // Lap 11 of the first set (passings 40 to 44): the sensor reads 30 % long.
        var (from, to) = (ride.Passings[40].Time, ride.Passings[44].Time);
        double Wheel(double t, double metres) =>
            metres + 0.3 * (ride.Distance(Math.Clamp(t, from, to)) - ride.Distance(from));

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 1.1, scale: 1.01, Wheel), ride.Sets);

        Assert.True(result.SpeedAvailable);
        var inLap = result.Samples.Where(s => s.Time > At(from) && s.Time < At(to)).ToList();
        Assert.NotEmpty(inLap);
        foreach (var sample in inLap)
        {
            var t = (sample.Time - Origin).TotalSeconds;
            var i = ride.Passings.FindLastIndex(p => p.Time <= t);
            var (a, b) = (ride.Passings[i], ride.Passings[i + 1]);
            var constant = a.Distance + (b.Distance - a.Distance) * (t - a.Time) / (b.Time - a.Time);
            Assert.Equal(constant, sample.DistanceMetres!.Value, 6);
        }
        // Outside the lap and its neighbours the device distance is used: it is not constant speed.
        var later = result.Samples.Where(s => s.Time > At(ride.Passings[70].Time) && s.Time < At(ride.Passings[78].Time)).ToList();
        Assert.Contains(later, sample =>
        {
            var t = (sample.Time - Origin).TotalSeconds;
            var i = ride.Passings.FindLastIndex(p => p.Time <= t);
            var (a, b) = (ride.Passings[i], ride.Passings[i + 1]);
            return Math.Abs(a.Distance + (b.Distance - a.Distance) * (t - a.Time) / (b.Time - a.Time) - sample.DistanceMetres!.Value) > 0.01;
        });
    }

    [Theory]
    [InlineData(1.02)] // high on the banking: the wheel reads 2 % more than the line
    [InlineData(0.985)] // inside the line (cutting onto the blue band): 1.5 % less
    public void Extra_distance_compares_a_set_with_the_rolling_laps(double further)
    {
        var ride = TwoSets();
        var stopped = ride.Distance(ride.Restart);
        double Wheel(double t, double metres) => t < ride.Restart ? metres : stopped + (metres - stopped) * further;

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 0.8, scale: 1.0, Wheel), ride.Sets);

        Assert.True(result.SpeedAvailable);
        Assert.Equal(2, result.ExtraDistanceRatios.Count);
        Assert.InRange(result.ExtraDistanceRatios[0]!.Value, -0.005, 0.005);
        Assert.InRange(result.ExtraDistanceRatios[1]!.Value, further - 1 - 0.005, further - 1 + 0.005);
    }

    [Fact]
    public void A_set_with_fewer_than_two_laps_has_no_extra_distance()
    {
        var ride = TwoSets(laps: 8);
        var sets = ride.Sets.Append(new SessionSet(ride.Sets[1].End, ride.Sets[1].End.AddSeconds(1))).ToList();

        var result = DeviceCalibration.Calibrate(ride.Samples(), Device(ride, offset: 0, scale: 1), sets);

        Assert.True(result.SpeedAvailable);
        Assert.NotNull(result.ExtraDistanceRatios[0]);
        Assert.Null(result.ExtraDistanceRatios[2]);
    }

    /// <summary>The device riding a fixed gear: cadence in whole revolutions per minute from the wheel's own speed.</summary>
    private static List<DeviceRecord> Pedalling(List<DeviceRecord> records, Func<int, double> developmentInWheelMetres) =>
        records.Select((record, i) => record with
        {
            Cadence = i == 0 ? 0 : (int)Math.Round(Math.Max(0, record.DistanceMetres!.Value - records[i - 1].DistanceMetres!.Value) * 60 / developmentInWheelMetres(i))
        }).ToList();

    [Theory]
    [InlineData(1.05, 1.05)] // a wrong wheel size on the device is corrected
    [InlineData(1.01, 1.0)] // a percent is the line ridden: the wheel is trusted
    public void Development_is_the_fixed_gear_of_each_set_also_when_riding_high_on_the_banking(double scale, double corrected)
    {
        const double further = 1.04;
        var ride = TwoSets();
        var stopped = ride.Distance(ride.Restart);
        double Wheel(double t, double metres) => t < ride.Restart ? metres : stopped + (metres - stopped) * further;
        // 7.40 m in the rolling set and 8.40 m in the fast one, which rides 4 % further than the measuring line.
        var records = Pedalling(Device(ride, offset: 1.2, scale, Wheel), i => (i - 30 < ride.Restart ? 7.40 : 8.40) / corrected);

        var result = DeviceCalibration.Calibrate(ride.Samples(), records, ride.Sets);

        Assert.True(result.SpeedAvailable);
        Assert.Equal(7.40, result.DevelopmentMetres[0]!.Value, 0.05);
        Assert.Equal(8.40, result.DevelopmentMetres[1]!.Value, 0.05);
    }

    [Fact]
    public void Development_is_null_without_one_steady_gear_cadence_or_accepted_speed()
    {
        var ride = TwoSets();
        var device = Device(ride, offset: 0, scale: 1);

        // Gears changed every half a minute, no cadence, and a wheel that does not fit the passings.
        var geared = DeviceCalibration.Calibrate(ride.Samples(), Pedalling(device, i => i / 30 % 2 == 0 ? 6.0 : 8.0), ride.Sets);
        var noCadence = DeviceCalibration.Calibrate(ride.Samples(), device.Select(r => r with { Cadence = null }).ToList(), ride.Sets);
        var rejected = DeviceCalibration.Calibrate(ride.Samples(), Pedalling(Device(ride, offset: 0, scale: 1.3), _ => 7.0), ride.Sets);

        Assert.True(geared.SpeedAvailable);
        Assert.All(geared.DevelopmentMetres, Assert.Null);
        Assert.All(noCadence.DevelopmentMetres, Assert.Null);
        Assert.False(rejected.SpeedAvailable);
        Assert.All(rejected.DevelopmentMetres, Assert.Null);
    }
}
