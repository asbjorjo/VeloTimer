using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// Challenges on info screens. Whether the facility may show screens at all is checked by Displays; here a challenge only
/// has to count the facility. Drafts and cancelled challenges do not exist for screens; archived ones do, so the winners
/// stay until the screen is changed.
/// </summary>
public sealed class ScreenChallengeService(ChallengesDbContext db, IChallengeScoreSource scores, TimeProvider clock)
{
    private const int Spare = 10;

    public async Task<ScreenChallengeDTO> GetAsync(Guid facilityId, Guid id, int rows, bool teams, CancellationToken ct)
    {
        var challenge = await db.Challenges.AsNoTracking().Include(c => c.Goals).SingleOrDefaultAsync(c => c.Id == id
                && (c.Status == ChallengeStatus.Published || c.Status == ChallengeStatus.Final)
                && (c.AllFacilities || c.Facilities.Any(f => f.FacilityId == facilityId)), ct)
            ?? throw new ChallengeException(404, ChallengeErrorCodes.NotFound);
        var state = challenge.StateAt(clock.GetUtcNow().UtcDateTime);

        IQueryable<ChallengeStanding> standing = state == ChallengeState.Final ? db.Results.AsNoTracking() : db.Scores.AsNoTracking();
        var levels = state == ChallengeState.Upcoming ? [] : await standing.Where(s => s.ChallengeId == id)
            .GroupBy(s => s.GoalLevel).Select(g => new { Level = g.Key, Count = g.Count() }).ToListAsync(ct);
        var riders = challenge.Enrolment == ChallengeEnrolment.Join
            ? await db.Participants.CountAsync(p => p.ChallengeId == id && p.LeftAtUtc == null, ct)
            : levels.Sum(l => l.Count);
        // One that ranks only teams has no other ranking to show.
        if (challenge.TeamRule is not null && (teams || challenge.TeamsOnly))
        {
            var ranked = state == ChallengeState.Upcoming ? [] : await db.Teams.AsNoTracking().Where(t => t.ChallengeId == id && t.Rank != null)
                .OrderBy(t => t.Rank).ThenBy(t => t.NameKey).Take(rows).ToListAsync(ct);
            var reached = state == ChallengeState.Upcoming || challenge.TeamGoals.Length == 0 ? []
                : await db.Teams.AsNoTracking().Where(t => t.ChallengeId == id && t.GoalLevel > 0).Select(t => t.GoalLevel).ToListAsync(ct);
            return Answer(ranked.Select(t => new ScreenChallengeRowDTO(t.Rank!.Value, t.Name, t.Score!.Value, t.GoalLevel)),
                challenge.TeamGoals.Select((target, index) => new ScreenChallengeGoalDTO(target, reached.Count(level => level > index))),
                await ChallengeTeams.Members(db, id).Select(p => p.TeamId).Distinct().CountAsync(ct));
        }
        // A few more than asked for, so that riders who have just gone private do not leave the screen short.
        var ranking = state == ChallengeState.Upcoming ? [] : (await ChallengeRanking.ReadAsync(db, scores, challenge, ct, rows + Spare)).Rows.Take(rows);
        return Answer(ranking.Select(r => new ScreenChallengeRowDTO(r.Rank, r.RiderName, r.Score, r.GoalLevel)),
            challenge.Goals.OrderBy(g => g.Level).Select(g => new ScreenChallengeGoalDTO(g.Target, levels.Where(l => l.Level >= g.Level).Sum(l => l.Count))), null);

        ScreenChallengeDTO Answer(IEnumerable<ScreenChallengeRowDTO> shown, IEnumerable<ScreenChallengeGoalDTO> goals, int? teamCount) => new(id, state,
            challenge.EnglishName, challenge.NorwegianName, challenge.Metric, challenge.ItemName, Utc(challenge.FromUtc), Utc(challenge.ToUtc), goals.ToList(), riders, shown.ToList(), teamCount);
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
