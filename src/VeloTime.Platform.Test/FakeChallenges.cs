using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>An in-memory riders' Challenges API with one challenge of each kind, for the page tests and the browser harness.</summary>
internal sealed class FakeChallenges : IChallengesService
{
    public static readonly Guid RunningId = Guid.Parse("0000c4a2-0000-0000-0000-000000000001");
    public static readonly Guid JoinedId = Guid.Parse("0000c4a2-0000-0000-0000-000000000002");
    public static readonly Guid UpcomingId = Guid.Parse("0000c4a2-0000-0000-0000-000000000003");
    public static readonly Guid FinalId = Guid.Parse("0000c4a2-0000-0000-0000-000000000004");
    public static readonly Guid BestTimeId = Guid.Parse("0000c4a2-0000-0000-0000-000000000005");
    /// <summary>With teams, not started: the rider has none yet, and <see cref="InviteToken"/> leads to one.</summary>
    public static readonly Guid TeamsUpcomingId = Guid.Parse("0000c4a2-0000-0000-0000-000000000006");
    /// <summary>With teams, running: the rider is the captain of one.</summary>
    public static readonly Guid TeamsRunningId = Guid.Parse("0000c4a2-0000-0000-0000-000000000007");
    public const string InviteToken = "sprinters-invite";
    private readonly Dictionary<Guid, ChallengeTeamDTO> _teams = [];
    private static readonly ChallengeFacilityDTO Arena = new(FakeDisplaysAdministration.FacilityId, "Harness Arena");
    private readonly Dictionary<Guid, RiderChallengeDTO> _challenges;

    public List<Guid?> Riders { get; } = [];
    public List<RiderTrophyDTO> Trophies { get; }
    /// <summary>Runs between reading a challenge and answering.</summary>
    public Func<Task>? Before { get; set; }

    public FakeChallenges()
    {
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddHours(-1);
        _challenges = new[]
        {
            Make(RunningId, ChallengeState.Running, "Christmas laps", "Julerunder", ChallengeMetric.Laps, today.AddDays(-4), today.AddDays(4), [100, 250, 500], 18,
                    new(today.AddDays(-4), 312, 3, 2, 2, 369, null)) with
                {
                    English = new("Christmas laps", "Ride as many laps as you can between Christmas and New Year."),
                    Norwegian = new("Julerunder", "Kjør så mange runder du klarer i romjulen.")
                },
            Make(BestTimeId, ChallengeState.Settling, "Fast 200 m", "Rask 200 m", ChallengeMetric.BestTime, today.AddDays(-30), today, [13, 12], 9,
                new(null, 12.418, 2, 1, 1, 12.081, null)) with { ItemName = "200 m flying", Enrolment = ChallengeEnrolment.Everyone },
            Make(UpcomingId, ChallengeState.Upcoming, "January distance", "Januardistansen", ChallengeMetric.Distance, today.AddDays(5), today.AddDays(36), [100_000, 250_000], 4, null),
            Make(JoinedId, ChallengeState.Running, "Ten days on the track", "Ti dager på banen", ChallengeMetric.ActiveDays, today.AddDays(-20), today.AddDays(20), [10], 31, null),
            Make(FinalId, ChallengeState.Final, "Autumn distance", "Høstdistansen", ChallengeMetric.Distance, today.AddDays(-50), today.AddDays(-20), [100_000, 250_000], 22,
                new(null, 262_500, 1, 2, null, null, null)) with { Enrolment = ChallengeEnrolment.Everyone },
            Make(TeamsUpcomingId, ChallengeState.Upcoming, "Club relay January", "Klubbstafetten januar", ChallengeMetric.Laps, today.AddDays(6), today.AddDays(37), [200], 7, null) with
                { Teams = new(ChallengeTeamRule.BestMembers, 3, 6, true, [600]), TeamCount = 2, PreviousTeam = "Watt and see" },
            Make(TeamsRunningId, ChallengeState.Running, "Teams of December", "Desemberlagene", ChallengeMetric.Laps, today.AddDays(-20), today.AddDays(5), [200], 23,
                new(today.AddDays(-22), 188, 7, 0, null, 201, new("Watt and see", 5, 811, 2, 1))) with { Teams = new(ChallengeTeamRule.BestMembers, 3, 6, true, [500, 1000]), TeamCount = 5 }
        }.ToDictionary(c => c.Id);
        _teams[TeamsRunningId] = new("Watt and see", 6, true, true, null, 811, 2,
        [
            new(Guid.NewGuid(), "Kari Nordmann", true, true, 188, false), new(Guid.NewGuid(), "Ida Solberg", false, false, 312, true), new(Guid.NewGuid(), "Emil Haugen", false, false, 290, true),
            new(Guid.NewGuid(), null, false, false, null, true), new(Guid.NewGuid(), "Oskar Dahl", false, false, null, false)
        ]);
        var final = _challenges[FinalId];
        Trophies =
        [
            Trophy(final, ChallengeTrophyKind.Placement, 1, "distance-gold", null),
            Trophy(final, ChallengeTrophyKind.Goal, 2, "distance-goal-2", 250_000),
            Trophy(_challenges[RunningId] with { Id = Guid.NewGuid(), English = new("Spring laps", null), Norwegian = new("Vårrunder", null) }, ChallengeTrophyKind.Placement, 2, "laps-silver", null),
            Trophy(_challenges[JoinedId] with { Id = Guid.NewGuid(), Progress = new(null, 11, 8, 1, 7, 12, null) }, ChallengeTrophyKind.Goal, 1, "days-goal-1", 10),
            Trophy(_challenges[BestTimeId] with { Id = Guid.NewGuid() }, ChallengeTrophyKind.Placement, 3, "time-bronze", null)
        ];
    }

    public RiderChallengeDTO? Find(Guid id) => _challenges.GetValueOrDefault(id);

    private static RiderChallengeDTO Make(Guid id, ChallengeState state, string english, string norwegian, ChallengeMetric metric, DateTimeOffset from, DateTimeOffset to,
        double[] goals, int riders, ChallengeProgressDTO? progress) =>
        new(id, state, new(english, null), new(norwegian, null), SportType.TrackCycling, false, [Arena], metric, null, from, to, "Europe/Oslo", ChallengeEnrolment.Join, goals, true,
            state == ChallengeState.Final ? null : to.AddHours(48), state == ChallengeState.Final ? to.AddHours(48) : null, state == ChallengeState.Upcoming ? null : DateTimeOffset.UtcNow.AddSeconds(-40),
            riders, progress, null, 0, null);

    private static RiderTrophyDTO Trophy(RiderChallengeDTO challenge, ChallengeTrophyKind kind, int level, string artwork, double? goal) =>
        new(Guid.NewGuid(), challenge.Id, kind, level, challenge.English.Name, challenge.Norwegian.Name, [Arena.Name], challenge.From, challenge.To, challenge.TimeZone, challenge.Metric,
            challenge.ItemName, challenge.Progress!.Score!.Value, challenge.Progress.Rank, goal, artwork, challenge.To.AddHours(48), null);

    public Task<IReadOnlyList<RiderChallengeDTO>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RiderChallengeDTO>>(_challenges.Values.OrderByDescending(c => c.To).ToList());

    public Task<IReadOnlyList<RiderChallengeDTO>> ListTakingPartAsync(Guid? riderId, CancellationToken ct)
    {
        Riders.Add(riderId);
        return Task.FromResult<IReadOnlyList<RiderChallengeDTO>>(_challenges.Values.Where(c => c.Progress is not null && c.State != ChallengeState.Final).OrderBy(c => c.To).ToList());
    }

    public Func<Exception>? TrophiesFail { get; set; }

    public Task<IReadOnlyList<RiderTrophyDTO>> ListTrophiesAsync(Guid? riderId, CancellationToken ct)
    {
        Riders.Add(riderId);
        return TrophiesFail is { } fail ? throw fail() : Task.FromResult<IReadOnlyList<RiderTrophyDTO>>(Trophies);
    }

    public async Task<RiderChallengeDTO> GetAsync(Guid id, CancellationToken ct)
    {
        var challenge = Load(id);
        if (Before is { } before) await before();
        return challenge;
    }

    public Task<ChallengeRankingDTO> GetRankingAsync(Guid id, CancellationToken ct)
    {
        var challenge = Load(id);
        string[] names = ["Ida Solberg", "Jonas Berg", "Maja Lunde", "Emil Haugen", "Sara Nygård", "Oskar Dahl"];
        double Score(int index) => challenge.Metric switch
        {
            ChallengeMetric.Laps => 426 - index * 57,
            ChallengeMetric.BestTime => 12.081 + index * 0.337,
            ChallengeMetric.Distance => 262_500 - index * 31_250,
            _ => 14 - index
        };
        var rows = names.Select((name, index) => new ChallengeRankingRowDTO(index + 1, name, index + 1 == challenge.Progress?.Rank, Score(index),
            VeloTime.Module.Challenges.Service.ChallengeRules.GoalLevel(challenge.Metric, Score(index), challenge.Goals.Select((goal, level) => (level + 1, goal))))).ToList();
        if (challenge.State == ChallengeState.Upcoming || challenge.Teams is { RankRiders: false }) rows = [];
        return Task.FromResult(new ChallengeRankingDTO(challenge.State == ChallengeState.Final, challenge.StandingsAt, challenge.RiderCount, 2, rows, Teams(challenge)));
    }

    private List<ChallengeTeamRankingRowDTO>? Teams(RiderChallengeDTO challenge)
    {
        if (challenge.Teams is null) return null;
        var own = _teams.GetValueOrDefault(challenge.Id);
        if (challenge.State == ChallengeState.Upcoming)
            return [new(null, "Spin doctors", 4, false, null, 0), new(null, "The sprinters", 3, false, null, 0), .. own is null ? [] : new[] { new ChallengeTeamRankingRowDTO(null, own.Name, own.Members.Count, true, null, 0) }];
        return [new(1, "Spin doctors", 6, false, 1042, 2), new(2, own!.Name, own.Members.Count, true, own.Score, 1), new(3, "The sprinters", 4, false, 655, 1), new(4, "Chain reaction", 5, false, 402, 0), new(null, "Late starters", 2, false, null, 0)];
    }

    public Task<ChallengeTeamDTO> GetTeamAsync(Guid id, CancellationToken ct) => Task.FromResult(Own(id));

    public Task<ChallengeTeamDTO> CreateTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct)
    {
        var name = Name(request.Name);
        return Task.FromResult(Enter(id, new(name, 6, true, false, "new-invite", null, null, [new(Guid.NewGuid(), "Kari Nordmann", true, true, null, false)])));
    }

    public Task<ChallengeTeamDTO> RenameTeamAsync(Guid id, ChallengeTeamNameRequest request, CancellationToken ct) => Task.FromResult(Put(id, Open(id) with { Name = Name(request.Name) }));

    public Task LeaveTeamAsync(Guid id, CancellationToken ct)
    {
        Open(id);
        _teams.Remove(id);
        _challenges[id] = Load(id) with { Progress = Load(id).Progress! with { Team = null } };
        return Task.CompletedTask;
    }

    public Task<ChallengeTeamInviteDTO> PreviewTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct) =>
        Load(id).Teams is not null && request.Token == InviteToken ? Task.FromResult(new ChallengeTeamInviteDTO("The sprinters", 3, 6)) : throw new ChallengeUiException(404, ChallengeErrorCodes.NotFound);

    public async Task<ChallengeTeamDTO> JoinTeamAsync(Guid id, ChallengeTeamTokenRequest request, CancellationToken ct)
    {
        var team = await PreviewTeamAsync(id, request, ct);
        return Enter(id, new(team.Name, 6, false, false, null, null, null,
        [
            new(Guid.NewGuid(), "Maja Lunde", true, false, null, false), new(Guid.NewGuid(), "Sara Nygård", false, false, null, false), new(Guid.NewGuid(), null, false, false, null, false),
            new(Guid.NewGuid(), "Kari Nordmann", false, true, null, false)
        ]));
    }

    public Task<ChallengeTeamDTO> ReplaceTeamInviteAsync(Guid id, CancellationToken ct) => Task.FromResult(Put(id, Open(id) with { InviteToken = "replaced-invite" }));

    public Task<ChallengeTeamDTO> RemoveTeamMemberAsync(Guid id, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Put(id, Open(id) with { InviteToken = "replaced-invite", Members = Open(id).Members.Where(m => m.Id != memberId).ToList() }));

    /// <summary>Someone joins the rider's own team through the link.</summary>
    public void JoinedByAnother(Guid id, string name) => Put(id, _teams[id] with { Members = [.. _teams[id].Members, new(Guid.NewGuid(), name, false, false, null, false)] });

    private static string Name(string? name) => VeloTime.Module.Challenges.Service.ChallengeRules.TeamName(name, out var error) switch
    {
        null => throw Refused(error!),
        "The sprinters" => throw Refused(ChallengeFieldCodes.Taken),
        var good => good
    };
    private static ChallengeUiException Refused(string code) => new(400, ChallengeErrorCodes.Invalid, new Dictionary<string, string[]> { ["name"] = [code] });
    private ChallengeTeamDTO Own(Guid id) => _teams.GetValueOrDefault(id) ?? throw new ChallengeUiException(404, ChallengeErrorCodes.NotFound);
    private ChallengeTeamDTO Open(Guid id) => Own(id) is { IsLocked: false } team ? team : throw new ChallengeUiException(409, ChallengeErrorCodes.TeamsLocked);

    private ChallengeTeamDTO Enter(Guid id, ChallengeTeamDTO team)
    {
        if (_teams.ContainsKey(id)) throw new ChallengeUiException(409, ChallengeErrorCodes.AlreadyInTeam);
        if (Load(id).State != ChallengeState.Upcoming) throw new ChallengeUiException(409, ChallengeErrorCodes.TeamsLocked);
        return Put(id, team);
    }

    private ChallengeTeamDTO Put(Guid id, ChallengeTeamDTO team)
    {
        _challenges[id] = Load(id) with { Progress = (Load(id).Progress ?? new(DateTimeOffset.UtcNow, null, null, 0, null, null, null)) with { Team = new(team.Name, team.Members.Count, team.Score, team.Rank, 0) }, PreviousTeam = null };
        return _teams[id] = team;
    }

    public Task<RiderChallengeDTO> JoinAsync(Guid id, CancellationToken ct) => Change(id, c => c.Progress is null
        ? c with { RiderCount = c.RiderCount + 1, Progress = new(DateTimeOffset.UtcNow, null, null, 0, null, null, null) } : c);

    public Task<RiderChallengeDTO> LeaveAsync(Guid id, CancellationToken ct) => Change(id, c => c.Progress is null ? c : c with { RiderCount = c.RiderCount - 1, Progress = null });

    private Task<RiderChallengeDTO> Change(Guid id, Func<RiderChallengeDTO, RiderChallengeDTO> change)
    {
        var challenge = Load(id);
        if (challenge.Enrolment != ChallengeEnrolment.Join || challenge.State == ChallengeState.Final) throw new ChallengeUiException(409, ChallengeErrorCodes.WrongState);
        return Task.FromResult(_challenges[id] = change(challenge));
    }

    private RiderChallengeDTO Load(Guid id) => _challenges.TryGetValue(id, out var challenge) ? challenge : throw new ChallengeUiException(404, ChallengeErrorCodes.NotFound);
}
