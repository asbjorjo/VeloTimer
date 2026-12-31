using System.Text;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using static VeloTime.WebUI.Mud.Services.RiderSessionCsv;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// One effort of a riding team as CSV: a row for each rider at each loop, in the order they crossed it, with the front's lap on every row of
/// the loop. Written as <see cref="RiderSessionCsv"/> is. A cell is empty where the loop did not read the rider, and the place and the time
/// behind the front also where it did not read the one in front.
/// </summary>
public static class TeamEffortCsv
{
    public const string Header = "distance_m,front_time_utc,front_s,front_lap_s,front_half_lap_s,place,rider,state,gap_s,behind_front_s";

    public static string Write(TeamEffortDTO effort, RidingTeamDTO team)
    {
        var riders = team.People.Where(p => p.Role == RidingTeamRoles.Rider).OrderBy(p => p.JoinedAt).ThenBy(p => p.UserId).ToList();
        var csv = new StringBuilder(Header).Append("\r\n");
        foreach (var pass in effort.Passes)
        {
            var mark = effort.Marks.FirstOrDefault(m => Math.Abs(m.DistanceMetres - pass.DistanceMetres) <= 2); // as far off as a loop can be
            double? behind = pass.Seconds is null ? null : 0;
            foreach (var (place, index) in pass.Places.Select((place, index) => (place, index)))
            {
                // Those with a time come first, in order, so the gaps add up until the first one without.
                if (index > 0) behind += place.Gap;
                var timed = pass.Seconds is not null && place.State is not (TeamPlaceStates.NotTimed or TeamPlaceStates.Away);
                csv.AppendJoin(',',
                    Number(pass.DistanceMetres),
                    pass.Seconds is { } front ? Time(effort.Start.AddSeconds(front)) : "",
                    Value(pass.Seconds),
                    Value(mark?.LapSeconds),
                    Value(mark?.HalfLapSeconds),
                    timed ? Number(index + 1) : "",
                    Field(Name(place.Rider)),
                    place.State,
                    Value(place.Gap),
                    Value(timed ? behind : null)).Append("\r\n");
            }
        }
        return csv.ToString();

        string Name(Guid rider)
        {
            var at = riders.FindIndex(r => r.UserId == rider);
            return at >= 0 && !string.IsNullOrWhiteSpace(riders[at].Name) ? riders[at].Name! : $"Rider {at + 1}";
        }
        static string Value(double? value) => value is { } v ? Number(v) : "";
    }
}
