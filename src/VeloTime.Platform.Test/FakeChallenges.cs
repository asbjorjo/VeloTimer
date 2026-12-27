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
                    new(today.AddDays(-4), 312, 3, 2, 2, 369)) with
                {
                    English = new("Christmas laps", "Ride as many laps as you can between Christmas and New Year."),
                    Norwegian = new("Julerunder", "Kjør så mange runder du klarer i romjulen.")
                },
            Make(BestTimeId, ChallengeState.Settling, "Fast 200 m", "Rask 200 m", ChallengeMetric.BestTime, today.AddDays(-30), today, [13, 12], 9,
                new(null, 12.418, 2, 1, 1, 12.081)) with { ItemName = "200 m flying", Enrolment = ChallengeEnrolment.Everyone },
            Make(UpcomingId, ChallengeState.Upcoming, "January distance", "Januardistansen", ChallengeMetric.Distance, today.AddDays(5), today.AddDays(36), [100_000, 250_000], 4, null),
            Make(JoinedId, ChallengeState.Running, "Ten days on the track", "Ti dager på banen", ChallengeMetric.ActiveDays, today.AddDays(-20), today.AddDays(20), [10], 31, null),
            Make(FinalId, ChallengeState.Final, "Autumn distance", "Høstdistansen", ChallengeMetric.Distance, today.AddDays(-50), today.AddDays(-20), [100_000, 250_000], 22,
                new(null, 262_500, 1, 2, null, null)) with { Enrolment = ChallengeEnrolment.Everyone }
        }.ToDictionary(c => c.Id);
        var final = _challenges[FinalId];
        Trophies =
        [
            Trophy(final, ChallengeTrophyKind.Placement, 1, "distance-gold", null),
            Trophy(final, ChallengeTrophyKind.Goal, 2, "distance-goal-2", 250_000),
            Trophy(_challenges[RunningId] with { Id = Guid.NewGuid(), English = new("Spring laps", null), Norwegian = new("Vårrunder", null) }, ChallengeTrophyKind.Placement, 2, "laps-silver", null),
            Trophy(_challenges[JoinedId] with { Id = Guid.NewGuid(), Progress = new(null, 11, 8, 1, 7, 12) }, ChallengeTrophyKind.Goal, 1, "days-goal-1", 10),
            Trophy(_challenges[BestTimeId] with { Id = Guid.NewGuid() }, ChallengeTrophyKind.Placement, 3, "time-bronze", null)
        ];
    }

    public RiderChallengeDTO? Find(Guid id) => _challenges.GetValueOrDefault(id);

    private static RiderChallengeDTO Make(Guid id, ChallengeState state, string english, string norwegian, ChallengeMetric metric, DateTimeOffset from, DateTimeOffset to,
        double[] goals, int riders, ChallengeProgressDTO? progress) =>
        new(id, state, new(english, null), new(norwegian, null), SportType.TrackCycling, false, [Arena], metric, null, from, to, "Europe/Oslo", ChallengeEnrolment.Join, goals, true,
            state == ChallengeState.Final ? null : to.AddHours(48), state == ChallengeState.Final ? to.AddHours(48) : null, state == ChallengeState.Upcoming ? null : DateTimeOffset.UtcNow.AddSeconds(-40),
            riders, progress);

    private static RiderTrophyDTO Trophy(RiderChallengeDTO challenge, ChallengeTrophyKind kind, int level, string artwork, double? goal) =>
        new(Guid.NewGuid(), challenge.Id, kind, level, challenge.English.Name, challenge.Norwegian.Name, [Arena.Name], challenge.From, challenge.To, challenge.TimeZone, challenge.Metric,
            challenge.ItemName, challenge.Progress!.Score!.Value, challenge.Progress.Rank, goal, artwork, challenge.To.AddHours(48));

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
        return Task.FromResult(new ChallengeRankingDTO(challenge.State == ChallengeState.Final, challenge.StandingsAt, challenge.RiderCount, 2, rows));
    }

    public Task<RiderChallengeDTO> JoinAsync(Guid id, CancellationToken ct) => Change(id, c => c.Progress is null
        ? c with { RiderCount = c.RiderCount + 1, Progress = new(DateTimeOffset.UtcNow, null, null, 0, null, null) } : c);

    public Task<RiderChallengeDTO> LeaveAsync(Guid id, CancellationToken ct) => Change(id, c => c.Progress is null ? c : c with { RiderCount = c.RiderCount - 1, Progress = null });

    private Task<RiderChallengeDTO> Change(Guid id, Func<RiderChallengeDTO, RiderChallengeDTO> change)
    {
        var challenge = Load(id);
        if (challenge.Enrolment != ChallengeEnrolment.Join || challenge.State == ChallengeState.Final) throw new ChallengeUiException(409, ChallengeErrorCodes.WrongState);
        return Task.FromResult(_challenges[id] = change(challenge));
    }

    private RiderChallengeDTO Load(Guid id) => _challenges.TryGetValue(id, out var challenge) ? challenge : throw new ChallengeUiException(404, ChallengeErrorCodes.NotFound);
}
