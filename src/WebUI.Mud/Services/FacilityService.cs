using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.Module.Facilities.Interface;

namespace VeloTime.WebUI.Mud.Services
{
    public class FacilityService(IFacilitiesClient facilities, ITimingClient timing, WebUiCache cache,
        VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility? visibility = null, IHttpContextAccessor? httpContextAccessor = null,
        Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider? authenticationStateProvider = null,
        ILogger<FacilityService>? logger = null, TimeProvider? time = null) : IFacilityService, VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService
    {
        /// <summary>
        /// The facilities riders can pick (docs/facility-subscription-plan.md, phase 2): those with Website in effect, or
        /// every facility for platform admins. Statistics enforces the same rule on the data, so if the visibility
        /// snapshot cannot be read the full list is shown rather than an empty picker.
        /// </summary>
        public async Task<IEnumerable<FacilityView>> GetVisibleFacilitiesAsync(CancellationToken cancellationToken = default)
        {
            var all = await GetFacilitiesAsync(cancellationToken);
            if (visibility is null) return all;
            var user = await CurrentUserAsync();
            var administrator = user is not null && VeloTime.Module.Access.Interface.AccessClaims.FromClaims(user).PlatformAdministrator;
            try
            {
                var visible = (await VeloTime.Module.Facilities.Interface.Data.FacilityVisibilityExtensions.VisibleFacilitiesAsync(
                    visibility, FacilityFeatures.Website, cancellationToken: cancellationToken)).ToHashSet();
                // Platform admins keep every facility, those without Website labelled "Disabled". Copies, because the
                // listed views are shared through the cache.
                return administrator
                    ? all.Select(facility => visible.Contains(facility.Id) ? facility : new FacilityView
                    {
                        Id = facility.Id, Name = facility.Name, TimeZone = facility.TimeZone, Installations = facility.Installations,
                        LayoutId = facility.LayoutId, IsSelected = facility.IsSelected, WebsiteOff = true, Sport = facility.Sport
                    }).ToArray()
                    : all.Where(facility => visible.Contains(facility.Id)).ToArray();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(exception, "Facility visibility could not be read; listing every facility.");
                return all;
            }
        }

        /// <summary>
        /// The caller: the request's user in a BFF call (signed in or not), else the circuit's user. The Blazor
        /// authentication state throws outside a component, as in a BFF call from a signed-out visitor, so it is only a
        /// fallback and never fails the lookup.
        /// </summary>
        private async Task<System.Security.Claims.ClaimsPrincipal?> CurrentUserAsync()
        {
            if (httpContextAccessor?.HttpContext?.User is { } requestUser
                && (requestUser.Identity?.IsAuthenticated == true || authenticationStateProvider is null)) return requestUser;
            if (authenticationStateProvider is null) return null;
            try
            {
                return (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
            }
            catch (InvalidOperationException)
            {
                return httpContextAccessor?.HttpContext?.User;
            }
        }

        public async Task<CourseLayoutDetailView> GetCourseLayoutDetailAsync(Guid layoutId, CancellationToken cancellationToken = default)
        {
            // Detail views expose current timing-point IDs. A scheduled boundary can change
            // those IDs without a mutation/cache eviction, so always read the current projection.
            var layout = FacilityLookupSnapshots.From(
                await facilities.GetCourseLayoutAsync(layoutId, cancellationToken: cancellationToken), layoutId);

            return new CourseLayoutDetailView
            {
                Id = layout.Id,
                Segments = layout.Segments.Select(s => new SegmentDetailView
                {
                    Id = s.Id,
                    Distance = s.Length,
                    Order = s.Order,
                    StartPoint = new CoursePointView
                    {
                        Id = s.Start.Id,
                        Name = s.Start.Name,
                        TimingPoint = s.Start.TimingPointId ?? Guid.Empty,
                    },
                    EndPoint = new CoursePointView
                    {
                        Id = s.End.Id,
                        Name = s.End.Name,
                        TimingPoint = s.End.TimingPointId ?? Guid.Empty,
                    },
                }).OrderBy(s => s.Order),
            };
        }

        public async Task<IReadOnlyList<SessionLapPointView>> GetLapPointsAsync(Guid facilityId, DateTimeOffset at, CancellationToken cancellationToken = default)
        {
            ICollection<CourseLayoutDTO> layouts;
            try
            {
                layouts = await facilities.ListFacilityLayoutsAsync(facilityId, at, cancellationToken);
            }
            catch (VeloTime.Module.Facilities.Client.ApiException exception)
            {
                throw new HttpRequestException("The course could not be loaded.", exception,
                    exception.StatusCode == 404 ? System.Net.HttpStatusCode.NotFound : System.Net.HttpStatusCode.BadGateway);
            }
            var points = new List<SessionLapPointView>();
            foreach (var layout in layouts.Where(layout => layout.InUse))
            {
                var segments = layout.Segments.OrderBy(segment => segment.Order).ToList();
                // Laps are a closed loop's; on an open course every stretch is its own lap.
                if (segments.Count == 0 || segments[^1].End.Id != segments[0].Start.Id) continue;
                var line = segments[0].Start.Id;
                foreach (var point in segments.Select(segment => segment.Start).Where(point => point.TimingPointId is not null))
                {
                    var known = points.FindIndex(other => other.Id == point.Id);
                    if (known < 0) points.Add(new(point.Id, point.Name, point.Id == line));
                    else if (point.Id == line) points[known] = points[known] with { IsLapLine = true };
                }
            }
            return points;
        }

        public async Task<IEnumerable<FacilityView>> GetFacilitiesAsync(CancellationToken token)
        {
            try
            {
                return await GetFacilityListAsync(token);
            }
            catch (VeloTime.Module.Facilities.Client.ApiException exception)
            {
                throw new HttpRequestException("Facilities could not be loaded.", exception,
                    exception.StatusCode == 503 ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.BadGateway);
            }
        }

        private Task<FacilityLookupSnapshot[]> FacilitySnapshotsAsync(CancellationToken token) =>
            cache.GetPublicAsync(
                "facility-list", "facility-view-v3", "all",
                async (IFacilitiesClient factoryClient, CancellationToken factoryToken) =>
                    FacilityLookupSnapshots.Facilities(await factoryClient.ListFacilitiesAsync(cancellationToken: factoryToken)),
                [FacilitiesCacheTags.Relationships], token);

        private async Task<IEnumerable<FacilityView>> GetFacilityListAsync(CancellationToken token)
        {
            var f = await FacilitySnapshotsAsync(token);

            return f.Select(facility => new FacilityView
            {
                Id = facility.Id,
                Name = facility.Name,
                TimeZone = facility.TimeZone,
                LayoutId = facility.LayoutIds.ToArray(),
                Sport = VeloTime.WebUI.Mud.Client.Services.SportWords.Parse(facility.Sport),
            }).OrderBy(facility => facility.Name).ToArray();
        }

        private Task<LayoutLookupSnapshot[]> GeometryLayoutsAsync(Guid id, CancellationToken token) =>
            cache.GetPublicAsync(
                "facility-layout-list", "course-layout-geometry-view-v2", id.ToString("N"),
                async (IFacilitiesClient factoryClient, CancellationToken factoryToken) =>
                    FacilityLookupSnapshots.GeometryLayouts(
                        await factoryClient.ListFacilityLayoutsAsync(id, cancellationToken: factoryToken), id),
                [FacilitiesCacheTags.Relationships], token);

        /// <summary>
        /// The public facility map (docs/track-map-plan.md, phase 3): every facility the caller may see, with its pin and
        /// the outline of the layout it runs now. A facility whose layouts cannot be read keeps its pin.
        /// </summary>
        public async Task<IReadOnlyList<VeloTime.WebUI.Mud.Client.Maps.FacilityMapView>> GetFacilityMapAsync(CancellationToken cancellationToken = default)
        {
            var visible = (await GetVisibleFacilitiesAsync(cancellationToken)).ToArray();
            var snapshots = (await FacilitySnapshotsAsync(cancellationToken)).ToDictionary(facility => facility.Id);
            var now = (time ?? TimeProvider.System).GetUtcNow();
            var maps = new List<VeloTime.WebUI.Mud.Client.Maps.FacilityMapView>(visible.Length);
            foreach (var facility in visible)
            {
                snapshots.TryGetValue(facility.Id, out var snapshot);
                var tracks = new List<VeloTime.WebUI.Mud.Client.Maps.FacilityMapTrack>();
                try
                {
                    var course = await CourseMapAsync(facility.Id, cancellationToken);
                    var active = FacilityLookupSnapshots.ActiveLayouts(course.Layouts, now);
                    if (active.Count > 0)
                    {
                        var timed = course.TimedPoints.Where(point => point.Covers(now)).Select(point => point.Id).ToHashSet();
                        var layouts = await GeometryLayoutsAsync(facility.Id, cancellationToken);
                        foreach (var id in active)
                        {
                            if (layouts.FirstOrDefault(candidate => candidate.Id == id) is not { } layout) continue;
                            var segments = layout.Segments.OrderBy(segment => segment.Order).ToArray();
                            tracks.Add(new()
                            {
                                Id = layout.Id,
                                Outline = layout.Outline,
                                Closed = segments.Length > 0 && segments[^1].End.Id == segments[0].Start.Id,
                                Segments = segments.Select(segment => new VeloTime.WebUI.Mud.Client.Maps.FacilityMapSegment(
                                    segment.Start.Id, segment.Start.Name, segment.End.Id, segment.End.Name, segment.Length,
                                    timed.Contains(segment.Start.Id), timed.Contains(segment.End.Id))).ToArray(),
                            });
                        }
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger?.LogWarning(exception, "The layouts of facility {FacilityId} could not be read for the map.", facility.Id);
                }
                maps.Add(new()
                {
                    Id = facility.Id,
                    Name = facility.Name,
                    Sport = facility.Sport,
                    WebsiteOff = facility.WebsiteOff,
                    Latitude = snapshot?.Latitude,
                    Longitude = snapshot?.Longitude,
                    Tracks = tracks,
                });
            }
            return maps;
        }

        /// <summary>When the facility runs each layout and which course points are timed (cached; "now" is applied per request).</summary>
        private Task<FacilityCourseMapSnapshot> CourseMapAsync(Guid id, CancellationToken token) =>
            cache.GetPublicAsync(
                "facility-course-map", "course-map-v1", id.ToString("N"),
                async (IFacilitiesClient factoryClient, CancellationToken factoryToken) =>
                    FacilityLookupSnapshots.CourseMap(await factoryClient.GetFacilityCourseHistoryAsync(id, factoryToken), id),
                [FacilitiesCacheTags.Relationships], token);

        public async Task<IEnumerable<CourseLayoutView>> GetFacilityLayoutsAsync(Guid id, CancellationToken token)
        {
            var layouts = await GeometryLayoutsAsync(id, token);

            return layouts.Select(layout => new CourseLayoutView
            {
                Id = layout.Id,
                Segments = layout.Segments.Select(segment => new SegmentView
                {
                    Id = segment.Id,
                    Name = $"{segment.Start.Name} - {segment.End.Name}",
                    StartName = segment.Start.Name ?? string.Empty,
                    EndName = segment.End.Name ?? string.Empty,
                    Distance = segment.Length,
                    Order = segment.Order,
                }).OrderBy(s => s.Order),
            }).ToArray();
        }

        public async Task<IEnumerable<InstallationView>> GetInstallationsAsync(Guid id, CancellationToken cancellationToken)
        {
            var i = await timing.ListInstallationsAsync(id, cancellationToken);
            var facilityName = await GetFacilityNameAsync(id, cancellationToken);

            return i.Select(i => new InstallationView
            {
                Id = i.Id,
                FacilityId = i.FacilityId,
                FacilityName = facilityName,
                Description = i.Description,
                AgentId = i.AgentId,
                TimingSystem = i.TimingSystem.Name,
            }).ToArray();
        }

        private async Task<string> GetFacilityNameAsync(Guid facilityId, CancellationToken cancellationToken)
        {
            if (facilityId == Guid.Empty)
                return string.Empty;

            return await cache.GetPublicAsync(
                "facility-name", "string-v1", facilityId.ToString("N"),
                async (IFacilitiesClient factoryClient, CancellationToken token) =>
                {
                    var facility = await factoryClient.GetFacilityAsync(facilityId, token);
                    if (facility is null || facility.Id != facilityId || string.IsNullOrWhiteSpace(facility.Name))
                        throw new InvalidDataException("A facility name could not be resolved.");
                    return facility.Name;
                },
                [FacilitiesCacheTags.Relationships], cancellationToken);
        }
    }
}
