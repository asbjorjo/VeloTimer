namespace VeloTime.Module.Statistics.Service.Pacing;

/// <summary>What a rider put out in one effort of the team, in watts; null where they were not there long enough, or the recording has holes.</summary>
/// <param name="Average">All the time they were in the line.</param>
/// <param name="Front">Leading it.</param>
/// <param name="Line">Behind somebody.</param>
/// <param name="Places">By place in the line, from the second.</param>
/// <param name="Turns">Leading, for each of the effort's turns: null for the turns of others.</param>
public sealed record TeamRiderPower(double Average, double? Front, double? Line, IReadOnlyList<(int Place, double Watts)> Places, IReadOnlyList<double?> Turns);

/// <summary>
/// Puts a rider's recorded power together with their place in the line. A piece is what they rode from one loop to the next, on their own times.
/// It counts for a place only when they had that place at both loops: the piece in which they swung off or took over is neither.
/// </summary>
public static class TeamPower
{
    /// <summary>The least time an average is worth showing for.</summary>
    public const double MinSeconds = 5;
    /// <summary>How much of a piece must have power.</summary>
    public const double MinCoverage = 0.9;
    /// <summary>Recorded values further apart than this have a hole between them.</summary>
    public const double MaxGapSeconds = DeviceData.DeviceCalibration.MaxDeviceGapSeconds;

    /// <param name="recorded">The rider's power on the loops' clock, in time order.</param>
    public static TeamRiderPower? Of(TeamEffort effort, Guid rider, IReadOnlyList<(DateTime Time, int Watts)> recorded)
    {
        var (all, front, line) = (new Sum(), new Sum(), new Sum());
        var places = new SortedDictionary<int, Sum>();
        var turns = effort.Turns.Select(_ => new Sum()).ToList();
        for (var i = 1; i < effort.Passes.Count; i++)
        {
            var (before, after) = (effort.Passes[i - 1], effort.Passes[i]);
            if (At(before) is not { } from || At(after) is not { } to || Energy(recorded, from.Time, to.Time) is not { } piece) continue;
            all.Add(piece);
            if (before.Leader is null || after.Leader is null) continue;
            if (from.Place == 1 && to.Place == 1)
            {
                front.Add(piece);
                var turn = effort.Turns.ToList().FindIndex(t => t.Rider == rider && before.Metres >= t.StartMetres - 1 && after.Metres <= t.StartMetres + t.Metres + 1);
                if (turn >= 0) turns[turn].Add(piece);
            }
            else if (from.Place > 1 && to.Place > 1)
            {
                line.Add(piece);
                // With somebody unread, those behind them would seem to be a place further up.
                if (from.Place != to.Place || Unread(before) || Unread(after)) continue;
                if (!places.TryGetValue(from.Place, out var sum)) places[from.Place] = sum = new();
                sum.Add(piece);
            }
        }
        return all.Watts is not { } average ? null : new(average, front.Watts, line.Watts,
            places.Where(p => p.Value.Watts is not null).Select(p => (p.Key, p.Value.Watts!.Value)).ToList(), turns.Select(t => t.Watts).ToList());

        (int Place, DateTime Time)? At(TeamLinePass pass)
        {
            for (var i = 0; i < pass.Places.Count; i++)
                if (pass.Places[i] is { State: TeamRiderState.InLine, Time: { } time } place && place.Rider == rider) return (i + 1, time);
            return null;
        }
        static bool Unread(TeamLinePass pass) => pass.Places.Any(p => p.State == TeamRiderState.NotTimed);
    }

    /// <summary>The work between two times and how much of the time had power, or null when too little had. A value stands for the time since the one before it.</summary>
    private static (double Joules, double Seconds)? Energy(IReadOnlyList<(DateTime Time, int Watts)> recorded, DateTime from, DateTime to)
    {
        var (low, high) = (0, recorded.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (recorded[middle].Time <= from) low = middle + 1;
            else high = middle;
        }
        var (joules, seconds) = (0.0, 0.0);
        for (var i = Math.Max(1, low); i < recorded.Count && recorded[i - 1].Time < to; i++)
        {
            if ((recorded[i].Time - recorded[i - 1].Time).TotalSeconds > MaxGapSeconds) continue;
            var start = recorded[i - 1].Time > from ? recorded[i - 1].Time : from;
            var end = recorded[i].Time < to ? recorded[i].Time : to;
            var covered = (end - start).TotalSeconds;
            joules += recorded[i].Watts * covered;
            seconds += covered;
        }
        return to > from && seconds >= MinCoverage * (to - from).TotalSeconds ? (joules, seconds) : null;
    }

    private sealed class Sum
    {
        private double joules, seconds;
        public void Add((double Joules, double Seconds) piece) => (joules, seconds) = (joules + piece.Joules, seconds + piece.Seconds);
        public double? Watts => seconds >= MinSeconds ? joules / seconds : null;
    }
}
