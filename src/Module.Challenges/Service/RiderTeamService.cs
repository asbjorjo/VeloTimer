using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// Riders make their own teams and invite each other by link, until the challenge starts. Making or joining a team also
/// joins the challenge.
/// </summary>
public sealed class RiderTeamService(ChallengesDbContext db, RiderChallengeService challenges, IChallengeScoreSource scores, TimeProvider clock)
{
    /// <summary>The rider's team; 404 without one.</summary>
    public async Task<ChallengeTeamDTO> GetAsync(Guid id, Guid rider, CancellationToken ct)
    {
        var challenge = await (await challenges.VisibleAsync(ct)).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();
        var team = challenge.TeamRule is null ? null
            : await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => ChallengeTeams.Members(db, id).Any(p => p.UserId == rider && p.TeamId == t.Id), ct);
        if (team is null) throw NotFound();
        var members = await ChallengeTeams.Members(db, id).AsNoTracking().Where(p => p.TeamId == team.Id).OrderBy(p => p.JoinedAtUtc).ThenBy(p => p.Id).ToListAsync(ct);
        var riders = members.Select(m => m.UserId).ToList();
        IQueryable<ChallengeStanding> standing = challenge.Status == ChallengeStatus.Final ? db.Results.AsNoTracking() : db.Scores.AsNoTracking();
        var points = await standing.Where(s => s.ChallengeId == id && riders.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId, s => s.Score, ct);
        var counted = ChallengeRules.TeamScore(challenge.Metric, challenge.TeamRule!.Value, challenge.TeamBestMembers, points.Select(p => (p.Key, p.Value)))?.Counted;
        var names = await ChallengeRanking.NamesAsync(scores, riders, ct);
        var locked = challenge.Status != ChallengeStatus.Published || challenge.TeamsLockedAt(Now);
        var captain = team.CaptainUserId == rider;
        members = [.. members.OrderByDescending(m => m.UserId == team.CaptainUserId)];
        return new(team.Name, challenge.TeamMaximumMembers ?? 0, captain, locked, captain && !locked ? team.InviteToken : null, team.Score, team.Rank,
            members.Select(m =>
            {
                var shown = m.UserId == rider || names.TryGetValue(m.UserId, out var known) && known.IsPublic;
                double? score = shown && points.TryGetValue(m.UserId, out var value) ? value : null;
                return new ChallengeTeamMemberDTO(m.Id, shown && names.TryGetValue(m.UserId, out var name) ? name.Name : null, m.UserId == team.CaptainUserId,
                    m.UserId == rider, score, score is not null && counted?.Contains(m.UserId) == true);
            }).ToList());
    }

    public async Task<ChallengeTeamDTO> CreateAsync(Guid id, Guid rider, string? name, CancellationToken ct)
    {
        await ChangeAsync(id, async (challenge, now) =>
        {
            var participant = await EnrolAsync(id, rider, now, ct);
            await ChallengeTeams.AddMemberAsync(db, challenge, await ChallengeTeams.CreateAsync(db, challenge, name, now, ct), participant, ct);
        }, ct);
        return await GetAsync(id, rider, ct);
    }

    /// <summary>The team a link leads to, so the rider can see what they are asked to join.</summary>
    public async Task<ChallengeTeamInviteDTO> InviteAsync(Guid id, string? token, CancellationToken ct)
    {
        var challenge = await (await challenges.VisibleAsync(ct)).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();
        RequireOpen(challenge, Now);
        var team = await ByTokenAsync(id, token, ct);
        return new(team.Name, await ChallengeTeams.Members(db, id).CountAsync(p => p.TeamId == team.Id, ct), challenge.TeamMaximumMembers ?? 0);
    }

    public async Task<ChallengeTeamDTO> JoinAsync(Guid id, Guid rider, string? token, CancellationToken ct)
    {
        await ChangeAsync(id, async (challenge, now) =>
        {
            var team = await ByTokenAsync(id, token, ct);
            var mine = await ChallengeTeams.Members(db, id).Where(p => p.UserId == rider).Select(p => p.TeamId).SingleOrDefaultAsync(ct);
            if (mine == team.Id) return;
            await ChallengeTeams.AddMemberAsync(db, challenge, team, await EnrolAsync(id, rider, now, ct), ct);
        }, ct);
        return await GetAsync(id, rider, ct);
    }

    /// <summary>Leaves the team and stays in the challenge.</summary>
    public Task LeaveAsync(Guid id, Guid rider, CancellationToken ct) => ChangeAsync(id, async (_, _) =>
    {
        if (await ChallengeTeams.Members(db, id).SingleOrDefaultAsync(p => p.UserId == rider, ct) is { } participant)
            await ChallengeTeams.RemoveMemberAsync(db, participant, keepEmpty: false, ct);
    }, ct);

    public Task<ChallengeTeamDTO> RenameAsync(Guid id, Guid rider, string? name, CancellationToken ct) =>
        CaptainAsync(id, rider, team => ChallengeTeams.RenameAsync(db, team, name, ct), ct);

    /// <summary>A new link; the old one stops working.</summary>
    public Task<ChallengeTeamDTO> ReplaceInviteAsync(Guid id, Guid rider, CancellationToken ct) => CaptainAsync(id, rider, team =>
    {
        team.InviteToken = ChallengeTeams.NewToken();
        return Task.CompletedTask;
    }, ct);

    /// <summary>Takes a member out. The link is replaced as well, or they could walk straight back in.</summary>
    public Task<ChallengeTeamDTO> RemoveMemberAsync(Guid id, Guid rider, Guid memberId, CancellationToken ct) => CaptainAsync(id, rider, async team =>
    {
        var member = await ChallengeTeams.Members(db, id).SingleOrDefaultAsync(p => p.Id == memberId && p.TeamId == team.Id, ct) ?? throw NotFound();
        if (member.UserId == rider) throw ChallengeTeams.Conflict(ChallengeErrorCodes.WrongState);
        await ChallengeTeams.RemoveMemberAsync(db, member, keepEmpty: false, ct);
        team.InviteToken = ChallengeTeams.NewToken();
    }, ct);

    private async Task<ChallengeTeamDTO> CaptainAsync(Guid id, Guid rider, Func<ChallengeTeam, Task> change, CancellationToken ct)
    {
        await ChangeAsync(id, async (_, _) =>
        {
            var team = await db.Teams.SingleOrDefaultAsync(t => ChallengeTeams.Members(db, id).Any(p => p.UserId == rider && p.TeamId == t.Id), ct) ?? throw NotFound();
            if (team.CaptainUserId != rider) throw new ChallengeException(403, ChallengeErrorCodes.Forbidden);
            await change(team);
        }, ct);
        return await GetAsync(id, rider, ct);
    }

    private Task ChangeAsync(Guid id, Func<Challenge, DateTime, Task> change, CancellationToken ct) => challenges.ChangeAsync(id, (challenge, now) =>
    {
        RequireOpen(challenge, now);
        return change(challenge, now);
    }, ct);

    private static void RequireOpen(Challenge challenge, DateTime now)
    {
        if (challenge.TeamRule is null || challenge.Status != ChallengeStatus.Published) throw ChallengeTeams.Conflict(ChallengeErrorCodes.WrongState);
        if (challenge.TeamsLockedAt(now)) throw ChallengeTeams.Conflict(ChallengeErrorCodes.TeamsLocked);
    }

    /// <summary>The rider as a participant without a team, joining the challenge when needed.</summary>
    private async Task<ChallengeParticipant> EnrolAsync(Guid id, Guid rider, DateTime now, CancellationToken ct)
    {
        var participant = await RiderChallengeService.EnrolAsync(db, id, rider, now, ct);
        return participant.TeamId is null ? participant : throw ChallengeTeams.Conflict(ChallengeErrorCodes.AlreadyInTeam);
    }

    private async Task<ChallengeTeam> ByTokenAsync(Guid id, string? token, CancellationToken ct) =>
        await db.Teams.SingleOrDefaultAsync(t => t.ChallengeId == id && t.InviteToken == token, ct) ?? throw NotFound();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static ChallengeException NotFound() => new(404, ChallengeErrorCodes.NotFound);
}
