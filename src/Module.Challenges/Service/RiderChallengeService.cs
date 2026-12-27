using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// What riders do with challenges: see them, join, follow their own progress and collect trophies. Drafts do not exist for
/// riders, and a challenge at chosen facilities is hidden when none of them has an active Website subscription; its trophies are not.
/// </summary>
public sealed class RiderChallengeService(ChallengesDbContext db, IChallengeFacilitySource facilities, IChallengeScoreSource scores, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime is var now ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) : default;

    /// <summary>Every challenge that is not cancelled or archived, the one that ends last first, with the rider's own progress.</summary>
    public async Task<IReadOnlyList<RiderChallengeDTO>> ListAsync(Guid rider, Guid? facilityId, CancellationToken ct)
    {
        var query = await VisibleAsync(ct);
        if (facilityId is { } facility) query = query.Where(c => c.AllFacilities || c.Facilities.Any(f => f.FacilityId == facility));
        return await ReadAsync(query.Where(c => c.ArchivedAtUtc == null && c.Status != ChallengeStatus.Cancelled), rider, ct);
    }

    /// <summary>The challenges the rider takes part in that are not final yet, the one that ends first first.</summary>
    public async Task<IReadOnlyList<RiderChallengeDTO>> MineAsync(Guid rider, CancellationToken ct)
    {
        var query = (await VisibleAsync(ct)).Where(c => c.Status == ChallengeStatus.Published && (c.Enrolment == ChallengeEnrolment.Join
            ? db.Participants.Any(p => p.ChallengeId == c.Id && p.UserId == rider && p.LeftAtUtc == null)
            : db.Scores.Any(s => s.ChallengeId == c.Id && s.UserId == rider)));
        return (await ReadAsync(query, rider, ct)).OrderBy(c => c.To).ThenBy(c => c.Id).ToList();
    }

    public async Task<RiderChallengeDTO> GetAsync(Guid id, Guid rider, CancellationToken ct) =>
        (await ReadAsync((await VisibleAsync(ct)).Where(c => c.Id == id), rider, ct)).SingleOrDefault() ?? throw NotFound();

    public async Task<ChallengeRankingDTO> RankingAsync(Guid id, Guid rider, CancellationToken ct)
    {
        var challenge = await (await VisibleAsync(ct)).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();
        var standings = await ChallengeRanking.ReadAsync(db, scores, challenge, ct);
        var started = challenge.TeamsLockedAt(Now);
        return new(standings.IsFinal, standings.At, standings.RiderCount, standings.PrivateRiderCount,
            standings.Rows.Select(r => new ChallengeRankingRowDTO(r.Rank, r.RiderName, r.RiderId == rider, r.Score, r.GoalLevel)).ToList(),
            challenge.TeamRule is null ? [] : (await db.Teams.AsNoTracking().Where(t => t.ChallengeId == id)
                // A team nobody came to is only of interest while someone still can.
                .Where(t => !started || ChallengeTeams.Members(db, id).Any(p => p.TeamId == t.Id)).OrderBy(t => t.Rank ?? int.MaxValue).ThenBy(t => t.NameKey)
                .Select(t => new ChallengeTeamRankingRowDTO(t.Rank, t.Name, ChallengeTeams.Members(db, id).Count(p => p.TeamId == t.Id),
                    ChallengeTeams.Members(db, id).Any(p => p.TeamId == t.Id && p.UserId == rider), t.Score, t.GoalLevel)).ToListAsync(ct)));
    }

    /// <summary>
    /// Joins, until the challenge ends. Everything the rider rode in the period counts. Joining twice changes nothing. Before
    /// the start of a challenge copied with its teams, riders are back on the team they were on.
    /// </summary>
    public async Task<RiderChallengeDTO> JoinAsync(Guid id, Guid rider, CancellationToken ct)
    {
        await ChangeAsync(id, async (challenge, now) =>
        {
            if (now >= challenge.ToUtc) throw WrongState();
            var team = challenge.TeamsLockedAt(now) ? null : await ChallengeTeams.Previous(db, rider).FirstOrDefaultAsync(t => t.ChallengeId == id, ct);
            var participant = await EnrolAsync(db, id, rider, now, ct);
            if (team is not null) await ChallengeTeams.AddMemberAsync(db, challenge, team, participant, ct);
        }, ct);
        return await GetAsync(id, rider, ct);
    }

    /// <summary>The rider's row, tracked and taking part.</summary>
    internal static async Task<ChallengeParticipant> EnrolAsync(ChallengesDbContext db, Guid id, Guid rider, DateTime now, CancellationToken ct)
    {
        var participant = await db.Participants.SingleOrDefaultAsync(p => p.ChallengeId == id && p.UserId == rider, ct);
        if (participant is null) db.Participants.Add(participant = new ChallengeParticipant { ChallengeId = id, UserId = rider, JoinedAtUtc = now });
        else if (participant.LeftAtUtc is not null) (participant.JoinedAtUtc, participant.LeftAtUtc, participant.TeamId) = (now, null, null);
        return participant;
    }

    /// <summary>Leaves, until the result is final. The rider is out of the standings, and their team, at once.</summary>
    public async Task<RiderChallengeDTO> LeaveAsync(Guid id, Guid rider, CancellationToken ct)
    {
        await ChangeAsync(id, async (challenge, now) =>
        {
            if (await db.Participants.SingleOrDefaultAsync(p => p.ChallengeId == id && p.UserId == rider && p.LeftAtUtc == null, ct) is not { } participant) return;
            await db.Scores.Where(s => s.ChallengeId == id && s.UserId == rider).ExecuteDeleteAsync(ct);
            await ChallengeTeams.RemoveMemberAsync(db, participant, keepEmpty: false, ct);
            participant.LeftAtUtc = now;
            await ChallengeTeams.StandAgainAsync(db, challenge, ct);
        }, ct);
        return await GetAsync(id, rider, ct);
    }

    /// <summary>The rider's trophies, latest first. Withdrawn ones are gone; those of hidden challenges are not.</summary>
    public async Task<IReadOnlyList<RiderTrophyDTO>> TrophiesAsync(Guid rider, CancellationToken ct) =>
        (await db.Trophies.AsNoTracking().Where(t => t.UserId == rider && t.WithdrawnAtUtc == null)
            .OrderByDescending(t => t.AwardedAtUtc).ThenByDescending(t => t.Kind).ThenBy(t => t.Id).ToListAsync(ct))
        .Select(t => new RiderTrophyDTO(t.Id, t.ChallengeId, t.Kind, t.Level, t.EnglishName, t.NorwegianName, t.Places, Utc(t.FromUtc), Utc(t.ToUtc),
            t.TimeZone, t.Metric, t.ItemName, t.Score, t.Rank, t.GoalTarget, t.Artwork, Utc(t.AwardedAtUtc), t.TeamName)).ToList();

    /// <summary>
    /// Changes who takes part under the challenge's row lock, which the worker also holds while it stores a reading or the
    /// final result (<see cref="ChallengeRefresher"/>).
    /// </summary>
    internal async Task ChangeAsync(Guid id, Func<Challenge, DateTime, Task> change, CancellationToken ct)
    {
        if (!await (await VisibleAsync(ct)).AnyAsync(c => c.Id == id, ct)) throw NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var challenge = await db.Challenges.FromSql($"SELECT * FROM challenges.challenge WHERE id = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw NotFound();
        if (challenge.Status != ChallengeStatus.Published || challenge.Enrolment != ChallengeEnrolment.Join) throw WrongState();
        await change(challenge, Now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    internal async Task<IQueryable<Challenge>> VisibleAsync(CancellationToken ct)
    {
        IReadOnlyCollection<Guid> published;
        try { published = await facilities.PublishedAsync(ct); }
        catch (ChallengeSourceException) { throw new ChallengeException(503, ChallengeErrorCodes.DependencyUnavailable); }
        return db.Challenges.AsNoTracking().Where(c => c.Status != ChallengeStatus.Draft &&
            (c.AllFacilities || c.Facilities.Any(f => published.Contains(f.FacilityId))));
    }

    private async Task<List<RiderChallengeDTO>> ReadAsync(IQueryable<Challenge> query, Guid rider, CancellationToken ct)
    {
        var challenges = await query.Include(c => c.Facilities).Include(c => c.Goals).OrderByDescending(c => c.ToUtc).ThenBy(c => c.Id)
            .Take(ChallengeLimits.MaximumListed).AsSplitQuery().ToListAsync(ct);
        var ids = challenges.Select(c => c.Id).ToList();
        var joined = await db.Participants.AsNoTracking().Where(p => ids.Contains(p.ChallengeId) && p.LeftAtUtc == null)
            .GroupBy(p => p.ChallengeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var mine = await db.Participants.AsNoTracking().Where(p => ids.Contains(p.ChallengeId) && p.UserId == rider && p.LeftAtUtc == null)
            .ToDictionaryAsync(p => p.ChallengeId, ct);
        var teamCounts = await db.Participants.AsNoTracking().Where(p => ids.Contains(p.ChallengeId) && p.LeftAtUtc == null && p.TeamId != null)
            .GroupBy(p => p.ChallengeId).Select(g => new { g.Key, Count = g.Select(p => p.TeamId).Distinct().Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var teamIds = mine.Values.Select(p => p.TeamId).OfType<Guid>().ToList();
        var teams = teamIds.Count == 0 ? [] : await db.Teams.AsNoTracking().Where(t => teamIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.Score, t.Rank, t.GoalLevel, Members = db.Participants.Count(p => p.ChallengeId == t.ChallengeId && p.TeamId == t.Id && p.LeftAtUtc == null) })
            .ToDictionaryAsync(t => t.Id, ct);
        var now = Now;
        var open = challenges.Where(c => c is { TeamRule: not null, Status: ChallengeStatus.Published } && !c.TeamsLockedAt(now)).Select(c => c.Id).ToList();
        var previous = open.Count == 0 ? [] : (await ChallengeTeams.Previous(db, rider).AsNoTracking().Where(t => open.Contains(t.ChallengeId))
            .Select(t => new { t.ChallengeId, t.Name }).ToListAsync(ct)).DistinctBy(t => t.ChallengeId).ToDictionary(t => t.ChallengeId, t => t.Name);
        // A challenge has either current scores or a frozen result.
        var current = await StandingAsync(db.Scores, ids, rider, ct);
        var frozen = await StandingAsync(db.Results, ids, rider, ct);
        return challenges.Select(c =>
        {
            var standing = c.Status == ChallengeStatus.Final ? frozen : current;
            var signUp = c.Enrolment == ChallengeEnrolment.Join;
            var participant = signUp ? mine.GetValueOrDefault(c.Id) : null;
            var joinedAt = participant?.JoinedAtUtc;
            var team = c.TeamRule is not null && participant?.TeamId is { } teamId && teams.TryGetValue(teamId, out var known)
                ? new ChallengeTeamProgressDTO(known.Name, known.Members, known.Score, known.Rank, known.GoalLevel) : null;
            standing.Own.TryGetValue(c.Id, out var own);
            // Between leaving and the next reading nothing is left of the rider; a former everyone-challenge has no joiners.
            var takesPart = joinedAt is not null || own is not null && (!signUp || c.Status == ChallengeStatus.Final);
            var ahead = own?.Rank is not null && standing.Ahead.TryGetValue(c.Id, out var next) ? next : null;
            return new RiderChallengeDTO(c.Id, c.StateAt(now), new(c.EnglishName, c.EnglishDescription), new(c.NorwegianName, c.NorwegianDescription), c.Sport,
                c.AllFacilities, c.Facilities.Select(f => new ChallengeFacilityDTO(f.FacilityId, f.Name)).OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.Id).ToList(),
                c.Metric, c.ItemName, Utc(c.FromUtc), Utc(c.ToUtc), c.TimeZone, c.Enrolment, c.Goals.OrderBy(g => g.Level).Select(g => g.Target).ToList(), c.PlacementTrophies,
                c.Status == ChallengeStatus.Published && c.HeldAtUtc is null ? Utc(c.SettlesAtUtc) : null, Utc(c.FinalAtUtc), Utc(c.StandingsAtUtc),
                signUp ? joined.GetValueOrDefault(c.Id) : standing.Counts.GetValueOrDefault(c.Id),
                takesPart ? new(Utc(joinedAt), own?.Score, own?.Rank, own?.GoalLevel ?? 0, ahead?.Rank,
                    ahead is null ? null : ChallengeRules.LowerIsBetter(c.Metric) ? ahead.Highest : ahead.Lowest, team) : null,
                ChallengeTeams.Rules(c), c.TeamRule is null ? 0 : teamCounts.GetValueOrDefault(c.Id), previous.GetValueOrDefault(c.Id));
        }).ToList();
    }

    private sealed record Ahead(int? Rank, double Lowest, double Highest);
    private sealed record Standing(Dictionary<Guid, int> Counts, Dictionary<Guid, ChallengeStanding> Own, Dictionary<Guid, Ahead> Ahead);

    /// <summary>The rider's rows in one of the two standing tables, how many riders each challenge has, and who is ahead.</summary>
    private static async Task<Standing> StandingAsync<T>(DbSet<T> table, List<Guid> ids, Guid rider, CancellationToken ct) where T : ChallengeStanding
    {
        var rows = table.AsNoTracking().Where(s => ids.Contains(s.ChallengeId));
        var counts = await rows.GroupBy(s => s.ChallengeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var own = await rows.Where(s => s.UserId == rider).ToDictionaryAsync(s => s.ChallengeId, s => (ChallengeStanding)s, ct);
        // The place just ahead holds the worst of the better scores.
        var ahead = await (from me in rows.Where(s => s.UserId == rider)
                           from other in rows
                           where other.ChallengeId == me.ChallengeId && other.Rank < me.Rank
                           group other by other.ChallengeId into g
                           select new { g.Key, Rank = g.Max(s => s.Rank), Lowest = g.Min(s => s.Score), Highest = g.Max(s => s.Score) })
            .ToDictionaryAsync(g => g.Key, g => new Ahead(g.Rank, g.Lowest, g.Highest), ct);
        return new(counts, own, ahead);
    }

    private static ChallengeException NotFound() => new(404, ChallengeErrorCodes.NotFound);
    private static ChallengeException WrongState() => new(409, ChallengeErrorCodes.WrongState);
    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset? Utc(DateTime? value) => value is { } known ? Utc(known) : null;
}
