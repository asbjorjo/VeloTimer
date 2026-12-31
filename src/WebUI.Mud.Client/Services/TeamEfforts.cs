using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>What a riding team rode together (api/team-efforts-contract.md). Open to the people in the team.</summary>
public interface ITeamEffortsService
{
    /// <summary>The longest distance that fits in each stretch, or the fastest over <paramref name="metres"/>.</summary>
    Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres = null, CancellationToken cancellationToken = default);
    /// <summary>The effort over <paramref name="metres"/> that starts nearest <paramref name="start"/>; without a distance the whole stretch.</summary>
    Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default);
    /// <summary>Names the stretch an effort is in, and writes a note about it; empty removes them.</summary>
    Task<TeamEffortNoteDTO> SaveNoteAsync(Guid teamId, DateTimeOffset start, int? metres, TeamEffortNoteDTO note, CancellationToken cancellationToken = default);
    /// <summary>The team's target times, one for each distance at most.</summary>
    Task<IReadOnlyList<TeamTargetDTO>> TargetsAsync(Guid teamId, CancellationToken cancellationToken = default);
    Task<TeamTargetDTO> SaveTargetAsync(Guid teamId, int metres, SaveTeamTargetRequest target, CancellationToken cancellationToken = default);
    Task DeleteTargetAsync(Guid teamId, int metres, CancellationToken cancellationToken = default);
}

/// <summary>Shared routes for the BFF, its browser client and the pages.</summary>
public static class TeamEffortRoutes
{
    public static string ListUrl(Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres = null) =>
        $"api/teams/{teamId:D}/efforts?from={Instant(from)}&to={Instant(to)}{Over(metres)}";
    public static string Url(Guid teamId, DateTimeOffset start, int? metres) => $"api/teams/{teamId:D}/efforts/detail?{Query(start, metres)}";
    public static string NoteUrl(Guid teamId, DateTimeOffset start, int? metres) => $"api/teams/{teamId:D}/efforts/note?{Query(start, metres)}";
    public static string CsvUrl(Guid teamId, DateTimeOffset start, int? metres) => $"api/teams/{teamId:D}/efforts/detail.csv?{Query(start, metres)}";
    public static string Trend(Guid teamId, int metres) => $"{RiderRoutes.Team(teamId)}/trend?metres={metres.ToString(CultureInfo.InvariantCulture)}";
    /// <summary>The pacing page of an effort.</summary>
    public static string Page(Guid teamId, DateTimeOffset start, int? metres) => $"{RiderRoutes.Team(teamId)}/efforts?{Query(start, metres)}";

    public static string TargetsUrl(Guid teamId) => $"api/teams/{teamId:D}/targets";
    public static string TargetUrl(Guid teamId, int metres) => $"{TargetsUrl(teamId)}/{metres.ToString(CultureInfo.InvariantCulture)}";
    /// <summary>Two efforts side by side; without <paramref name="other"/> the page asks for it.</summary>
    public static string Compare(Guid teamId, DateTimeOffset start, int metres, DateTimeOffset? other = null) =>
        $"{RiderRoutes.Team(teamId)}/efforts/compare?{Query(start, metres)}{(other is { } o ? $"&other={Instant(o)}" : "")}";

    private static string Query(DateTimeOffset start, int? metres) =>
        $"start={Instant(start)}{Over(metres)}";
    private static string Over(int? metres) => metres is { } m ? $"&metres={m.ToString(CultureInfo.InvariantCulture)}" : "";
    private static string Instant(DateTimeOffset time) => Uri.EscapeDataString(time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
}

/// <summary>Team efforts from the WebUI host.</summary>
public sealed class TeamEffortsHttpService(HttpClient httpClient) : ITeamEffortsService
{
    public async Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres = null, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TeamEffortsDTO>(TeamEffortRoutes.ListUrl(teamId, from, to, metres), cancellationToken)
            ?? throw new HttpRequestException("No team efforts.", null, HttpStatusCode.BadGateway);

    public async Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TeamEffortDTO>(TeamEffortRoutes.Url(teamId, start, metres), cancellationToken)
            ?? throw new HttpRequestException("No team effort.", null, HttpStatusCode.BadGateway);

    public async Task<TeamEffortNoteDTO> SaveNoteAsync(Guid teamId, DateTimeOffset start, int? metres, TeamEffortNoteDTO note, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(TeamEffortRoutes.NoteUrl(teamId, start, metres), note, cancellationToken);
        return await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TeamEffortNoteDTO>(cancellationToken)
            ?? throw new HttpRequestException("No team note.", null, HttpStatusCode.BadGateway);
    }

    public async Task<IReadOnlyList<TeamTargetDTO>> TargetsAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<TeamTargetDTO>>(TeamEffortRoutes.TargetsUrl(teamId), cancellationToken)
            ?? throw new HttpRequestException("No team targets.", null, HttpStatusCode.BadGateway);

    public async Task<TeamTargetDTO> SaveTargetAsync(Guid teamId, int metres, SaveTeamTargetRequest target, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(TeamEffortRoutes.TargetUrl(teamId, metres), target, cancellationToken);
        return await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TeamTargetDTO>(cancellationToken)
            ?? throw new HttpRequestException("No team target.", null, HttpStatusCode.BadGateway);
    }

    public async Task DeleteTargetAsync(Guid teamId, int metres, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.DeleteAsync(TeamEffortRoutes.TargetUrl(teamId, metres), cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>
/// The names and colours of a team's riders. A colour follows the rider, in the order they joined, so it is the same in every effort.
/// </summary>
public sealed class TeamRiderNames
{
    private const string Rest = "var(--vt-text-muted)";
    private readonly Dictionary<Guid, (string Name, string Short, string Initials, string Color)> _riders = [];
    private readonly string _unnamed;

    public TeamRiderNames(RidingTeamDTO team, string unnamed)
    {
        _unnamed = unnamed;
        var riders = team.People.Where(p => p.Role == RidingTeamRoles.Rider).OrderBy(p => p.JoinedAt).ThenBy(p => p.UserId).ToList();
        for (var i = 0; i < riders.Count; i++)
        {
            var name = string.IsNullOrWhiteSpace(riders[i].Name) ? unnamed : riders[i].Name!.Trim();
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // The first name, with an initial when two riders share it.
            var shared = riders.Count(p => FirstWord(p.Name) is { } first && string.Equals(first, words[0], StringComparison.OrdinalIgnoreCase)) > 1;
            var brief = shared && words.Length > 1 ? $"{words[0]} {words[^1][..1]}" : words[0];
            var initials = words.Length > 1 ? words[0][..1] + words[^1][..1] : name[..Math.Min(2, name.Length)];
            _riders[riders[i].UserId] = (name, brief, initials.ToUpperInvariant(), i < ChartColors.Palette.Length ? ChartColors.Palette[i] : Rest);
        }
    }

    public string Name(Guid rider) => _riders.TryGetValue(rider, out var r) ? r.Name : _unnamed;
    public string Short(Guid rider) => _riders.TryGetValue(rider, out var r) ? r.Short : _unnamed;
    public string Initials(Guid rider) => _riders.TryGetValue(rider, out var r) ? r.Initials : "?";
    public string Color(Guid rider) => _riders.TryGetValue(rider, out var r) ? r.Color : Rest;

    private static string? FirstWord(string? name) => name?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
}
