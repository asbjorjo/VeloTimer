using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The admin Overview's header, counts and Needs attention list for one facility, in one call
/// (docs/facility-admin-overview-plan.md, BFF overview). Each section is loaded in parallel with its own time limit; a
/// section is null when the caller may not read it or it failed, and a failed one is named in <see cref="FailedSections"/>,
/// so one slow module never blanks the page. The activity chart, heatmap and Agents and loops load on their own.
/// </summary>
public sealed record FacilityOverviewView(
    Guid FacilityId,
    DateTimeOffset AsOfUtc,
    DateTimeOffset? SportSince,
    bool? WebsiteOn,
    bool? DisplaysOn,
    int? DernyTransponders,
    int? TranspondersSeen,
    IReadOnlyList<DisplaySummaryDTO>? Displays,
    IReadOnlyList<NotificationAdministrationDTO>? Notices,
    int? Grants,
    int? Invites,
    IReadOnlyList<AttentionItem> Attention,
    IReadOnlyList<string> FailedSections);

public interface IFacilityOverviewService
{
    Task<FacilityOverviewView> GetAsync(Guid facilityId, CancellationToken cancellationToken = default);
}

public sealed class FacilityOverviewHttpService(HttpClient httpClient) : IFacilityOverviewService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<FacilityOverviewView> GetAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<FacilityOverviewView>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/overview", null, cancellationToken)
        ?? throw new InvalidDataException("The facility overview response is missing.");
}
