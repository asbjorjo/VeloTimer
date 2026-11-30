using System.Net;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// "Transponders seen here": Timing's sightings at one facility, with owners composed here so the browser never
/// receives an owner's user id or email (docs/access-control-plan.md decision 4). An owner whose Statistics profile is
/// public is shown by profile name (Statistics <c>ResolvePublicProfileNames</c>, which returns public profiles only);
/// any other owner (private profile, no profile, or a lookup that failed) is shown as "Private rider". Both calls carry
/// the user's token; responses are live and never cached.
/// </summary>
public sealed class TranspondersSeenService(ITimingClient timing, IStatisticsClient statistics, WebUiCache cache,
    ILogger<TranspondersSeenService> logger) : ITranspondersSeenService
{
    /// <summary>The most user ids Statistics <c>ResolvePublicProfileNames</c> accepts per request.</summary>
    internal const int PublicNameBatchSize = 200;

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

    /// <summary>
    /// Profile names of the owners whose Statistics profile is public, in batches of
    /// <see cref="PublicNameBatchSize"/>; Statistics leaves everyone else out.
    /// </summary>
    private async Task<Dictionary<Guid, string>> PublicNamesAsync(IReadOnlyList<Guid> owners, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var batch in owners.Chunk(PublicNameBatchSize))
        {
            try
            {
                var resolved = await statistics.ResolvePublicProfileNamesAsync(new ResolvePublicProfileNamesRequest { UserIds = batch }, cancellationToken);
                foreach (var profile in resolved ?? [])
                    if (profile is not null && batch.Contains(profile.UserId) && !string.IsNullOrWhiteSpace(profile.ProfileName))
                        names[profile.UserId] = profile.ProfileName;
            }
            catch (Exception exception) when (exception is VeloTime.Module.Statistics.Client.ApiException or HttpRequestException
                or Newtonsoft.Json.JsonException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
            {
                // Fail closed: owners whose names cannot be resolved are shown as private riders.
                logger.LogWarning(exception, "Owner profile names could not be resolved for transponders seen; the owners are shown as private.");
            }
        }
        return names;
    }

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
}
