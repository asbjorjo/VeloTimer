using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// What a riding team rode together, and its pacing (docs/team-pursuit-plan.md, api/team-efforts-contract.md). Worked out on
/// every read from the riders' samples; only the times a team aims for, and its names and notes, are stored. Open to the people in the team, as Access has them, and not to
/// personal access tokens. A rider's times count from the day they joined, and only what was ridden in a line leaves here.
/// </summary>
internal static class TeamEffortEndpoints
{
    /// <summary>A rider's sessions belong to one ride of the team when they are at most this far apart.</summary>
    private static readonly TimeSpan SessionReach = TimeSpan.FromMinutes(1);
    /// <summary>A ride that crosses the edge of the period is read whole, so that it looks the same whatever period is asked for.</summary>
    private static readonly TimeSpan RideReach = TimeSpan.FromHours(12);
    /// <summary>Somebody else counts as riding in the line when they were in it at this many loops; once or twice is overtaking.</summary>
    private const int OthersLoops = 3;

    internal static void MapTeamEffortEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var teams = endpoints.MapGroup("/teams/{teamId:guid}/efforts").RequireAuthorization().WithTags(["TeamEfforts"]);
        teams.MapGet("", List).WithName("ListTeamEfforts")
            .WithSummary($"List what the riders of a riding team rode together in a period of at most {TeamEffortLimits.MaxDays} days, the fastest first (anyone in the team)")
            .Produces<TeamEffortsDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        teams.MapGet("/detail", Get).WithName("GetTeamEffort")
            .WithSummary("Get the pacing of one effort of a riding team: laps, turns in front, and the line at every loop (anyone in the team)")
            .Produces<TeamEffortDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        teams.MapPut("/note", SaveNote).WithName("SaveTeamEffortNote")
            .WithSummary("Name what a riding team rode together at a time and write a note about it; empty removes them (anyone in the team)")
            .Produces<TeamEffortNoteDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var targets = endpoints.MapGroup("/teams/{teamId:guid}/targets").RequireAuthorization().WithTags(["TeamEfforts"]);
        targets.MapGet("", ListTargets).WithName("ListTeamTargets")
            .WithSummary("List the times a riding team aims for, the longest distance first (anyone in the team)")
            .Produces<List<TeamTargetDTO>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        targets.MapPut("/{metres:int}", SaveTarget).WithName("SaveTeamTarget")
            .WithSummary("Set the time a riding team aims for over a distance (anyone in the team)")
            .Produces<TeamTargetDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        targets.MapDelete("/{metres:int}", DeleteTarget).WithName("DeleteTeamTarget")
            .WithSummary("Remove the time a riding team aims for over a distance (anyone in the team)")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<Results<Ok<List<TeamTargetDTO>>, NotFound, ProblemHttpResult>> ListTargets(Guid teamId, HttpContext http,
        IRidingTeamReader teams, StatisticsDbContext storage, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();
        return TypedResults.Ok(await storage.Set<TeamTarget>().AsNoTracking().Where(t => t.TeamId == teamId).OrderByDescending(t => t.Metres)
            .Select(t => new TeamTargetDTO(t.Metres, t.Seconds, t.OpeningLapSeconds)).ToListAsync(cancellationToken));
    }

    private static async Task<Results<Ok<TeamTargetDTO>, NotFound, ValidationProblem, ProblemHttpResult>> SaveTarget(Guid teamId, int metres,
        SaveTeamTargetRequest request, HttpContext http, IRidingTeamReader teams, StatisticsDbContext storage, ILogger<IRidingTeamReader> logger,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TeamEffortLimits.IsTarget(metres, request.Seconds, request.OpeningLapSeconds))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["seconds"] = [$"Use a distance of {string.Join(", ", TeamEffortLimits.Distances)} m, a time that gives {TeamEffortLimits.MinTargetSpeed}-{TeamEffortLimits.MaxTargetSpeed} m/s, and an opening lap from {TeamEffortLimits.MinOpeningLapSeconds} s to half of the time."]
            });
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();
        if (await UpdateAsync() == 0)
        {
            storage.Add(new TeamTarget { TeamId = teamId, Metres = metres, Seconds = request.Seconds, OpeningLapSeconds = request.OpeningLapSeconds });
            try { await storage.SaveChangesAsync(cancellationToken); }
            // Somebody else in the team set it at the same time: the last one counts.
            catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested) { if (await UpdateAsync() == 0) throw; }
        }
        return TypedResults.Ok(new TeamTargetDTO(metres, request.Seconds, request.OpeningLapSeconds));

        Task<int> UpdateAsync() => storage.Set<TeamTarget>().Where(t => t.TeamId == teamId && t.Metres == metres).ExecuteUpdateAsync(set => set
            .SetProperty(t => t.Seconds, request.Seconds).SetProperty(t => t.OpeningLapSeconds, request.OpeningLapSeconds), cancellationToken);
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteTarget(Guid teamId, int metres, IRidingTeamReader teams,
        StatisticsDbContext storage, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();
        await storage.Set<TeamTarget>().Where(t => t.TeamId == teamId && t.Metres == metres).ExecuteDeleteAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<TeamEffortsDTO>, NotFound, ValidationProblem, ProblemHttpResult>> List(
        Guid teamId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, [FromQuery] int? metres, HttpContext http, IRidingTeamReader teams,
        StatisticsDbContext storage, FacilityGate gate, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (to <= from || to - from > TimeSpan.FromDays(TeamEffortLimits.MaxDays) + TimeSpan.FromHours(1)) // a day of the clock change has 25 hours
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["to"] = [$"Use a period of at most {TeamEffortLimits.MaxDays} days."]
            });
        if (metres is { } asked && !TeamEffortLimits.Distances.Contains(asked)) return WrongDistance("the longest of them that fits");
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();

        var scope = await gate.ScopeAsync(cancellationToken);
        var (start, end) = (from.UtcDateTime, to.UtcDateTime);
        var efforts = new List<TeamEffortSummaryDTO>();
        IReadOnlyList<int> distances = metres is { } only ? [only] : TeamEffortLimits.Distances;
        var notes = await NotesAsync(storage, teamId, Moved(start, -RideReach.TotalSeconds), Moved(end, RideReach.TotalSeconds), cancellationToken);
        foreach (var ride in await RidesAsync(storage, gate, team, start, end, cancellationToken))
        {
            if (!scope.Allows(ride.FacilityId) || await LineAsync(storage, ride, cancellationToken) is not { Track: { } track } line) continue;
            foreach (var stretch in line.Stretches)
            {
                var window = distances.Select(d => TeamLine.Fastest(track, stretch, d)).FirstOrDefault(w => w is not null);
                if (window is null) continue;
                var at = stretch.Passes[window.First].Time;
                if (at < start || at >= end) continue;
                efforts.Add(new(RiderSessionEndpoints.Utc(at), window.Metres, window.Seconds!.Value, window.TimedRider,
                    window.Seconds.Value / window.Metres * track.LapMetres, ride.FacilityId, TeamLine.Riders(stretch, window), stretch.Metres,
                    About(notes, stretch, line.Stretches).FirstOrDefault()?.Name));
            }
        }
        return TypedResults.Ok(new TeamEffortsDTO(efforts.OrderBy(e => e.Seconds / e.DistanceMetres).ThenBy(e => e.Start)
            .Take(TeamEffortLimits.MaxListed).ToList(), efforts.Count > TeamEffortLimits.MaxListed));
    }

    private static async Task<Results<Ok<TeamEffortDTO>, NotFound, ValidationProblem, ProblemHttpResult>> Get(
        Guid teamId, [FromQuery] DateTimeOffset start, [FromQuery] int? metres, HttpContext http, IRidingTeamReader teams,
        StatisticsDbContext storage, FacilityGate gate, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (metres is { } asked && !TeamEffortLimits.Distances.Contains(asked)) return WrongDistance("the whole stretch");
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();

        if (await FindAsync(storage, gate, team, start.UtcDateTime, metres, cancellationToken) is not { } effort) return TypedResults.NotFound();
        if (!(await gate.ScopeAsync(cancellationToken)).Allows(effort.Ride.FacilityId)) return FacilityInactive.Problem();
        var note = About(await NotesAsync(storage, teamId, effort.Stretch.Start, effort.Stretch.End, cancellationToken), effort.Stretch, effort.Stretches).FirstOrDefault();
        var sharing = team.People.Where(p => p.SharesPower && p.Role == RidingTeamRoles.Rider).Select(p => p.UserId).ToHashSet();
        var shown = team.People.Where(p => p.IsMe).Select(p => p.UserId).Concat(sharing).ToHashSet();
        return TypedResults.Ok(((await DetailAsync(storage, effort.Ride, effort.Track, effort.Rows, effort.Stretch, effort.Window, metres, cancellationToken))
            with { Name = note?.Name, Note = note?.Note }).With(
                await TeamEffortPower.ReadAsync(storage, TeamLine.Analyse(effort.Track, effort.Stretch, effort.Window),
                    effort.Ride.Parts.Select(p => (p.Rider, p.Session)), shown, cancellationToken), sharing));
    }

    /// <summary>The name and note are of the stretch, so every effort in it has the same.</summary>
    private static async Task<Results<Ok<TeamEffortNoteDTO>, NotFound, UnauthorizedHttpResult, ValidationProblem, ProblemHttpResult>> SaveNote(
        Guid teamId, [FromQuery] DateTimeOffset start, [FromQuery] int? metres, TeamEffortNoteDTO request, HttpContext http, IRidingTeamReader teams,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, ILogger<IRidingTeamReader> logger, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (RiderSessionEndpoints.Rider(http.User) is not { } writer) return TypedResults.Unauthorized();
        if (metres is { } asked && !TeamEffortLimits.Distances.Contains(asked)) return WrongDistance("the whole stretch");
        var (name, note) = (Text(request.Name), Text(request.Note));
        if (name?.Length > TeamEffortLimits.MaxNameLength || note?.Length > TeamEffortLimits.MaxNoteLength || name?.Any(char.IsControl) == true || note?.Contains('\0') == true)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["name"] = [$"Use a name of one line and at most {TeamEffortLimits.MaxNameLength} characters, and a note of at most {TeamEffortLimits.MaxNoteLength}."]
            });
        var (team, unavailable) = await TeamAsync(teams, teamId, logger, cancellationToken);
        if (unavailable is not null) return unavailable;
        if (team is null) return TypedResults.NotFound();
        if (await FindAsync(storage, gate, team, start.UtcDateTime, metres, cancellationToken) is not { } effort) return TypedResults.NotFound();
        if (!(await gate.ScopeAsync(cancellationToken)).Allows(effort.Ride.FacilityId)) return FacilityInactive.Problem();

        // Somebody writing at the same moment can leave two; the newest is shown, and the next save clears both.
        var stretch = effort.Stretch;
        var old = About(await NotesAsync(storage, teamId, stretch.Start, stretch.End, cancellationToken), stretch, effort.Stretches).Select(n => n.Id).ToList();
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await storage.Set<TeamEffortNote>().Where(n => old.Contains(n.Id)).ExecuteDeleteAsync(cancellationToken);
        if (name is not null || note is not null)
        {
            storage.Add(new TeamEffortNote
            {
                Id = Guid.CreateVersion7(), TeamId = teamId, At = stretch.Start + (stretch.End - stretch.Start) / 2, Riders = [.. stretch.Riders],
                Name = name, Note = note, WrittenByUserId = writer, WrittenAt = clock.GetUtcNow().UtcDateTime
            });
            await storage.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(new TeamEffortNoteDTO(name, note));

        static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    internal static ValidationProblem WrongDistance(string without) => TypedResults.ValidationProblem(new Dictionary<string, string[]>
    {
        ["metres"] = [$"Use {string.Join(", ", TeamEffortLimits.Distances)}, or leave it out for {without}."]
    });

    private static Task<List<TeamEffortNote>> NotesAsync(StatisticsDbContext storage, Guid teamId, DateTime from, DateTime to, CancellationToken cancellationToken) =>
        storage.Set<TeamEffortNote>().AsNoTracking().Where(n => n.TeamId == teamId && n.At >= from && n.At <= to).ToListAsync(cancellationToken);

    /// <summary>
    /// What was written about a stretch, the newest first. A rider can leave one group for another on the track at the same time, so what was
    /// written belongs to the stretch that shares most riders with it, and to no other.
    /// </summary>
    private static IEnumerable<TeamEffortNote> About(IEnumerable<TeamEffortNote> notes, TeamStretch stretch, IReadOnlyList<TeamStretch> all) =>
        notes.Where(n => ReferenceEquals(stretch, all.Where(s => n.At >= s.Start && n.At <= s.End && n.Riders.Intersect(s.Riders).Any())
                .OrderByDescending(s => n.Riders.Intersect(s.Riders).Count()).ThenBy(s => s.Riders.Except(n.Riders).Count()).ThenBy(s => s.Start).FirstOrDefault()))
            .OrderByDescending(n => n.WrittenAt).ThenBy(n => n.Id);

    private sealed record Found(Ride Ride, TeamTrack Track, IReadOnlyList<Row> Rows, IReadOnlyList<TeamStretch> Stretches, TeamStretch Stretch, TeamWindow Window);

    /// <summary>The effort that starts nearest a time, over a distance or as the whole stretch.</summary>
    private static async Task<Found?> FindAsync(StatisticsDbContext storage, FacilityGate gate, RidingTeamDTO team, DateTime at, int? metres,
        CancellationToken cancellationToken)
    {
        var found = new List<Found>();
        foreach (var ride in await RidesAsync(storage, gate, team, Moved(at, -1), Moved(at, 1), cancellationToken))
        {
            if (await LineAsync(storage, ride, cancellationToken) is not { Track: { } track } line) continue;
            foreach (var stretch in line.Stretches.Where(s => s.Start <= Moved(at, 1) && s.End >= at))
                if ((metres is { } distance
                        ? TeamLine.Windows(track, stretch, distance).MinBy(w => Math.Abs((stretch.Passes[w.First].Time - at).Ticks))
                        : TeamLine.Whole(track, stretch)) is { } window)
                    found.Add(new(ride, track, line.Rows, line.Stretches, stretch, window));
        }
        return found.OrderBy(f => Math.Abs((f.Stretch.Passes[f.Window.First].Time - at).Ticks)).ThenByDescending(f => f.Stretch.Riders.Count).FirstOrDefault();
    }

    internal static async Task<(RidingTeamDTO? Team, ProblemHttpResult? Unavailable)> TeamAsync(IRidingTeamReader teams, Guid teamId, ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await teams.GetAsync(teamId, cancellationToken), null);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Riding team {TeamId} could not be read from Access.", teamId);
            return (null, TypedResults.Problem("The team could not be read; try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable));
        }
    }

    /// <summary>Stops at the first and last date there is.</summary>
    private static DateTime Moved(DateTime time, double seconds) =>
        new(Math.Clamp(time.Ticks + (long)(seconds * TimeSpan.TicksPerSecond), DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Utc);

    /// <summary>Sessions of at least two of the team's riders that overlap at one facility.</summary>
    internal sealed record Ride(Guid FacilityId, IReadOnlyList<Part> Parts);

    /// <summary>What a rider shares of one session.</summary>
    internal sealed record Part(Guid Rider, RidingSession Session, DateTime From);

    internal sealed record Row(Guid Rider, Guid TransponderId, Guid StartPassingId, DateTime TimeStart, DateTime TimeEnd, Guid From, Guid To, double Distance, double? Lap);

    internal sealed record Line(TeamTrack? Track, IReadOnlyList<Row> Rows, IReadOnlyList<TeamStretch> Stretches);

    internal static async Task<IReadOnlyList<Ride>> RidesAsync(StatisticsDbContext storage, FacilityGate gate, RidingTeamDTO team, DateTime from, DateTime to,
        CancellationToken cancellationToken)
    {
        var riders = team.People.Where(p => p.Role == RidingTeamRoles.Rider).ToDictionary(p => p.UserId);
        var ids = riders.Keys.ToList();
        var (earliest, latest) = (Moved(from, -RideReach.TotalSeconds), Moved(to, RideReach.TotalSeconds));
        var sessions = await storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.StatsProfileUserId != null && ids.Contains(s.StatsProfileUserId.Value) && s.SportType == SportType.TrackCycling
                && s.TimeStart <= latest && s.TimeEnd >= earliest)
            .ToListAsync(cancellationToken);
        var rides = new List<Ride>();
        foreach (var facility in sessions.GroupBy(s => s.FacilityId))
        {
            var zone = await gate.ZoneAsync(facility.Key, cancellationToken);
            var parts = facility.Select(s => new Part(s.StatsProfileUserId!.Value, s, SharedFrom(riders[s.StatsProfileUserId.Value], zone)))
                .Where(p => p.Session.TimeEnd > p.From).OrderBy(p => p.Session.TimeStart).ThenBy(p => p.Session.Id);
            var open = new List<Part>();
            var until = DateTime.MinValue;
            foreach (var part in parts)
            {
                if (open.Count > 0 && part.Session.TimeStart > until + SessionReach) Close();
                open.Add(part);
                if (part.Session.TimeEnd > until) until = part.Session.TimeEnd;
            }
            Close();

            void Close()
            {
                if (open.Select(p => p.Rider).Distinct().Count() > 1 && open[0].Session.TimeStart <= to && until >= from) rides.Add(new(facility.Key, open.ToList()));
                open.Clear();
            }
        }
        return rides;
    }

    /// <summary>
    /// The start of the day the rider joined, where they rode, but never from before they last stopped sharing with this team.
    /// </summary>
    internal static DateTime SharedFrom(RidingTeamPersonDTO rider, TimeZoneInfo zone)
    {
        var day = RiderActivityEndpoints.Instant(TimeZoneInfo.ConvertTime(rider.JoinedAt, zone).Date, zone).UtcDateTime;
        return rider.SharesAfter is { } after && after.UtcDateTime > day ? after.UtcDateTime : day;
    }

    internal static async Task<Line> LineAsync(StatisticsDbContext storage, Ride ride, CancellationToken cancellationToken, double minMetres = TeamLine.MinMetres)
    {
        var parts = ride.Parts.ToDictionary(p => p.Session.Id);
        var ids = parts.Keys.ToList();
        var samples = await storage.Set<Sample>().AsNoTracking().Where(s => ids.Contains(s.SessionId))
            .Select(s => new { s.SessionId, s.TransponderId, s.StartPassingId, s.TimeStart, s.TimeEnd, s.CoursePointStartId, s.CoursePointEndId, s.Distance, s.ClosedLoopDistanceMetres })
            .ToListAsync(cancellationToken);
        // Before the rider shared, and after the transponder became somebody else's, it is not the team's.
        var rows = samples.Where(s => parts[s.SessionId] is var part && s.TimeStart >= part.From && !(s.TimeEnd > part.Session.OwnedUntil))
            .Select(s => new Row(parts[s.SessionId].Rider, s.TransponderId, s.StartPassingId, s.TimeStart, s.TimeEnd, s.CoursePointStartId, s.CoursePointEndId,
                s.Distance, s.ClosedLoopDistanceMetres)).ToList();
        if (TeamTrack.From(rows.Select(r => (r.From, r.To, r.Distance, r.Lap))) is not { } track) return new(null, rows, []);
        var crossings = rows.SelectMany(r => new[] { new TeamCrossing(r.Rider, r.From, r.TimeStart), new TeamCrossing(r.Rider, r.To, r.TimeEnd) }).Distinct();
        return new(track, rows, TeamLine.Find(track, crossings, minMetres));
    }

    private static async Task<TeamEffortDTO> DetailAsync(StatisticsDbContext storage, Ride ride, TeamTrack track, IReadOnlyList<Row> rows, TeamStretch stretch,
        TeamWindow window, int? metres, CancellationToken cancellationToken)
    {
        var effort = TeamLine.Analyse(track, stretch, window);
        var hours = await SteadyEffortEndpoints.HoursAsync(storage, ride.FacilityId, effort.Start, effort.End, cancellationToken);
        var halfway = effort.Start + (effort.End - effort.Start) / 2;
        var density = SteadyEffortEndpoints.Density(hours, halfway);

        var choices = TeamEffortLimits.Distances.Select(d => TeamLine.Fastest(track, stretch, d)).OfType<TeamWindow>().Select(w => Choice(w, false))
            .Append(Choice(TeamLine.Whole(track, stretch), true)).ToList();
        TeamEffortChoiceDTO Choice(TeamWindow w, bool whole) => new(RiderSessionEndpoints.Utc(stretch.Passes[w.First].Time), w.Metres, w.Seconds, whole);

        // The same loop a lap away, and further when it was not read there.
        var starts = metres is { } distance
            ? TeamLine.Windows(track, stretch, distance).Where(w => stretch.Passes[w.First].Loop == stretch.Passes[window.First].Loop).ToList() : [];
        DateTimeOffset? Neighbour(TeamWindow? w) => w is null ? null : RiderSessionEndpoints.Utc(stretch.Passes[w.First].Time);

        return new(RiderSessionEndpoints.Utc(effort.Start), RiderSessionEndpoints.Utc(effort.End), ride.FacilityId, window.Metres, window.Seconds, window.TimedRider,
            track.LapMetres, density, density is not null && hours.Values.Any(h => h.AirDensityEstimated && h.HourStart < halfway.AddHours(1) && h.HourStart > halfway.AddHours(-1)),
            effort.Standing, effort.HalfLaps, await OthersInLineAsync(storage, rows, stretch, window, cancellationToken),
            (await SteadyEffortEndpoints.DerniesAsync(storage, ride.FacilityId, effort.Start, effort.End, cancellationToken)).Count > 0,
            choices, Neighbour(starts.LastOrDefault(w => w.First < window.First)), Neighbour(starts.FirstOrDefault(w => w.First > window.First)),
            effort.Marks.Select(m => new TeamEffortMarkDTO(m.Metres, m.Seconds, m.LapSeconds, m.HalfLapSeconds)).ToList(),
            effort.Turns.Select(t => new TeamEffortTurnDTO(t.Rider, t.StartMetres, t.Metres, t.LapSeconds, t.LapChange, t.ChangeCost, t.BackOnSeconds)).ToList(),
            effort.Riders.Select(r => new TeamEffortRiderDTO(r.Rider, r.FrontShare, r.FrontLapSeconds, r.AverageGap, r.LeftAtMetres, r.NotTimed)).ToList(),
            effort.Passes.Select(p => new TeamEffortPassDTO(p.Metres, p.Seconds,
                p.Places.Select(x => new TeamEffortPlaceDTO(x.Rider, State(x.State), x.Gap)).ToList())).ToList());
    }

    internal static string State(TeamRiderState state) => state switch
    {
        TeamRiderState.InLine => TeamPlaceStates.InLine,
        TeamRiderState.Off => TeamPlaceStates.Off,
        TeamRiderState.NotTimed => TeamPlaceStates.NotTimed,
        _ => TeamPlaceStates.Away,
    };

    /// <summary>Whether a transponder that is not the team's was between its riders, or just ahead of them, for several loops.</summary>
    private static async Task<bool> OthersInLineAsync(StatisticsDbContext storage, IReadOnlyList<Row> rows, TeamStretch stretch, TeamWindow window,
        CancellationToken cancellationToken)
    {
        var passes = stretch.Passes.Skip(window.First).Take(window.Last - window.First + 1).ToList();
        var ahead = TimeSpan.FromSeconds(TeamLine.GapSeconds);
        var (from, to) = (passes[0].Time - ahead, passes[^1].Line[^1].Time);
        var during = rows.Where(r => r.TimeEnd >= from && r.TimeStart <= to).ToList();
        var own = during.Select(r => r.TransponderId).Distinct().ToList();
        // One passing of the team's per loop tells which timing point it is.
        var known = during.GroupBy(r => r.From).ToDictionary(g => g.First().StartPassingId, g => g.Key);
        var knownIds = known.Keys.ToList();
        var points = await storage.Set<PassingFact>().AsNoTracking().Where(p => knownIds.Contains(p.PassingId))
            .Select(p => new { p.PassingId, p.TimingPointId }).ToListAsync(cancellationToken);
        var pointIds = points.Select(p => p.TimingPointId).Distinct().ToList();
        var others = (await storage.Set<PassingFact>().AsNoTracking()
                .Where(p => p.Time >= from && p.Time <= to && pointIds.Contains(p.TimingPointId) && !own.Contains(p.TransponderId))
                .Select(p => new { p.TimingPointId, p.TransponderId, p.Time }).ToListAsync(cancellationToken))
            .ToLookup(p => p.TimingPointId);
        var loops = points.ToLookup(p => known[p.PassingId], p => p.TimingPointId);
        return passes.SelectMany(pass => loops[pass.Loop].SelectMany(point => others[point])
                .Where(o => o.Time >= pass.Time - ahead && o.Time <= pass.Line[^1].Time).Select(o => o.TransponderId).Distinct())
            .GroupBy(transponder => transponder).Any(g => g.Count() >= OthersLoops);
    }
}
