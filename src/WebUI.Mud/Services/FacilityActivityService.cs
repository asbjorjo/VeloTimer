using System.Globalization;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Facility activity through Statistics, with the user's token. Facility.Overview is the entry gate; Statistics checks
/// <c>facility.manage</c>, <c>timing.view</c> or <c>timing.manage</c> on the facility (403 otherwise).
/// </summary>
public sealed class FacilityActivityService(IStatisticsClient statistics, WebUiCache cache) : IFacilityActivityService
{
    public Task<Contracts.FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.FacilityOverview, cancellationToken);
            var response = await statistics.GetFacilityActivityAsync(facilityId, period.Bucket, period.Count, timeZone, period.From, period.To, cancellationToken)
                ?? throw new InvalidDataException("The facility activity response is missing.");
            return new Contracts.FacilityActivitySeriesDTO(response.FacilityId, response.Bucket, response.TimeZone,
                Buckets(response.Buckets), Buckets(response.Previous), response.ActiveNow, response.LastPassingAt,
                Span(response.ActiveWindow), response.AsOfUtc);
        });

    public Task<Contracts.FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId, FacilityActivityPeriod period, string timeZone,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.FacilityOverview, cancellationToken);
            var response = await statistics.GetFacilityActivityHeatmapAsync(facilityId, null, timeZone, period.Bucket, period.Count, period.From, period.To, cancellationToken)
                ?? throw new InvalidDataException("The facility activity heatmap response is missing.");
            return new Contracts.FacilityActivityHeatmapDTO(response.FacilityId, response.TimeZone, response.Weeks,
                response.From, response.To,
                (response.Cells ?? []).Where(cell => cell is not null)
                    .Select(cell => new Contracts.FacilityActivityHeatmapCellDTO(cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToList());
        });

    public Task<Contracts.FacilityAttentionDTO> GetAttentionAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.FacilityOverview, cancellationToken);
            var response = await statistics.GetFacilityAttentionAsync(facilityId, null, cancellationToken)
                ?? throw new InvalidDataException("The facility attention response is missing.");
            return new Contracts.FacilityAttentionDTO(response.FacilityId, response.Days,
                (response.LowBatteryTransponders ?? []).ToList(), response.RecomputeRequests, response.LastPassingAt, response.AsOfUtc);
        });

    private static List<Contracts.FacilityActivityBucketDTO> Buckets(IEnumerable<FacilityActivityBucketDTO>? buckets) =>
        (buckets ?? []).Where(bucket => bucket is not null)
            .Select(bucket => new Contracts.FacilityActivityBucketDTO(bucket.Start, bucket.Riders, bucket.Sessions,
                bucket.DistanceMetres, Span(bucket.RideTime)))
            .ToList();

    private static TimeSpan Span(string? value) =>
        string.IsNullOrEmpty(value) ? TimeSpan.Zero : TimeSpan.Parse(value, CultureInfo.InvariantCulture);
}
