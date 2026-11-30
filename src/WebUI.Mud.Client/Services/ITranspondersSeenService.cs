namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// One row of "Transponders seen here" (api/timing-loop-health-contract.md). The owner follows
/// docs/access-control-plan.md decision 4: <see cref="OwnerName"/> is set only when the owner's Statistics profile is
/// public; <see cref="OwnerPrivate"/> marks an owner who is shown as "Private rider". The owner's user id and email
/// never reach the browser. Times are UTC and strength/hits are decoder units; the page formats them.
/// </summary>
public sealed record TransponderSeenView(
    Guid TransponderId,
    string TransponderType,
    string SystemId,
    string DisplayCode,
    string Label,
    DateTimeOffset LastSeenUtc,
    int Passings,
    int LowStrengthPassings,
    int LowHitsPassings,
    double? LastStrength,
    double? AverageStrength,
    int? LastHits,
    double? AverageHits,
    string? OwnerName,
    bool OwnerPrivate);

/// <summary>Read-only transponder sightings at one facility, for <c>Transponders.Seen</c> holders.</summary>
public interface ITranspondersSeenService
{
    Task<IReadOnlyList<TransponderSeenView>> ListAsync(Guid facilityId, int days, CancellationToken cancellationToken = default);
}

public static class TranspondersSeenDays
{
    /// <summary>The windows the page offers; Timing accepts 1 to 30 days.</summary>
    public static readonly IReadOnlyList<int> Options = [1, 7, 30];
    public const int Default = 7;
}

public sealed class TranspondersSeenHttpService(HttpClient httpClient) : ITranspondersSeenService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<IReadOnlyList<TransponderSeenView>> ListAsync(Guid facilityId, int days, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<TransponderSeenView>>(HttpMethod.Get,
            $"api/admin/timing/facilities/{facilityId}/transponders-seen?days={days}", null, cancellationToken) ?? [];
}
