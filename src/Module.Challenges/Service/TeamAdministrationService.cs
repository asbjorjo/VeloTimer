using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// Admins see to the teams of a challenge they run, also after the start, until the result is final. A name can be changed
/// even then: it stays on the result page and on screens. Every change is written to the history, without naming riders.
/// </summary>
public sealed class TeamAdministrationService(ChallengesDbContext db, ChallengeService challenges, IChallengeScoreSource scores, TimeProvider clock)
{
    public async Task<ChallengeTeamsAdministrationDTO> GetAsync(Guid id, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await challenges.LoadAsync(id, access, ct);
        db.ChangeTracker.Clear();
        if (challenge.TeamRule is null) return new([], []);
        var teams = await db.Teams.AsNoTracking().Where(t => t.ChallengeId == id).ToListAsync(ct);
        var participants = await db.Participants.AsNoTracking().Where(p => p.ChallengeId == id && p.LeftAtUtc == null).ToListAsync(ct);
        IQueryable<ChallengeStanding> standing = challenge.Status == ChallengeStatus.Final ? db.Results.AsNoTracking() : db.Scores.AsNoTracking();
        var points = await standing.Where(s => s.ChallengeId == id).ToDictionaryAsync(s => s.UserId, s => s.Score, ct);
        var names = await ChallengeRanking.NamesAsync(scores, participants.Select(p => p.UserId), ct);
        var sizes = participants.Where(p => p.TeamId is not null).CountBy(p => p.TeamId!.Value).ToDictionary();
        var captains = teams.Select(t => t.CaptainUserId).ToHashSet();
        var open = challenge.Status == ChallengeStatus.Published && !challenge.TeamsLockedAt(Now);
        return new(
            teams.OrderBy(t => t.Rank ?? int.MaxValue).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(t => new ChallengeTeamAdministrationDTO(t.Id, t.Name, sizes.GetValueOrDefault(t.Id), open ? t.InviteToken : null, t.Score, t.Rank)).ToList(),
            participants.Select(p =>
                {
                    var name = names.TryGetValue(p.UserId, out var known) && known.IsPublic ? known.Name : null;
                    return new ChallengeTeamRiderDTO(p.Id, name, p.TeamId, p.TeamId is not null && captains.Contains(p.UserId),
                        name is not null && points.TryGetValue(p.UserId, out var score) ? score : null);
                })
                .OrderBy(r => r.TeamId is not null).ThenBy(r => r.Name is null).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id).ToList());
    }

    public Task CreateAsync(Guid id, string? name, string? author, ChallengeAccess access, CancellationToken ct) =>
        ChangeAsync(id, ChallengeActions.TeamCreated, author, access, async (challenge, now) => (await ChallengeTeams.CreateAsync(db, challenge, name, now, ct)).Name, ct);

    public Task RenameAsync(Guid id, Guid teamId, string? name, string? author, ChallengeAccess access, CancellationToken ct) =>
        ChangeAsync(id, ChallengeActions.TeamRenamed, author, access, async (_, _) =>
        {
            var team = await TeamAsync(id, teamId, ct);
            var before = team.Name;
            await ChallengeTeams.RenameAsync(db, team, name, ct);
            return $"{before} → {team.Name}";
        }, ct, whenFinal: true);

    /// <summary>The members stay in the challenge without a team.</summary>
    public Task RemoveAsync(Guid id, Guid teamId, string? author, ChallengeAccess access, CancellationToken ct) =>
        ChangeAsync(id, ChallengeActions.TeamRemoved, author, access, async (_, _) =>
        {
            var team = await TeamAsync(id, teamId, ct);
            await ChallengeTeams.ClearAsync(db, team, ct);
            db.Teams.Remove(team);
            return team.Name;
        }, ct);

    /// <summary>
    /// Moves a rider with their whole score, or takes them out of their team. The link of the team they leave is replaced, or
    /// they could walk straight back in.
    /// </summary>
    public Task MoveAsync(Guid id, Guid participantId, Guid? teamId, string? author, ChallengeAccess access, CancellationToken ct) =>
        ChangeAsync(id, ChallengeActions.TeamMemberMoved, author, access, async (challenge, _) =>
        {
            var rider = await db.Participants.SingleOrDefaultAsync(p => p.ChallengeId == id && p.Id == participantId && p.LeftAtUtc == null, ct) ?? throw NotFound();
            if (rider.TeamId == teamId) return null;
            var left = rider.TeamId is { } old ? await TeamAsync(id, old, ct) : null;
            var from = left?.Name;
            left?.InviteToken = ChallengeTeams.NewToken();
            await ChallengeTeams.RemoveMemberAsync(db, rider, keepEmpty: true, ct);
            if (teamId is not { } target) return $"{from} → –";
            var to = await TeamAsync(id, target, ct);
            await ChallengeTeams.AddMemberAsync(db, challenge, to, rider, ct);
            return $"{from ?? "–"} → {to.Name}";
        }, ct);

    /// <summary>
    /// Runs a change under the challenge's row lock and scores the teams again. The change returns what the history says, or
    /// null when nothing changed.
    /// </summary>
    private async Task ChangeAsync(Guid id, string action, string? author, ChallengeAccess access, Func<Challenge, DateTime, Task<string?>> change,
        CancellationToken ct, bool whenFinal = false)
    {
        await challenges.LoadAsync(id, access, ct);
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var challenge = await db.Challenges.FromSql($"SELECT * FROM challenges.challenge WHERE id = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw NotFound();
        var final = challenge.Status == ChallengeStatus.Final;
        if (challenge.TeamRule is null || !(challenge.Status is ChallengeStatus.Draft or ChallengeStatus.Published || final && whenFinal)) throw ChallengeTeams.Conflict(ChallengeErrorCodes.WrongState);
        if (await change(challenge, Now) is not { } detail) return;
        db.Audits.Add(new ChallengeAudit { ChallengeId = id, AtUtc = Now, Action = action, Actor = author, Detail = detail });
        if (final) await db.SaveChangesAsync(ct);
        else await ChallengeTeams.StandAgainAsync(db, challenge, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task<ChallengeTeam> TeamAsync(Guid id, Guid teamId, CancellationToken ct) =>
        await db.Teams.SingleOrDefaultAsync(t => t.ChallengeId == id && t.Id == teamId, ct) ?? throw NotFound();

    private DateTime Now => clock.GetUtcNow().UtcDateTime is var now ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) : default;
    private static ChallengeException NotFound() => new(404, ChallengeErrorCodes.NotFound);
}
