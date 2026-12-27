using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>
/// What riders, admins and the worker do to teams alike. Every change is made in a transaction that holds the challenge's
/// row lock, so members, sizes, names and standings always fit together.
/// </summary>
internal static class ChallengeTeams
{
    /// <summary>The riders of the challenge who have a team.</summary>
    public static IQueryable<ChallengeParticipant> Members(ChallengesDbContext db, Guid challengeId) =>
        db.Participants.Where(p => p.ChallengeId == challengeId && p.LeftAtUtc == null && p.TeamId != null);

    /// <summary>
    /// Scores and ranks the teams from the members' scores, on the tracked teams, and returns who counted for each. Reads the
    /// members from the database, so save them first.
    /// </summary>
    public static async Task<IReadOnlyDictionary<ChallengeTeam, IReadOnlySet<Guid>>> StandAsync(ChallengesDbContext db, Challenge challenge,
        IReadOnlyDictionary<Guid, double> scores, CancellationToken ct)
    {
        if (challenge.TeamRule is not { } rule) return new Dictionary<ChallengeTeam, IReadOnlySet<Guid>>();
        var teams = await db.Teams.Where(t => t.ChallengeId == challenge.Id).ToListAsync(ct);
        var members = (await Members(db, challenge.Id).AsNoTracking().Select(p => new { p.TeamId, p.UserId }).ToListAsync(ct)).ToLookup(p => p.TeamId, p => p.UserId);
        var counted = new Dictionary<ChallengeTeam, IReadOnlySet<Guid>>();
        var goals = challenge.TeamGoals.Select((target, index) => (index + 1, target)).ToList();
        foreach (var team in teams)
        {
            var own = members[team.Id].Where(scores.ContainsKey).Select(id => (id, scores[id]));
            var standing = ChallengeRules.TeamScore(challenge.Metric, rule, challenge.TeamBestMembers, own);
            team.Score = standing?.Score;
            team.GoalLevel = standing is { Score: var score } ? ChallengeRules.GoalLevel(challenge.Metric, score, goals) : 0;
            if (standing is { } known) counted[team] = known.Counted;
        }
        var ranks = ChallengeRules.Ranks(challenge.Metric, counted.Keys.Select(team => (team.Id, team.Score!.Value)));
        foreach (var team in teams) team.Rank = ranks.TryGetValue(team.Id, out var rank) ? rank : null;
        return counted;
    }

    /// <summary>The standing after a change of members; before the start there is none.</summary>
    public static async Task StandAgainAsync(ChallengesDbContext db, Challenge challenge, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await StandAsync(db, challenge, await db.Scores.AsNoTracking().Where(s => s.ChallengeId == challenge.Id).ToDictionaryAsync(s => s.UserId, s => s.Score, ct), ct);
    }

    public static async Task<ChallengeTeam> CreateAsync(ChallengesDbContext db, Challenge challenge, string? name, DateTime now, CancellationToken ct)
    {
        if (await db.Teams.CountAsync(t => t.ChallengeId == challenge.Id, ct) >= ChallengeLimits.MaximumTeams) throw Conflict(ChallengeErrorCodes.TooManyTeams);
        var (text, key) = await NameAsync(db, challenge.Id, null, name, ct);
        var team = new ChallengeTeam { Id = Guid.CreateVersion7(), ChallengeId = challenge.Id, Name = text, NameKey = key, InviteToken = NewToken(), CreatedAtUtc = now };
        db.Teams.Add(team);
        return team;
    }

    /// <summary>
    /// The teams under their old names in a copy of the challenge, without members: riders choose themselves whether to join
    /// again. A copied team nobody came back to, as in a draft, is passed over: its copy points to where the riders were.
    /// </summary>
    public static async Task<int> CopyAsync(ChallengesDbContext db, Challenge from, Challenge to, DateTime now, CancellationToken ct)
    {
        var teams = await db.Teams.AsNoTracking().Where(t => t.ChallengeId == from.Id).OrderBy(t => t.Id).ToListAsync(ct);
        var used = await Members(db, from.Id).Select(p => p.TeamId!.Value).Distinct().ToHashSetAsync(ct);
        db.Teams.AddRange(teams.Select(t => new ChallengeTeam
        {
            Id = Guid.CreateVersion7(), ChallengeId = to.Id, Name = t.Name, NameKey = t.NameKey, InviteToken = NewToken(), CreatedAtUtc = now,
            CopiedFromTeamId = used.Contains(t.Id) ? t.Id : t.CopiedFromTeamId ?? t.Id
        }));
        return teams.Count;
    }

    /// <summary>
    /// The copied teams with room where the rider was a member before. A challenge can have several, as its teams may come from
    /// different earlier challenges: the first is the one the rider's latest team became, and the one that counts. None in a
    /// challenge the rider has been in already: whoever left it or was taken off a team needs the invite link to come back.
    /// </summary>
    public static IOrderedQueryable<ChallengeTeam> Previous(ChallengesDbContext db, Guid rider) => db.Teams.Where(t => t.CopiedFromTeamId != null &&
        db.Participants.Any(p => p.UserId == rider && p.LeftAtUtc == null && p.TeamId == t.CopiedFromTeamId) &&
        !db.Participants.Any(p => p.UserId == rider && p.ChallengeId == t.ChallengeId) &&
        db.Challenges.Any(c => c.Id == t.ChallengeId && c.TeamRule != null &&
            db.Participants.Count(p => p.ChallengeId == c.Id && p.TeamId == t.Id && p.LeftAtUtc == null) < c.TeamMaximumMembers))
        // Version 7 ids: the newest team has the highest.
        .OrderByDescending(t => t.CopiedFromTeamId);

    public static async Task RenameAsync(ChallengesDbContext db, ChallengeTeam team, string? name, CancellationToken ct) =>
        (team.Name, team.NameKey) = await NameAsync(db, team.ChallengeId, team.Id, name, ct);

    private static async Task<(string Name, string Key)> NameAsync(ChallengesDbContext db, Guid challengeId, Guid? own, string? text, CancellationToken ct)
    {
        if (ChallengeRules.TeamName(text, out var error) is not { } name) throw Name(error!);
        var key = ChallengeRules.TeamNameKey(name);
        if (await db.Teams.AnyAsync(t => t.ChallengeId == challengeId && t.Id != own && t.NameKey == key, ct)) throw Name(ChallengeFieldCodes.Taken);
        return (name, key);

        static ChallengeValidationException Name(string code) => new(new Dictionary<string, string[]> { ["name"] = [code] });
    }

    /// <summary>Puts a tracked participant without a team in this one. The first member becomes the captain.</summary>
    public static async Task AddMemberAsync(ChallengesDbContext db, Challenge challenge, ChallengeTeam team, ChallengeParticipant participant, CancellationToken ct)
    {
        if (await Members(db, challenge.Id).CountAsync(p => p.TeamId == team.Id, ct) >= challenge.TeamMaximumMembers) throw Conflict(ChallengeErrorCodes.TeamFull);
        participant.TeamId = team.Id;
        team.CaptainUserId ??= participant.UserId;
    }

    /// <summary>
    /// Takes a tracked participant out of their team. The member who has been in the challenge longest follows a captain, and
    /// a team nobody is left in goes away, unless an admin <paramref name="keepEmpty"/> it for others. A copied one stays for
    /// those who were on it before and have not joined yet.
    /// </summary>
    public static async Task RemoveMemberAsync(ChallengesDbContext db, ChallengeParticipant participant, bool keepEmpty, CancellationToken ct)
    {
        if (participant.TeamId is not { } teamId) return;
        var team = await db.Teams.SingleAsync(t => t.Id == teamId, ct);
        var next = await Members(db, participant.ChallengeId).Where(p => p.TeamId == teamId && p.UserId != participant.UserId)
            .OrderBy(p => p.JoinedAtUtc).ThenBy(p => p.Id).Select(p => (Guid?)p.UserId).FirstOrDefaultAsync(ct);
        participant.TeamId = null;
        if (team.CaptainUserId == participant.UserId) team.CaptainUserId = next;
        if (next is not null || keepEmpty || team.CopiedFromTeamId is not null) return;
        await ClearAsync(db, team, ct);
        db.Teams.Remove(team);
    }

    /// <summary>Takes everyone out of the team, also riders who left the challenge through a release that knew no teams.</summary>
    public static async Task ClearAsync(ChallengesDbContext db, ChallengeTeam team, CancellationToken ct)
    {
        foreach (var member in await db.Participants.Where(p => p.ChallengeId == team.ChallengeId && p.TeamId == team.Id).ToListAsync(ct)) member.TeamId = null;
    }

    /// <summary>128 random bits, safe in an address.</summary>
    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    public static ChallengeException Conflict(string code) => new(409, code);

    public static ChallengeTeamRulesDTO? Rules(Challenge c) =>
        c.TeamRule is { } rule ? new(rule, c.TeamBestMembers, c.TeamMaximumMembers ?? 0, !c.TeamsOnly, c.TeamGoals) : null;
}
