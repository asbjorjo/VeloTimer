using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>What admins do with challenges. Every change is written to the history in the same transaction.</summary>
public sealed class ChallengeService(ChallengesDbContext db, IChallengeFacilitySource facilities, IChallengeScoreSource scores, TimeProvider clock)
{
    // PostgreSQL keeps microseconds; what is returned is what is stored.
    private DateTime Now => clock.GetUtcNow().UtcDateTime is var now ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) : default;

    /// <summary>Challenges the caller runs, optionally those that name one facility; newest period first.</summary>
    public async Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(ChallengeAccess access, Guid? facilityId, CancellationToken ct)
    {
        var query = db.Challenges.AsNoTracking().Include(c => c.Facilities).AsQueryable();
        if (access.Facilities is { } granted) query = query.Where(c => !c.AllFacilities && c.Facilities.All(f => granted.Contains(f.FacilityId)));
        if (facilityId is { } facility) query = query.Where(c => c.AllFacilities || c.Facilities.Any(f => f.FacilityId == facility));
        var now = Now;
        return (await query.OrderByDescending(c => c.FromUtc).ThenBy(c => c.Id).ToListAsync(ct)).Select(c => new ChallengeSummaryDTO(
            c.Id, c.Version, c.StateAt(now), c.EnglishName, c.NorwegianName, c.AllFacilities, Names(c), c.Metric, Utc(c.FromUtc), Utc(c.ToUtc),
            c.TimeZone, c.HeldAtUtc is not null, c.ArchivedAtUtc is not null, Utc(c.UpdatedAtUtc))).ToList();
    }

    public async Task<ChallengeAdministrationDTO> GetAsync(Guid id, ChallengeAccess access, CancellationToken ct) =>
        Dto(await LoadAsync(id, access, ct));

    public async Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await AddAsync(draft, author, access, ct);
        Audit(challenge, ChallengeActions.Created, author);
        await db.SaveChangesAsync(ct);
        return Dto(challenge);
    }

    /// <summary>A checked draft, not saved yet.</summary>
    private async Task<Challenge> AddAsync(ChallengeDraftDTO draft, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var normalised = Normalize(draft);
        access.Require(normalised.AllFacilities, normalised.FacilityIds);
        var challenge = new Challenge
        {
            Id = Guid.CreateVersion7(), EnglishName = "", NorwegianName = "", TimeZone = "", CreatedAtUtc = Now, UpdatedAtUtc = Now, UpdatedBy = author
        };
        Apply(challenge, normalised, await CheckAsync(normalised, ct));
        db.Challenges.Add(challenge);
        return challenge;
    }

    /// <summary>A new draft with the same settings and, when asked, the same teams.</summary>
    public async Task<ChallengeAdministrationDTO> CopyAsync(Guid id, bool teams, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var source = await LoadAsync(id, access, ct);
        // A challenge at all facilities holds the ones that counted; the copy is at all facilities again.
        var copy = await AddAsync(Draft(source), author, access, ct);
        var copied = teams && source.TeamRule is not null ? await ChallengeTeams.CopyAsync(db, source, copy, Now, ct) : 0;
        Audit(copy, ChallengeActions.Created, author, copied > 0 ? $"teams={copied}" : null);
        await db.SaveChangesAsync(ct);
        return Dto(copy);
    }

    public async Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        var normalised = Normalize(request.Challenge);
        access.Require(normalised.AllFacilities, normalised.FacilityIds);
        var state = challenge.StateAt(Now);
        if (state is ChallengeState.Final or ChallengeState.Cancelled) throw WrongState();
        if (ChallengeRules.SameRules(Draft(challenge), normalised))
        {
            ApplyTexts(challenge, normalised);
        }
        else
        {
            if (state is ChallengeState.Running or ChallengeState.Settling) throw new ChallengeException(409, ChallengeErrorCodes.Locked);
            var names = await CheckAsync(normalised, ct);
            // Riders change teams under the row lock without a new version: hold it from the check until the new rules are saved.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM challenges.challenge WHERE id = {id} FOR UPDATE", ct);
            await RequireTeamsFitAsync(challenge, normalised.Teams, ct);
            Apply(challenge, normalised, names);
            if (state != ChallengeState.Draft)
            {
                RequireJoinable(challenge);
                challenge.RulesSetAtUtc = Now;
            }
            var saved = await SaveAsync(challenge, ChallengeActions.Updated, author, null, ct);
            await transaction.CommitAsync(ct);
            return saved;
        }
        return await SaveAsync(challenge, ChallengeActions.Updated, author, null, ct);
    }

    /// <summary>Only a draft: anything riders have seen is cancelled and kept.</summary>
    public async Task DeleteAsync(Guid id, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct);
        if (challenge.Status != ChallengeStatus.Draft) throw WrongState();
        db.Challenges.Remove(challenge);
        await CommitAsync(ct);
    }

    public async Task<ChallengeAdministrationDTO> PublishAsync(Guid id, ChallengeActionRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.Status != ChallengeStatus.Draft) throw WrongState();
        // Facilities and items may have changed since the draft was saved.
        var draft = Draft(challenge);
        Apply(challenge, draft, await CheckAsync(draft, ct));
        RequireJoinable(challenge);
        challenge.Status = ChallengeStatus.Published;
        challenge.PublishedAtUtc = challenge.RulesSetAtUtc = Now;
        return await SaveAsync(challenge, ChallengeActions.Published, author, null, ct);
    }

    public async Task<ChallengeAdministrationDTO> CancelAsync(Guid id, ChallengeActionRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.Status != ChallengeStatus.Published) throw WrongState();
        challenge.Status = ChallengeStatus.Cancelled;
        challenge.RefreshDueAtUtc = null;
        challenge.HeldAtUtc = null;
        challenge.HoldReason = null;
        return await SaveAsync(challenge, ChallengeActions.Cancelled, author, Reason(request), ct);
    }

    /// <summary>Keeps the result from becoming final while something is checked. Standings go on.</summary>
    public async Task<ChallengeAdministrationDTO> HoldAsync(Guid id, ChallengeActionRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.Status != ChallengeStatus.Published || challenge.HeldAtUtc is not null) throw WrongState();
        challenge.HeldAtUtc = Now;
        challenge.HoldReason = Reason(request);
        challenge.FinishRequestedAtUtc = null;
        return await SaveAsync(challenge, ChallengeActions.Held, author, challenge.HoldReason, ct);
    }

    public async Task<ChallengeAdministrationDTO> ReleaseAsync(Guid id, ChallengeActionRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.Status != ChallengeStatus.Published || challenge.HeldAtUtc is null) throw WrongState();
        challenge.HeldAtUtc = null;
        challenge.HoldReason = null;
        challenge.RefreshDueAtUtc = null;
        return await SaveAsync(challenge, ChallengeActions.Released, author, Reason(request), ct);
    }

    /// <summary>Ends the settling early. The worker makes the result final from a fresh reading.</summary>
    public async Task<ChallengeAdministrationDTO> FinishAsync(Guid id, ChallengeActionRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.StateAt(Now) != ChallengeState.Settling || challenge.HeldAtUtc is not null) throw WrongState();
        challenge.FinishRequestedAtUtc = Now;
        challenge.RefreshDueAtUtc = null;
        return await SaveAsync(challenge, ChallengeActions.FinishRequested, author, Reason(request), ct);
    }

    /// <summary>Takes a finished or cancelled challenge out of the lists, or puts it back.</summary>
    public async Task<ChallengeAdministrationDTO> ArchiveAsync(Guid id, ChallengeActionRequest request, bool archive, string? author, ChallengeAccess access,
        CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct, request.ExpectedVersion);
        if (challenge.Status is not (ChallengeStatus.Final or ChallengeStatus.Cancelled) || challenge.ArchivedAtUtc is not null == archive) throw WrongState();
        challenge.ArchivedAtUtc = archive ? Now : null;
        return await SaveAsync(challenge, archive ? ChallengeActions.Archived : ChallengeActions.Restored, author, null, ct);
    }

    public async Task<ChallengeStandingsDTO> StandingsAsync(Guid id, ChallengeAccess access, CancellationToken ct)
    {
        var challenge = await LoadAsync(id, access, ct);
        return await ChallengeRanking.ReadAsync(db, scores, challenge, ct);
    }

    public async Task<IReadOnlyList<ChallengeTrophyDTO>> TrophiesAsync(Guid id, ChallengeAccess access, CancellationToken ct)
    {
        await LoadAsync(id, access, ct);
        // Why a trophy was withdrawn can say who a private rider is, so only the platform reads it, here and in the history.
        var trophies = await db.Trophies.AsNoTracking().Where(t => t.ChallengeId == id)
            .OrderByDescending(t => t.Kind).ThenBy(t => t.Kind == ChallengeTrophyKind.Goal || t.Kind == ChallengeTrophyKind.TeamGoal ? -t.Level : t.Level).ThenBy(t => t.Id).ToListAsync(ct);
        var names = await ChallengeRanking.NamesAsync(scores, trophies.Select(t => t.UserId), ct);
        return trophies.Select(t =>
        {
            var name = names.TryGetValue(t.UserId, out var known) && known.IsPublic ? known.Name : null;
            return new ChallengeTrophyDTO(t.Id, name is null ? null : t.UserId, name, t.Kind, t.Level, t.Score, Utc(t.AwardedAtUtc),
                t.WithdrawnAtUtc is { } at ? Utc(at) : null, access.IsPlatform ? t.WithdrawnReason : null, t.TeamName);
        }).ToList();
    }

    /// <summary>Platform admins only. The row stays, so the trophy cannot be given again.</summary>
    public async Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, string? author, ChallengeAccess access, CancellationToken ct)
    {
        access.RequirePlatform();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw Field("reason", ChallengeFieldCodes.Required);
        if (reason.Length > ChallengeLimits.MaximumReasonLength) throw Field("reason", ChallengeFieldCodes.TooLong);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = Now;
        var withdrawn = await db.Trophies.Where(t => t.Id == trophyId && t.ChallengeId == id && t.WithdrawnAtUtc == null).ExecuteUpdateAsync(set => set
            .SetProperty(t => t.WithdrawnAtUtc, now).SetProperty(t => t.WithdrawnBy, author).SetProperty(t => t.WithdrawnReason, reason), ct);
        if (withdrawn == 0)
            throw await db.Trophies.AnyAsync(t => t.Id == trophyId && t.ChallengeId == id, ct) ? WrongState() : new ChallengeException(404, ChallengeErrorCodes.NotFound);
        // Not the reason or the rider: facility admins read the history (see TrophiesAsync).
        db.Audits.Add(new ChallengeAudit { ChallengeId = id, AtUtc = now, Action = ChallengeActions.TrophyWithdrawn, Actor = author, Detail = $"trophy={trophyId}" });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<ChallengeHistoryEntryDTO>> HistoryAsync(Guid id, ChallengeAccess access, CancellationToken ct)
    {
        await LoadAsync(id, access, ct);
        return (await db.Audits.AsNoTracking().Where(a => a.ChallengeId == id).OrderByDescending(a => a.Id).Take(200).ToListAsync(ct))
            .Select(a => new ChallengeHistoryEntryDTO(Utc(a.AtUtc), a.Action, a.Actor, a.Detail)).ToList();
    }

    internal async Task<Challenge> LoadAsync(Guid id, ChallengeAccess access, CancellationToken ct, long? expectedVersion = null)
    {
        var challenge = await db.Challenges.Include(c => c.Facilities).Include(c => c.Goals).AsSplitQuery().SingleOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new ChallengeException(404, ChallengeErrorCodes.NotFound);
        access.Require(challenge.AllFacilities, challenge.Facilities.Select(f => f.FacilityId));
        if (expectedVersion is { } version && version != challenge.Version) throw new ChallengeException(409, ChallengeErrorCodes.VersionConflict);
        return challenge;
    }

    private async Task<ChallengeAdministrationDTO> SaveAsync(Challenge challenge, string action, string? author, string? detail, CancellationToken ct)
    {
        challenge.Version++;
        challenge.UpdatedAtUtc = Now;
        challenge.UpdatedBy = author;
        Audit(challenge, action, author, detail);
        await CommitAsync(ct);
        return Dto(challenge);
    }

    private async Task CommitAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ChallengeException(409, ChallengeErrorCodes.VersionConflict); }
    }

    private void Audit(Challenge challenge, string action, string? author, string? detail = null) =>
        db.Audits.Add(new ChallengeAudit { ChallengeId = challenge.Id, AtUtc = Now, Action = action, Actor = author, Detail = detail });

    private static ChallengeDraftDTO Normalize(ChallengeDraftDTO draft) =>
        ChallengeRules.Normalize(draft, out var errors) ?? throw new ChallengeValidationException(errors);

    /// <summary>The names of the chosen facilities. Throws when one is unknown or runs another sport, or the item is unknown.</summary>
    private async Task<Dictionary<Guid, string>> CheckAsync(ChallengeDraftDTO draft, CancellationToken ct)
    {
        try
        {
            var known = (await facilities.ListAsync(ct)).ToDictionary(f => f.Id);
            if (draft.FacilityIds.Any(id => !known.ContainsKey(id))) throw Field("facilityIds", ChallengeFieldCodes.NotFound);
            if (draft.FacilityIds.Any(id => known[id].Sport != draft.Sport)) throw Field("facilityIds", ChallengeFieldCodes.OtherSport);
            if (draft.StatisticsItemId is { } item && await scores.ItemNameAsync(item, ct) is null) throw Field("statisticsItemId", ChallengeFieldCodes.NotFound);
            return draft.FacilityIds.ToDictionary(id => id, id => known[id].Name);
        }
        catch (ChallengeSourceException) { throw new ChallengeException(503, ChallengeErrorCodes.DependencyUnavailable); }
    }

    private void RequireJoinable(Challenge challenge)
    {
        if (challenge.Enrolment == ChallengeEnrolment.Join && challenge.ToUtc <= Now) throw Field("enrolment", ChallengeFieldCodes.AlreadyEnded);
        if (challenge.TeamRule is not null && challenge.TeamsLockedAt(Now)) throw Field("from", ChallengeFieldCodes.AlreadyStarted);
    }

    /// <summary>
    /// Riders may have made teams since the challenge was published: they must still have a place in it. A draft only has
    /// teams without members, copied or made by an admin, and they go with the rules.
    /// </summary>
    private async Task RequireTeamsFitAsync(Challenge challenge, ChallengeTeamRulesDTO? rules, CancellationToken ct)
    {
        var id = challenge.Id;
        if (rules is null)
        {
            if (challenge.Status == ChallengeStatus.Draft) await db.Teams.Where(t => t.ChallengeId == id).ExecuteDeleteAsync(ct);
            else if (await db.Teams.AnyAsync(t => t.ChallengeId == id, ct)) throw Field("teams", ChallengeFieldCodes.InUse);
        }
        else if (await ChallengeTeams.Members(db, id).GroupBy(p => p.TeamId).AnyAsync(g => g.Count() > rules.MaximumMembers, ct))
            throw Field("teams.maximumMembers", ChallengeFieldCodes.TooFew);
    }

    private static void ApplyTexts(Challenge challenge, ChallengeDraftDTO draft)
    {
        (challenge.EnglishName, challenge.EnglishDescription) = (draft.English.Name, draft.English.Description);
        (challenge.NorwegianName, challenge.NorwegianDescription) = (draft.Norwegian.Name, draft.Norwegian.Description);
        challenge.SettlingHours = draft.SettlingHours;
    }

    private static void Apply(Challenge challenge, ChallengeDraftDTO draft, IReadOnlyDictionary<Guid, string> names)
    {
        ApplyTexts(challenge, draft);
        challenge.Sport = draft.Sport;
        challenge.AllFacilities = draft.AllFacilities;
        challenge.Metric = draft.Metric;
        if (challenge.StatisticsItemId != draft.StatisticsItemId) challenge.ItemName = null;
        challenge.StatisticsItemId = draft.StatisticsItemId;
        challenge.FromUtc = draft.From.UtcDateTime;
        challenge.ToUtc = draft.To.UtcDateTime;
        challenge.TimeZone = draft.TimeZone;
        challenge.Enrolment = draft.Enrolment;
        challenge.PlacementTrophies = draft.PlacementTrophies;
        challenge.TeamRule = draft.Teams?.Rule;
        challenge.TeamBestMembers = draft.Teams?.BestMembers;
        challenge.TeamMaximumMembers = draft.Teams?.MaximumMembers;
        challenge.TeamsOnly = draft.Teams is { RankRiders: false };
        challenge.TeamGoals = draft.Teams?.Goals?.ToArray() ?? [];
        challenge.Facilities.RemoveAll(f => !names.ContainsKey(f.FacilityId));
        foreach (var (id, name) in names)
            if (challenge.Facilities.Find(f => f.FacilityId == id) is { } facility) facility.Name = name;
            else challenge.Facilities.Add(new ChallengeFacility { ChallengeId = challenge.Id, FacilityId = id, Name = name });
        challenge.Goals.RemoveAll(g => g.Level > draft.Goals.Count);
        foreach (var (target, level) in draft.Goals.Select((target, index) => (target, index + 1)))
            if (challenge.Goals.Find(g => g.Level == level) is { } goal) goal.Target = target;
            else challenge.Goals.Add(new ChallengeGoal { ChallengeId = challenge.Id, Level = level, Target = target });
    }

    private static ChallengeDraftDTO Draft(Challenge c) => new(new(c.EnglishName, c.EnglishDescription), new(c.NorwegianName, c.NorwegianDescription),
        c.Sport, c.AllFacilities, c.AllFacilities ? [] : c.Facilities.Select(f => f.FacilityId).Order().ToList(), c.Metric, c.StatisticsItemId,
        Utc(c.FromUtc), Utc(c.ToUtc), c.TimeZone, c.Enrolment, c.Goals.OrderBy(g => g.Level).Select(g => g.Target).ToList(), c.PlacementTrophies, c.SettlingHours,
        ChallengeTeams.Rules(c));

    private ChallengeAdministrationDTO Dto(Challenge c) => new(c.Id, c.Version, c.StateAt(Now), Draft(c), Names(c), c.ItemName, Utc(c.PublishedAtUtc),
        c.Status == ChallengeStatus.Published ? Utc(c.SettlesAtUtc) : null, Utc(c.FinalAtUtc), c.HeldAtUtc is not null, c.HoldReason,
        c.FinishRequestedAtUtc is not null && c.Status == ChallengeStatus.Published, c.ArchivedAtUtc is not null, Utc(c.StandingsAtUtc), c.StandingsProblem,
        c.RecomputePending && c.Status == ChallengeStatus.Published, Utc(c.UpdatedAtUtc), c.UpdatedBy);

    private static List<ChallengeFacilityDTO> Names(Challenge c) =>
        c.Facilities.Select(f => new ChallengeFacilityDTO(f.FacilityId, f.Name)).OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.Id).ToList();

    private static string? Reason(ChallengeActionRequest request)
    {
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        return reason?.Length > ChallengeLimits.MaximumReasonLength ? throw Field("reason", ChallengeFieldCodes.TooLong) : reason;
    }

    private static ChallengeException WrongState() => new(409, ChallengeErrorCodes.WrongState);
    private static ChallengeValidationException Field(string field, string code) => new(new Dictionary<string, string[]> { [field] = [code] });
    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset? Utc(DateTime? value) => value is { } known ? Utc(known) : null;
}
