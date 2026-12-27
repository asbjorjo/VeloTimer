using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Storage;
using VeloTime.Module.Displays.Storage;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Service;
using VeloTime.Module.Facilities.Storage;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

internal class Worker(IServiceProvider serviceProvider, IHostApplicationLifetime hostApplicationLifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        using var scope = serviceProvider.CreateScope();

        var timingContext = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        var facilityContext = scope.ServiceProvider.GetRequiredService<FacilityDbContext>();
        var statisticsContext = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        var displaysContext = scope.ServiceProvider.GetRequiredService<DisplaysDbContext>();
        var challengesContext = scope.ServiceProvider.GetRequiredService<ChallengesDbContext>();
        
        var installations = await timingContext.Set<Installation>().Where(i => i.AgentId == TimingData.Installation.AgentId).ToListAsync();
        Installation installation;

        if (installations.Any())
        {
            installation = installations.First();
        }
        else
        {
            installation = TimingData.Installation;
            await timingContext.AddAsync(installation);
            await timingContext.SaveChangesAsync();
        }


        var sola = await timingContext.Set<Installation>()
            .Include(i => i.TimingPoints)
            .SingleAsync(i => i.AgentId == TimingData.Installation.AgentId);

        if (!sola.TimingPoints.Any())
        {
            sola.TimingPoints.AddRange(TimingData.timingPoints);
            await timingContext.SaveChangesAsync();
        }

        foreach (var timingpoint in sola.TimingPoints)
        {
            if (string.IsNullOrEmpty(timingpoint.Description)) timingpoint.Description = TimingData.timingPoints.Single(t => t.SystemId == timingpoint.SystemId).Description;
        }
        await timingContext.SaveChangesAsync();

        var facility = await facilityContext.Set<Facility>()
            .Include(f => f.Layouts).ThenInclude(l => l.Revisions).ThenInclude(r => r.Segments).ThenInclude(s => s.Start)
            .SingleOrDefaultAsync(f => f.Name == "Sola Arena");
        if (facility is null)
        {
            facility = new() { Id = Guid.NewGuid(), Name = "Sola Arena" };
            await facilityContext.AddAsync(facility);
            await facilityContext.SaveChangesAsync();
        }
        if (sola.Facility != facility.Id)
        {
            // Seeded before any passing exists, so the assignment covers all history and needs no change event.
            await timingContext.Set<InstallationFacilityAssignment>().Where(a => a.InstallationId == sola.Id).ExecuteDeleteAsync();
            sola.Facility = facility.Id;
            timingContext.Add(new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = sola.Id, FacilityId = facility.Id });
            await timingContext.SaveChangesAsync();
        }
        if (facility.Layouts.Count == 0)
        {
            // One layout in use for all time with one unbounded revision, and each course point associated with its
            // timing point for all time (docs/replay-safe-statistics-plan.md §4.2).
            List<CoursePoint> coursePoints = sola.TimingPoints.Select(t => new CoursePoint { Id = Guid.NewGuid(), Name = t.Description }).ToList();
            foreach (var (point, timingPoint) in coursePoints.Zip(sola.TimingPoints))
                point.TimingAssociations.Add(new CoursePointTimingAssociation
                {
                    Id = Guid.NewGuid(), CoursePointId = point.Id, CoursePoint = point, TimingPointId = timingPoint.Id
                });
            var layout = new CourseLayout { Id = Guid.NewGuid(), FacilityId = facility.Id, Facility = facility };
            var revision = new CourseLayoutRevision { Id = Guid.NewGuid(), CourseLayoutId = layout.Id, CourseLayout = layout };
            CoursePoint Point(string name) => coursePoints.Single(c => c.Name == name);
            (string From, string To, double Length)[] segments =
            [
                ("Finish", "200m", 50), ("200m", "Green", 60), ("Green", "100m", 40), ("100m", "Red", 85), ("Red", "Finish", 15)
            ];
            for (var order = 0; order < segments.Length; order++)
                revision.Segments.Add(new CourseSegment
                {
                    Id = Guid.NewGuid(), Revision = revision, CourseLayoutRevisionId = revision.Id, Order = order,
                    Start = Point(segments[order].From), End = Point(segments[order].To), Length = segments[order].Length
                });
            layout.Revisions.Add(revision);
            layout.Assignments.Add(new FacilityLayoutAssignment
            {
                Id = Guid.NewGuid(), FacilityId = facility.Id, CourseLayoutId = layout.Id, CourseLayout = layout
            });
            facility.Layouts.Add(layout);
            await facilityContext.AddRangeAsync(coursePoints);
            await facilityContext.AddAsync(layout);
            await facilityContext.SaveChangesAsync();
        }

        IEnumerable<CoursePoint> coursepoints = facility.Layouts.First().Revisions.SelectMany(r => r.Segments).Select(s => s.Start)
            .DistinctBy(p => p.Id);

        // The lap item is the one measured by the course layout, so a renamed lap is found rather than seeded again:
        // first the one configured Finish to Finish at Sola, then any other. A database from before course-layout laps
        // may still hold a fixed-distance item named "Lap".
        var finish = coursepoints.Single(c => c.Name == "Finish").Id;
        var lap = await statisticsContext.Set<SimpleStatisticsItemConfig>()
                      .Where(c => c.CoursePointStart == finish && c.CoursePointEnd == finish &&
                                  c.StatisticsItem.Sport != SportType.LongTrackSkating &&
                                  c.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout)
                      .Select(c => c.StatisticsItem)
                      .OrderBy(s => s.Id)
                      .FirstOrDefaultAsync()
                  ?? await statisticsContext.Set<StatisticsItem>()
                      .Where(s => s.Sport != SportType.LongTrackSkating && s.DistanceMode == StatisticsDistanceMode.CourseLayout)
                      .OrderBy(s => s.Id)
                      .FirstOrDefaultAsync()
                  ?? await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "Lap");
        lap ??= new() { Name = "Lap", Description = "Lap",  Distance = 0, DistanceMode = StatisticsDistanceMode.CourseLayout};
        if (lap.Id == Guid.Empty || !await statisticsContext.Set<SimpleStatisticsItemConfig>()
                .AnyAsync(c => c.StatisticsItem.Id == lap.Id && c.CoursePointStart == finish && c.CoursePointEnd == finish))
        {
            statisticsContext.Add(new SimpleStatisticsItemConfig { StatisticsItem = lap, CoursePointStart = finish, CoursePointEnd = finish });
            await statisticsContext.SaveChangesAsync();
        }

        var s200m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "200m");
        if (s200m is null)
        {
            s200m = new() { Name = "200m", Description = "200m flying", Distance = 200 };
            SimpleStatisticsItemConfig s200msola = new() { StatisticsItem = s200m, CoursePointStart = coursepoints.Single(c => c.Name == "200m").Id, CoursePointEnd = coursepoints.Single(c => c.Name == "Finish").Id };
            statisticsContext.Add(s200msola);
            await statisticsContext.SaveChangesAsync();
        }

        var s250m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "250m");
        if (s250m is null)
        {
            s250m = new() { Name = "250m", Description = "Pursuit lap", Distance = 250 };
            SimpleStatisticsItemConfig s200red = new() { StatisticsItem = s250m, CoursePointStart = coursepoints.Single(c => c.Name == "Red").Id, CoursePointEnd = coursepoints.Single(c => c.Name == "Red").Id };
            SimpleStatisticsItemConfig s200green = new() { StatisticsItem = s250m, CoursePointStart = coursepoints.Single(c => c.Name == "Green").Id, CoursePointEnd = coursepoints.Single(c => c.Name == "Green").Id };
            statisticsContext.Add(s200red);
            statisticsContext.Add(s200green);
            await statisticsContext.SaveChangesAsync();
        }

        var pursuits = await statisticsContext.Set<SimpleStatisticsItemConfig>().Where(s => s.StatisticsItem == s250m).ToListAsync();
        
        var s500m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "500m");
        if (s500m is null)
        {
            s500m = new() { Name = "500m", Description = "500m", Distance = 500 };
            IEnumerable<MultiStatisticsItemConfig> s500msola = new List<MultiStatisticsItemConfig>
            {
                new() { StatisticsItem = s500m, ParentConfig = pursuits.ElementAt(0), Repetitions = 2 },
                new() { StatisticsItem = s500m, ParentConfig = pursuits.ElementAt(1), Repetitions = 2 },
            };
            await statisticsContext.AddRangeAsync(s500msola);
        }
        var s1000m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "1000m");
        if (s1000m is null)
        {
            s1000m = new() { Name = "1000m", Description = "1000m", Distance = 1000 };
            IEnumerable<MultiStatisticsItemConfig> s1000msola = new List<MultiStatisticsItemConfig>
            {
                new() { StatisticsItem = s1000m, ParentConfig = pursuits.ElementAt(0), Repetitions = 4 },
                new() { StatisticsItem = s1000m, ParentConfig = pursuits.ElementAt(1), Repetitions = 4 },
            };
            await statisticsContext.AddRangeAsync(s1000msola);
        }
        var s3000m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "3000m");
        if (s3000m is null)
        {
            s3000m = new() { Name = "3000m", Description = "3000m", Distance = 3000 };
            IEnumerable<MultiStatisticsItemConfig> s3000msola = new List<MultiStatisticsItemConfig>
            {
                new() { StatisticsItem = s3000m, ParentConfig = pursuits.ElementAt(0), Repetitions = 12, SetBestOnly = true },
                new() { StatisticsItem = s3000m, ParentConfig = pursuits.ElementAt(1), Repetitions = 12, SetBestOnly = true },
            };
            await statisticsContext.AddRangeAsync(s3000msola);
        }
        var s4000m = await statisticsContext.Set<StatisticsItem>().SingleOrDefaultAsync(s => s.Sport != SportType.LongTrackSkating && s.Name == "4000m");
        if (s4000m is null)
        {
            s4000m = new() { Name = "4000m", Description = "4000m", Distance = 4000 };
            IEnumerable<MultiStatisticsItemConfig> s4000msola = new List<MultiStatisticsItemConfig>
            {
                new() { StatisticsItem = s4000m, ParentConfig = pursuits.ElementAt(0), Repetitions = 16, SetBestOnly = true },
                new() { StatisticsItem = s4000m, ParentConfig = pursuits.ElementAt(1), Repetitions = 16, SetBestOnly = true },
            };
            await statisticsContext.AddRangeAsync(s4000msola);
        }
        await statisticsContext.SaveChangesAsync();

        await SeedSkatingOvalAsync(timingContext, facilityContext, statisticsContext, lap, cancellationToken);

        // Results are derived from dated configuration versions; seeded definitions count all recorded history.
        var unversioned = await statisticsContext.Set<StatisticsItemConfig>().Include(c => c.StatisticsItem)
            .Where(c => !statisticsContext.Set<StatisticsConfigVersion>().Any(v => v.StatisticsItemConfigId == c.Id))
            .ToListAsync();
        foreach (var config in unversioned)
            StatisticsConfigVersioning.Create(statisticsContext, config.StatisticsItem, config, null, DateTime.UtcNow);
        await statisticsContext.SaveChangesAsync();

        await ChallengesData.SeedAsync(challengesContext, facility.Id, facility.Name, DateTimeOffset.UtcNow, cancellationToken);
        await DisplaysData.SeedAsync(displaysContext, facility.Id, new(lap.Id, s200m.Id, s4000m.Id), DateTimeOffset.UtcNow, cancellationToken);

        hostApplicationLifetime.StopApplication();
    }

    /// <summary>
    /// The dev long track skating oval (multi-sport plan phase 4d): installation p3-oval-dev with four loops 100 m apart,
    /// facility "Dev Ice Oval" in LongTrackSkating for all time, a 400 m layout, and the shared Lap item measured
    /// finish to finish on it. Seeded before any passing at the oval, so nothing needs a change event.
    /// </summary>
    private static async Task SeedSkatingOvalAsync(TimingDbContext timingContext, FacilityDbContext facilityContext,
        StatisticsDbContext statisticsContext, StatisticsItem lap, CancellationToken cancellationToken)
    {
        var oval = await timingContext.Set<Installation>().Include(i => i.TimingPoints)
            .SingleOrDefaultAsync(i => i.AgentId == TimingData.OvalInstallation.AgentId, cancellationToken);
        if (oval is null)
        {
            oval = TimingData.OvalInstallation;
            oval.TimingPoints.AddRange(TimingData.OvalTimingPoints);
            await timingContext.AddAsync(oval, cancellationToken);
            await timingContext.SaveChangesAsync(cancellationToken);
        }

        var facility = await facilityContext.Set<Facility>()
            .Include(f => f.Layouts).ThenInclude(l => l.Revisions).ThenInclude(r => r.Segments).ThenInclude(s => s.Start)
            .SingleOrDefaultAsync(f => f.Name == FacilitiesData.OvalName, cancellationToken);
        if (facility is null)
        {
            facility = new() { Id = Guid.NewGuid(), Name = FacilitiesData.OvalName, TimeZone = "Europe/Oslo" };
            await facilityContext.AddAsync(facility, cancellationToken);
            await facilityContext.AddAsync(FacilitySportService.Initial(facility.Id, SportType.LongTrackSkating), cancellationToken);
            await facilityContext.SaveChangesAsync(cancellationToken);
        }
        if (oval.Facility != facility.Id)
        {
            await timingContext.Set<InstallationFacilityAssignment>().Where(a => a.InstallationId == oval.Id).ExecuteDeleteAsync(cancellationToken);
            oval.Facility = facility.Id;
            timingContext.Add(new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = oval.Id, FacilityId = facility.Id });
            await timingContext.SaveChangesAsync(cancellationToken);
        }
        if (facility.Layouts.Count == 0)
        {
            var loops = oval.TimingPoints.OrderBy(t => t.SystemId, StringComparer.Ordinal).ToList();
            List<CoursePoint> coursePoints = loops.Select(t => new CoursePoint { Id = Guid.NewGuid(), Name = t.Description }).ToList();
            foreach (var (point, timingPoint) in coursePoints.Zip(loops))
                point.TimingAssociations.Add(new CoursePointTimingAssociation
                {
                    Id = Guid.NewGuid(), CoursePointId = point.Id, CoursePoint = point, TimingPointId = timingPoint.Id
                });
            var layout = new CourseLayout { Id = Guid.NewGuid(), FacilityId = facility.Id, Facility = facility };
            var revision = new CourseLayoutRevision { Id = Guid.NewGuid(), CourseLayoutId = layout.Id, CourseLayout = layout };
            // Inner lane, 100 m between loops: one lap is 400 m.
            for (var order = 0; order < coursePoints.Count; order++)
                revision.Segments.Add(new CourseSegment
                {
                    Id = Guid.NewGuid(), Revision = revision, CourseLayoutRevisionId = revision.Id, Order = order,
                    Start = coursePoints[order], End = coursePoints[(order + 1) % coursePoints.Count], Length = 100
                });
            layout.Revisions.Add(revision);
            layout.Assignments.Add(new FacilityLayoutAssignment
            {
                Id = Guid.NewGuid(), FacilityId = facility.Id, CourseLayoutId = layout.Id, CourseLayout = layout
            });
            facility.Layouts.Add(layout);
            await facilityContext.AddRangeAsync(coursePoints, cancellationToken);
            await facilityContext.AddAsync(layout, cancellationToken);
            await facilityContext.SaveChangesAsync(cancellationToken);
        }

        var points = facility.Layouts.First().Revisions.SelectMany(r => r.Segments).Select(s => s.Start)
            .DistinctBy(p => p.Id).ToDictionary(p => p.Name, p => p.Id);
        var finish = points["Finish"];
        if (!await statisticsContext.Set<SimpleStatisticsItemConfig>()
                .AnyAsync(c => c.StatisticsItem == lap && c.CoursePointStart == finish, cancellationToken))
        {
            statisticsContext.Add(new SimpleStatisticsItemConfig { StatisticsItem = lap, CoursePointStart = finish, CoursePointEnd = finish });
            await statisticsContext.SaveChangesAsync(cancellationToken);
        }

        // Skating distances end at the finish and start where the rest is whole laps (distance windows):
        // 500 m is 100 m plus a lap, 1000 m 200 m plus two, and so on. Their own items and Hall of Fame categories.
        (int Metres, string From)[] distances = [(500, "300m"), (1000, "200m"), (1500, "100m"), (3000, "200m"), (5000, "200m")];
        foreach (var (metres, from) in distances)
        {
            var name = $"{metres}m";
            if (await statisticsContext.Set<StatisticsItem>()
                    .AnyAsync(i => i.Sport == SportType.LongTrackSkating && i.Name == name, cancellationToken))
                continue;
            var item = new StatisticsItem
            {
                Name = name, Description = $"{metres} m skating", Distance = metres,
                Sport = SportType.LongTrackSkating, HallOfFameCategory = name
            };
            statisticsContext.Add(new SimpleStatisticsItemConfig { StatisticsItem = item, CoursePointStart = points[from], CoursePointEnd = finish });
        }
        await statisticsContext.SaveChangesAsync(cancellationToken);
    }
}
