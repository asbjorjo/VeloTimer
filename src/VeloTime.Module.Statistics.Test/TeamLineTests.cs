using VeloTime.Module.Statistics.Service.Pacing;

namespace VeloTime.Module.Statistics.Test;

/// <summary>What decides that the pacing of a team pursuit is right (docs/team-pursuit-plan.md "Tests that decide it works").</summary>
public sealed class TeamLineTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc);
    private static readonly Guid Red = Id(1), Finish = Id(2), Green = Id(3), A = Id(11), B = Id(12), C = Id(13), D = Id(14), E = Id(15);
    private const double Gap = 0.15;
    private static readonly TeamTrack Track = new(250, new Dictionary<Guid, double> { [Red] = 0, [Finish] = 60, [Green] = 125 });

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    private static Guid Loop(int pass) => (pass % 3) switch { 0 => Red, 1 => Finish, _ => Green };
    private static double Metres(int pass) => pass / 3 * 250 + (pass % 3) switch { 0 => 0, 1 => 60, _ => 125 };

    /// <summary>
    /// Riders in the order given by <paramref name="line"/> at every loop, each at an even <paramref name="lap"/> seconds a lap. Whoever
    /// takes over keeps their speed, so the front falls back by their gap.
    /// </summary>
    private static List<TeamCrossing> Ride(int passes, Func<int, Guid[]> line, double lap = 16, double gap = Gap, DateTime? start = null)
    {
        var (crossings, back) = (new List<TeamCrossing>(), 0.0);
        for (var pass = 0; pass < passes; pass++)
        {
            var riders = line(pass);
            if (pass > 0) back += Array.IndexOf(line(pass - 1), riders[0]) * gap;
            crossings.AddRange(riders.Select((rider, place) => new TeamCrossing(rider, Loop(pass), (start ?? Start).AddSeconds(Metres(pass) / 250 * lap + back + place * gap))));
        }
        return crossings;
    }

    /// <summary>A leads a lap and a half (to 375 m), then B two laps, then C.</summary>
    private static Guid[] Rotation(int pass) => Metres(pass) switch { < 375 => [A, B, C, D], < 875 => [B, C, D, A], _ => [C, D, A, B] };

    /// <summary>16 laps: 48 passes and the finish.</summary>
    private const int Passes = 49;

    private static TeamEffort Analyse(List<TeamCrossing> crossings, double metres = 4000)
    {
        var stretch = Assert.Single(TeamLine.Find(Track, crossings));
        return TeamLine.Analyse(Track, stretch, Assert.IsType<TeamWindow>(TeamLine.Fastest(Track, stretch, metres)));
    }

    [Fact]
    public void Four_riders_give_the_order_the_turns_and_the_time_of_the_third()
    {
        var effort = Analyse(Ride(Passes, Rotation));

        Assert.Equal((4000, 3), (effort.Window.Metres, effort.Window.TimedRider));
        // First over the start to third over the finish, who was fourth behind the first two leaders.
        Assert.Equal(16 * 16 + 4 * Gap, effort.Window.Seconds!.Value, 3);
        Assert.Equal([(A, 0, 375), (B, 375, 500), (C, 875, 3125)], effort.Turns.Select(t => (t.Rider, t.StartMetres, t.Metres)));
        Assert.All(effort.Turns, t => Assert.Equal(16, t.LapSeconds!.Value, 3));
        // The line keeps its speed through the changes, so they cost nothing. The front falls back by a wheel at each.
        Assert.True(effort.HalfLaps);
        Assert.False(effort.Standing);
        Assert.All(effort.Marks.Skip(1), m => Assert.Equal(m.Metres is 375 or 875 ? 8 + Gap : 8, m.HalfLapSeconds!.Value, 3));
        Assert.All(effort.Marks.Skip(2), m => Assert.Equal(m.Metres is 375 or 500 or 875 or 1000 ? 16 + Gap : 16, m.LapSeconds!.Value, 3));
        Assert.All(effort.Turns.Skip(1), t => Assert.Equal(0, t.ChangeCost!.Value, 3));
        // A last led at 310 m, and was at the back of the line at 375 m.
        Assert.Equal(65 / 250.0 * 16 + 4 * Gap, effort.Turns[0].BackOnSeconds!.Value, 3);
        Assert.Null(effort.Turns[^1].BackOnSeconds);
        Assert.Equal([(C, 0.78125), (B, 0.125), (A, 0.09375), (D, 0)], effort.Riders.Select(r => (r.Rider, r.FrontShare)));
        Assert.All(effort.Riders, r => Assert.Equal((Gap, null, 0), (Math.Round(r.AverageGap!.Value, 3), r.LeftAtMetres, r.NotTimed)));
        Assert.Equal([A, B, C, D], effort.Passes[0].Places.Select(p => p.Rider));
    }

    [Fact]
    public void One_missing_reading_is_never_a_change_wherever_it_is()
    {
        var whole = Ride(Passes, Rotation);
        var expected = Analyse(whole).Turns.Select(t => (t.Rider, t.StartMetres)).ToList();
        for (var missing = 0; missing < whole.Count; missing++)
        {
            var stretch = Assert.Single(TeamLine.Find(Track, whole.Where((_, i) => i != missing)));
            var effort = TeamLine.Analyse(Track, stretch, TeamLine.Whole(Track, stretch));
            var turns = effort.Turns.Select(t => (t.Rider, t.StartMetres)).ToList();
            Assert.Equal(expected.Select(t => t.Rider), turns.Select(t => t.Rider));
            // Without the first reading of a new leader the change is seen a loop later at most.
            Assert.All(expected.Zip(turns), pair => Assert.InRange(pair.Second.StartMetres - pair.First.StartMetres, 0, 125));
        }
    }

    [Fact]
    public void A_missed_leader_is_not_timed_and_leaves_no_false_pace()
    {
        // Pass 6 is Red after two laps, while B leads.
        var crossings = Ride(Passes, Rotation).Where(c => !(c.Rider == B && c.Loop == Red && Math.Abs((c.Time - Start).TotalSeconds - 32 - Gap) < 0.01)).ToList();
        var effort = Analyse(crossings);

        var pass = effort.Passes.Single(p => p.Metres == 500);
        Assert.Equal((null, null), (pass.Seconds, pass.Leader));
        Assert.Equal([(C, TeamRiderState.InLine), (D, TeamRiderState.InLine), (A, TeamRiderState.InLine), (B, TeamRiderState.NotTimed)],
            pass.Places.Select(p => (p.Rider, p.State)));
        Assert.Equal([500, 625, 750], effort.Marks.Where(m => m.LapSeconds is null && m.Metres >= 250 || m.HalfLapSeconds is null && m.Metres > 0).Select(m => m.Metres));
        Assert.Equal(1, effort.Riders.Single(r => r.Rider == B).NotTimed);
    }

    [Fact]
    public void A_surge_at_the_change_shows_as_its_cost()
    {
        // B took over between 375 and 500 m, and that half lap was half a second slower.
        var change = Analyse(Ride(Passes, pass => Metres(pass) < 500 ? [A, B, C, D] : [B, C, D, A])
            .Select(c => (c.Time - Start).TotalSeconds >= 31.9 ? c with { Time = c.Time.AddSeconds(0.5) } : c).ToList()).Turns[1];
        Assert.Equal(500, change.StartMetres);
        Assert.Equal(0.5, change.ChangeCost!.Value, 3);
    }

    [Fact]
    public void Turns_of_any_length_at_the_same_speed_have_the_same_pace()
    {
        // Half a lap, a lap, a lap and a half, and round again.
        Guid[][] orders = [[A, B, C, D], [B, C, D, A], [C, D, A, B], [D, A, B, C]];
        var effort = Analyse(Ride(Passes, pass => orders[(Metres(pass) % 750) switch { < 125 => 0, < 375 => 1, _ => 2 }]));
        Assert.True(effort.Turns.Count > 12);
        Assert.All(effort.Turns, t => Assert.Equal(16, t.LapSeconds!.Value, 3));
        Assert.All(effort.Turns.Where(t => t.ChangeCost is not null), t => Assert.Equal(0, t.ChangeCost!.Value, 3));
    }

    [Fact]
    public void The_fourth_rider_leaves_the_line_and_the_third_still_stops_the_clock()
    {
        // From 3000 m D is 3 s behind, and at the finish the third rider is 1.4 s behind the second.
        var crossings = Ride(Passes, _ => [A, B, C, D]).Select(c => (c.Time - Start).TotalSeconds switch
        {
            var s when c.Rider == D && s > 191 => c with { Time = c.Time.AddSeconds(3) },
            var s when c.Rider == C && s > 255 => c with { Time = c.Time.AddSeconds(1.4) },
            _ => c
        }).ToList();
        var effort = Analyse(crossings);
        Assert.Equal(256 + 2 * Gap + 1.4, effort.Window.Seconds!.Value, 3);
        Assert.Equal(3000, effort.Riders.Single(r => r.Rider == D).LeftAtMetres);
        // Spreading out for the finish line is not leaving the line.
        Assert.Null(effort.Riders.Single(r => r.Rider == C).LeftAtMetres);
        Assert.Equal(TeamRiderState.Off, effort.Passes[^1].Places.Single(p => p.Rider == D).State);
    }

    [Fact]
    public void A_pair_is_timed_on_the_second_and_so_is_a_team_down_to_two()
    {
        var pair = Analyse(Ride(Passes, _ => [A, B]));
        Assert.Equal((2, 256.15), (pair.Window.TimedRider, Math.Round(pair.Window.Seconds!.Value, 3)));
        var down = Analyse(Ride(Passes, pass => pass < 20 ? [A, B, C] : [A, B]));
        Assert.Equal((2, 256.15), (down.Window.TimedRider, Math.Round(down.Window.Seconds!.Value, 3)));
        Assert.Equal(TeamRiderState.Away, down.Passes[^1].Places.Single(p => p.Rider == C).State);
    }

    [Fact]
    public void A_finish_without_the_third_reading_has_no_time()
    {
        var crossings = Ride(Passes, _ => [A, B, C, D]);
        var stretch = Assert.Single(TeamLine.Find(Track, crossings.Where(c => !(c.Rider == C && (c.Time - Start).TotalSeconds > 255))));
        Assert.Null(TeamLine.Whole(Track, stretch).Seconds);
    }

    [Fact]
    public void The_fastest_part_is_found_in_a_longer_ride_and_a_standing_start_is_told()
    {
        // Six easy laps in a line, then 4000 m at 16 s, then six easy laps.
        double Time(double metres) => metres < 1500 ? metres / 250 * 24 : metres < 5500 ? 144 + (metres - 1500) / 250 * 16 : 400 + (metres - 5500) / 250 * 24;
        var crossings = Enumerable.Range(0, 85).SelectMany(pass => new[] { A, B, C, D }
            .Select((r, i) => new TeamCrossing(r, Loop(pass), Start.AddSeconds(Time(Metres(pass)) + i * Gap)))).ToList();
        var effort = Analyse(crossings);
        Assert.Equal(Start.AddSeconds(144), effort.Start);
        Assert.Equal(256.3, effort.Window.Seconds!.Value, 3);
        Assert.False(effort.Standing);

        var standing = Analyse(Ride(Passes, _ => [A, B, C, D]).Select(c => (c.Time - Start).TotalSeconds > 1 ? c with { Time = c.Time.AddSeconds(5) } : c).ToList());
        Assert.True(standing.Standing);
    }

    [Fact]
    public void Riders_apart_or_together_too_briefly_give_nothing()
    {
        Assert.Empty(TeamLine.Find(Track, Ride(Passes, _ => [A, B, C, D], gap: 1.2)));
        Assert.Empty(TeamLine.Find(Track, Ride(12, _ => [A, B])));
        Assert.Empty(TeamLine.Find(Track, Ride(Passes, _ => [A])));
        // A pause of five minutes makes two stretches.
        Assert.Equal(2, TeamLine.Find(Track, Ride(Passes, Rotation).Concat(Ride(Passes, Rotation, start: Start.AddMinutes(10)))).Count);
    }

    [Fact]
    public void A_track_without_opposite_loops_has_whole_laps_only()
    {
        var track = new TeamTrack(250, new Dictionary<Guid, double> { [Red] = 0, [Finish] = 60 });
        var stretch = Assert.Single(TeamLine.Find(track, Ride(Passes, Rotation)));
        var effort = TeamLine.Analyse(track, stretch, TeamLine.Fastest(track, stretch, 4000)!);
        Assert.False(effort.HalfLaps);
        Assert.Equal(17, effort.Marks.Count);
        Assert.All(effort.Marks, m => Assert.Null(m.HalfLapSeconds));
        Assert.All(effort.Turns, t => Assert.Null(t.ChangeCost));
    }

    /// <summary>One more rider, <paramref name="offset"/> seconds after the front of the line, at the passes where it is not null.</summary>
    private static IEnumerable<TeamCrossing> Other(Guid rider, Func<int, double?> offset) => Enumerable.Range(0, Passes)
        .Where(pass => offset(pass) is not null).Select(pass => new TeamCrossing(rider, Loop(pass), Start.AddSeconds(Metres(pass) / 250 * 16 + offset(pass)!.Value)));

    [Theory]
    [InlineData(24, 24)]
    [InlineData(24, 25)]
    [InlineData(24, 28)]
    [InlineData(47, 48)]
    public void A_teammate_who_is_overtaken_is_not_the_front(int from, int to)
    {
        var line = Ride(Passes, _ => [A, B, C, D]);
        // Caught slowly, half a second ahead at the loops asked for, and then left behind.
        var effort = Analyse([.. line, .. Other(E, pass => pass < from ? (pass - from) * 0.7 - 0.5 : pass <= to ? -0.5 : (pass - to) * 0.9 + 0.8)]);
        Assert.Equal([A, B, C, D], effort.Riders.Select(r => r.Rider).Order());
        Assert.Equal((A, 4000), (Assert.Single(effort.Turns).Rider, effort.Turns[0].Metres));
        Assert.All(effort.Marks.Skip(1), m => Assert.Equal(8, m.HalfLapSeconds!.Value, 3));
        Assert.Equal(256.3, effort.Window.Seconds!.Value, 3);
    }

    [Fact]
    public void A_slower_teammate_who_is_caught_in_the_first_lap_does_not_start_the_clock()
    {
        // E rides 20 s laps and is 5 s ahead at the start.
        var effort = Analyse([.. Ride(Passes, _ => [A, B, C, D]), .. Other(E, pass => Metres(pass) / 250 * 4 - 5)]);
        Assert.Equal([A, B, C, D], effort.Riders.Select(r => r.Rider).Order());
        Assert.Equal(256.3, effort.Window.Seconds!.Value, 3);
        Assert.Equal(A, Assert.Single(effort.Turns).Rider);
        Assert.All(effort.Marks.Skip(1), m => Assert.Equal(8, m.HalfLapSeconds!.Value, 3));
    }

    [Fact]
    public void A_dropped_rider_who_is_lapped_does_not_finish_first()
    {
        // D leaves at 3000 m (pass 36), is half a lap behind six passes later, and 0.6 s ahead of A at the finish.
        var crossings = Ride(Passes, pass => pass < 36 ? [A, B, C, D] : [A, B, C])
            .Concat(Other(D, pass => pass < 36 ? null : pass < 42 ? 1.6 + (pass - 36) * 1.2 : -0.6 - (48 - pass) * 1.2)).ToList();
        var effort = Analyse(crossings);
        Assert.Equal(256.3, effort.Window.Seconds!.Value, 3);
        var d = effort.Riders.Single(r => r.Rider == D);
        Assert.Equal((3000, 0), (d.LeftAtMetres, d.NotTimed));
        Assert.Equal(A, Assert.Single(effort.Turns).Rider);
        // Shown for a lap after leaving, and no longer.
        Assert.Equal([3000, 3060, 3125], effort.Passes.Where(p => p.Places.Single(x => x.Rider == D).State == TeamRiderState.Off).Select(p => p.Metres));
    }

    [Theory]
    [InlineData(12, 16)]
    [InlineData(0, 2)]
    [InlineData(10, 25)]
    public void A_leader_who_gets_clear_and_comes_back_is_still_the_front(int from, int until)
    {
        var crossings = Ride(Passes, _ => [A, B, C, D]).Select((c, i) => c.Rider == A || i / 4 < from || i / 4 >= until ? c : c with { Time = c.Time.AddSeconds(1.1) }).ToList();
        var effort = Analyse(crossings);
        Assert.Equal((A, 4000), (Assert.Single(effort.Turns).Rider, effort.Turns[0].Metres));
        Assert.All(effort.Riders, r => Assert.Equal(0, r.NotTimed));
        Assert.All(effort.Marks.Skip(1), m => Assert.Equal(8, m.HalfLapSeconds!.Value, 3));
        Assert.Equal(1.25, effort.Passes[from].Places[1].Gap!.Value, 3);
    }

    [Fact]
    public void A_leader_who_rides_away_gives_the_others_no_false_pace()
    {
        // A is clear from 3000 m to the finish.
        var effort = Analyse(Ride(Passes, _ => [A, B, C, D]).Select((c, i) => c.Rider == A || i < 36 * 4 ? c : c with { Time = c.Time.AddSeconds(1.5) }).ToList());
        Assert.Equal([A, B], effort.Turns.Select(t => t.Rider));
        Assert.All(effort.Marks.Where(m => m.HalfLapSeconds is not null), m => Assert.Equal(8, m.HalfLapSeconds!.Value, 3));
        Assert.All(effort.Turns.Where(t => t.LapSeconds is not null), t => Assert.Equal(16, t.LapSeconds!.Value, 3));
        // A still finished first, so C is the third.
        Assert.Equal(256 + 1.5 + 2 * Gap, effort.Window.Seconds!.Value, 3);
    }

    [Fact]
    public void A_rider_who_left_is_shown_for_a_lap_and_again_only_if_they_decide_the_time()
    {
        var crossings = Ride(Passes, pass => [A, B, C]).Select((c, i) => c.Rider == C && i / 3 >= 12 ? c with { Time = c.Time.AddSeconds(3) } : c).ToList();
        var effort = Analyse(crossings);
        var shown = effort.Passes.Where(p => p.Places.Single(x => x.Rider == C) is { State: TeamRiderState.Off, Gap: not null }).Select(p => p.Metres).ToList();
        Assert.Equal([1000, 1060, 1125, 4000], shown);
        Assert.Equal((3, 256 + 3 + 2 * Gap), (effort.Window.TimedRider, Math.Round(effort.Window.Seconds!.Value, 3)));
    }

    [Fact]
    public void One_missing_reading_never_gives_a_wrong_time_when_the_order_changes_at_the_end()
    {
        var whole = Ride(Passes, pass => pass < 48 ? [A, B, C, D] : [B, C, D, A]);
        for (var missing = 0; missing < whole.Count; missing++)
        {
            var stretch = Assert.Single(TeamLine.Find(Track, whole.Where((_, i) => i != missing)));
            if (TeamLine.Whole(Track, stretch).Seconds is { } seconds) Assert.Equal(256 + 3 * Gap, seconds, 3);
        }
    }

    [Fact]
    public void An_effort_under_way_shows_what_is_ridden_and_never_a_turn_that_turns_out_wrong()
    {
        var whole = Ride(Passes, Rotation);
        var turns = Analyse(whole).Turns.Select(t => (t.Rider, t.StartMetres)).ToList();
        // From 500 m on, after every single reading.
        for (var read = 26; read <= whole.Count; read++)
        {
            var stretch = Assert.Single(TeamLine.Find(Track, whole.Take(read), TeamLine.JoinMetres));
            var progress = TeamLine.Running(Track, stretch, 0, 4000);
            Assert.Equal(4000, progress.Metres);
            Assert.Equal(progress.Effort.Turns.Select(t => (t.Rider, t.StartMetres)), turns.Take(progress.Effort.Turns.Count));
            Assert.All(progress.Effort.Marks.Where(m => m.HalfLapSeconds is not null && m.Metres is not (375 or 875)), m => Assert.Equal(8, m.HalfLapSeconds!.Value, 3));
            if (!progress.Finished) Assert.Null(progress.Effort.Window.Seconds);
            else if (progress.Effort.Window.Seconds is { } seconds) Assert.Equal(256 + 4 * Gap, seconds, 3);
        }
        Assert.Equal(256 + 4 * Gap, TeamLine.Running(Track, Assert.Single(TeamLine.Find(Track, whole)), 0, 4000).Effort.Window.Seconds!.Value, 3);
    }

    [Fact]
    public void Five_hundred_metres_is_enough_to_show_an_effort_under_way()
    {
        Assert.Empty(TeamLine.Find(Track, Ride(6, _ => [A, B, C]), TeamLine.JoinMetres));
        Assert.Single(TeamLine.Find(Track, Ride(7, _ => [A, B, C]), TeamLine.JoinMetres));
        Assert.Empty(TeamLine.Find(Track, Ride(12, _ => [A, B, C])));
    }

    [Fact]
    public void A_flying_start_counts_from_the_loop_given_and_a_missed_finish_gives_no_time()
    {
        var ride = Ride(Passes + 6, _ => [A, B, C]);
        var stretch = Assert.Single(TeamLine.Find(Track, ride));
        var progress = TeamLine.Running(Track, stretch, 4, 4000);
        Assert.True(progress.Finished);
        Assert.Equal((256 + 2 * Gap, 4000), (Math.Round(progress.Effort.Window.Seconds!.Value, 3), progress.Effort.Window.Metres));
        // The loop did not read anyone at the finish.
        var missed = Assert.Single(TeamLine.Find(Track, ride.Where((_, i) => i / 3 != 4 + 48)));
        progress = TeamLine.Running(Track, missed, 4, 4000);
        Assert.True(progress.Finished);
        Assert.Null(progress.Effort.Window.Seconds);
    }

    [Fact]
    public void A_track_without_loops_the_distance_apart_uses_the_nearest_laps()
    {
        var track = new TeamTrack(390, new Dictionary<Guid, double> { [Red] = 0 });
        var crossings = Enumerable.Range(0, 13).SelectMany(lap => new[] { A, B, C }.Select((r, i) => new TeamCrossing(r, Red, Start.AddSeconds(lap * 26 + i * Gap))));
        var stretch = Assert.Single(TeamLine.Find(track, crossings));
        Assert.Equal([3900, 3120, 1950, 1170], new[] { 4000, 3000, 2000, 1000 }.Select(d => TeamLine.Fastest(track, stretch, d)!.Metres));
    }

    [Fact]
    public void The_track_is_read_from_rides_between_its_loops()
    {
        var track = TeamTrack.From([(Red, Finish, 60, 250), (Finish, Green, 65, 250), (Green, Red, 125, 250), (Red, Red, 250, 250), (Red, Finish, 80, 333)])!;
        Assert.Equal(250, track.LapMetres);
        Assert.Equal((60, 125, 125, 250), (track.Ahead(Red, Finish), track.Ahead(Red, Green), track.Ahead(Green, Red), track.Ahead(Finish, Finish)));
        Assert.Null(TeamTrack.From([(Red, Finish, 60, null)]));
    }

    /// <summary>Watts once a second on the loops' clock, for a rider who starts at <see cref="Start"/>.</summary>
    private static List<(DateTime Time, int Watts)> Power(Func<double, int?> watts) => Enumerable.Range(-5, 280)
        .Where(second => watts(second) is not null).Select(second => (Start.AddSeconds(second), watts(second)!.Value)).ToList();

    [Fact]
    public void Power_in_front_and_in_the_line_leaves_out_where_the_rider_changes_place()
    {
        var effort = Analyse(Ride(Passes, Rotation));
        // A leads for 24 s, the last loop read in front after 19.8 s, and is fourth from 375 m, then third from 875 m.
        var power = TeamPower.Of(effort, A, Power(t => t <= 20 ? 480 : t <= 24 ? 1000 : t <= 56 ? 300 : 320))!;
        Assert.Equal(480, power.Front!.Value, 3);
        Assert.Equal([480, null, null], power.Turns);
        Assert.Equal([3, 4], power.Places.Select(p => p.Place));
        Assert.Equal((320, 300), (Math.Round(power.Places[0].Watts), Math.Round(power.Places[1].Watts)));
        Assert.InRange(power.Line!.Value, 315, 320);
        // The change counts for the whole only.
        Assert.InRange(power.Average, 340, 360);
        // D never leads.
        var last = TeamPower.Of(effort, D, Power(_ => 290))!;
        Assert.Equal((290, null, 290), ((int)last.Average, last.Front, (int)last.Line!));
    }

    [Fact]
    public void Power_with_holes_or_without_a_known_place_gives_no_figure_for_them()
    {
        var effort = Analyse(Ride(Passes, Rotation));
        Assert.Null(TeamPower.Of(effort, A, []));
        // Recorded only from 100 s on: nothing is known of the turn in front.
        var late = TeamPower.Of(effort, A, Power(t => t >= 100 ? 300 : null))!;
        Assert.Equal((null, 300), (late.Front, late.Line));
        // D is missed for a while, where A seems a place further up: those pieces count for the line but for no place.
        var crossings = Ride(Passes, Rotation);
        var missed = Analyse(crossings.Where(c => !(c.Rider == D && c.Time > Start.AddSeconds(30) && c.Time < Start.AddSeconds(40))).ToList());
        // Fourth at 300 W; the pieces where A only seems third have 400 W.
        var places = TeamPower.Of(missed, A, Power(t => t is > 24 and <= 40 ? 400 : 300))!.Places;
        Assert.Equal([(3, 300), (4, 300)], places.Select(p => (p.Place, Math.Round(p.Watts))));
    }
}
