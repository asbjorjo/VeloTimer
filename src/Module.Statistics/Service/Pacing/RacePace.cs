namespace VeloTime.Module.Statistics.Service.Pacing;

/// <summary>Where a rider was in an effort: metres and seconds from its start.</summary>
public readonly record struct PaceMark(double Metres, double Seconds);

/// <summary>What a set of efforts predicts, in seconds.</summary>
public sealed record PacePrediction(double Expected, double From, double To);

/// <summary>
/// Race pace from a rider's own efforts (docs/race-pace-plan.md, "Method"): moves known times to other air, puts a range
/// around them and lays a lap schedule. Starting from a known time, the result hardly depends on CdA, weight or power.
/// </summary>
public static class RacePace
{
    public const double MinDistance = 1000;
    public const double MaxDistance = 5000;
    public const double DefaultLapMetres = 250;
    /// <summary>The least race-to-race variation assumed, as a fraction of the time (about that of top riders).</summary>
    public const double DeviationFloor = 0.012;
    /// <summary>Standard deviations either side that hold about 8 in 10 of a normal distribution.</summary>
    public const double RangeDeviations = 1.28;
    /// <summary>A standing effort's first lap takes at least this much longer than its other laps (20-29 % in the simulation).</summary>
    public const double StandingFirstLap = 1.10;
    /// <summary>A rider slower than this share of the effort's speed just before it came to a start rather than a flying one.</summary>
    public const double StandingApproach = 0.6;

    /// <summary>
    /// How far a standing effort, less the start's cost, may be off the rider's best flying one: more is a slow start to
    /// ordinary riding, not a standing start ridden hard.
    /// </summary>
    public const double StandingWithin = 1.05;

    /// <summary>What a standing start costs over even laps by a distance, from the simulation; used without own standing efforts.</summary>
    private static readonly PaceMark[] ModelOpening = [new(0, 0), new(250, 4.2), new(500, 4.7)];

    /// <summary>Seconds a standing start costs in the simulation.</summary>
    public static double ModelStartCost => ModelOpening[^1].Seconds;

    /// <summary>Exponents k of t₂ = t₁ · (ρ₂ / ρ₁)^k by distance, from docs/research/race-pace/pace_simulation.py.</summary>
    private static readonly (double Metres, double Flying, double Standing)[] Exponents =
        [(1000, 0.39, 0.26), (3000, 0.35, 0.31), (4000, 0.345, 0.315)];

    public static double Exponent(double metres, bool standing)
    {
        double Of((double Metres, double Flying, double Standing) row) => standing ? row.Standing : row.Flying;
        if (metres <= Exponents[0].Metres) return Of(Exponents[0]);
        for (var i = 1; i < Exponents.Length; i++)
            if (metres <= Exponents[i].Metres)
                return Of(Exponents[i - 1]) + (Of(Exponents[i]) - Of(Exponents[i - 1]))
                    * (metres - Exponents[i - 1].Metres) / (Exponents[i].Metres - Exponents[i - 1].Metres);
        return Of(Exponents[^1]);
    }

    /// <summary>A time ridden at one air density as it would be at another.</summary>
    public static double Move(double seconds, double fromDensity, double toDensity, double metres, bool standing) =>
        seconds * Math.Pow(toDensity / fromDensity, Exponent(metres, standing));

    /// <param name="moved">The efforts' times, already moved to the race's air; at least one.</param>
    public static PacePrediction Predict(IReadOnlyList<double> moved)
    {
        var mean = moved.Average();
        var spread = moved.Count > 1 ? Math.Sqrt(moved.Sum(t => (t - mean) * (t - mean)) / (moved.Count - 1)) : 0;
        var half = RangeDeviations * Math.Max(spread, DeviationFloor * mean);
        return new PacePrediction(mean, mean - half, mean + half);
    }

    /// <summary>Whether an effort began from (nearly) standing still: slow just before it, and a first lap well over the others.</summary>
    /// <param name="marks">The effort from (0, 0) to its end.</param>
    /// <param name="approachSpeed">The speed over the stretch ending where the effort starts; null when there was none.</param>
    public static bool IsStanding(IReadOnlyList<PaceMark> marks, double lapMetres, double? approachSpeed)
    {
        var end = marks[^1];
        if (approachSpeed is { } speed && speed >= StandingApproach * end.Metres / end.Seconds) return false;
        var laps = new List<double>();
        for (var lap = 1; lap * lapMetres <= end.Metres + 1e-6; lap++) laps.Add(At(marks, lap * lapMetres) - At(marks, (lap - 1) * lapMetres));
        return laps.Count >= 2 && laps[0] >= StandingFirstLap * Median(laps.Skip(1));
    }

    /// <summary>
    /// The time a standing start costs over the effort's later, even pace, as it builds up over the first 500 m: the mean of
    /// the given standing efforts, or the simulation's when there are none.
    /// </summary>
    public static IReadOnlyList<PaceMark> Opening(IReadOnlyList<IReadOnlyList<PaceMark>> standing)
    {
        if (standing.Count == 0) return ModelOpening;
        const double step = 50, last = 500;
        return Enumerable.Range(0, (int)(last / step) + 1).Select(i => i * step)
            .Select(metres => new PaceMark(metres, standing.Average(marks =>
            {
                var end = marks[^1];
                var pace = (end.Seconds - At(marks, last)) / (end.Metres - last);
                return At(marks, metres) - metres * pace;
            }))).ToList();
    }

    /// <summary>The running time at every lap line and the finish, for a whole time.</summary>
    /// <param name="opening">What the start costs (see <see cref="Opening"/>); null for a flying start, ridden even.</param>
    public static IReadOnlyList<PaceMark> Schedule(double metres, double lapMetres, double seconds, IReadOnlyList<PaceMark>? opening)
    {
        var cost = opening is null ? 0 : opening[^1].Seconds;
        var pace = (seconds - cost) / metres;
        var marks = new List<PaceMark>();
        for (var lap = 1; lap * lapMetres < metres - 0.5; lap++)
        {
            var at = lap * lapMetres;
            marks.Add(new PaceMark(at, at * pace + (opening is null ? 0 : At(opening, at))));
        }
        marks.Add(new PaceMark(metres, seconds));
        return marks;
    }

    /// <summary>The seconds at a distance, between the marks either side; the last mark's beyond the end.</summary>
    internal static double At(IReadOnlyList<PaceMark> marks, double metres)
    {
        for (var i = 1; i < marks.Count; i++)
        {
            if (metres > marks[i].Metres) continue;
            var (a, b) = (marks[i - 1], marks[i]);
            return b.Metres > a.Metres ? a.Seconds + (b.Seconds - a.Seconds) * (metres - a.Metres) / (b.Metres - a.Metres) : b.Seconds;
        }
        return marks[^1].Seconds;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }
}
