using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class AdminLookupHttpService(HttpClient httpClient) : IAdminLookupService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<TransponderOptionPage> SearchTranspondersAsync(string search, int page = 0, CancellationToken cancellationToken = default) =>
        await client.SendAsync<TransponderOptionPage>(HttpMethod.Get,
            $"api/admin/lookups/transponders?page={page}&search={Uri.EscapeDataString(search ?? "")}", null, cancellationToken)
        ?? throw new HttpRequestException("The transponder lookup is missing.");

    public async Task<IReadOnlyList<TransponderOption>> ResolveTranspondersAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
        ids.Count == 0 ? [] :
        await client.SendAsync<List<TransponderOption>>(HttpMethod.Post, "api/admin/lookups/transponders/resolve", ids, cancellationToken) ?? [];

    public async Task<IReadOnlyList<UserNameOption>> ResolveUserNamesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
        ids.Count == 0 ? [] :
        await client.SendAsync<List<UserNameOption>>(HttpMethod.Post, "api/admin/lookups/users/resolve", ids, cancellationToken) ?? [];
}
