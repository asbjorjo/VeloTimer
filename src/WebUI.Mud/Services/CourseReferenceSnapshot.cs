using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Facilities.Interface;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// One course point of one facility layout, for labelling statistics configurations. Flat with a
/// parameterless constructor so it round-trips through the reference-preserving cache serializer.
/// </summary>
internal sealed class CourseReferenceSnapshot
{
    public Guid FacilityId { get; set; }
    public string FacilityName { get; set; } = "";
    public Guid LayoutId { get; set; }
    public Guid PointId { get; set; }
    public string PointName { get; set; } = "";

    /// <summary>Every facility's layout points, from the same Facilities reads the public layout lists cache; evicted with Facilities relationships.</summary>
    internal static Task<CourseReferenceSnapshot[]> GetAsync(WebUiCache cache, CancellationToken cancellationToken) =>
        cache.GetPublicAsync(
            "statistics-course-references", "course-reference-rows-v1", "all",
            async (IFacilitiesClient client, CancellationToken token) =>
            {
                var facilities = FacilityLookupSnapshots.Facilities(await client.ListFacilitiesAsync(cancellationToken: token));
                var layouts = await Task.WhenAll(facilities.Select(async facility => (facility,
                    layouts: FacilityLookupSnapshots.GeometryLayouts(await client.ListFacilityLayoutsAsync(facility.Id, cancellationToken: token), facility.Id))));
                return layouts.SelectMany(entry => entry.layouts.SelectMany(layout => layout.Segments
                    .SelectMany(segment => new[] { segment.Start, segment.End })
                    .DistinctBy(point => point.Id)
                    .Select(point => new CourseReferenceSnapshot
                    {
                        FacilityId = entry.facility.Id, FacilityName = entry.facility.Name,
                        LayoutId = layout.Id, PointId = point.Id, PointName = point.Name
                    }))).ToArray();
            },
            [FacilitiesCacheTags.Relationships], cancellationToken);
}
