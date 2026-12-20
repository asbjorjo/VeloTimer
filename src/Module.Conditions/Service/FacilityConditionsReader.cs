using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>Current conditions for facilities, from the stored MET readings and the facilities' settings.</summary>
public sealed class FacilityConditionsReader(ConditionsDbContext storage, ConditionsFacilities facilities, TimeProvider clock)
{
    /// <summary>The conditions now at each facility that shows them and has a recent reading; others are left out.</summary>
    public async Task<IReadOnlyList<FacilityConditionsDTO>> CurrentAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var settings = (await facilities.GetAsync(cancellationToken))
            .Where(facility => facilityIds.Contains(facility.Id) && !facility.ConditionsOff)
            .ToDictionary(facility => facility.Id);
        if (settings.Count == 0) return [];
        var ids = settings.Keys.ToList();
        var from = now - EffectiveConditions.MeanWindow;
        var readings = await storage.Readings.AsNoTracking()
            .Where(reading => ids.Contains(reading.FacilityId) && reading.Time >= from
                && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast))
            .ToListAsync(cancellationToken);
        var result = new List<FacilityConditionsDTO>();
        foreach (var group in readings.GroupBy(reading => reading.FacilityId))
        {
            var latest = group.MaxBy(reading => reading.Time);
            if (EffectiveConditions.Compute(settings[group.Key], latest, group.ToList(), now) is { } conditions)
                result.Add(conditions);
        }
        return result;
    }
}
