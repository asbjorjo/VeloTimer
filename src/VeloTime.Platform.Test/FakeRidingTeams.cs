using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Two riding teams: one the user rides in and manages, one they coach. Changes are kept in memory.</summary>
public sealed class FakeRidingTeams : IRidingTeamsService
{
    public static readonly Guid ManagedId = Guid.Parse("0000001a-0000-0000-0000-000000000001"), CoachedId = Guid.Parse("0000001a-0000-0000-0000-000000000002"), InvitingId = Guid.Parse("0000001a-0000-0000-0000-000000000003");
    public static readonly Guid Me = Guid.Parse("0000000a-0000-0000-0000-00000000000a"), Ida = Guid.Parse("0000001b-0000-0000-0000-000000000001");
    public const string RiderInvite = "rider-invite", CoachInvite = "coach-invite", FullInvite = "full-invite";

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);
    private readonly List<RidingTeamDTO> _teams;
    public List<string> Calls { get; } = [];
    /// <summary>Thrown by the next change.</summary>
    public AccessUiException? Refuse { get; set; }

    public FakeRidingTeams(bool empty = false) => _teams = empty ? [] :
    [
        new(ManagedId, "Sola 4000", Start, RidingTeamRoles.Rider, true,
        [
            Person(Me, "Kari Nordmann", RidingTeamRoles.Rider, true, 0), Person(Ida, "Ida Berg", RidingTeamRoles.Rider, false, 1),
            Person(Guid.Parse("0000001b-0000-0000-0000-000000000002"), "Jonas Lie", RidingTeamRoles.Rider, false, 2),
            Person(Guid.Parse("0000001b-0000-0000-0000-000000000003"), null, RidingTeamRoles.Rider, false, 9),
            Person(Guid.Parse("0000001b-0000-0000-0000-000000000004"), "Ingrid Trener", RidingTeamRoles.Coach, true, 3)
        ], "riders-link", "coaches-link"),
        new(CoachedId, "Juniors", Start, RidingTeamRoles.Coach, false,
            [Person(Ida, "Ida Berg", RidingTeamRoles.Rider, true, 0), Person(Me, "Kari Nordmann", RidingTeamRoles.Coach, false, 4)], null, null)
    ];

    private static RidingTeamPersonDTO Person(Guid id, string? name, string role, bool manages, int day) => new(id, name, role, manages, Start.AddDays(day), null, id == Me);

    private RidingTeamDTO Find(Guid id) => _teams.SingleOrDefault(t => t.Id == id) ?? throw new AccessUiException(404, AccessProblemCodes.TeamNotFound);

    private RidingTeamDTO Change(Guid id, string call, Func<RidingTeamDTO, RidingTeamDTO> change)
    {
        Calls.Add(call);
        if (Refuse is { } refuse) { Refuse = null; throw refuse; }
        var team = change(Find(id));
        _teams[_teams.FindIndex(t => t.Id == id)] = team;
        return team;
    }

    public Task<IReadOnlyList<RidingTeamDTO>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RidingTeamDTO>>([.. _teams]);
    public Task<RidingTeamDTO> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Find(id));

    public Task<RidingTeamDTO> CreateAsync(CreateRidingTeamRequest request, CancellationToken ct)
    {
        Calls.Add($"create {request.Name} {request.Rides}");
        var role = request.Rides ? RidingTeamRoles.Rider : RidingTeamRoles.Coach;
        _teams.Add(new(Guid.NewGuid(), request.Name, Start, role, true, [Person(Me, "Kari Nordmann", role, true, 0)], "new-riders", "new-coaches"));
        return Task.FromResult(_teams[^1]);
    }

    public Task<RidingTeamDTO> RenameAsync(Guid id, string name, CancellationToken ct) => Task.FromResult(Change(id, $"rename {name}", t => t with { Name = name }));

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        Change(id, "delete", t => t);
        _teams.RemoveAll(t => t.Id == id);
        return Task.CompletedTask;
    }

    public Task<RidingTeamDTO> ReplaceLinkAsync(Guid id, string role, CancellationToken ct) => Task.FromResult(Change(id, $"link {role}",
        t => role == RidingTeamRoles.Rider ? t with { RiderLink = "replaced-link" } : t with { CoachLink = "replaced-link" }));

    public Task<RidingTeamDTO> SetManagerAsync(Guid id, Guid userId, bool manages, CancellationToken ct) => Task.FromResult(Change(id, $"manager {userId} {manages}",
        t => t with { People = [.. t.People.Select(p => p.UserId == userId ? p with { Manages = manages } : p)] }));

    public Task<RidingTeamDTO> SharePowerAsync(Guid id, bool shares, CancellationToken ct) => Task.FromResult(Change(id, $"power {shares}",
        t => t with { People = [.. t.People.Select(p => p.IsMe ? p with { SharesPower = shares } : p)] }));

    public Task RemoveAsync(Guid id, Guid userId, CancellationToken ct)
    {
        Change(id, $"remove {userId}", t => t with { People = [.. t.People.Where(p => p.UserId != userId)] });
        if (userId == Me) _teams.RemoveAll(t => t.Id == id);
        return Task.CompletedTask;
    }

    public Task<RidingTeamInviteDTO> PreviewAsync(string token, CancellationToken ct) => Task.FromResult(token switch
    {
        RiderInvite => new RidingTeamInviteDTO(InvitingId, "The breakaway", RidingTeamRoles.Rider, 3, null, false),
        CoachInvite => new(ManagedId, "Sola 4000", RidingTeamRoles.Coach, 4, RidingTeamRoles.Rider, false),
        "riders-link" => new(ManagedId, "Sola 4000", RidingTeamRoles.Rider, 4, RidingTeamRoles.Rider, false),
        FullInvite => new(InvitingId, "The breakaway", RidingTeamRoles.Rider, 12, null, true),
        _ => throw new AccessUiException(404, AccessProblemCodes.InviteNotFound)
    });

    public Task<RidingTeamDTO> AcceptAsync(string token, CancellationToken ct)
    {
        Calls.Add($"accept {token}");
        if (Refuse is { } refuse) { Refuse = null; throw refuse; }
        if (token != RiderInvite) throw new AccessUiException(404, AccessProblemCodes.InviteNotFound);
        _teams.Add(new(InvitingId, "The breakaway", Start, RidingTeamRoles.Rider, false,
            [Person(Ida, "Ida Berg", RidingTeamRoles.Rider, true, 0), Person(Me, "Kari Nordmann", RidingTeamRoles.Rider, false, 29)], null, null));
        return Task.FromResult(_teams[^1]);
    }
}
