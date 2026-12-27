using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// Reads the standings of one challenge from Statistics, stores them and, once the settling time is over, freezes the
/// result and gives the trophies (docs/challenges-plan.md "Standings").
///
/// <para>A worker takes a challenge by pushing its due time ahead under a row lock, so two replicas never read the same one.
/// It stores the answer under a second row lock, and only when the challenge is still published at the version it read:
/// a change or cancellation in between throws the answer away. The final result, the trophies and the state change
/// commit together, so a challenge is never half finished.</para>
/// </summary>
public sealed class ChallengeRefresher(ChallengesDbContext db, IChallengeFacilitySource facilities, IChallengeScoreSource scores,
    TimeProvider clock, ILogger<ChallengeRefresher> logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    /// <summary>When a worker that stopped halfway loses its challenge to another.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Refreshes the started challenge that has waited longest; false when none is due.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        if (await TakeAsync(ct) is not { } id) return false;
        var challenge = await db.Challenges.AsNoTracking().Include(c => c.Facilities).Include(c => c.Goals).AsSplitQuery().SingleAsync(c => c.Id == id, ct);
        var readAt = Now;
        try
        {
            var known = await facilities.ListAsync(ct);
            var counted = Counted(challenge, known, readAt);
            if (counted.Count == 0)
            {
                // Never final on nothing: an empty result would be kept for good.
                logger.LogWarning("Challenge {ChallengeId} at all facilities has no facility to count.", id);
                await ProblemAsync(id, ChallengeProblems.NoFacilities, readAt, ct);
                return true;
            }
            var joined = challenge.Enrolment == ChallengeEnrolment.Everyone
                ? null
                : await db.Participants.AsNoTracking().Where(p => p.ChallengeId == id && p.LeftAtUtc == null).Select(p => p.UserId).ToListAsync(ct);
            var reading = await scores.ReadAsync(new(challenge.Metric, challenge.StatisticsItemId, counted, challenge.FromUtc, challenge.ToUtc,
                challenge.TimeZone, joined), ct);
            await StoreAsync(challenge, readAt, joined, reading, counted, known.ToDictionary(f => f.Id, f => f.Name), ct);
        }
        catch (ChallengeSourceException e)
        {
            logger.LogWarning(e, "Standings of challenge {ChallengeId} could not be read ({Problem}); the last ones are kept.", id, e.Problem);
            await ProblemAsync(id, e.Problem, readAt, ct);
        }
        return true;
    }

    /// <summary>
    /// The facilities that count. A chosen one counts even when its subscription ends meanwhile. "All" is the published ones
    /// of the sport, and one that has counted keeps counting for the same reason; none is added after the end.
    /// </summary>
    private static List<Guid> Counted(Challenge challenge, IReadOnlyList<FacilityInfo> known, DateTime now)
    {
        var counted = challenge.Facilities.Select(f => f.FacilityId).ToList();
        if (challenge.AllFacilities && (now < challenge.ToUtc || counted.Count == 0))
            counted.AddRange(known.Where(f => f.IsPublished && f.Sport == challenge.Sport).Select(f => f.Id).Except(counted).ToList());
        return counted;
    }

    private Task ProblemAsync(Guid id, string problem, DateTime readAt, CancellationToken ct) =>
        db.Challenges.Where(c => c.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(c => c.StandingsProblem, problem).SetProperty(c => c.RefreshDueAtUtc, readAt + Interval), ct);

    private async Task<Guid?> TakeAsync(CancellationToken ct)
    {
        var now = Now;
        var taken = await db.Database.SqlQuery<Guid>($"""
            UPDATE challenges.challenge SET refresh_due_at_utc = {now + Lease}
            WHERE id = (
                SELECT id FROM challenges.challenge
                WHERE status = 'Published' AND from_utc <= {now} AND (refresh_due_at_utc IS NULL OR refresh_due_at_utc <= {now})
                ORDER BY refresh_due_at_utc NULLS FIRST, id
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        return taken.Count == 0 ? null : taken[0];
    }

    private async Task StoreAsync(Challenge read, DateTime readAt, List<Guid>? asked, ScoreReading reading, IReadOnlyList<Guid> counted,
        IReadOnlyDictionary<Guid, string> names, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var challenge = await db.Challenges.FromSql($"SELECT * FROM challenges.challenge WHERE id = {read.Id} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (challenge is null || challenge.Status != ChallengeStatus.Published || challenge.Version != read.Version)
        {
            // Changed while Statistics was asked: due again at once, for the challenge as it is now.
            if (challenge is not null)
            {
                challenge.RefreshDueAtUtc = null;
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return;
        }
        challenge.StandingsAtUtc = readAt;
        challenge.StandingsProblem = null;
        challenge.RecomputePending = reading.RecomputePending;
        challenge.ItemName = reading.ItemName ?? challenge.ItemName;
        challenge.RefreshDueAtUtc = readAt + Interval;

        var places = await PlacesAsync(challenge, counted, names, ct);
        var (riders, someoneJoined) = await StillInAsync(read.Id, asked, reading.Riders, ct);
        var rows = Rows(read, riders);
        var teams = await ChallengeTeams.StandAsync(db, read, rows.ToDictionary(row => row.UserId, row => row.Score), ct);
        // The reading was made after the settling time, so everything that came in until then is in it.
        var settled = readAt >= challenge.SettlesAtUtc || challenge.FinishRequestedAtUtc is not null && readAt >= challenge.ToUtc;
        if (settled && challenge.HeldAtUtc is null && !reading.RecomputePending && !someoneJoined)
        {
            await db.Scores.Where(s => s.ChallengeId == read.Id).ExecuteDeleteAsync(ct);
            Finalise(challenge, read, readAt, rows, teams, places);
        }
        else
        {
            await ReplaceScoresAsync(read.Id, rows, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// The scores without riders who left while Statistics was asked, and whether someone joined meanwhile, who then has no
    /// score yet. Joining and leaving take the challenge's row lock too, so this is the list the result is stored for.
    /// </summary>
    private async Task<(IReadOnlyList<RiderScore> Riders, bool SomeoneJoined)> StillInAsync(Guid id, List<Guid>? asked,
        IReadOnlyList<RiderScore> read, CancellationToken ct)
    {
        if (asked is null) return (read, false);
        var now = await db.Participants.AsNoTracking().Where(p => p.ChallengeId == id && p.LeftAtUtc == null).Select(p => p.UserId).ToHashSetAsync(ct);
        return (read.Where(rider => now.Contains(rider.UserId)).ToList(), !now.IsSubsetOf(asked));
    }

    /// <summary>Stores the counted facilities with their current names, and returns the names.</summary>
    private async Task<string[]> PlacesAsync(Challenge challenge, IReadOnlyList<Guid> counted, IReadOnlyDictionary<Guid, string> names,
        CancellationToken ct)
    {
        var stored = await db.Facilities.Where(f => f.ChallengeId == challenge.Id).ToDictionaryAsync(f => f.FacilityId, ct);
        foreach (var facilityId in counted)
        {
            // A facility removed since the challenge was made keeps the name it had.
            if (!stored.TryGetValue(facilityId, out var facility))
                db.Facilities.Add(stored[facilityId] = new ChallengeFacility { ChallengeId = challenge.Id, FacilityId = facilityId, Name = names[facilityId] });
            else if (names.TryGetValue(facilityId, out var name)) facility.Name = name;
        }
        return counted.Select(id => stored[id].Name).Order(StringComparer.Ordinal).ToArray();
    }

    private static List<ChallengeScore> Rows(Challenge challenge, IReadOnlyList<RiderScore> read)
    {
        var riders = read.Select(rider => ChallengeRules.Exact(challenge.Metric, rider)).ToList();
        var ranks = challenge is { TeamRule: not null, TeamsOnly: true } ? new Dictionary<Guid, int>() : ChallengeRules.Ranks(challenge.Metric, riders);
        var goals = challenge.Goals.Select(goal => (goal.Level, goal.Target)).ToList();
        return riders.Select(rider => Fill(new ChallengeScore { ChallengeId = challenge.Id, UserId = rider.UserId }, rider)).ToList();

        ChallengeScore Fill(ChallengeScore row, RiderScore rider)
        {
            row.Rank = ranks.TryGetValue(rider.UserId, out var rank) ? rank : null;
            row.Score = rider.Score;
            row.Laps = rider.Laps;
            row.DistanceMetres = rider.DistanceMetres;
            row.ResultAtUtc = rider.ResultAtUtc;
            row.GoalLevel = ChallengeRules.GoalLevel(challenge.Metric, rider.Score, goals);
            return row;
        }
    }

    /// <summary>Writes only the riders whose standing changed: most of a long challenge stands still from minute to minute.</summary>
    private async Task ReplaceScoresAsync(Guid challengeId, List<ChallengeScore> rows, CancellationToken ct)
    {
        var stored = await db.Scores.Where(s => s.ChallengeId == challengeId).ToDictionaryAsync(s => s.UserId, ct);
        foreach (var row in rows)
        {
            if (stored.Remove(row.UserId, out var current)) db.Entry(current).CurrentValues.SetValues(row);
            else db.Scores.Add(row);
        }
        db.Scores.RemoveRange(stored.Values);
    }

    private void Finalise(Challenge challenge, Challenge read, DateTime now, List<ChallengeScore> rows,
        IReadOnlyDictionary<ChallengeTeam, IReadOnlySet<Guid>> teams, string[] places)
    {
        var goals = read.Goals.ToDictionary(goal => goal.Level, goal => goal.Target);
        var trophies = new List<Trophy>();
        foreach (var row in rows)
        {
            db.Results.Add(new ChallengeResult
            {
                ChallengeId = row.ChallengeId, UserId = row.UserId, Rank = row.Rank, Score = row.Score, Laps = row.Laps,
                DistanceMetres = row.DistanceMetres, ResultAtUtc = row.ResultAtUtc, GoalLevel = row.GoalLevel
            });
            if (row.GoalLevel > 0) Give(row.UserId, ChallengeTrophyKind.Goal, row.GoalLevel, row.Score, row.Rank, goals[row.GoalLevel]);
            if (challenge.PlacementTrophies && row.Rank is { } rank and <= ChallengeLimits.PodiumPlaces)
                Give(row.UserId, ChallengeTrophyKind.Placement, rank, row.Score, rank);
        }
        // Everyone whose score counted gets the team's trophy, private riders included: it names the team only.
        if (challenge.PlacementTrophies)
            foreach (var (team, counted) in teams.Where(t => t.Key.Rank <= ChallengeLimits.PodiumPlaces))
                foreach (var member in counted) Give(member, ChallengeTrophyKind.TeamPlacement, team.Rank!.Value, team.Score!.Value, team.Rank, team: team.Name);
        foreach (var (team, counted) in teams.Where(t => t.Key.GoalLevel > 0))
            foreach (var member in counted)
                Give(member, ChallengeTrophyKind.TeamGoal, team.GoalLevel, team.Score!.Value, team.Rank, read.TeamGoals[team.GoalLevel - 1], team.Name);
        db.Trophies.AddRange(trophies);
        challenge.Status = ChallengeStatus.Final;
        challenge.FinalAtUtc = now;
        challenge.RefreshDueAtUtc = null;
        challenge.Version++;
        db.Audits.Add(new ChallengeAudit
        {
            ChallengeId = challenge.Id, AtUtc = now, Action = ChallengeActions.Finalised,
            Detail = $"riders={rows.Count}; teams={teams.Count}; trophies={trophies.Count}"
        });
        logger.LogInformation("Challenge {ChallengeId} is final with {Riders} riders and {Trophies} trophies.", challenge.Id, rows.Count, trophies.Count);

        void Give(Guid rider, ChallengeTrophyKind kind, int level, double score, int? rank, double? target = null, string? team = null) => trophies.Add(new Trophy
        {
            Id = Guid.CreateVersion7(), ChallengeId = challenge.Id, UserId = rider, Kind = kind, Level = level,
            EnglishName = challenge.EnglishName, NorwegianName = challenge.NorwegianName, Places = places,
            FromUtc = challenge.FromUtc, ToUtc = challenge.ToUtc, TimeZone = challenge.TimeZone, Metric = challenge.Metric,
            ItemName = challenge.ItemName, TeamName = team, Score = score, Rank = rank, GoalTarget = target,
            Artwork = ChallengeRules.Artwork(challenge.Metric, kind, level), AwardedAtUtc = now, NoticeDueAtUtc = now
        });
    }
}
