using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Access.Storage;

namespace VeloTime.Module.Access.Service;

/// <summary>
/// Riding teams (docs/team-pursuit-plan.md, api/access-contract.md "Riding teams"). Being in the team is what opens it: no
/// role or permission does, so platform admins see a team only when they join it like anyone else.
/// </summary>
public sealed class RidingTeamService(AccessDbContext db, TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime is var now ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) : default;

    public async Task<IReadOnlyList<RidingTeamDTO>> ListAsync(Guid caller, CancellationToken ct)
    {
        var mine = db.RidingTeamPeople.Where(p => p.UserId == caller && p.LeftAt == null).Select(p => p.TeamId);
        var teams = await db.RidingTeams.AsNoTracking().Where(t => t.DeletedAt == null && mine.Contains(t.Id)).ToListAsync(ct);
        var ids = teams.Select(t => t.Id).ToList();
        var people = (await db.RidingTeamPeople.AsNoTracking().Where(p => ids.Contains(p.TeamId) && p.LeftAt == null).ToListAsync(ct))
            .ToLookup(p => p.TeamId);
        return teams.Where(t => people[t.Id].Any(p => p.UserId == caller))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).Select(t => ToDto(t, [.. people[t.Id]], caller)).ToList();
    }

    public async Task<RidingTeamDTO> GetAsync(Guid caller, Guid id, CancellationToken ct)
    {
        var team = await db.RidingTeams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id && t.DeletedAt == null, ct) ?? throw NotFound();
        return ToDto(team, await db.RidingTeamPeople.AsNoTracking().Where(p => p.TeamId == id && p.LeftAt == null).ToListAsync(ct), caller);
    }

    public async Task<RidingTeamDTO> CreateAsync(Guid caller, string? callerName, CreateRidingTeamRequest request, CancellationToken ct)
    {
        var name = TeamName(request.Name);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CheckTeamsAsync(caller, ct);
        var now = Now;
        var team = new RidingTeam
        {
            Id = Guid.CreateVersion7(), Name = name, RiderLink = NewLink(), CoachLink = NewLink(), CreatedBy = caller, CreatedAt = now
        };
        var person = Person(team.Id, caller, callerName, request.Rides ? RidingTeamRoles.Rider : RidingTeamRoles.Coach, manages: true, now, sharesAfter: null);
        db.Add(team);
        db.Add(person);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(team, [person], caller);
    }

    public Task<RidingTeamDTO> RenameAsync(Guid caller, Guid id, string? name, CancellationToken ct)
    {
        var valid = TeamName(name);
        return ManageAsync(caller, id, (team, _) => team.Name = valid, ct);
    }

    public Task DeleteAsync(Guid caller, Guid id, CancellationToken ct) => ManageAsync(caller, id, (team, people) => End(team, people, caller), ct);

    public Task<RidingTeamDTO> ReplaceLinkAsync(Guid caller, Guid id, string role, CancellationToken ct)
    {
        if (!RidingTeamRoles.IsKnown(role)) throw new AccessException(AccessProblemCodes.UnknownRole, 400, "Links are for a rider or a coach.");
        return ManageAsync(caller, id, (team, _) =>
        {
            if (role == RidingTeamRoles.Rider) team.RiderLink = NewLink();
            else team.CoachLink = NewLink();
        }, ct);
    }

    public Task<RidingTeamDTO> SetManagerAsync(Guid caller, Guid id, Guid userId, bool manages, CancellationToken ct) =>
        ManageAsync(caller, id, (_, people) =>
        {
            var person = people.SingleOrDefault(p => p.UserId == userId) ?? throw NotFound();
            if (!manages && person.Manages) KeepManager(people, person);
            person.Manages = manages;
        }, ct);

    /// <summary>The caller's own choice: nobody can make it for them.</summary>
    public async Task<RidingTeamDTO> SharePowerAsync(Guid caller, Guid id, bool shares, CancellationToken ct)
    {
        var (team, people) = await ChangeAsync(id, (_, people) =>
        {
            var me = people.SingleOrDefault(p => p.UserId == caller) ?? throw NotFound();
            if (me.Role != RidingTeamRoles.Rider) throw new AccessException(AccessProblemCodes.Forbidden, 403, "Only the team's riders have power to share.");
            me.PowerSharedAt = shares ? me.PowerSharedAt ?? Now : null;
        }, ct);
        return ToDto(team, people, caller);
    }

    /// <summary>
    /// Takes someone out: the caller themself, or anyone for a manager. The last one out deletes the team. When a manager takes
    /// someone out the links are replaced, or that person could walk straight back in.
    /// </summary>
    public Task RemoveAsync(Guid caller, Guid id, Guid userId, CancellationToken ct) => ChangeAsync(id, (team, people) =>
    {
        var me = people.SingleOrDefault(p => p.UserId == caller) ?? throw NotFound();
        if (userId != caller && !me.Manages) throw Forbidden();
        var person = people.SingleOrDefault(p => p.UserId == userId) ?? throw NotFound();
        if (people.Count == 1)
        {
            End(team, people, caller);
            return;
        }
        if (person.Manages) KeepManager(people, person);
        Leave(person, caller);
        if (userId != caller) (team.RiderLink, team.CoachLink) = (NewLink(), NewLink());
    }, ct);

    public async Task<RidingTeamInviteDTO> PreviewAsync(Guid caller, string? token, CancellationToken ct)
    {
        var (team, role) = await FindAsync(token, ct);
        var people = await db.RidingTeamPeople.AsNoTracking().Where(p => p.TeamId == team.Id && p.LeftAt == null).ToListAsync(ct);
        var current = people.SingleOrDefault(p => p.UserId == caller)?.Role;
        return new(team.Id, team.Name, role, people.Count(p => p.Role == RidingTeamRoles.Rider), current, current != role && IsFull(people, role));
    }

    /// <summary>
    /// Joins with a link. Someone already in the team with the other role changes to the link's: a rider who becomes a coach
    /// stops sharing, and a coach who becomes a rider starts.
    /// </summary>
    public async Task<RidingTeamDTO> AcceptAsync(Guid caller, string? callerName, string? token, CancellationToken ct)
    {
        var (found, _) = await FindAsync(token, ct);
        await ChangeAsync(found.Id, async (team, people) =>
        {
            // Read again under the lock: the link may just have been replaced.
            var role = RoleOf(team, token!.Trim()) ?? throw LinkNotFound();
            var me = people.SingleOrDefault(p => p.UserId == caller);
            if (me?.Role == role) return;
            if (IsFull(people, role)) throw new AccessException(AccessProblemCodes.TeamFull, 409, "The team is full.");
            if (me is null) await CheckTeamsAsync(caller, ct);
            else
            {
                Leave(me, caller);
                // The index allows one open stay, so the old one is closed first.
                await db.SaveChangesAsync(ct);
            }
            var stopped = await db.RidingTeamPeople.Where(p => p.TeamId == team.Id && p.UserId == caller && p.Role == RidingTeamRoles.Rider)
                .MaxAsync(p => p.LeftAt, ct);
            db.Add(Person(team.Id, caller, callerName, role, me?.Manages ?? false, Now, stopped));
        }, ct);
        return await GetAsync(caller, found.Id, ct);
    }

    private async Task<RidingTeamDTO> ManageAsync(Guid caller, Guid id, Action<RidingTeam, List<RidingTeamPerson>> change, CancellationToken ct)
    {
        var (team, people) = await ChangeAsync(id, (team, people) =>
        {
            var me = people.SingleOrDefault(p => p.UserId == caller) ?? throw NotFound();
            if (!me.Manages) throw Forbidden();
            change(team, people);
        }, ct);
        return ToDto(team, people, caller);
    }

    private Task<(RidingTeam, List<RidingTeamPerson>)> ChangeAsync(Guid id, Action<RidingTeam, List<RidingTeamPerson>> change, CancellationToken ct) =>
        ChangeAsync(id, (team, people) => { change(team, people); return Task.CompletedTask; }, ct);

    /// <summary>Runs a change under the team's row lock, so limits and "keeps a manager" hold when people act at once.</summary>
    private async Task<(RidingTeam, List<RidingTeamPerson>)> ChangeAsync(Guid id, Func<RidingTeam, List<RidingTeamPerson>, Task> change, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var team = await db.RidingTeams.FromSql($"SELECT * FROM access.riding_team WHERE id = {id} AND deleted_at IS NULL FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw NotFound();
        var people = await db.RidingTeamPeople.Where(p => p.TeamId == id && p.LeftAt == null).ToListAsync(ct);
        await change(team, people);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (team, people);
    }

    private async Task<(RidingTeam Team, string Role)> FindAsync(string? token, CancellationToken ct)
    {
        var link = token?.Trim();
        if (string.IsNullOrEmpty(link) || link.Length > 64) throw LinkNotFound();
        var team = await db.RidingTeams.AsNoTracking()
            .SingleOrDefaultAsync(t => t.DeletedAt == null && (t.RiderLink == link || t.CoachLink == link), ct) ?? throw LinkNotFound();
        return (team, RoleOf(team, link)!);
    }

    private static string? RoleOf(RidingTeam team, string link) =>
        team.RiderLink == link ? RidingTeamRoles.Rider : team.CoachLink == link ? RidingTeamRoles.Coach : null;

    /// <summary>Call it in the transaction that adds the person: it takes their lock, so joining several teams at once can't
    /// pass the limit. The lock comes after a team's row lock, never before one.</summary>
    private async Task CheckTeamsAsync(Guid caller, CancellationToken ct)
    {
        var key = $"riding-team-person:{caller:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        if (await db.RidingTeamPeople.CountAsync(p => p.UserId == caller && p.LeftAt == null, ct) >= RidingTeamLimits.TeamsPerPerson)
            throw new AccessException(AccessProblemCodes.TeamLimit, 409, $"You can be in {RidingTeamLimits.TeamsPerPerson} teams; leave one first.");
    }

    private void End(RidingTeam team, List<RidingTeamPerson> people, Guid by)
    {
        team.DeletedAt = Now;
        foreach (var person in people) Leave(person, by);
    }

    private void Leave(RidingTeamPerson person, Guid by) => (person.LeftAt, person.EndedBy) = (Now, by);

    private static void KeepManager(List<RidingTeamPerson> people, RidingTeamPerson leaving)
    {
        if (!people.Any(p => p.Manages && p.Id != leaving.Id))
            throw new AccessException(AccessProblemCodes.LastTeamManager, 409, "A team keeps at least one manager. Make someone else a manager first.");
    }

    private static bool IsFull(List<RidingTeamPerson> people, string role) =>
        people.Count(p => p.Role == role) >= (role == RidingTeamRoles.Rider ? RidingTeamLimits.Riders : RidingTeamLimits.Coaches);

    private static RidingTeamPerson Person(Guid teamId, Guid userId, string? name, string role, bool manages, DateTime now,
        DateTime? sharesAfter) => new()
    {
        Id = Guid.CreateVersion7(), TeamId = teamId, UserId = userId, Name = AccessService.DisplayName(name), Role = role, Manages = manages, JoinedAt = now,
        SharesAfter = sharesAfter
    };

    private static string TeamName(string? value) => value?.Trim() is { Length: > 0 and <= RidingTeamLimits.NameMaxLength } name
        ? name : throw new AccessException(AccessProblemCodes.TeamName, 400, $"The name must be 1 to {RidingTeamLimits.NameMaxLength} characters.");

    private static string NewLink() => AccessService.Base64Url(RandomNumberGenerator.GetBytes(24));

    /// <summary>The team as <paramref name="caller"/> sees it; 404 when they are not in it.</summary>
    private static RidingTeamDTO ToDto(RidingTeam team, List<RidingTeamPerson> people, Guid caller)
    {
        var me = people.SingleOrDefault(p => p.UserId == caller) ?? throw NotFound();
        return new(team.Id, team.Name, Utc(team.CreatedAt), me.Role, me.Manages,
            people.OrderByDescending(p => p.Role, StringComparer.Ordinal).ThenBy(p => p.JoinedAt).ThenBy(p => p.Id)
                .Select(p => new RidingTeamPersonDTO(p.UserId, p.Name, p.Role, p.Manages, Utc(p.JoinedAt),
                    p.SharesAfter is { } after ? Utc(after) : null, p.UserId == caller, p.PowerSharedAt is not null)).ToList(),
            me.Manages ? team.RiderLink : null, me.Manages ? team.CoachLink : null);
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static AccessException NotFound() => new(AccessProblemCodes.TeamNotFound, 404, "Team not found.");
    private static AccessException LinkNotFound() => new(AccessProblemCodes.InviteNotFound, 404, "The link does not work any more.");
    private static AccessException Forbidden() => new(AccessProblemCodes.Forbidden, 403, "Only the team's managers can do this.");
}
