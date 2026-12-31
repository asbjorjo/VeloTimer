using System.Net;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>One effort of the managed team of <see cref="FakeRidingTeams"/>: four riders over 4000 m, with a missed reading, a rider who
/// leaves the line and a standing start on request. A slower one a week before.</summary>
public sealed class FakeTeamEfforts : ITeamEffortsService
{
    public static readonly DateTimeOffset Start = new(DateTime.UtcNow.Date.AddDays(-2).AddHours(18.5), TimeSpan.Zero);
    public static readonly Guid Kari = FakeRidingTeams.Me, Ida = FakeRidingTeams.Ida, Jonas = Guid.Parse("0000001b-0000-0000-0000-000000000002"),
        Unnamed = Guid.Parse("0000001b-0000-0000-0000-000000000003");
    private static readonly double[] Halves = [8.21, 8.04, 7.98, 8.01, 7.95, 7.97, 8.12, 8.02, 7.99, 8.03, 8.06, 8.19, 7.92, 7.9, 7.94, 7.96, 8.15, 8.05,
        8.08, 8.07, 8.1, 8.24, 8.01, 8.03, 8.06, 8.09, 8.21, 8.14, 8.12, 8.16, 8.1, 8.05];
    private readonly bool _empty;
    public bool Standing { get; init; }
    /// <summary>Kari and Jonas have power, Jonas from a device whose clock is not lined up. Kari does not share theirs.</summary>
    public bool Power { get; init; }
    public bool HalfLaps { get; init; } = true;
    public HttpStatusCode? Refuse { get; init; }
    /// <summary>Lists that work before the next one fails.</summary>
    public int? FailAfter { get; set; }
    /// <summary>The most efforts over one distance in a list.</summary>
    public int Most { get; init; } = 100;
    public TeamEffortNoteDTO Written { get; set; } = new(null, null);
    /// <summary>One distance over half a year, getting faster.</summary>
    private static IEnumerable<TeamEffortSummaryDTO> Trend => Enumerable.Range(0, 14).Select(i => new TeamEffortSummaryDTO(Start.AddDays(-i * 12), 4000,
        258.26 + i * 0.9 + i % 3 * 1.4, 3, 16.1, Guid.Empty, [Kari, Ida, Jonas], 5250, i == 3 ? "Before the championship" : null));
    public HttpStatusCode? RefuseTargets { get; set; }
    /// <summary>The lap of the track a week before.</summary>
    public double OtherLap { get; init; } = 250;
    public double OtherMetres { get; init; } = 4000;
    public bool OpeningTimed { get; init; } = true;
    public List<TeamTargetDTO> Targets { get; init; } = [];
    public List<string> Calls { get; } = [];

    public FakeTeamEfforts(bool empty = false) => _empty = empty;

    public Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"list {(to - from).TotalDays:0}{(metres is { } m ? $" {m}" : "")}");
        if (FailAfter is { } left && Calls.Count(c => c.StartsWith("list", StringComparison.Ordinal)) > left) throw new HttpRequestException("Refused.", null, HttpStatusCode.ServiceUnavailable);
        Fail();
        if (metres is not null)
        {
            var all = Trend.Where(e => e.Start >= from && e.Start < to).ToList();
            return Task.FromResult(new TeamEffortsDTO(all.Take(Most).ToList(), all.Count > Most));
        }
        return Task.FromResult(new TeamEffortsDTO(_empty || Start < from || Start >= to ? [] :
        [
            new(Start, 4000, 258.35, 3, 16.147, Guid.Empty, [Kari, Ida, Jonas, Unnamed], 5250, Written.Name),
            new(Start.AddDays(-7), 4000, 263.91, 3, 16.494, Guid.Empty, [Kari, Ida, Jonas], 4000),
            new(Start.AddMinutes(-30), 2000, 152.4, 2, 19.05, Guid.Empty, [Kari, Ida], 2750)
        ], false));
    }

    public Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default)
    {
        Calls.Add($"get {start:HH:mm:ss} {metres}");
        Fail();
        var before = (Start.UtcDateTime.Date - start.UtcDateTime.Date).Days;
        if (before is not (0 or 7)) throw new HttpRequestException("No effort.", null, HttpStatusCode.NotFound);
        var times = new List<double> { 0 };
        foreach (var (half, i) in Halves.Select((h, i) => (h, i))) times.Add(times[^1] + half + (before == 7 ? 0.25 - i * 0.004 : 0) + (Standing && before == 0 && i < 2 ? 3 - i : 0));
        double? At(int half) => half == 9 ? null : times[half];
        var marks = Enumerable.Range(0, 33).Where(i => HalfLaps || i % 2 == 0).Select(i => new TeamEffortMarkDTO(i * 125, At(i),
            i < 2 || i < 4 && !OpeningTimed ? null : At(i) - At(i - 2), i < 1 || !HalfLaps ? null : At(i) - At(i - 1))).ToList();
        (Guid Rider, int From, int To)[] turns = [(Kari, 0, 6), (Ida, 6, 11), (Jonas, 11, 16), (Unnamed, 16, 18), (Kari, 18, 23), (Ida, 23, 28), (Jonas, 28, 32)];
        var lap = turns.Select(t => (times[t.To] - times[t.From]) / (t.To - t.From) * 2).ToList();
        return Task.FromResult(new TeamEffortDTO(start, start.AddSeconds(times[^1]), Guid.Empty, before == 7 ? OtherMetres : metres ?? 5250, times[^1] + 0.31, 3, before == 7 ? OtherLap : 250, before == 7 ? 1.204 : 1.187, true, Standing && before == 0,
            HalfLaps, Standing, false,
            [new(Start, 4000, 258.35, false), new(Start.AddSeconds(32), 3000, 193.1, false), new(Start.AddSeconds(48), 2000, 127.7, false),
                new(Start.AddSeconds(96), 1000, 63.4, false), new(Start, 5250, null, true)],
            null, metres is null ? null : Start.AddSeconds(16), marks,
            turns.Select((t, i) => new TeamEffortTurnDTO(t.Rider, t.From * 125, (t.To - t.From) * 125, lap[i], i == 0 ? null : lap[i] - lap[i - 1],
                i == 0 || !HalfLaps ? null : 0.12 - i * 0.03, i == turns.Length - 1 ? null : 5.2 + i * 0.4,
                Power && t.Rider == Kari ? 468 - i * 3 : Power && t.Rider == Jonas ? 441 + i : null)).ToList(),
            [new(Kari, 0.34, 16.05, 0.14, null, 0), new(Ida, 0.31, 16.11, 0.15, null, 1), new(Jonas, 0.28, 16.2, 0.17, null, 0), new(Unnamed, 0.06, 16.2, 0.24, 2750, 0)],
            Enumerable.Range(0, 33).Select(i => new TeamEffortPassDTO(i * 125, At(i), Line(turns.First(t => i < t.To || t.To == 32).Rider, i))).ToList(), before == 0 ? Written.Name : null, before == 0 ? Written.Note : null,
            !Power ? null : [new(Kari, 371, 463, 318, [new(2, 334), new(3, 312), new(4, 305)], true, false), new(Jonas, 352, 444, null, [], false, true)]));
    }

    public Task<TeamEffortNoteDTO> SaveNoteAsync(Guid teamId, DateTimeOffset start, int? metres, TeamEffortNoteDTO note, CancellationToken cancellationToken = default)
    {
        Calls.Add($"note {metres} {note.Name}|{note.Note}");
        return Task.FromResult(Written = new(string.IsNullOrWhiteSpace(note.Name) ? null : note.Name, string.IsNullOrWhiteSpace(note.Note) ? null : note.Note));
    }

    public Task<IReadOnlyList<TeamTargetDTO>> TargetsAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        if (RefuseTargets is { } status) throw new HttpRequestException("Refused.", null, status);
        return Task.FromResult<IReadOnlyList<TeamTargetDTO>>([.. Targets]);
    }

    public Task<TeamTargetDTO> SaveTargetAsync(Guid teamId, int metres, SaveTeamTargetRequest target, CancellationToken cancellationToken = default)
    {
        Calls.Add($"target {metres} {target.Seconds} {target.OpeningLapSeconds}");
        Targets.RemoveAll(t => t.DistanceMetres == metres);
        Targets.Add(new(metres, target.Seconds, target.OpeningLapSeconds));
        return Task.FromResult(Targets[^1]);
    }

    public Task DeleteTargetAsync(Guid teamId, int metres, CancellationToken cancellationToken = default)
    {
        Calls.Add($"no target {metres}");
        Targets.RemoveAll(t => t.DistanceMetres == metres);
        return Task.CompletedTask;
    }

    private void Fail()
    {
        if (Refuse is { } status) throw new HttpRequestException("Refused.", null, status);
    }

    private static List<TeamEffortPlaceDTO> Line(Guid leader, int half)
    {
        var order = new List<Guid> { Kari, Ida, Jonas, Unnamed };
        var line = order.Skip(order.IndexOf(leader)).Concat(order.Take(order.IndexOf(leader)))
            .Select((r, i) => new TeamEffortPlaceDTO(r, TeamPlaceStates.InLine, i == 0 ? null : 0.12 + (half + i) % 4 * 0.02)).ToList();
        if (half == 9) line = [.. line.Where(p => p.Rider != Ida).Select((p, i) => i == 0 ? p with { Gap = null } : p), new(Ida, TeamPlaceStates.NotTimed, null)];
        if (half is >= 20 and < 22) line = line.Select(p => p.Rider == Unnamed ? p with { Gap = 0.72 } : p).ToList();
        if (half >= 22) line = [.. line.Where(p => p.Rider != Unnamed), new(Unnamed, half < 28 ? TeamPlaceStates.Off : TeamPlaceStates.Away, half < 28 ? 1.4 + (half - 22) * 0.6 : null)];
        return line;
    }
}
