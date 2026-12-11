using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

internal static class StatisticsConfigurationViews
{
    internal static IReadOnlyList<StatisticsConfigurationView> Resolve(
        IReadOnlyList<Contracts.StatisticsConfigurationDTO> configurations, IReadOnlyList<CourseReferenceSnapshot> references)
    {
        var points = references.GroupBy(reference => reference.PointId).ToDictionary(group => group.Key, group => group.First());
        var layouts = references.GroupBy(reference => reference.LayoutId)
            .ToDictionary(group => group.Key, group => group.Select(reference => reference.PointId).ToHashSet());
        var layoutFacilities = references.GroupBy(reference => reference.LayoutId).ToDictionary(group => group.Key, group => group.First());
        return configurations.Select(config =>
        {
            if (config.Type != Contracts.StatisticsConfigurationType.Simple) return new StatisticsConfigurationView { Configuration = config };
            var start = config.CoursePointStart is { } startId ? points.GetValueOrDefault(startId) : null;
            var end = config.CoursePointEnd is { } endId ? points.GetValueOrDefault(endId) : null;
            var layoutId = config.RequiredCoursePoints?.CourseLayoutId ?? LegacyLayout(config, layouts, start?.FacilityId);
            var facility = start ?? end ?? (layoutId is { } id ? layoutFacilities.GetValueOrDefault(id) : null);
            return new StatisticsConfigurationView
            {
                Configuration = config,
                FacilityId = facility?.FacilityId,
                FacilityName = facility?.FacilityName,
                CourseLayoutId = layoutId,
                StartName = start?.PointName,
                EndName = end?.PointName,
                RequiredPointNames = (config.RequiredCoursePoints?.CoursePointIds ?? []).Concat(config.IntermediateCoursePointIds ?? [])
                    .Where(points.ContainsKey).Distinct().ToDictionary(id => id, id => points[id].PointName)
            };
        }).ToArray();
    }

    // Legacy endpoint-only definitions have no saved layout: the first of the facility's layouts holding both endpoints.
    private static Guid? LegacyLayout(Contracts.StatisticsConfigurationDTO config, Dictionary<Guid, HashSet<Guid>> layouts, Guid? facilityId) =>
        facilityId is null || config.CoursePointStart is not { } start || config.CoursePointEnd is not { } end ? null
            : layouts.Where(layout => layout.Value.Contains(start) && layout.Value.Contains(end)).Select(layout => (Guid?)layout.Key).FirstOrDefault();
}
