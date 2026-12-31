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
    Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);
    /// <summary>The effort over <paramref name="metres"/> that starts nearest <paramref name="start"/>; without a distance the whole stretch.</summary>
    Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default);
}

/// <summary>Shared routes for the BFF, its browser client and the pages.</summary>
public static class TeamEffortRoutes
{
    public static string ListUrl(Guid teamId, DateTimeOffset from, DateTimeOffset to) => $"api/teams/{teamId:D}/efforts?from={Instant(from)}&to={Instant(to)}";
    public static string Url(Guid teamId, DateTimeOffset start, int? metres) => $"api/teams/{teamId:D}/efforts/detail?{Query(start, metres)}";
    /// <summary>The pacing page of an effort.</summary>
    public static string Page(Guid teamId, DateTimeOffset start, int? metres) => $"{RiderRoutes.Team(teamId)}/efforts?{Query(start, metres)}";

    private static string Query(DateTimeOffset start, int? metres) =>
        $"start={Instant(start)}{(metres is { } m ? $"&metres={m.ToString(CultureInfo.InvariantCulture)}" : "")}";
    private static string Instant(DateTimeOffset time) => Uri.EscapeDataString(time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
}

/// <summary>Team efforts from the WebUI host.</summary>
public sealed class TeamEffortsHttpService(HttpClient httpClient) : ITeamEffortsService
{
    public async Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TeamEffortsDTO>(TeamEffortRoutes.ListUrl(teamId, from, to), cancellationToken)
            ?? throw new HttpRequestException("No team efforts.", null, HttpStatusCode.BadGateway);

    public async Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TeamEffortDTO>(TeamEffortRoutes.Url(teamId, start, metres), cancellationToken)
            ?? throw new HttpRequestException("No team effort.", null, HttpStatusCode.BadGateway);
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
