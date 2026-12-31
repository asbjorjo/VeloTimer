using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The effort of <see cref="FakeTeamEfforts"/> while it is ridden, as far as a number of half laps.</summary>
internal static class FakeTeamLive
{
    public static TeamLiveEffortDTO At(int halves, DateTimeOffset start, int metres = 4000, bool standing = false, bool rolling = false)
    {
        var whole = new FakeTeamEfforts { Standing = standing }.GetAsync(FakeRidingTeams.ManagedId, FakeTeamEfforts.Start, metres).Result;
        halves = Math.Min(halves, metres / 125);
        var (ridden, finished) = (halves * 125.0, halves == metres / 125);
        var marks = whole.Marks.Where(m => m.DistanceMetres <= ridden).ToList();
        var turns = whole.Turns.Where(t => t.StartMetres < ridden).Select(t => t with { DistanceMetres = Math.Min(t.DistanceMetres, ridden - t.StartMetres) }).ToList();
        var front = marks.Last(m => m.Seconds is not null).Seconds!.Value;
        return new(start, start.AddSeconds(front), DisplaySettingsBrowserHostTests.FacilityId, 250, metres, ridden, finished, finished ? front + 0.31 : null, 3, rolling,
            standing && marks.Count > 6, true, null, halves > 0 ? start.AddSeconds(8) : null, marks, turns, whole.Passes[halves].Places);
    }

    public static RiderLiveMessage Message(params TeamLiveEffortDTO[] efforts) =>
        new(TeamLiveEvents.Team, JsonSerializer.Serialize(new TeamLiveDTO(efforts), JsonSerializerOptions.Web));
}
