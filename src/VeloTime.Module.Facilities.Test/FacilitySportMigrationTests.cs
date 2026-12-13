using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Facilities.Model;

namespace VeloTime.Module.Facilities.Test;

public class FacilitySportMigrationTests
{
    [FacilitiesPostgresFact]
    public async Task Migration_SeedsEveryExistingFacilityAsTrackCyclingForAllTime()
    {
        await using var database = new FacilitiesAssociationDatabase();
        await database.InitializeAsync(targetMigration: "20261205110836_FacilityLiveTiming");
        await using var storage = database.CreateContext();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await storage.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO facility.facility (id, name, time_zone, live_timing) VALUES ({first}, 'One', 'Europe/Oslo', true), ({second}, 'Two', 'Europe/Oslo', true)");

        await storage.Database.MigrateAsync();

        var sports = await storage.Set<FacilitySportAssignment>().AsNoTracking().OrderBy(row => row.FacilityId).ToListAsync();
        Assert.Equal(new[] { first, second }.Order(), sports.Select(row => row.FacilityId));
        Assert.All(sports, row =>
        {
            Assert.Equal(SportType.TrackCycling, row.Sport);
            Assert.Null(row.ValidFromUtc);
            Assert.Null(row.ValidToUtc);
            Assert.Null(row.SessionGap);
            Assert.Null(row.PrimaryMetric);
        });
    }

    [FacilitiesPostgresFact]
    public async Task Exclusion_RejectsOverlappingSportsOfOneFacility_AndAllowsAdjacentOnes()
    {
        await using var database = new FacilitiesAssociationDatabase();
        await database.InitializeAsync();
        await using var storage = database.CreateContext();
        var facility = new Facility { Id = Guid.NewGuid(), Name = "Oval" };
        var other = new Facility { Id = Guid.NewGuid(), Name = "Other" };
        var winter = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        storage.AddRange(facility, other,
            new FacilitySportAssignment { Id = Guid.NewGuid(), FacilityId = facility.Id, ValidToUtc = winter },
            new FacilitySportAssignment { Id = Guid.NewGuid(), FacilityId = facility.Id, Sport = SportType.LongTrackSkating, ValidFromUtc = winter },
            new FacilitySportAssignment { Id = Guid.NewGuid(), FacilityId = other.Id });
        await storage.SaveChangesAsync();

        storage.Add(new FacilitySportAssignment
        {
            Id = Guid.NewGuid(), FacilityId = facility.Id, Sport = SportType.Running, ValidFromUtc = winter.AddDays(-1), ValidToUtc = winter.AddDays(1)
        });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => storage.SaveChangesAsync());
        var postgres = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal("ex_facility_sport_assignment_interval", postgres.ConstraintName);
    }
}
