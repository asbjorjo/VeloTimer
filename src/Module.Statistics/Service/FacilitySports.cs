using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>
/// Facilities' sports as Statistics knows them from the cached course histories (docs/multi-sport-plan.md, phase 3):
/// public boards that compare facilities pick the facilities of one sport.
/// </summary>
public sealed class FacilitySports(StatisticsDbContext storage, IFacilityCourseHistoryReader courses)
{
    /// <summary>The facility's sport at <paramref name="instant"/>.</summary>
    /// <exception cref="FacilityLapsUnavailableException">Facilities could not answer.</exception>
    public async Task<SportType> AtAsync(Guid facilityId, DateTime instant, CancellationToken cancellationToken)
    {
        try
        {
            return (await courses.GetFacilityCourseAsync(facilityId, cancellationToken)).SportAt(instant).Sport;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FacilityLapsUnavailableException(exception);
        }
    }

    /// <summary>
    /// The <paramref name="visible"/> facilities (or, when every facility is visible, every facility Statistics has
    /// derived results at) whose sport at <paramref name="instant"/> is <paramref name="sport"/>.
    /// </summary>
    /// <exception cref="FacilityLapsUnavailableException">Facilities could not answer.</exception>
    public async Task<IReadOnlyList<Guid>> OfSportAsync(SportType sport, IReadOnlyCollection<Guid>? visible, DateTime instant,
        CancellationToken cancellationToken)
    {
        var candidates = visible ?? await storage.Set<StatisticsFacility>().AsNoTracking().Select(facility => facility.Id)
            .ToListAsync(cancellationToken);
        var matching = new List<Guid>();
        foreach (var facilityId in candidates.Distinct().Order())
            if (await AtAsync(facilityId, instant, cancellationToken) == sport)
                matching.Add(facilityId);
        return matching;
    }
}
