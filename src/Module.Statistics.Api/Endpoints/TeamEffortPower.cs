using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The riders' power in one effort of a team (api/team-efforts-contract.md "Power"). Only averages leave here, only for the effort, and only for
/// <c>shown</c>: the riders who agreed to show it to this team, and the caller themself.
/// </summary>
internal static class TeamEffortPower
{
    internal static async Task<IReadOnlyList<(Guid Rider, TeamRiderPower Power, bool ClockMatched)>> ReadAsync(StatisticsDbContext storage, TeamEffort effort,
        IEnumerable<(Guid Rider, RidingSession Session)> sessions, IReadOnlySet<Guid> shown, CancellationToken cancellationToken)
    {
        var found = new List<(Guid, TeamRiderPower, bool)>();
        // The last rider finishes after the front.
        var end = effort.Passes[^1].Places.Max(p => p.Time) ?? effort.End;
        foreach (var rider in sessions.Where(s => shown.Contains(s.Rider) && effort.Riders.Any(r => r.Rider == s.Rider)
                     && s.Session.TimeStart <= end && s.Session.TimeEnd >= effort.Start).GroupBy(s => s.Rider))
        {
            var bySecond = new SortedDictionary<long, (DateTime Time, int Watts, bool Matched)>();
            foreach (var (_, session) in rider)
            {
                var recordings = (await DeviceRecordingEndpoints.OverlappingAsync(storage, rider.Key, session, cancellationToken))
                    .Where(r => r.Data?.Power is not null && r.TimeStart <= end.AddMinutes(1) && r.TimeEnd >= effort.Start.AddMinutes(-1)).ToList();
                if (recordings.Count == 0) continue;
                // Where recordings overlap, the latest upload wins, as on the session page.
                foreach (var (_, result) in (await DeviceRecordingEndpoints.CalibrateAsync(storage, session, recordings, cancellationToken)).Recordings)
                {
                    var during = result.Samples.Where(s => s.Power is not null && s.Time >= effort.Start.AddSeconds(-TeamPower.MaxGapSeconds)
                        && s.Time <= end.AddSeconds(TeamPower.MaxGapSeconds)).ToList();
                    foreach (var sample in during) bySecond[sample.Time.Ticks / TimeSpan.TicksPerSecond] = (sample.Time, sample.Power!.Value, result.SpeedAvailable);
                }
            }
            if (TeamPower.Of(effort, rider.Key, bySecond.Values.Select(s => (s.Time, s.Watts)).ToList()) is { } power)
                found.Add((rider.Key, power, bySecond.Values.All(s => s.Matched)));
        }
        return found;
    }

    /// <summary>In the order of the effort's riders, with the watts of a turn on the turn.</summary>
    internal static TeamEffortDTO With(this TeamEffortDTO effort, IReadOnlyList<(Guid Rider, TeamRiderPower Power, bool ClockMatched)> power, IReadOnlySet<Guid> shared) => effort with
    {
        Power = effort.Riders.SelectMany(r => power.Where(p => p.Rider == r.Rider)).Select(p => new TeamEffortPowerDTO(p.Rider, Math.Round(p.Power.Average),
            Rounded(p.Power.Front), Rounded(p.Power.Line), p.Power.Places.Select(x => new TeamPlacePowerDTO(x.Place, Math.Round(x.Watts))).ToList(),
            p.ClockMatched, shared.Contains(p.Rider))).ToList(),
        Turns = effort.Turns.Select((t, i) => t with { Watts = Rounded(power.Where(p => p.Rider == t.Rider).Select(p => p.Power.Turns[i]).FirstOrDefault()) }).ToList()
    };

    private static double? Rounded(double? watts) => watts is { } value ? Math.Round(value) : null;
}
