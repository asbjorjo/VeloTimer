namespace VeloTime.Module.Statistics.Service.Pacing;

/// <summary>One rider over one loop.</summary>
public readonly record struct TeamCrossing(Guid Rider, Guid Loop, DateTime Time);

/// <summary>Where the loops lie on the lap, in metres from one of them.</summary>
public sealed record TeamTrack(double LapMetres, IReadOnlyDictionary<Guid, double> Positions)
{
    /// <summary>
    /// The track that rides between its loops describe, or null without a known lap length. Distances from another layout
    /// (another lap length) are left out.
    /// </summary>
    public static TeamTrack? From(IEnumerable<(Guid From, Guid To, double Distance, double? Lap)> rides)
    {
        var all = rides.Distinct().ToList();
        if (all.Where(r => r.Lap is > 0).GroupBy(r => r.Lap!.Value).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key is not { } lap) return null;
        var links = all.Where(r => r.Lap == lap && r.From != r.To && r.Distance > 0)
            .SelectMany(r => new[] { (r.From, r.To, Step: r.Distance % lap), (From: r.To, To: r.From, Step: lap - r.Distance % lap) }).ToLookup(l => l.From);
        var first = all.Where(r => r.Lap == lap).Select(r => r.From).Min();
        var positions = new Dictionary<Guid, double> { [first] = 0 };
        var open = new Queue<Guid>([first]);
        while (open.TryDequeue(out var loop))
            foreach (var link in links[loop])
                if (positions.TryAdd(link.To, (positions[loop] + link.Step) % lap)) open.Enqueue(link.To);
        return new(lap, positions);
    }

    /// <summary>Metres from one loop to the next time over another; a whole lap for the same loop.</summary>
    public double Ahead(Guid from, Guid to)
    {
        var metres = ((Positions[to] - Positions[from]) % LapMetres + LapMetres) % LapMetres;
        return metres < TeamLine.MetresTolerance ? LapMetres : metres;
    }
}

/// <summary>
/// The line over one loop, first rider first, <paramref name="Metres"/> into the stretch. <paramref name="Behind"/> are the
/// team's riders who followed within half a lap without being in the line.
/// </summary>
public sealed record TeamPass(Guid Loop, double Metres, IReadOnlyList<TeamCrossing> Line, IReadOnlyList<TeamCrossing> Behind)
{
    public DateTime Time => Line[0].Time;
    internal IEnumerable<TeamCrossing> All => Line.Concat(Behind);
}

/// <summary>Where at least two riders of a team rode in a line.</summary>
public sealed record TeamStretch(IReadOnlyList<TeamPass> Passes)
{
    public DateTime Start => Passes[0].Time;
    public DateTime End => Passes[^1].Time;
    public double Metres => Passes[^1].Metres;
    public IReadOnlyList<Guid> Riders { get; } = TeamLine.Regulars(Passes);
}

/// <summary>A piece of a stretch, from one pass to another over the same distance, timed on <paramref name="TimedRider"/>.</summary>
public sealed record TeamWindow(int First, int Last, double Metres, int TimedRider, double? Seconds);

public enum TeamRiderState
{
    /// <summary>Within a second of the rider ahead.</summary>
    InLine,
    /// <summary>On the track, but not in the line.</summary>
    Off,
    /// <summary>In the line, but the loop did not read them.</summary>
    NotTimed,
    /// <summary>Not riding yet, or no more.</summary>
    Away
}

/// <summary><paramref name="Gap"/> is in seconds to the rider ahead, null for the first one and without a time.</summary>
public sealed record TeamPlace(Guid Rider, TeamRiderState State, double? Gap);

/// <summary>The line at one loop: riders in the order they crossed, then those without a time.</summary>
public sealed record TeamLinePass(Guid Loop, double Metres, double? Seconds, Guid? Leader, IReadOnlyList<TeamPlace> Places);

/// <summary>The front of the team at a whole or half lap; null where a time is missing.</summary>
public sealed record TeamMark(double Metres, double? Seconds, double? LapSeconds, double? HalfLapSeconds);

public sealed record TeamTurn(Guid Rider, double StartMetres, double Metres, double? LapSeconds, double? LapChange, double? ChangeCost, double? BackOnSeconds);

public sealed record TeamRider(Guid Rider, double FrontShare, double? FrontLapSeconds, double? AverageGap, double? LeftAtMetres, int NotTimed);

public sealed record TeamEffort(TeamWindow Window, DateTime Start, DateTime End, bool Standing, bool HalfLaps, IReadOnlyList<TeamMark> Marks,
    IReadOnlyList<TeamTurn> Turns, IReadOnlyList<TeamRider> Riders, IReadOnlyList<TeamLinePass> Passes);

/// <summary>
/// Works out how a team rode together from when each rider crossed each loop (docs/team-pursuit-plan.md). It knows nothing of
/// names or storage. The team's pace is always the front of the line, so a change of leader does not show as a slow lap.
/// </summary>
public static class TeamLine
{
    /// <summary>The most a rider may be behind the rider ahead to be in the line.</summary>
    public const double GapSeconds = 1;
    public const double MinMetres = 1000;
    /// <summary>How far a distance between loops may be off the one asked for.</summary>
    internal const double MetresTolerance = 2;
    /// <summary>Slower or faster between two loops means that the riders stopped, or that the passes don't belong together.</summary>
    private const double MinSpeed = 5.5, MaxSpeed = 25;
    /// <summary>An opening lap this much slower than the usual one is from a standing start.</summary>
    private const double StandingRatio = 1.15;

    /// <summary>The stretches of <see cref="MinMetres"/> and more where at least two riders were in a line, in time order.</summary>
    public static IReadOnlyList<TeamStretch> Find(TeamTrack track, IEnumerable<TeamCrossing> crossings)
    {
        var byLoop = crossings.Where(c => track.Positions.ContainsKey(c.Loop)).ToLookup(c => c.Loop);
        var chains = byLoop.SelectMany(Chains).Where(c => c.Count > 1)
            .OrderBy(c => c[0].Time).ThenBy(c => c[0].Loop);
        var open = new List<List<TeamPass>>();
        var done = new List<List<TeamPass>>();
        foreach (var chain in chains)
        {
            var riders = chain.Select(c => c.Rider).ToHashSet();
            var best = open.Select(line => (Line: line, Metres: Advance(track, line, chain[0]), Shared: Recent(track, line).Count(riders.Contains)))
                .Where(l => l.Metres is not null && l.Shared > 1).OrderByDescending(l => l.Shared).ThenByDescending(l => l.Line[^1].Time).FirstOrDefault();
            if (best.Line is not null) best.Line.Add(new(chain[0].Loop, best.Line[^1].Metres + best.Metres!.Value, chain, []));
            else open.Add([new(chain[0].Loop, 0, chain, [])]);
            // Nobody comes back to a line two slow laps later.
            var gone = open.Where(l => (chain[0].Time - l[^1].Time).TotalSeconds > 2 * track.LapMetres / MinSpeed).ToList();
            done.AddRange(gone);
            open.RemoveAll(gone.Contains);
        }
        var stretches = done.Concat(open).Where(l => l[^1].Metres >= MinMetres).Select(l => new TeamStretch(WithBehind(track, byLoop, l))).Where(s => s.Riders.Count > 1).ToList();
        // The back of a line that has split is a line of its own; it is already shown as the riders who left the front one.
        return stretches.Where(s => !stretches.Any(o => o != s && o.Riders.Count > s.Riders.Count && s.Riders.All(o.Riders.Contains) && o.Start <= s.Start && o.End >= s.End))
            .OrderBy(s => s.Start).ToList();
    }

    private static List<TeamPass> WithBehind(TeamTrack track, ILookup<Guid, TeamCrossing> byLoop, List<TeamPass> passes)
    {
        var sorted = passes.Select(p => p.Loop).Distinct().ToDictionary(l => l, l => byLoop[l].OrderBy(c => c.Time).ToList());
        return passes.Select((pass, i) =>
        {
            var (from, to) = (passes[Math.Max(0, i - 1)], passes[Math.Min(passes.Count - 1, i + 1)]);
            var until = pass.Time + (to.Time - from.Time) * (track.LapMetres / 2 / (to.Metres - from.Metres));
            var seen = pass.Line.Select(c => c.Rider).ToHashSet();
            var all = sorted[pass.Loop];
            var behind = new List<TeamCrossing>();
            for (var at = FirstAfter(all, pass.Line[^1].Time); at < all.Count && all[at].Time <= until; at++)
                if (seen.Add(all[at].Rider)) behind.Add(all[at]);
            return pass with { Behind = behind };
        }).ToList();
    }

    private static int FirstAfter(List<TeamCrossing> crossings, DateTime time)
    {
        var (low, high) = (0, crossings.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (crossings[middle].Time > time) high = middle;
            else low = middle + 1;
        }
        return low;
    }

    /// <summary>Riders in one loop's crossings who follow each other closely, each at most once in a chain.</summary>
    private static IEnumerable<List<TeamCrossing>> Chains(IEnumerable<TeamCrossing> crossings)
    {
        List<TeamCrossing> chain = [];
        foreach (var crossing in crossings.OrderBy(c => c.Time).ThenBy(c => c.Rider))
        {
            if (chain.Count > 0 && (crossing.Time - chain[^1].Time).TotalSeconds > GapSeconds)
            {
                yield return chain;
                chain = [];
            }
            // A second transponder on the same bike.
            if (chain.All(c => c.Rider != crossing.Rider)) chain.Add(crossing);
        }
        if (chain.Count > 0) yield return chain;
    }

    private static HashSet<Guid> Recent(TeamTrack track, List<TeamPass> line)
    {
        var from = line[^1].Metres - track.LapMetres;
        return Enumerable.Reverse(line).TakeWhile(p => p.Metres > from).SelectMany(p => p.Line).Select(c => c.Rider).ToHashSet();
    }

    /// <summary>
    /// How far the line rode to its next pass, at most a lap further than the shortest way so that unread loops don't end it.
    /// Null when no such distance gives a speed riders could have had.
    /// </summary>
    private static double? Advance(TeamTrack track, List<TeamPass> line, TeamCrossing next)
    {
        var last = line[^1];
        var seconds = (next.Time - last.Time).TotalSeconds;
        if (seconds <= 0) return null;
        var shortest = track.Ahead(last.Loop, next.Loop);
        var possible = new[] { shortest, shortest + track.LapMetres }.Where(m => m / seconds is >= MinSpeed and <= MaxSpeed).ToList();
        if (possible.Count < 2 || line.Count < 2) return possible.Count == 0 ? null : possible[0];
        var before = line[^2];
        var speed = (last.Metres - before.Metres) / (last.Time - before.Time).TotalSeconds;
        return possible.MinBy(m => Math.Abs(m / seconds - speed));
    }

    /// <summary>The riders who were in the line more than in passing, those most in it first.</summary>
    internal static IReadOnlyList<Guid> Regulars(IReadOnlyList<TeamPass> passes)
    {
        var least = Math.Max(passes.Count < 6 ? 2 : 3, passes.Count * 0.1);
        return passes.SelectMany(p => p.Line).GroupBy(c => c.Rider).Where(g => g.Count() >= least).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).ToList();
    }

    /// <summary>
    /// The team's fastest <paramref name="metres"/> in the stretch, or null when none of that length was fully timed. Starts with
    /// a loop half a lap away come first, because only they give half laps.
    /// </summary>
    public static TeamWindow? Fastest(TeamTrack track, TeamStretch stretch, double metres)
    {
        var timed = Windows(track, stretch, metres).Where(w => w.Seconds is not null).ToList();
        return timed.Where(w => HasOpposite(track, stretch.Passes[w.First].Loop)).MinBy(w => w.Seconds) ?? timed.MinBy(w => w.Seconds);
    }

    private static bool HasOpposite(TeamTrack track, Guid loop) =>
        track.Positions.Keys.Any(other => Math.Abs(track.Ahead(loop, other) - track.LapMetres / 2) <= MetresTolerance);

    /// <summary>Every piece of <paramref name="metres"/> in the stretch, by where it starts.</summary>
    public static IReadOnlyList<TeamWindow> Windows(TeamTrack track, TeamStretch stretch, double metres)
    {
        var (passes, windows, last) = (stretch.Passes, new List<TeamWindow>(), 0);
        for (var first = 0; first < passes.Count; first++)
        {
            while (last < passes.Count && passes[last].Metres - passes[first].Metres < metres - MetresTolerance) last++;
            if (last == passes.Count) break;
            if (passes[last].Metres - passes[first].Metres <= metres + MetresTolerance) windows.Add(Window(track, stretch, first, last));
        }
        return windows;
    }

    public static TeamWindow Whole(TeamTrack track, TeamStretch stretch) => Window(track, stretch, 0, stretch.Passes.Count - 1);

    /// <summary>Who rode in the line in one piece of a stretch.</summary>
    public static IReadOnlyList<Guid> Riders(TeamStretch stretch, TeamWindow window) => Regulars(stretch, window.First, window.Last);

    private static IReadOnlyList<Guid> Regulars(TeamStretch stretch, int first, int last) => Regulars(stretch.Passes.Skip(first).Take(last - first + 1).ToList());

    private static TeamWindow Window(TeamTrack track, TeamStretch stretch, int first, int last)
    {
        var passes = stretch.Passes;
        var metres = passes[last].Metres - passes[first].Metres;
        var riders = Regulars(stretch, first, last);
        // The rules time the third rider; when only two are left at the finish it is the second.
        var left = passes[last].All.Concat(last > first ? passes[last - 1].All : []).Select(c => c.Rider).Where(riders.Contains).Distinct().Count();
        var timed = Math.Clamp(left, 2, 3);
        double? seconds = riders.Count > 1 && last > first && !LeaderMissed(track, passes, first) && Finish(passes, riders, last, timed) is { } finish
            ? (finish - passes[first].Time).TotalSeconds : null;
        return new(first, last, metres, timed, seconds);
    }

    /// <summary>
    /// Whether somebody the loop did not read may have led over it, so that its first time is another rider's: they were ahead of
    /// the first rider read at the loop before or after.
    /// </summary>
    private static bool LeaderMissed(TeamTrack track, IReadOnlyList<TeamPass> passes, int at)
    {
        var pass = passes[at];
        var first = pass.Line[0].Rider;
        var read = pass.All.Select(c => c.Rider).ToHashSet();
        return Ahead(at - 1).Concat(Ahead(at + 1)).Any(r => !read.Contains(r) && StillThere(r));

        IEnumerable<Guid> Ahead(int other) => other < 0 || other >= passes.Count || passes[other].Line.All(c => c.Rider != first)
            ? [] : passes[other].Line.TakeWhile(c => c.Rider != first).Select(c => c.Rider);
        // Somebody who swung off the track is not missed.
        bool StillThere(Guid rider) => at == passes.Count - 1
            || passes.Skip(at + 1).TakeWhile(p => p.Metres - pass.Metres <= track.LapMetres).Any(p => p.All.Any(c => c.Rider == rider));
    }

    /// <summary>When the timed rider finished: null when the loop missed somebody who may have been ahead of them.</summary>
    private static DateTime? Finish(IReadOnlyList<TeamPass> passes, IReadOnlyList<Guid> riders, int last, int timed)
    {
        var finishers = passes[last].All.Where(c => riders.Contains(c.Rider)).ToList();
        var ahead = passes[last - 1].All.Where(c => riders.Contains(c.Rider)).Take(timed);
        return finishers.Count >= timed && ahead.All(a => finishers.Any(f => f.Rider == a.Rider)) ? finishers[timed - 1].Time : null;
    }

    /// <summary>Works out one piece of a stretch: pace, turns, and each rider's place at every loop.</summary>
    public static TeamEffort Analyse(TeamTrack track, TeamStretch stretch, TeamWindow window)
    {
        var (passes, first, last) = (stretch.Passes, window.First, window.Last);
        var riders = Regulars(stretch, first, last);
        var (start, zero) = (passes[first].Time, passes[first].Metres);
        double? Seconds(int at) => LeaderMissed(track, passes, at) ? null : (passes[at].Time - start).TotalSeconds;

        var lines = Enumerable.Range(first, last - first + 1)
            .Select(at => new TeamLinePass(passes[at].Loop, passes[at].Metres - zero, Seconds(at),
                LeaderMissed(track, passes, at) ? null : passes[at].Line[0].Rider, Places(track, passes, riders, at))).ToList();
        var (marks, half) = Marks(track, lines);
        var laps = marks.Where(m => m.LapSeconds is not null).ToList();
        var standing = laps.Count > 2 && laps[0].Metres <= track.LapMetres + MetresTolerance
            && laps[0].LapSeconds > StandingRatio * laps.Skip(1).Select(m => m.LapSeconds!.Value).Order().ElementAt((laps.Count - 1) / 2);
        var turns = Turns(track, passes, window, lines, half ? marks : [], standing);
        return new(window, start, passes[last].Time, standing, half, marks, turns,
            riders.Select(r => Rider(track, r, window, turns, lines)).OrderByDescending(r => r.FrontShare).ThenBy(r => r.Rider).ToList(), lines);
    }

    private static IReadOnlyList<TeamPlace> Places(TeamTrack track, IReadOnlyList<TeamPass> passes, IReadOnlyList<Guid> riders, int at)
    {
        var pass = passes[at];
        var read = pass.All.ToList();
        var inLine = pass.Line.Count;
        var places = read.Select((c, i) => new TeamPlace(c.Rider, i < inLine ? TeamRiderState.InLine : TeamRiderState.Off,
            i == 0 ? null : (c.Time - read[i - 1].Time).TotalSeconds)).Where(p => riders.Contains(p.Rider)).ToList();
        places.AddRange(riders.Where(r => read.All(c => c.Rider != r)).Select(r => new TeamPlace(r, Unread(r), null)).OrderBy(p => p.State));
        return places;

        // A rider who was there both before and after was missed by the loop.
        TeamRiderState Unread(Guid rider)
        {
            var before = Seen(rider, -1);
            var after = Seen(rider, 1);
            if (before is null || after is null) return TeamRiderState.Away;
            return before.Line.Any(c => c.Rider == rider) || after.Line.Any(c => c.Rider == rider) ? TeamRiderState.NotTimed : TeamRiderState.Off;
        }

        TeamPass? Seen(Guid rider, int step)
        {
            for (var i = at + step; i >= 0 && i < passes.Count && Math.Abs(passes[i].Metres - pass.Metres) <= track.LapMetres; i += step)
                if (passes[i].All.Any(c => c.Rider == rider)) return passes[i];
            return null;
        }
    }

    /// <summary>The front at every half lap, or at every lap on a track without a loop half a lap from the start.</summary>
    private static (IReadOnlyList<TeamMark> Marks, bool Half) Marks(TeamTrack track, IReadOnlyList<TeamLinePass> lines)
    {
        var step = track.LapMetres / 2;
        var times = new double?[(int)((lines[^1].Metres + MetresTolerance) / step) + 1];
        var half = false;
        foreach (var line in lines)
        {
            var number = (int)Math.Round(line.Metres / step);
            if (Math.Abs(line.Metres - number * step) > MetresTolerance) continue;
            times[number] = line.Seconds;
            half |= number % 2 == 1;
        }
        double? Since(int number, int back) => number >= back ? times[number] - times[number - back] : null;
        return (Enumerable.Range(0, times.Length).Where(n => half || n % 2 == 0)
            .Select(n => new TeamMark(n * step, times[n], Since(n, 2), half ? Since(n, 1) : null)).ToList(), half);
    }

    private static List<TeamTurn> Turns(TeamTrack track, IReadOnlyList<TeamPass> passes, TeamWindow window, IReadOnlyList<TeamLinePass> lines,
        IReadOnlyList<TeamMark> halves, bool standing)
    {
        // From the start of the stretch, so that a missed reading where the piece starts does not give it the wrong leader.
        var starts = new List<(Guid Rider, int At)> { (passes[LeaderMissed(track, passes, 0) ? 1 : 0].Line[0].Rider, 0) };
        for (var at = 1; at <= window.Last; at++)
        {
            var (leader, front) = (starts[^1].Rider, passes[at].Line[0].Rider);
            // Where the leader may have been missed, the next loop tells.
            if (front != leader && !LeaderMissed(track, passes, at) && StillAhead(track, passes, at, front, leader)) starts.Add((front, at));
        }
        var opening = starts.FindLastIndex(s => s.At <= window.First);
        starts.RemoveRange(0, opening);
        starts[0] = (starts[0].Rider, window.First);

        var turns = new List<TeamTurn>();
        for (var i = 0; i < starts.Count; i++)
        {
            var (rider, from) = starts[i];
            var to = i + 1 < starts.Count ? starts[i + 1].At : window.Last;
            var (begin, end) = (lines[from - window.First], lines[to - window.First]);
            var metres = end.Metres - begin.Metres;
            // The last loop decided by a change at the finish line itself has no length.
            if (metres <= 0) continue;
            var lap = (end.Seconds - begin.Seconds) / metres * track.LapMetres;
            turns.Add(new(rider, begin.Metres, metres, lap, i == 0 ? null : lap - turns[^1].LapSeconds,
                i == 0 ? null : ChangeCost(halves, begin.Metres, standing), i + 1 < starts.Count ? BackOn(passes, window, rider, to) : null));
        }
        return turns;
    }

    /// <summary>
    /// Whether <paramref name="front"/>, first at <paramref name="at"/>, is still ahead of <paramref name="leader"/> the next
    /// time both are read. Without it, one missed or early reading would look like a turn.
    /// </summary>
    private static bool StillAhead(TeamTrack track, IReadOnlyList<TeamPass> passes, int at, Guid front, Guid leader)
    {
        var later = false;
        for (var i = at + 1; i < passes.Count && passes[i].Metres - passes[at].Metres <= track.LapMetres; i++)
        {
            later = true;
            var order = passes[i].All.Select(c => c.Rider).ToList();
            var (f, l) = (order.IndexOf(front), order.IndexOf(leader));
            if (f >= 0 && l >= 0) return f < l;
        }
        // The old leader is gone.
        return later && passes.Skip(at + 1).TakeWhile(p => p.Metres - passes[at].Metres <= track.LapMetres).Any(p => p.All.Any(c => c.Rider == front));
    }

    private static double? ChangeCost(IReadOnlyList<TeamMark> halves, double metres, bool standing)
    {
        var at = halves.ToList().FindIndex(m => m.Metres >= metres - MetresTolerance);
        // From a standing start the first lap is slow whoever leads.
        if (at < (standing ? 4 : 2) || at + 1 >= halves.Count) return null;
        return halves[at].HalfLapSeconds - (halves[at - 1].HalfLapSeconds + halves[at + 1].HalfLapSeconds) / 2;
    }

    /// <summary>Seconds from the rider's last time in front, before <paramref name="change"/>, until they are last in the line.</summary>
    private static double? BackOn(IReadOnlyList<TeamPass> passes, TeamWindow window, Guid rider, int change)
    {
        var led = change - 1;
        while (led > window.First && passes[led].Line[0].Rider != rider) led--;
        for (var at = change; at <= window.Last && passes[at].Line[0].Rider != rider; at++)
            if (passes[at].Line[^1].Rider == rider) return (passes[at].Line[^1].Time - passes[led].Time).TotalSeconds;
        return null;
    }

    private static TeamRider Rider(TeamTrack track, Guid rider, TeamWindow window, IReadOnlyList<TeamTurn> turns, IReadOnlyList<TeamLinePass> lines)
    {
        var own = turns.Where(t => t.Rider == rider).ToList();
        var timed = own.Where(t => t.LapSeconds is not null).ToList();
        var places = lines.Select(l => (l.Metres, Place: l.Places.Single(p => p.Rider == rider), Whole: l.Places.All(p => p.State != TeamRiderState.NotTimed))).ToList();
        // Behind a rider the loop missed, the gap is to the one before.
        var gaps = places.Where(p => p.Whole && p.Place is { State: TeamRiderState.InLine, Gap: not null }).Select(p => p.Place.Gap!.Value).ToList();
        var last = places.FindLastIndex(p => p.Place.State is TeamRiderState.InLine or TeamRiderState.NotTimed);
        // Riders spread out for the finish line, which is not leaving the line.
        double? left = last < places.Count - 1 && window.Metres - places[last + 1].Metres >= track.LapMetres / 2 - MetresTolerance ? places[last + 1].Metres : null;
        return new(rider, own.Sum(t => t.Metres) / window.Metres, timed.Count == 0 ? null : timed.Sum(t => t.LapSeconds!.Value * t.Metres) / timed.Sum(t => t.Metres),
            gaps.Count == 0 ? null : gaps.Average(), left, places.Count(p => p.Place.State == TeamRiderState.NotTimed));
    }
}
