namespace VeloTime.Module.Challenges.Interface;

/// <summary>A challenge as an info screen shows it. Without rider ids, and private riders at most in the counts.</summary>
/// <param name="ItemName">The best-time item's name, once known.</param>
/// <param name="Goals">Those of the riders or, when <paramref name="Rows"/> are teams, of the teams; easiest first.</param>
/// <param name="RiderCount">Riders who have joined or, when everyone takes part, riders with a score.</param>
/// <param name="TeamCount">The teams with a member, when <paramref name="Rows"/> are teams; null when they are riders.</param>
/// <param name="Rows">The current standing or, when the state is final, the result; empty before the start.</param>
public sealed record ScreenChallengeDTO(
    Guid Id,
    ChallengeState State,
    string EnglishName,
    string NorwegianName,
    ChallengeMetric Metric,
    string? ItemName,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<ScreenChallengeGoalDTO> Goals,
    int RiderCount,
    IReadOnlyList<ScreenChallengeRowDTO> Rows,
    int? TeamCount);

/// <param name="Target">In the metric's unit.</param>
/// <param name="ReachedCount">Riders or teams that have reached it, those who went on to a harder one included.</param>
public sealed record ScreenChallengeGoalDTO(double Target, int ReachedCount);

/// <param name="RiderName">The team's name in a ranking of teams.</param>
/// <param name="GoalLevel">The highest goal reached, from 1; 0 for none.</param>
public sealed record ScreenChallengeRowDTO(int Rank, string RiderName, double Score, int GoalLevel);
