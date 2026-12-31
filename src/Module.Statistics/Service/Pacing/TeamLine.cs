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
/// The line over one loop, first rider first, <paramref name="Metres"/> into the stretch. A leader who got clear of the others is
/// still its first rider. <paramref name="Behind"/> are riders who were in the line at most a lap before or after.
/// </summary>
public sealed record TeamPass(Guid Loop, double Metres, IReadOnlyList<TeamCrossing> Line, IReadOnlyList<TeamCrossing> Behind)
{
    /// <summary>Riders who left the line longer ago and still ride within half a lap: they count at the finish only.</summary>
    internal IReadOnlyList<TeamCrossing> Gone { get; init; } = [];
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
public sealed record TeamPlace(Guid Rider, TeamRiderState State, double? Gap)
{
    /// <summary>When the rider crossed the loop; null when it did not read them.</summary>
    public DateTime? Time { get; init; }
}

/// <summary>The line at one loop: riders in the order they crossed, then those without a time.</summary>
public sealed record TeamLinePass(Guid Loop, double Metres, double? Seconds, Guid? Leader, IReadOnlyList<TeamPlace> Places)
{
    /// <summary>A leader well clear of the line left it, or came back to it: the time since the loop before is not anybody's pace.</summary>
    internal bool NewFront { get; init; }
}

/// <summary>The front of the team at a whole or half lap; null where a time is missing.</summary>
public sealed record TeamMark(double Metres, double? Seconds, double? LapSeconds, double? HalfLapSeconds);

public sealed record TeamTurn(Guid Rider, double StartMetres, double Metres, double? LapSeconds, double? LapChange, double? ChangeCost, double? BackOnSeconds);

public sealed record TeamRider(Guid Rider, double FrontShare, double? FrontLapSeconds, double? AverageGap, double? LeftAtMetres, int NotTimed);

public sealed record TeamEffort(TeamWindow Window, DateTime Start, DateTime End, bool Standing, bool HalfLaps, IReadOnlyList<TeamMark> Marks,
    IReadOnlyList<TeamTurn> Turns, IReadOnlyList<TeamRider> Riders, IReadOnlyList<TeamLinePass> Passes);

/// <summary>An effort over <paramref name="Metres"/> as far as it has come; its window has the time once it is finished.</summary>
public sealed record TeamProgress(double Metres, bool Finished, TeamEffort Effort);

/// <summary>
/// Works out how a team rode together from when each rider crossed each loop (docs/team-pursuit-plan.md). It knows nothing of
/// names or storage. The team's pace is always the front of the line, so the old leader's way to the back does not show as a slow lap.
/// </summary>
public static class TeamLine
{
    /// <summary>The most a rider may be behind the rider ahead to be in the line.</summary>
    public const double GapSeconds = 1;
    public const double MinMetres = 1000;
    /// <summary>How far a rider who joins later has to stay in the line to be in it. Someone being overtaken is in it for less.</summary>
    public const double JoinMetres = MinMetres / 2;
    /// <summary>How far a distance between loops may be off the one asked for.</summary>
    internal const double MetresTolerance = 2;
    /// <summary>Slower or faster between two loops means that the riders stopped, or that the passes don't belong together.</summary>
    private const double MinSpeed = 5.5, MaxSpeed = 25;
    /// <summary>An opening lap this much slower than the usual one is from a standing start.</summary>
    private const double StandingRatio = 1.15;

    /// <summary>The stretches of <paramref name="minMetres"/> and more where at least two riders were in a line, in time order.</summary>
    public static IReadOnlyList<TeamStretch> Find(TeamTrack track, IEnumerable<TeamCrossing> crossings, double minMetres = MinMetres)
    {
        var byLoop = crossings.Where(c => track.Positions.ContainsKey(c.Loop)).ToLookup(c => c.Loop);
        var chains = byLoop.SelectMany(Chains).Where(c => c.Count > 1)
            .OrderBy(c => c[0].Time).ThenBy(c => c[0].Loop);
        var open = new List<List<TeamPass>>();
        var done = new List<List<TeamPass>>();
        foreach (var chain in chains)
        {
            var riders = chain.Select(c => c.Rider).ToHashSet();
            var best = open.Select(line => (Line: line, Metres: Advance(track, line, chain[0]), Recent: Recent(track, line)))
                .Select(l => (l.Line, l.Metres, Shared: l.Recent.Count(riders.Contains), Missing: l.Recent.Count(x => !riders.Contains(x))))
                .Where(l => l.Metres is not null && l.Shared > 1)
                .OrderByDescending(l => l.Shared).ThenBy(l => l.Missing).ThenByDescending(l => l.Line[^1].Time).FirstOrDefault();
            if (best.Line is not null) best.Line.Add(new(chain[0].Loop, best.Line[^1].Metres + best.Metres!.Value, chain, []));
            else open.Add([new(chain[0].Loop, 0, chain, [])]);
            // Nobody comes back to a line two slow laps later.
            var gone = open.Where(l => (chain[0].Time - l[^1].Time).TotalSeconds > 2 * track.LapMetres / MinSpeed).ToList();
            done.AddRange(gone);
            open.RemoveAll(gone.Contains);
        }
        var stretches = done.Concat(open).Where(l => l[^1].Metres >= minMetres - MetresTolerance).Select(l => Followed(track, byLoop, l))
            .Where(l => l.Count > 0 && l[^1].Metres >= minMetres - MetresTolerance).Select(l => new TeamStretch(l)).Where(s => s.Riders.Count > 1).ToList();
        // The back of a line that has split is a line of its own; it is already shown as the riders who left the front one.
        return stretches.Where(s => !stretches.Any(o => o != s && o.Riders.Count > s.Riders.Count && s.Riders.All(o.Riders.Contains) && o.Start <= s.Start && o.End >= s.End))
            .OrderBy(s => s.Start).ToList();
    }

    /// <summary>
    /// The passes with each rider followed from loop to loop. Somebody who is only passed is taken out, a leader who gets clear is
    /// put back in front, and so are those who dropped behind for a lap. A rider who was away has to stay in the line for a while
    /// to be in it again, so that a dropped rider who is lapped is not its leader.
    /// </summary>
    private static List<TeamPass> Followed(TeamTrack track, ILookup<Guid, TeamCrossing> byLoop, List<TeamPass> passes)
    {
        var sorted = passes.Select(p => p.Loop).Distinct().ToDictionary(l => l, l => byLoop[l].OrderBy(c => c.Time).ToList());
        // Where each rider was at each pass: seconds behind the line, less than zero ahead of it, zero in it.
        var near = new List<Dictionary<Guid, (TeamCrossing Crossing, double Offset)>>();
        var quarter = new List<double>();
        for (var i = 0; i < passes.Count; i++)
        {
            var (pass, from, to) = (passes[i], passes[Math.Max(0, i - 1)], passes[Math.Min(passes.Count - 1, i + 1)]);
            var half = (to.Time - from.Time).TotalSeconds * (track.LapMetres / 2 / (to.Metres - from.Metres));
            quarter.Add(half / 2);
            var here = pass.Line.ToDictionary(c => c.Rider, c => (c, 0.0));
            var all = sorted[pass.Loop];
            for (var at = FirstAfter(all, pass.Time.AddSeconds(-half)); at < all.Count && (all[at].Time - pass.Line[^1].Time).TotalSeconds <= half; at++)
            {
                var crossing = all[at];
                var offset = crossing.Time < pass.Time ? (crossing.Time - pass.Time).TotalSeconds : Math.Max(0, (crossing.Time - pass.Line[^1].Time).TotalSeconds);
                if (offset != 0 && (!here.TryGetValue(crossing.Rider, out var other) || Math.Abs(offset) < Math.Abs(other.Item2))) here[crossing.Rider] = (crossing, offset);
            }
            near.Add(here);
        }

        var line = passes.Select(_ => new List<TeamCrossing>()).ToList();
        var behind = passes.Select(_ => new List<TeamCrossing>()).ToList();
        var gone = passes.Select(_ => new List<TeamCrossing>()).ToList();
        foreach (var rider in passes.SelectMany(p => p.Line).Select(c => c.Rider).Distinct())
        {
            var spell = new List<int>();
            for (var i = 0; i < passes.Count; i++)
            {
                if (!near[i].TryGetValue(rider, out var now)) continue;
                if (spell.Count > 0 && !Follows(spell[^1], i, near[spell[^1]][rider].Offset, now.Offset)) Close();
                // Whoever is outside the line without having been in it is somebody else's, except where the stretch begins.
                if (spell.Count > 0 || now.Offset == 0 || Near(0, i)) spell.Add(i);
            }
            Close();

            void Close()
            {
                var inLine = spell.Where(i => near[i][rider].Offset == 0).ToList();
                // Overtaking a teammate slowly takes a lap or two. Whoever was in the line from the start had not been caught.
                if (inLine.Count >= Least(passes.Count) && (Near(0, spell[0]) && near[spell[0]][rider].Offset == 0 || passes[inLine[^1]].Metres - passes[inLine[0]].Metres >= JoinMetres - MetresTolerance))
                    foreach (var i in spell)
                    {
                        var (crossing, offset) = near[i][rider];
                        var before = inLine.LastOrDefault(x => x <= i, -1);
                        var after = inLine.FirstOrDefault(x => x >= i, -1);
                        var close = before >= 0 && Near(before, i) || after >= 0 && Near(i, after);
                        if (offset == 0 || offset < 0 && (close || before >= 0 && after >= 0)) line[i].Add(crossing);
                        else (close ? behind : gone)[i].Add(crossing);
                    }
                spell.Clear();
            }
        }
        var kept = passes.Select((pass, i) => new TeamPass(pass.Loop, pass.Metres, Ordered(line[i]), Ordered(behind[i])) { Gone = Ordered(gone[i]) })
            .Where(p => p.Line.Count > 0).ToList();
        return kept.Count == 0 ? [] : kept.Select(p => p with { Metres = p.Metres - kept[0].Metres }).ToList();

        bool Near(int from, int to) => passes[to].Metres - passes[from].Metres <= track.LapMetres + MetresTolerance;
        // Someone who is lapped jumps from half a lap behind to half a lap ahead.
        bool Follows(int from, int to, double before, double now) => (Near(from, to) || to - from <= 2) && Math.Abs(now - before) < quarter[to];
    }

    private static List<TeamCrossing> Ordered(IEnumerable<TeamCrossing> crossings) => crossings.OrderBy(c => c.Time).ThenBy(c => c.Rider).ToList();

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

    /// <summary>In the line at this many loops, a rider was in it and not only passed.</summary>
    private static int Least(int passes) => passes < 6 ? 2 : 3;

    /// <summary>The riders who were in the line more than in passing, those most in it first. Every pass has at least one of them.</summary>
    internal static IReadOnlyList<Guid> Regulars(IReadOnlyList<TeamPass> passes)
    {
        var least = Math.Max(Least(passes.Count), Math.Min(passes.Count * 0.1, 6));
        var counts = passes.SelectMany(p => p.Line).GroupBy(c => c.Rider).ToDictionary(g => g.Key, g => g.Count());
        var regulars = counts.Where(c => c.Value >= least).Select(c => c.Key).ToHashSet();
        foreach (var pass in passes)
            if (!pass.Line.Any(c => regulars.Contains(c.Rider))) regulars.UnionWith(pass.Line.Select(c => c.Rider));
        return regulars.OrderByDescending(r => counts[r]).ThenBy(r => r).ToList();
    }

    /// <summary>
    /// The passes from <paramref name="from"/> to <paramref name="to"/> with only the riders of the piece from <paramref name="first"/>
    /// to <paramref name="last"/>, so that nobody else is its front. Those who left the line earlier are back for the finish.
    /// </summary>
    private static (IReadOnlyList<Guid> Riders, IReadOnlyList<TeamPass> Passes, int First, int Last) Piece(TeamStretch stretch, int first, int last, int from, int to)
    {
        var riders = Regulars(stretch, first, last);
        var (passes, begin, end) = (new List<TeamPass>(), 0, 0);
        for (var i = from; i <= to; i++)
        {
            var pass = stretch.Passes[i];
            var line = pass.Line.Where(c => riders.Contains(c.Rider)).ToList();
            if (line.Count == 0) continue;
            var behind = pass.Behind.Where(c => riders.Contains(c.Rider)).ToList();
            var gone = pass.Gone.Where(c => riders.Contains(c.Rider)).ToList();
            if (i == first) begin = passes.Count;
            if (i == last)
            {
                end = passes.Count;
                var front = line[0].Time;
                line = Ordered(line.Concat(gone.Where(c => c.Time < front)));
                behind = Ordered(behind.Concat(gone.Where(c => c.Time >= front)));
            }
            passes.Add(pass with { Line = line, Behind = behind, Gone = gone });
        }
        return (riders, passes, begin, end);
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

    /// <summary>The distance itself when two loops lie that far apart, and the nearest whole laps on other tracks.</summary>
    private static double Possible(TeamTrack track, double metres) =>
        track.Positions.Keys.Any(a => track.Positions.Keys.Any(b => Math.Abs((metres - track.Ahead(a, b)) / track.LapMetres
            - Math.Round((metres - track.Ahead(a, b)) / track.LapMetres)) * track.LapMetres <= MetresTolerance))
            ? metres : Math.Max(1, Math.Round(metres / track.LapMetres)) * track.LapMetres;

    /// <summary>
    /// Every piece of <paramref name="metres"/> in the stretch, by where it starts. On a track whose loops never lie that far apart it
    /// is the nearest whole number of laps.
    /// </summary>
    public static IReadOnlyList<TeamWindow> Windows(TeamTrack track, TeamStretch stretch, double metres)
    {
        metres = Possible(track, metres);
        var (passes, windows, last) = (stretch.Passes, new List<TeamWindow>(), 0);
        for (var first = 0; first < passes.Count; first++)
        {
            while (last < passes.Count && passes[last].Metres - passes[first].Metres < metres - MetresTolerance) last++;
            if (last == passes.Count) break;
            if (passes[last].Metres - passes[first].Metres <= metres + MetresTolerance) windows.Add(Window(track, stretch, first, last));
        }
        return windows;
    }

    /// <summary>
    /// What has been ridden of <paramref name="metres"/> from one pass on, while the riders are still at it. The latest pass can lack riders whose
    /// time is still on its way: the front has no time then, and nobody is a new leader before the next loop agrees.
    /// </summary>
    public static TeamProgress Running(TeamTrack track, TeamStretch stretch, int first, double metres)
    {
        metres = Possible(track, metres);
        var (passes, last) = (stretch.Passes, first);
        while (last < passes.Count - 1 && passes[last].Metres - passes[first].Metres < metres - MetresTolerance) last++;
        var window = Window(track, stretch, first, last);
        var finished = window.Metres >= metres - MetresTolerance;
        // Without the finish loop's reading the distance is another one, and so is the time.
        if (!finished || window.Metres > metres + MetresTolerance) window = window with { Seconds = null };
        return new(metres, finished, Analyse(track, stretch, window));
    }

    public static TeamWindow Whole(TeamTrack track, TeamStretch stretch) => Window(track, stretch, 0, stretch.Passes.Count - 1);

    /// <summary>Who rode in the line in one piece of a stretch.</summary>
    public static IReadOnlyList<Guid> Riders(TeamStretch stretch, TeamWindow window) => Regulars(stretch, window.First, window.Last);

    private static IReadOnlyList<Guid> Regulars(TeamStretch stretch, int first, int last) => Regulars(stretch.Passes.Skip(first).Take(last - first + 1).ToList());

    private static TeamWindow Window(TeamTrack track, TeamStretch stretch, int first, int last)
    {
        var metres = stretch.Passes[last].Metres - stretch.Passes[first].Metres;
        var until = last;
        while (until + 1 < stretch.Passes.Count && stretch.Passes[until + 1].Metres - stretch.Passes[last].Metres <= track.LapMetres) until++;
        var (riders, passes, begin, end) = Piece(stretch, first, last, Math.Max(0, first - 1), until);
        // The rules time the third rider; when only two are left at the finish it is the second.
        var left = passes[end].All.Concat(end > begin ? passes[end - 1].All : []).Select(c => c.Rider).Distinct().Count();
        var timed = Math.Clamp(left, 2, 3);
        double? seconds = riders.Count > 1 && end > begin && !LeaderMissed(track, passes, begin) && Finish(passes, end, timed) is { } finish
            ? (finish - passes[begin].Time).TotalSeconds : null;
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
            ? [] : passes[other].Line.TakeWhile(c => c.Rider != first).Select(c => c.Rider).Where(x => passes[other].Gone.All(c => c.Rider != x));
        // Somebody who swung off the track is not missed.
        bool StillThere(Guid rider) => at == passes.Count - 1
            || passes.Skip(at + 1).TakeWhile(p => p.Metres - pass.Metres <= track.LapMetres).Any(p => p.All.Any(c => c.Rider == rider));
    }

    /// <summary>When the timed rider finished: null when the loop missed somebody who may have been ahead of them.</summary>
    private static DateTime? Finish(IReadOnlyList<TeamPass> passes, int last, int timed)
    {
        var finishers = passes[last].All.ToList();
        if (finishers.Count < timed) return null;
        var rider = finishers[timed - 1].Rider;
        var before = passes[last - 1].All.Select(c => c.Rider).ToList();
        var missed = before.Where(b => finishers.All(f => f.Rider != b)).ToList();
        if (missed.Count == 0) return finishers[timed - 1].Time;
        // They were behind the timed rider before, and nobody changed places since.
        var places = finishers.Select(f => before.IndexOf(f.Rider)).Where(i => i >= 0).ToList();
        var behind = before.Contains(rider) && missed.All(m => before.IndexOf(m) > before.IndexOf(rider)) && places.SequenceEqual(places.Order());
        if (behind && last + 1 < passes.Count)
        {
            var after = passes[last + 1].All.Select(c => c.Rider).ToList();
            behind = !missed.Any(m => after.Contains(m) && after.IndexOf(m) < after.IndexOf(rider));
        }
        return behind ? finishers[timed - 1].Time : null;
    }

    /// <summary>Works out one piece of a stretch: pace, turns, and each rider's place at every loop.</summary>
    public static TeamEffort Analyse(TeamTrack track, TeamStretch stretch, TeamWindow window)
    {
        var (riders, passes, first, last) = Piece(stretch, window.First, window.Last, 0, stretch.Passes.Count - 1);
        var (start, zero) = (passes[first].Time, passes[first].Metres);
        double? Seconds(int at) => LeaderMissed(track, passes, at) ? null : (passes[at].Time - start).TotalSeconds;

        var lines = Enumerable.Range(first, last - first + 1)
            .Select(at => new TeamLinePass(passes[at].Loop, passes[at].Metres - zero, Seconds(at),
                LeaderMissed(track, passes, at) ? null : passes[at].Line[0].Rider, Places(track, passes, riders, at)) { NewFront = at > first && NewFront(at) }).ToList();
        var (marks, half) = Marks(track, lines);
        var laps = marks.Where(m => m.LapSeconds is not null).ToList();
        var standing = laps.Count > 2 && laps[0].Metres <= track.LapMetres + MetresTolerance
            && laps[0].LapSeconds > StandingRatio * laps.Skip(1).Select(m => m.LapSeconds!.Value).Order().ElementAt((laps.Count - 1) / 2);
        var turns = Turns(track, passes, first, last, lines, half ? marks : [], standing);
        return new(window, start, passes[last].Time, standing, half, marks, turns,
            riders.Select(r => Rider(track, r, window, turns, lines)).OrderByDescending(r => r.FrontShare).ThenBy(r => r.Rider).ToList(), lines);

        bool NewFront(int at)
        {
            if (LeaderMissed(track, passes, at)) return false;
            var before = at - 1;
            while (before > first && LeaderMissed(track, passes, before)) before--;
            return Left(passes[before], passes[at]) || Left(passes[at], passes[before]);
        }
        static bool Left(TeamPass one, TeamPass other) => one.Line.Count > 1 && (one.Line[1].Time - one.Time).TotalSeconds > GapSeconds
            && other.All.All(c => c.Rider != one.Line[0].Rider);
    }

    private static IReadOnlyList<TeamPlace> Places(TeamTrack track, IReadOnlyList<TeamPass> passes, IReadOnlyList<Guid> riders, int at)
    {
        var pass = passes[at];
        var read = pass.All.ToList();
        var inLine = pass.Line.Count;
        var places = read.Select((c, i) => new TeamPlace(c.Rider, i < inLine ? TeamRiderState.InLine : TeamRiderState.Off,
            i == 0 ? null : (c.Time - read[i - 1].Time).TotalSeconds) { Time = c.Time }).Where(p => riders.Contains(p.Rider)).ToList();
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
        double? Since(int number, int back) => number >= back && !AnyNewFront(lines, (number - back) * step, number * step) ? times[number] - times[number - back] : null;
        return (Enumerable.Range(0, times.Length).Where(n => half || n % 2 == 0)
            .Select(n => new TeamMark(n * step, times[n], Since(n, 2), half ? Since(n, 1) : null)).ToList(), half);
    }

    private static bool AnyNewFront(IReadOnlyList<TeamLinePass> lines, double after, double until) =>
        lines.Any(l => l.NewFront && l.Metres > after + MetresTolerance && l.Metres <= until + MetresTolerance);

    private static List<TeamTurn> Turns(TeamTrack track, IReadOnlyList<TeamPass> passes, int first, int last, IReadOnlyList<TeamLinePass> lines,
        IReadOnlyList<TeamMark> halves, bool standing)
    {
        // From the start of the stretch, so that a missed reading where the piece starts does not give it the wrong leader.
        var starts = new List<(Guid Rider, int At)> { (passes[LeaderMissed(track, passes, 0) ? 1 : 0].Line[0].Rider, 0) };
        for (var at = 1; at <= last; at++)
        {
            var (leader, front) = (starts[^1].Rider, passes[at].Line[0].Rider);
            // Where the leader may have been missed, the next loop tells.
            if (front != leader && !LeaderMissed(track, passes, at) && StillAhead(track, passes, at, front, leader)) starts.Add((front, at));
        }
        var opening = starts.FindLastIndex(s => s.At <= first);
        starts.RemoveRange(0, opening);
        starts[0] = (starts[0].Rider, first);

        // Nothing is behind at the start; every later turn begins with a new leader who was.
        var behind = starts.Select((s, i) => i == 0 ? 0 : Behind(track, passes, first, s.At)).ToList();
        var paces = halves.Select(m => m.HalfLapSeconds - Enumerable.Range(0, starts.Count)
            .Where(i => m.Metres - lines[starts[i].At - first].Metres is var after && after >= -MetresTolerance && after < track.LapMetres / 2 - MetresTolerance)
            .Aggregate((double?)0, (sum, i) => sum + behind[i])).ToList();

        var turns = new List<TeamTurn>();
        for (var i = 0; i < starts.Count; i++)
        {
            var (rider, from) = starts[i];
            var to = i + 1 < starts.Count ? starts[i + 1].At : last;
            var (begin, end) = (lines[from - first], lines[to - first]);
            var metres = end.Metres - begin.Metres;
            // The last loop decided by a change at the finish line itself has no length.
            if (metres <= 0) continue;
            // The next leader ends the turn, and was behind this one all the time.
            var lap = AnyNewFront(lines, begin.Metres, end.Metres) ? null
                : (end.Seconds - begin.Seconds - (i + 1 < starts.Count ? behind[i + 1] : 0)) / metres * track.LapMetres;
            turns.Add(new(rider, begin.Metres, metres, lap, i == 0 ? null : lap - turns[^1].LapSeconds,
                i == 0 ? null : ChangeCost(halves, paces, begin.Metres, standing), i + 1 < starts.Count ? BackOn(passes, first, last, rider, to) : null));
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

    /// <summary>
    /// How far the rider who takes over at a loop was behind the old leader at the last loop, at most a lap back, that read them both.
    /// The front falls back by that much at every change, also when nobody slows down, so it is no part of anybody's pace.
    /// </summary>
    private static double? Behind(TeamTrack track, IReadOnlyList<TeamPass> passes, int first, int change)
    {
        var rider = passes[change].Line[0].Rider;
        for (var at = change - 1; at >= first && passes[change].Metres - passes[at].Metres <= track.LapMetres + MetresTolerance; at--)
        {
            var (pass, place) = (passes[at], passes[at].Line.Select(c => c.Rider).ToList().IndexOf(rider));
            if (place > 0 && !LeaderMissed(track, passes, at)) return (pass.Line[place].Time - pass.Time).TotalSeconds;
        }
        return null;
    }

    private static double? ChangeCost(IReadOnlyList<TeamMark> halves, IReadOnlyList<double?> paces, double metres, bool standing)
    {
        var at = halves.ToList().FindIndex(m => m.Metres >= metres - MetresTolerance);
        // From a standing start the first lap is slow whoever leads.
        if (at < (standing ? 4 : 2) || at + 1 >= halves.Count) return null;
        return paces[at] - (paces[at - 1] + paces[at + 1]) / 2;
    }

    /// <summary>Seconds from the rider's last time in front, before <paramref name="change"/>, until they are last in the line.</summary>
    private static double? BackOn(IReadOnlyList<TeamPass> passes, int first, int last, Guid rider, int change)
    {
        var led = change - 1;
        while (led > first && passes[led].Line[0].Rider != rider) led--;
        for (var at = change; at <= last && passes[at].Line[0].Rider != rider; at++)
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
        return new(rider, window.Metres > 0 ? own.Sum(t => t.Metres) / window.Metres : 0, timed.Count == 0 ? null : timed.Sum(t => t.LapSeconds!.Value * t.Metres) / timed.Sum(t => t.Metres),
            gaps.Count == 0 ? null : gaps.Average(), left, places.Count(p => p.Place.State == TeamRiderState.NotTimed));
    }
}
