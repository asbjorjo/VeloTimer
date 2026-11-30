using System.Net;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// "Transponders seen here": Timing's sightings at one facility, with owners composed here so the browser never
/// receives an owner's user id or email (docs/access-control-plan.md decision 4). An owner whose Statistics profile is
/// public is shown by profile name; any other owner (private profile, no profile, or a lookup that failed) is shown as
/// "Private rider". Both calls carry the user's token; responses are live and never cached.
/// </summary>
public sealed class TranspondersSeenService(ITimingClient timing, IStatisticsClient statistics, WebUiCache cache,
    ILogger<TranspondersSeenService> logger) : ITranspondersSeenService
{
    private const int ProfileLookupConcurrency = 8;

    public Task<IReadOnlyList<TransponderSeenView>> ListAsync(Guid facilityId, int days, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AdministrationAuthorization.TranspondersSeenPolicy, cancellationToken);
            if (facilityId == Guid.Empty || !TranspondersSeenDays.Options.Contains(days))
                throw new HttpRequestException("Choose a facility and 1, 7 or 30 days.", null, HttpStatusCode.BadRequest);
            var seen = (await timing.ListTranspondersSeenAtFacilityAsync(facilityId, days, cancellationToken)
                ?? throw new InvalidDataException("The transponders seen response is missing.")).ToList();
            if (seen.Any(row => row is null || row.TransponderId == Guid.Empty))
                throw new InvalidDataException("A transponders seen row is invalid.");
            var names = await PublicNamesAsync(seen.Where(row => row.OwnerUserId is { } id && id != Guid.Empty)
                .Select(row => row.OwnerUserId!.Value).Distinct().ToList(), cancellationToken);
            return (IReadOnlyList<TransponderSeenView>)seen.Select(row =>
            {
                var hasOwner = row.OwnerUserId is { } owner && owner != Guid.Empty;
                var name = hasOwner ? names.GetValueOrDefault(row.OwnerUserId!.Value) : null;
                return new TransponderSeenView(row.TransponderId, row.TransponderType ?? "", row.SystemId ?? "", row.DisplayCode ?? "",
                    row.Label ?? "", row.LastSeenUtc.ToUniversalTime(), row.Passings, row.LowStrengthPassings, row.LowHitsPassings,
                    Finite(row.LastStrength), Finite(row.AverageStrength), row.LastHits, Finite(row.AverageHits),
                    name, hasOwner && name is null);
            }).ToList();
        });

    /// <summary>Profile names of the owners whose Statistics profile is public; everyone else is left out.</summary>
    private async Task<Dictionary<Guid, string>> PublicNamesAsync(IReadOnlyList<Guid> owners, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        if (owners.Count == 0) return names;
        using var gate = new SemaphoreSlim(ProfileLookupConcurrency);
        var lookups = owners.Select(async owner =>
        {
            await gate.WaitAsync(cancellationToken);
            try { return (owner, Name: await PublicNameAsync(owner, cancellationToken)); }
            finally { gate.Release(); }
        });
        foreach (var (owner, name) in await Task.WhenAll(lookups))
            if (name is not null) names[owner] = name;
        return names;
    }

    private async Task<string?> PublicNameAsync(Guid owner, CancellationToken cancellationToken)
    {
        try
        {
            var profile = await statistics.GetStatsProfileByIdAsync(owner, cancellationToken);
            return profile is { IsPublic: true } && profile.UserId == owner && !string.IsNullOrWhiteSpace(profile.ProfileName)
                ? profile.ProfileName : null;
        }
        catch (VeloTime.Module.Statistics.Client.ApiException exception) when (exception.StatusCode == 404)
        {
            return null;
        }
        catch (Exception exception) when (exception is VeloTime.Module.Statistics.Client.ApiException or HttpRequestException
            or Newtonsoft.Json.JsonException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            // Fail closed: an owner whose profile cannot be read is shown as a private rider.
            logger.LogWarning(exception, "An owner profile could not be read for transponders seen; the owner is shown as private.");
            return null;
        }
    }

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
}
