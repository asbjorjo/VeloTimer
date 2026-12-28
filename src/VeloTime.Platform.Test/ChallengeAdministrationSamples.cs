using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>An in-memory Challenges admin API with one challenge in each state, for the page tests and the browser harness.</summary>
internal sealed class FakeChallengesAdministration : IChallengesAdministrationService
{
    public static readonly Guid FacilityId = FakeDisplaysAdministration.FacilityId;
    public static readonly Guid RunningId = Guid.Parse("0000c4a1-0000-0000-0000-000000000001");
    public static readonly Guid SettlingId = Guid.Parse("0000c4a1-0000-0000-0000-000000000002");
    public static readonly Guid FinalId = Guid.Parse("0000c4a1-0000-0000-0000-000000000003");
    public static readonly Guid DraftId = Guid.Parse("0000c4a1-0000-0000-0000-000000000004");
    /// <summary>Upcoming with teams; riders have joined and made two of them.</summary>
    public static readonly Guid TeamsId = Guid.Parse("0000c4a1-0000-0000-0000-000000000005");
    private ChallengeTeamsAdministrationDTO _teams = new([], []);
    private static readonly string[] Riders =
        ["Ida Solberg", "Jonas Berg", "Maja Lunde", "Emil Haugen", "Sara Nygård", "Oskar Dahl", "Nora Vik", "Henrik Moen", "Thea Strand", "Lars Bakke"];

    private readonly Dictionary<Guid, ChallengeAdministrationDTO> _challenges = [];
    private readonly Dictionary<Guid, List<ChallengeTrophyDTO>> _trophies = [];
    private readonly Dictionary<Guid, List<ChallengeHistoryEntryDTO>> _history = [];

    public bool? CopiedTeams { get; private set; }
    public List<(ChallengeAdminAction Action, ChallengeActionRequest Request)> Actions { get; } = [];

    public FakeChallengesAdministration()
    {
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddHours(-1);
        Add(DraftId, ChallengeState.Draft, Draft("January distance", "Januardistansen", ChallengeMetric.Distance, today.AddDays(5), today.AddDays(36), [100_000, 250_000, 500_000]));
        Add(RunningId, ChallengeState.Running, Draft("Christmas laps", "Julerunder", ChallengeMetric.Laps, today.AddDays(-4), today.AddDays(4), [100, 250, 500]) with
        {
            English = new("Christmas laps", "Ride as many laps as you can between Christmas and New Year."),
            Norwegian = new("Julerunder", "Kjør så mange runder du klarer i romjulen.")
        });
        Add(SettlingId, ChallengeState.Settling, Draft("Fast lap December", "Rask runde desember", ChallengeMetric.BestTime, today.AddDays(-30), today, [20, 18.5]) with
        {
            StatisticsItemId = Guid.NewGuid()
        });
        Add(FinalId, ChallengeState.Final, Draft("Autumn days", "Høstdager", ChallengeMetric.ActiveDays, today.AddDays(-90), today.AddDays(-30), [10, 20]));
        Add(TeamsId, ChallengeState.Upcoming, Draft("Club relay January", "Klubbstafetten januar", ChallengeMetric.Laps, today.AddDays(6), today.AddDays(37), []) with
        {
            Enrolment = ChallengeEnrolment.Join, Teams = new(ChallengeTeamRule.BestMembers, 3, 6, true, [500, 1000])
        });
        ChallengeTeamAdministrationDTO Team(string name, int members) => new(Guid.NewGuid(), name, members, name.ToLowerInvariant().Replace(' ', '-'), null, null);
        var (doctors, sprinters) = (Team("Spin doctors", 3), Team("The sprinters", 2));
        _teams = new([doctors, sprinters], [.. Riders.Take(8).Select((rider, i) => new ChallengeTeamRiderDTO(Guid.NewGuid(), i == 2 ? null : rider,
            i < 3 ? null : i < 6 ? doctors.Id : sprinters.Id, i is 3 or 6, null))]);
        _trophies[FinalId] = [
            .. Riders.Take(3).Select((rider, index) => Trophy(rider, ChallengeTrophyKind.Placement, index + 1, 24 - index)),
            Trophy(Riders[0], ChallengeTrophyKind.Goal, 2, 24), Trophy(null, ChallengeTrophyKind.Goal, 1, 14), Trophy(Riders[4], ChallengeTrophyKind.Goal, 1, 12)];
    }

    public static ChallengeDraftDTO Draft(string english, string norwegian, ChallengeMetric metric, DateTimeOffset from, DateTimeOffset to, double[] goals) =>
        new(new(english, null), new(norwegian, null), SportType.TrackCycling, false, [FacilityId], metric, null, from, to, "Europe/Oslo",
            ChallengeEnrolment.Everyone, goals, true, ChallengeLimits.DefaultSettlingHours);

    /// <summary>Someone else saves the challenge.</summary>
    public void SaveElsewhere(Guid id, Func<ChallengeDraftDTO, ChallengeDraftDTO> change) =>
        Put(_challenges[id] with { Challenge = change(_challenges[id].Challenge), UpdatedBy = "someone" });

    public Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ChallengeSummaryDTO>>(_challenges.Values
        .OrderByDescending(c => c.Challenge.From).Select(c => new ChallengeSummaryDTO(c.Id, c.Version, c.State, c.Challenge.English.Name, c.Challenge.Norwegian.Name,
            c.Challenge.AllFacilities, c.Facilities, c.Challenge.Metric, c.Challenge.From, c.Challenge.To, c.Challenge.TimeZone, c.IsHeld, c.IsArchived, c.UpdatedAt)).ToList());

    public Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Load(id));

    public Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct) =>
        Task.FromResult(Add(Guid.NewGuid(), ChallengeState.Draft, Valid(draft)));

    public Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct) =>
        Task.FromResult(Put(Load(id, request.ExpectedVersion) with { Challenge = Valid(request.Challenge) }));

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        if (Load(id).State != ChallengeState.Draft) throw new ChallengeUiException(409, ChallengeErrorCodes.WrongState);
        _challenges.Remove(id);
        return Task.CompletedTask;
    }

    public Task<ChallengeAdministrationDTO> CopyAsync(Guid id, bool teams, CancellationToken ct)
    {
        CopiedTeams = teams;
        return Task.FromResult(Add(Guid.NewGuid(), ChallengeState.Draft, Load(id).Challenge));
    }

    public Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct)
    {
        var challenge = Load(id, request.ExpectedVersion);
        Actions.Add((action, request));
        var (changed, entry) = action switch
        {
            ChallengeAdminAction.Publish => (challenge with { State = challenge.Challenge.From > DateTimeOffset.UtcNow ? ChallengeState.Upcoming : ChallengeState.Running }, ChallengeActions.Published),
            ChallengeAdminAction.Cancel => (challenge with { State = ChallengeState.Cancelled }, ChallengeActions.Cancelled),
            ChallengeAdminAction.Hold => (challenge with { IsHeld = true, HoldReason = request.Reason }, ChallengeActions.Held),
            ChallengeAdminAction.Release => (challenge with { IsHeld = false, HoldReason = null }, ChallengeActions.Released),
            ChallengeAdminAction.Finish => (challenge with { FinishRequested = true }, ChallengeActions.FinishRequested),
            ChallengeAdminAction.Archive => (challenge with { IsArchived = true }, ChallengeActions.Archived),
            _ => (challenge with { IsArchived = false }, ChallengeActions.Restored)
        };
        _history[id].Insert(0, new(DateTimeOffset.UtcNow, entry, "harness-admin", request.Reason));
        return Task.FromResult(Put(changed));
    }

    public Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct)
    {
        var challenge = Load(id);
        if (challenge.State is ChallengeState.Draft or ChallengeState.Upcoming) return Task.FromResult(new ChallengeStandingsDTO(false, null, 0, 0, []));
        double Score(int index) => challenge.Challenge.Metric switch
        {
            ChallengeMetric.Laps => 612 - index * 57,
            ChallengeMetric.BestTime => 17.412 + index * 0.337,
            _ => 24 - index * 2
        };
        return Task.FromResult(new ChallengeStandingsDTO(challenge.State == ChallengeState.Final, DateTimeOffset.UtcNow.AddSeconds(-40), Riders.Length + 2, 2,
            Riders.Select((rider, index) => new ChallengeStandingRowDTO(index + 1, Guid.NewGuid(), rider, Score(index), null, null, null,
                ChallengeRules.GoalLevel(challenge.Challenge.Metric, Score(index), challenge.Challenge.Goals.Select((goal, level) => (level + 1, goal))))).ToList()));
    }

    public Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ChallengeTrophyDTO>>(_trophies.GetValueOrDefault(id)?.ToList() ?? []);

    public Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct)
    {
        var index = _trophies[id].FindIndex(trophy => trophy.Id == trophyId);
        _trophies[id][index] = _trophies[id][index] with { WithdrawnAt = DateTimeOffset.UtcNow, WithdrawnReason = request.Reason };
        _history[id].Insert(0, new(DateTimeOffset.UtcNow, ChallengeActions.TrophyWithdrawn, "harness-admin", $"trophy={trophyId}"));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ChallengeHistoryEntryDTO>>(_history[id].ToList());

    public Task<ChallengeTeamsAdministrationDTO> GetTeamsAsync(Guid id, CancellationToken ct) => Task.FromResult(id == TeamsId ? _teams
        : new(CopiedTeams == true && Load(id).State == ChallengeState.Draft ? _teams.Teams.Select(t => t with { Id = Guid.NewGuid(), MemberCount = 0, InviteToken = null }).ToList() : [], []));

    public Task<ChallengeTeamsAdministrationDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) =>
        Teams(id, ChallengeActions.TeamCreated, request.Name, _teams with { Teams = [.. _teams.Teams, new(Guid.NewGuid(), request.Name!, 0, "made-by-admin", null, null)] });

    public Task<ChallengeTeamsAdministrationDTO> RenameTeamAsync(Guid id, Guid teamId, ChallengeTeamNameRequest request, CancellationToken ct) =>
        Teams(id, ChallengeActions.TeamRenamed, request.Name, _teams with { Teams = _teams.Teams.Select(t => t.Id == teamId ? t with { Name = request.Name! } : t).ToList() });

    public Task<ChallengeTeamsAdministrationDTO> RemoveTeamAsync(Guid id, Guid teamId, CancellationToken ct) => Teams(id, ChallengeActions.TeamRemoved, null,
        new(_teams.Teams.Where(t => t.Id != teamId).ToList(), _teams.Riders.Select(r => r.TeamId == teamId ? r with { TeamId = null, IsCaptain = false } : r).ToList()));

    public Task<ChallengeTeamsAdministrationDTO> MoveRiderAsync(Guid id, Guid participantId, MoveChallengeRiderRequest request, CancellationToken ct)
    {
        var riders = _teams.Riders.Select(r => r.Id == participantId ? r with { TeamId = request.TeamId, IsCaptain = false } : r).ToList();
        return Teams(id, ChallengeActions.TeamMemberMoved, "Spin doctors → The sprinters", new(_teams.Teams.Select(t => t with { MemberCount = riders.Count(r => r.TeamId == t.Id) }).ToList(), riders));
    }

    private Task<ChallengeTeamsAdministrationDTO> Teams(Guid id, string action, string? detail, ChallengeTeamsAdministrationDTO teams)
    {
        _history[id].Insert(0, new(DateTimeOffset.UtcNow, action, "harness-admin", detail));
        return Task.FromResult(_teams = teams);
    }

    private static ChallengeTrophyDTO Trophy(string? rider, ChallengeTrophyKind kind, int level, double score) =>
        new(Guid.NewGuid(), rider is null ? null : Guid.NewGuid(), rider, kind, level, score, DateTimeOffset.UtcNow.AddDays(-28), null, null, null);

    private ChallengeAdministrationDTO Add(Guid id, ChallengeState state, ChallengeDraftDTO draft)
    {
        var now = DateTimeOffset.UtcNow;
        _history[id] = [new(now.AddDays(-5), ChallengeActions.Created, "harness-admin", null)];
        if (state != ChallengeState.Draft) _history[id].Insert(0, new(now.AddDays(-4), ChallengeActions.Published, "harness-admin", null));
        if (state == ChallengeState.Final) _history[id].Insert(0, new(now.AddDays(-28), ChallengeActions.Finalised, null, "riders=12; trophies=6"));
        return _challenges[id] = new(id, 1, state, draft, draft.FacilityIds.Select(f => new ChallengeFacilityDTO(f, "Harness Arena")).ToList(),
            draft.Metric == ChallengeMetric.BestTime ? "Lap" : null, state == ChallengeState.Draft ? null : draft.From, draft.To.AddHours(draft.SettlingHours),
            state == ChallengeState.Final ? draft.To.AddHours(draft.SettlingHours) : null, false, null, false, false, now, null, false, now, "harness-admin");
    }

    private ChallengeAdministrationDTO Put(ChallengeAdministrationDTO challenge) =>
        _challenges[challenge.Id] = challenge with { Version = challenge.Version + 1, UpdatedAt = DateTimeOffset.UtcNow };

    private ChallengeAdministrationDTO Load(Guid id, long? expectedVersion = null)
    {
        if (!_challenges.TryGetValue(id, out var challenge)) throw new ChallengeUiException(404, ChallengeErrorCodes.NotFound);
        if (expectedVersion is { } version && version != challenge.Version) throw new ChallengeUiException(409, ChallengeErrorCodes.VersionConflict);
        return challenge;
    }

    private static ChallengeDraftDTO Valid(ChallengeDraftDTO draft) =>
        ChallengeRules.Normalize(draft, out var errors) ?? throw new ChallengeUiException(400, ChallengeErrorCodes.Invalid, errors);
}
