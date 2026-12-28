using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;
using VeloTime.Module.Facilities.Interface.Sports;

/// <summary>The dev Christmas lap challenge at Sola Arena, v1's Sola 300: whoever rides takes part, and 300 laps is the goal.</summary>
internal static class ChallengesData
{
    /// <summary>Fixed, so the seeded screen can name it and a second run finds it.</summary>
    public static readonly Guid Sola300 = Guid.Parse("50300000-0000-4000-8000-000000000300");

    /// <summary>Adds the challenge as published, unless it is there already. The Challenges worker reads its standings.</summary>
    public static async Task SeedAsync(ChallengesDbContext db, Guid facilityId, string facilityName, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Challenges.AnyAsync(c => c.Id == Sola300, ct)) return;
        var (from, to) = DisplaysData.ChristmasWindow(now);
        var at = now.UtcDateTime;
        db.Challenges.Add(new()
        {
            Id = Sola300, EnglishName = "Sola 300 Challenge", EnglishDescription = "Ride 300 laps between Christmas Eve and New Year's Eve.",
            NorwegianName = "Sola 300 Challenge", NorwegianDescription = "Kjør 300 runder fra julaften til nyttårsaften.",
            Sport = SportType.TrackCycling, Metric = ChallengeMetric.Laps, FromUtc = from.UtcDateTime, ToUtc = to.UtcDateTime, TimeZone = DisplaysData.Zone,
            Enrolment = ChallengeEnrolment.Everyone, PlacementTrophies = true, SettlingHours = ChallengeLimits.DefaultSettlingHours,
            Status = ChallengeStatus.Published, PublishedAtUtc = at, RulesSetAtUtc = at, CreatedAtUtc = at, UpdatedAtUtc = at, UpdatedBy = DisplaysData.Author,
            Facilities = [new() { ChallengeId = Sola300, FacilityId = facilityId, Name = facilityName }],
            Goals = [new() { ChallengeId = Sola300, Level = 1, Target = 300 }]
        });
        db.Audits.Add(new() { ChallengeId = Sola300, AtUtc = at, Action = ChallengeActions.Created, Actor = DisplaysData.Author });
        db.Audits.Add(new() { ChallengeId = Sola300, AtUtc = at, Action = ChallengeActions.Published, Actor = DisplaysData.Author });
        await db.SaveChangesAsync(ct);
    }
}
