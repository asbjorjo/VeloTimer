using System.Net;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Composes Timing transponder lookups with Statistics profile names. Owner names come from Statistics profiles
/// only (not Keycloak), so every administrator role can use these pickers. Responses are live and never cached.
/// </summary>
public sealed class AdminLookupService(ITimingClient timing, IStatisticsClient statistics, WebUiCache cache) : IAdminLookupService
{
    private const int PageSize = 10;
    private const int MaximumIds = 100;

    public Task<TransponderOptionPage> SearchTranspondersAsync(string search, int page = 0, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AdministrationAuthorization.ReferencePolicy, cancellationToken);
            search = search?.Trim() ?? "";
            if (page < 0 || page > int.MaxValue / PageSize || search.Length > 100)
                throw new HttpRequestException("Page must be nonnegative and the search at most 100 characters.", null, HttpStatusCode.BadRequest);
            // Owner names live in Statistics; match them first and let Timing include those owners' transponders.
            IReadOnlyList<Guid> ownerIds = [];
            if (search.Length >= 2)
            {
                try
                {
                    var profiles = await statistics.SearchOwnerProfilesAsync(search, 0, PageSize, cancellationToken);
                    ownerIds = profiles?.Profiles?.Select(profile => profile.UserId).Where(id => id != Guid.Empty).Distinct().ToList() ?? [];
                }
                catch (VeloTime.Module.Statistics.Client.ApiException exception) when (exception.StatusCode == 403)
                {
                    // Owner search is platform data; facility administrators search labels and codes only.
                }
            }
            var result = await timing.LookupTranspondersAsync(page, PageSize, search, false, ownerIds, cancellationToken)
                ?? throw new InvalidDataException("The transponder lookup response is missing.");
            return new TransponderOptionPage(await ToOptionsAsync(result.Items, cancellationToken), result.TotalCount);
        });

    public Task<IReadOnlyList<TransponderOption>> ResolveTranspondersAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AdministrationAuthorization.ReferencePolicy, cancellationToken);
            var distinct = ValidateIds(ids);
            if (distinct.Length == 0) return (IReadOnlyList<TransponderOption>)[];
            var items = await timing.ResolveTranspondersAsync(distinct, cancellationToken)
                ?? throw new InvalidDataException("The transponder resolve response is missing.");
            return await ToOptionsAsync(items, cancellationToken);
        });

    public Task<IReadOnlyList<UserNameOption>> ResolveUserNamesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AdministrationAuthorization.ReferencePolicy, cancellationToken);
            var distinct = ValidateIds(ids);
            var names = await ProfileNamesAsync(distinct, cancellationToken);
            return (IReadOnlyList<UserNameOption>)distinct.Select(id => new UserNameOption(id, names.GetValueOrDefault(id))).ToList();
        });

    private async Task<IReadOnlyList<TransponderOption>> ToOptionsAsync(IEnumerable<VeloTime.Module.Timing.Client.TransponderLookupItem> items,
        CancellationToken cancellationToken)
    {
        var list = items.ToList();
        var owners = await ProfileNamesAsync(list.Where(item => item.CurrentOwnerId is { } id && id != Guid.Empty)
            .Select(item => item.CurrentOwnerId!.Value).Distinct().ToArray(), cancellationToken);
        return list.Select(item => new TransponderOption(item.Id, item.Label ?? "",
            string.IsNullOrEmpty(item.DisplayCode) ? item.SystemId ?? "" : item.DisplayCode, item.Type ?? "",
            item.CurrentOwnerId is { } owner ? owners.GetValueOrDefault(owner) : null)).ToList();
    }

    private async Task<Dictionary<Guid, string?>> ProfileNamesAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0) return [];
        ICollection<OwnerProfileDTO> profiles;
        try
        {
            profiles = await statistics.ResolveOwnerProfilesAsync(new ResolveOwnerProfilesRequest { UserIds = ids }, cancellationToken);
        }
        catch (VeloTime.Module.Statistics.Client.ApiException exception) when (exception.StatusCode == 403)
        {
            // Owner names are platform data (Transponder.Status.Admin). Facility administrators still get the
            // transponder labels and codes, without the owners (docs/access-control-plan.md decision 4).
            return [];
        }
        if (profiles is null || profiles.Any(profile => !ids.Contains(profile.UserId)))
            throw new InvalidDataException("The owner profile response is invalid.");
        return profiles.GroupBy(profile => profile.UserId).ToDictionary(group => group.Key, group => group.First().ProfileName);
    }

    private static Guid[] ValidateIds(IReadOnlyList<Guid> ids)
    {
        if (ids is null || ids.Count > MaximumIds || ids.Contains(Guid.Empty))
            throw new HttpRequestException($"Provide at most {MaximumIds} nonempty IDs.", null, HttpStatusCode.BadRequest);
        return ids.Distinct().ToArray();
    }
}
