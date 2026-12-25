using VeloTime.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.Metrics;
using System.Reflection;
using SlimMessageBus;
using VeloTime.Module.Timing.Interface.Messages;
using System.Text.Json;
using System.Text.Json.Serialization;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using VeloTime.Module.Timing.Mapping;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson;

namespace VeloTime.Module.Timing.Test;

public sealed class TimingServiceTests
{
    [Fact]
    public async Task AgentService_RefusesUnknownAgentsAndLeavesNothingBehind()
    {
        await using var database = await TestDatabase.CreateAsync();

        var refused = await Assert.ThrowsAsync<AgentNotAllowedException>(() =>
            database.GatedAgentService.RegisterPassingAsync(Observation("stranger", "p-1", "not-a-chip", "loop-1", DateTime.UtcNow)));

        Assert.Equal(AgentRejection.UnknownAgent, refused.Reason);
        Assert.Empty(await database.Storage.Set<Installation>().ToListAsync());
        Assert.Empty(await database.Storage.Set<Transponder>().ToListAsync());
        Assert.Empty(await database.Storage.Set<RejectedPassing>().ToListAsync());
        Assert.Empty(database.Bus.Published);
    }

    [Fact]
    public async Task AtmosphericReadings_AreForwardedWithTheFacilityAtTheirTime()
    {
        await using var database = await TestDatabase.CreateAsync();
        var oldFacility = Guid.NewGuid();
        var facility = Guid.NewGuid();
        var moved = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
        var installation = new Installation { Id = Guid.NewGuid(), AgentId = "sensor-agent" };
        installation.FacilityAssignments.Add(new InstallationFacilityAssignment
            { Id = Guid.NewGuid(), InstallationId = installation.Id, FacilityId = oldFacility, ValidToUtc = moved });
        installation.FacilityAssignments.Add(new InstallationFacilityAssignment
            { Id = Guid.NewGuid(), InstallationId = installation.Id, FacilityId = facility, ValidFromUtc = moved });
        database.Storage.Add(installation);
        await database.Storage.SaveChangesAsync();
        var readings = new AtmosphericReadingService(database.InstallationService, database.Storage, database.Bus.AsBus());

        // Unknown and pending agents are refused like passings.
        await Assert.ThrowsAsync<AgentNotAllowedException>(() => readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Indoor", DateTime.UtcNow, 293.15, 0.4, 100_000), CancellationToken.None));
        var code = await database.Registrations.IssueEnrollmentCodeAsync(installation.Id, CancellationToken.None);
        Assert.NotNull(await database.Registrations.EnrollAsync(code.Code, CancellationToken.None));

        var now = new DateTime(2026, 12, 20, 14, 35, 12, 345, DateTimeKind.Utc);
        readings = new AtmosphericReadingService(database.InstallationService, database.Storage, database.Bus.AsBus(), new FixedClock(now));
        Assert.Equal(AtmosphericReadingOutcome.Forwarded, await readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Indoor", now, 293.15, 1.4, 100_000), CancellationToken.None));
        var forwarded = Assert.IsType<FacilityAtmosphericReadingV1>(Assert.Single(database.Bus.Published));
        Assert.True(Assert.Single(database.Bus.PublishedInTransaction));
        Assert.Equal(facility, forwarded.FacilityId);
        Assert.Equal(installation.Id, forwarded.InstallationId);
        Assert.Equal(new DateTime(2026, 12, 20, 14, 35, 12, DateTimeKind.Utc), forwarded.Time);
        Assert.Equal(293.15, forwarded.Temperature);
        // Humidity over 100 % is dropped on its own.
        Assert.Null(forwarded.RelativeHumidity);
        Assert.Equal(100_000, forwarded.Pressure);

        // A reading from before the move belongs to the old facility.
        await readings.ForwardAsync(new AtmosphericObservation("sensor-agent", "hall", "Indoor", moved.AddHours(-1), 293.15, 0.4, null),
            CancellationToken.None);
        Assert.Equal(oldFacility, Assert.IsType<FacilityAtmosphericReadingV1>(database.Bus.Published[^1]).FacilityId);

        // Nothing valid, an unknown placement, a clock far ahead or a reading over a day old: dropped.
        Assert.Equal(AtmosphericReadingOutcome.Invalid, await readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Indoor", now, 500, -1, 10), CancellationToken.None));
        Assert.Equal(AtmosphericReadingOutcome.Invalid, await readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Attic", now, 293.15, null, null), CancellationToken.None));
        Assert.Equal(AtmosphericReadingOutcome.Invalid, await readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Indoor", now.AddMinutes(10), 293.15, null, null), CancellationToken.None));
        Assert.Equal(AtmosphericReadingOutcome.Invalid, await readings.ForwardAsync(
            new AtmosphericObservation("sensor-agent", "hall", "Indoor", now.AddDays(-1).AddMinutes(-1), 293.15, null, null), CancellationToken.None));
        Assert.Equal(2, database.Bus.Published.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AtmosphericReadings_AdvanceLastSeenWhenValid(bool hasFacility)
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.InstallationService.CreateInstallationForAgent("sensor-agent");
        var id = (await database.Storage.Set<Installation>().AsNoTracking().SingleAsync()).Id;
        if (hasFacility)
        {
            database.Storage.Add(new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = id, FacilityId = Guid.NewGuid() });
            await database.Storage.SaveChangesAsync();
        }
        var now = new DateTime(2026, 12, 20, 14, 35, 12, DateTimeKind.Utc);
        var readings = new AtmosphericReadingService(database.InstallationService, database.Storage, database.Bus.AsBus(), new FixedClock(now));
        async Task<(AtmosphericReadingOutcome Outcome, DateTime? LastSeen)> SendAsync(DateTime time, double temperature)
        {
            var outcome = await readings.ForwardAsync(
                new AtmosphericObservation("sensor-agent", "hall", "Indoor", time, temperature, null, null), CancellationToken.None);
            return (outcome, (await database.Storage.Set<Installation>().AsNoTracking().SingleAsync()).LastSeen);
        }
        var accepted = hasFacility ? AtmosphericReadingOutcome.Forwarded : AtmosphericReadingOutcome.NoFacility;

        // An invalid reading does not count as activity.
        Assert.Equal((AtmosphericReadingOutcome.Invalid, null), await SendAsync(now, 500));
        Assert.Equal((accepted, now.AddMinutes(-2)), await SendAsync(now.AddMinutes(-2), 293.15));
        Assert.Equal((accepted, now), await SendAsync(now, 293.15));
        // A late reading does not move it back.
        Assert.Equal((accepted, now), await SendAsync(now.AddMinutes(-1), 293.15));
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    [Fact]
    public async Task AgentService_RecordsOnlyForEnrolledAgents()
    {
        await using var database = await TestDatabase.CreateAsync();
        var installation = new Installation { Id = Guid.NewGuid(), AgentId = "registered" };
        database.Storage.Add(installation);
        await database.Storage.SaveChangesAsync();

        // Registered but not enrolled: refused.
        var pending = await Assert.ThrowsAsync<AgentNotAllowedException>(() =>
            database.GatedAgentService.RegisterPassingAsync(Observation("registered", "p-1", "106187718", "loop-1", DateTime.UtcNow)));
        Assert.Equal(AgentRejection.PendingAgent, pending.Reason);

        var code = await database.Registrations.IssueEnrollmentCodeAsync(installation.Id, CancellationToken.None);
        Assert.NotNull(await database.Registrations.EnrollAsync(code.Code, CancellationToken.None));
        var recorded = await database.GatedAgentService.RegisterPassingAsync(Observation("registered", "p-1", "106187718", "loop-1", DateTime.UtcNow));
        Assert.Equal(PassingRegistrationOutcome.Recorded, recorded.Outcome);

        await database.Registrations.RevokeAsync(installation.Id, CancellationToken.None);
        var refused = await Assert.ThrowsAsync<AgentNotAllowedException>(() =>
            database.GatedAgentService.RegisterPassingAsync(Observation("registered", "p-2", "106187718", "loop-1", DateTime.UtcNow)));
        Assert.Equal(AgentRejection.RevokedAgent, refused.Reason);
    }

    [Fact]
    public async Task Registrations_IssueOneLiveCodeAndRevokeClearsIt()
    {
        await using var database = await TestDatabase.CreateAsync();
        var installation = new Installation { Id = Guid.NewGuid(), AgentId = "new-venue" };
        database.Storage.Add(installation);
        await database.Storage.SaveChangesAsync();

        var first = await database.Registrations.IssueEnrollmentCodeAsync(installation.Id, CancellationToken.None);
        var second = await database.Registrations.IssueEnrollmentCodeAsync(installation.Id, CancellationToken.None);

        Assert.Matches("^VT(-[A-Z2-7]{5}){4}$", second.Code);
        Assert.NotEqual(first.Code, second.Code);
        Assert.Equal("new-venue", second.AgentId);
        Assert.InRange(second.ExpiresAtUtc - DateTime.UtcNow, TimeSpan.FromHours(47.9), TimeSpan.FromHours(48));
        var codes = await database.Storage.Set<AgentCredential>().AsNoTracking().OrderBy(c => c.CreatedAt).ToListAsync();
        Assert.Equal(2, codes.Count);
        Assert.NotNull(codes[0].RevokedAt);
        Assert.Null(codes[1].RevokedAt);
        // Only the hash is stored, of the code as an operator might type it.
        Assert.Equal(AgentRegistrationService.Hash(AgentRegistrationService.NormaliseCode(second.Code.ToLowerInvariant().Replace("-", " "))), codes[1].SecretHash);
        Assert.DoesNotContain(codes, c => c.SecretHash.Contains(second.Code[3..8], StringComparison.OrdinalIgnoreCase));

        var revoked = await database.Registrations.RevokeAsync(installation.Id, CancellationToken.None);
        Assert.Equal(AgentStatus.Revoked, revoked.AgentStatus);
        Assert.All(await database.Storage.Set<AgentCredential>().AsNoTracking().ToListAsync(), c => Assert.NotNull(c.RevokedAt));
        await Assert.ThrowsAsync<VeloTime.Module.Common.AdministrationConflictException>(() =>
            database.Registrations.IssueEnrollmentCodeAsync(installation.Id, CancellationToken.None));

        var reactivated = await database.Registrations.ReactivateAsync(installation.Id, CancellationToken.None);
        Assert.Equal(AgentStatus.Pending, (await database.Storage.Set<Installation>().AsNoTracking().SingleAsync()).AgentStatus);
        Assert.Single(await database.Storage.Set<AgentCredential>().AsNoTracking().Where(c => c.RevokedAt == null).ToListAsync());
        Assert.NotEqual(second.Code, reactivated.Code);
        await Assert.ThrowsAsync<VeloTime.Module.Common.AdministrationConflictException>(() =>
            database.Registrations.ReactivateAsync(installation.Id, CancellationToken.None));
    }

    [Fact]
    public async Task InstallationService_CreatesAndLooksUpInstallationsAndTimingPoints()
    {
        await using var database = await TestDatabase.CreateAsync();

        var installation = await database.InstallationService.CreateInstallationForAgent("agent-1", TimingSystem.MyLaps_X2);
        var repeatedInstallation = await database.InstallationService.CreateInstallationForAgent("agent-1", TimingSystem.Unknown);

        Assert.Equal(installation.Id, repeatedInstallation.Id);
        Assert.Equal(installation.Id, (await database.InstallationService.GetInstallationForAgent("agent-1"))?.Id);
        Assert.Single(await database.InstallationService.GetAllInstallations());

        var timingPoint = await database.InstallationService.CreateTimingPoint(installation, "loop-1");
        var repeatedTimingPoint = await database.InstallationService.CreateTimingPoint(installation, "loop-1");

        Assert.Equal(timingPoint.Id, repeatedTimingPoint.Id);
        Assert.Equal(timingPoint.Id, (await database.InstallationService.GetTimingPoint(installation, "loop-1"))?.Id);
        Assert.Equal(installation.Id, (await database.InstallationService.GetInstallionForTimingPoint(timingPoint.Id)).Id);
    }

    [Fact]
    public async Task InstallationService_RegistersTransponderAndFindsLatestPassing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var installation = new Installation { Id = Guid.NewGuid(), AgentId = "agent-2", TimingSystem = TimingSystem.MyLaps_X2 };
        var timingPoint = new TimingPoint { Id = Guid.NewGuid(), SystemId = "loop-2", Installation = installation, Description = "Finish" };
        var transponder = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187718" };
        Assert.Equal("106187718", database.Storage.Entry(transponder).Property(nameof(Transponder.SystemId)).CurrentValue);
        installation.TimingPoints.Add(timingPoint);
        database.Storage.Add(installation);
        database.Storage.Add(transponder);
        await database.Storage.SaveChangesAsync();

        Assert.Null(await database.InstallationService.GetTransponder(TransponderType.MylapsProChip, "missing"));
        var registered = await database.InstallationService.RegisterTransponder(new MylapsProChipTransponder { SystemId = "106187719" });
        var repeated = await database.InstallationService.RegisterTransponder(new MylapsProChipTransponder { SystemId = "106187719" });
        Assert.Equal(registered.Id, repeated.Id);

        var passing = new Passing
        {
            Id = Guid.NewGuid(),
            Time = DateTime.UtcNow,
            Transponder = transponder,
            TimingPoint = timingPoint, Installation = timingPoint.Installation, SourcePassingId = Guid.NewGuid(),
            TransponderId = transponder.Id,
            TimingPointId = timingPoint.Id
        };
        database.Storage.Add(passing);
        await database.Storage.SaveChangesAsync();

        Assert.Equal(passing.Id, (await database.InstallationService.GetLastPassingForTransponder(transponder, installation))?.Id);
    }

    [Fact]
    public async Task InstallationService_UpdatesLastSeenOnlyForNewerTimestamps()
    {
        await using var database = await TestDatabase.CreateAsync();
        var installation = await database.InstallationService.CreateInstallationForAgent("agent-3");
        var firstTimestamp = DateTime.UtcNow.AddMinutes(-1);
        var newerTimestamp = DateTime.UtcNow;

        await database.InstallationService.UpdateLastSeenAsync(installation, newerTimestamp);
        await database.InstallationService.UpdateLastSeenAsync(installation, firstTimestamp);

        var persisted = await database.Storage.Set<Installation>().SingleAsync(item => item.Id == installation.Id);
        Assert.Equal(newerTimestamp, persisted.LastSeen);
    }

    [Fact]
    public async Task TransponderQuery_SortsByObservationWithMissingLastAndPrioritizesCurrentPersonalOwnership()
    {
        await using var database = await TestDatabase.CreateAsync();
        var ownerId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var activeRecent = CreateTransponder("Active recent");
        var activeOld = CreateTransponder("Active old");
        var activeUnseen = CreateTransponder("Active unseen");
        var endedRecent = CreateTransponder("Ended recent");
        var endedUnseen = CreateTransponder("Ended unseen");
        var transponders = new[] { activeRecent, activeOld, activeUnseen, endedRecent, endedUnseen };

        foreach (var transponder in transponders)
        {
            var ended = transponder == endedRecent || transponder == endedUnseen;
            transponder.Owners.Add(new TransponderOwner
            {
                Id = Guid.NewGuid(),
                TransponderId = transponder.Id,
                OwnerId = ownerId,
                Transponder = transponder,
                OwnedFrom = now.AddDays(-30),
                OwnedTo = ended ? now.AddDays(-1) : null
            });
        }

        var installation = new Installation { Id = Guid.NewGuid(), AgentId = "sort-test", TimingSystem = TimingSystem.MyLaps_X2 };
        var timingPoint = new TimingPoint
        {
            Id = Guid.NewGuid(),
            SystemId = "sort-test",
            Description = "Sort test",
            Installation = installation,
            InstallationId = installation.Id
        };
        database.Storage.AddRange(installation, timingPoint);
        database.Storage.Set<Transponder>().AddRange(transponders);
        AddPassing(activeRecent, now.AddMinutes(-5));
        AddPassing(activeOld, now.AddDays(-10));
        AddPassing(endedRecent, now.AddMinutes(-1));
        await database.Storage.SaveChangesAsync();

        var adminPage = await TransponderQuery.ListAsync(database.Storage,
            new TransponderPageRequest(0, 20, "", true, SortBy: "lastSeen", SortDescending: true),
            null, CancellationToken.None, statusAdministration: true);
        var personalPage = await TransponderQuery.ListAsync(database.Storage,
            new TransponderPageRequest(0, 20, "", true, SortBy: "ownedLastSeen", SortDescending: true),
            ownerId, CancellationToken.None);

        Assert.Equal(new[] { "Ended recent", "Active recent", "Active old", "Active unseen", "Ended unseen" },
            adminPage.Items.Select(row => row.Transponder.Label));
        Assert.Equal(new[] { "Active recent", "Active old", "Active unseen", "Ended recent", "Ended unseen" },
            personalPage.Items.Select(row => row.Transponder.Label));

        void AddPassing(Transponder transponder, DateTime time) => database.Storage.Add(new Passing
        {
            Id = Guid.NewGuid(),
            Time = time,
            TransponderId = transponder.Id,
            Transponder = transponder,
            TimingPointId = timingPoint.Id,
            TimingPoint = timingPoint, Installation = timingPoint.Installation, SourcePassingId = Guid.NewGuid()
        });

        static MylapsProChipTransponder CreateTransponder(string label) => new()
        {
            Id = Guid.NewGuid(),
            SystemId = Guid.NewGuid().ToString("N"),
            Label = label
        };
    }

    [Fact]
    public async Task TransponderService_ListsFindsAndUpdatesTransponders()
    {
        await using var database = await TestDatabase.CreateAsync();
        var transponder = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187720" };
        Assert.Equal("106187720", database.Storage.Entry(transponder).Property(nameof(Transponder.SystemId)).CurrentValue);
        database.Storage.Add(transponder);
        await database.Storage.SaveChangesAsync();
        database.Storage.ChangeTracker.Clear();

        Assert.Contains(await database.TransponderService.ListAllTransponders(), item => item.Id == transponder.Id);
        Assert.Equal(transponder.Id, (await database.TransponderService.GetTransponderById(transponder.Id))?.Id);

        var updated = await database.TransponderService.GetTransponderById(transponder.Id);
        Assert.NotNull(updated);
        updated.AddOwner(Guid.NewGuid(), DateTime.UtcNow);
        await database.TransponderService.Update(updated);

        Assert.Single((await database.TransponderService.GetTransponderById(transponder.Id))!.Owners);
        Assert.Null(await database.TransponderService.GetTransponderById(Guid.NewGuid()));
    }

    [Fact]
    public async Task AgentService_RecordsPassingAndEnqueuesOneRecordedEventInItsTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var timestamp = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234567);

        var first = await database.AgentService.RegisterPassingAsync(Observation("agent-4", "p-1", "106187721", "loop-4", timestamp, lowBattery: true));

        Assert.Equal(PassingRegistrationOutcome.Recorded, first.Outcome);
        Assert.Equal(timestamp.AddTicks(-7), first.Passing.Time); // Stored at timestamptz (1 µs) precision.
        var stored = await database.Storage.Set<Passing>().SingleAsync();
        Assert.Equal(Id("p-1"), stored.SourcePassingId);
        Assert.Equal((await database.Storage.Set<Installation>().SingleAsync()).Id, stored.InstallationId);
        var recorded = Assert.IsType<PassingRecordedV1>(Assert.Single(database.Bus.Published));
        Assert.Equal(new PassingRecordedV1(stored.Id, stored.InstallationId, stored.TimingPointId, stored.TransponderId, stored.Time,
            true, false, false), recorded);
        Assert.True(database.Bus.PublishedInTransaction.Single());
    }

    [Fact]
    public async Task AgentService_RedeliveredObservationIsADuplicateAndPublishesNothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var observation = Observation("agent-4", "p-1", "106187721", "loop-4", DateTime.UtcNow, lowBattery: true, lowStrength: true, lowHits: true);

        var first = await database.AgentService.RegisterPassingAsync(observation);
        var duplicate = await database.AgentService.RegisterPassingAsync(observation);

        Assert.Equal(PassingRegistrationOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(first.Passing.Id, duplicate.Passing.Id);
        Assert.True(duplicate.Passing.LowBattery && duplicate.Passing.LowStrength && duplicate.Passing.LowHits);
        Assert.Single(await database.Storage.Set<Passing>().ToListAsync());
        Assert.Single(database.Bus.Published);
        Assert.Empty(await database.Storage.Set<PassingConflict>().ToListAsync());
    }

    [Fact]
    public async Task AgentService_StoresStrengthAndHitsAndFlagsAChangedStrengthAsAConflict()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = DateTime.UtcNow;
        var measured = Observation("agent-s", "p-s", "106187721", "loop-1", time) with { Strength = 88.5, Hits = 30 };
        var first = await database.AgentService.RegisterPassingAsync(measured);
        var duplicate = await database.AgentService.RegisterPassingAsync(measured);
        var changed = await database.AgentService.RegisterPassingAsync(measured with { Strength = 70 });
        var unmeasured = await database.AgentService.RegisterPassingAsync(measured with { Strength = null, Hits = null });

        Assert.Equal(PassingRegistrationOutcome.Recorded, first.Outcome);
        Assert.Equal(PassingRegistrationOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(PassingRegistrationOutcome.Conflict, changed.Outcome);
        Assert.Equal(PassingRegistrationOutcome.Conflict, unmeasured.Outcome);
        var stored = await database.Storage.Set<Passing>().AsNoTracking().SingleAsync();
        Assert.Equal((88.5, 30), (stored.Strength, stored.Hits));
        var conflicts = await database.Storage.Set<PassingConflict>().AsNoTracking().OrderBy(c => c.Strength).ToListAsync();
        Assert.Equal([null, 70], conflicts.Select(c => c.Strength));
        Assert.Equal([null, 30], conflicts.Select(c => c.Hits));
        Assert.Single(database.Bus.Published);
    }

    [Fact]
    public async Task AgentService_SameSourceIdWithDifferentPayloadIsRejectedAndFlagged()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = DateTime.UtcNow;
        var first = await database.AgentService.RegisterPassingAsync(Observation("agent-c", "p-1", "106187721", "loop-1", time));

        var changed = Observation("agent-c", "p-1", "106187721", "loop-1", time.AddSeconds(1));
        var conflict = await database.AgentService.RegisterPassingAsync(changed);
        var repeated = await database.AgentService.RegisterPassingAsync(changed);

        Assert.Equal(PassingRegistrationOutcome.Conflict, conflict.Outcome);
        Assert.Equal(PassingRegistrationOutcome.Conflict, repeated.Outcome);
        Assert.Equal(first.Passing.Id, conflict.Passing.Id);
        var stored = await database.Storage.Set<Passing>().SingleAsync();
        Assert.Equal(first.Passing.Time, stored.Time); // The recorded fact is never rewritten.
        var flagged = await database.Storage.Set<PassingConflict>().SingleAsync();
        Assert.Equal(PassingConflictReason.SourcePassingIdPayloadMismatch, flagged.Reason);
        Assert.Equal(first.Passing.Id, flagged.ExistingPassingId);
        Assert.Equal(PassingTime.Normalize(changed.Time), flagged.Time);
        Assert.Equal(2, flagged.Occurrences);
        Assert.Single(database.Bus.Published);
    }

    [Fact]
    public async Task AgentService_DifferentSourceIdForTheSameObservationIsFlagged()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = DateTime.UtcNow;
        var first = await database.AgentService.RegisterPassingAsync(Observation("agent-d", "p-1", "106187721", "loop-1", time));

        var other = await database.AgentService.RegisterPassingAsync(Observation("agent-d", "p-2", "106187721", "loop-1", time));

        Assert.Equal(PassingRegistrationOutcome.Conflict, other.Outcome);
        Assert.Equal(PassingConflictReason.DuplicateObservation, other.Conflict!.Reason);
        Assert.Equal(first.Passing.Id, other.Conflict.ExistingPassingId);
        Assert.Single(await database.Storage.Set<Passing>().ToListAsync());
        Assert.Single(database.Bus.Published);
    }

    [Fact]
    public async Task AgentService_SourceIdsAreScopedToTheirInstallation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = DateTime.UtcNow;

        var a = await database.AgentService.RegisterPassingAsync(Observation("agent-a", "p-1", "106187721", "loop-1", time));
        var b = await database.AgentService.RegisterPassingAsync(Observation("agent-b", "p-1", "106187721", "loop-1", time));

        Assert.Equal(PassingRegistrationOutcome.Recorded, a.Outcome);
        Assert.Equal(PassingRegistrationOutcome.Recorded, b.Outcome);
        Assert.NotEqual(a.Passing.InstallationId, b.Passing.InstallationId);
        Assert.Equal(2, database.Bus.Published.Count);
    }

    [Fact]
    public async Task AgentService_LatePassingIsRecordedLikeAnyOther()
    {
        await using var database = await TestDatabase.CreateAsync();
        var start = new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

        // P1, P3, then the late P2: previously the late passing could never be processed.
        foreach (var (id, seconds) in new[] { ("p-1", 0), ("p-3", 20), ("p-2", 10) })
            Assert.Equal(PassingRegistrationOutcome.Recorded,
                (await database.AgentService.RegisterPassingAsync(Observation("late-agent", id, "106187724", "finish", start.AddSeconds(seconds)))).Outcome);

        Assert.Equal([Id("p-1"), Id("p-2"), Id("p-3")], await database.Storage.Set<Passing>().OrderBy(p => p.Time).Select(p => p.SourcePassingId).ToListAsync());
        Assert.Equal(3, database.Bus.Published.Count);
    }

    [Fact]
    public async Task AgentService_FailedEnqueueRollsBackThePassing()
    {
        await using var database = await TestDatabase.CreateAsync();
        database.Bus.Failure = new InvalidOperationException("outbox unavailable");
        var observation = Observation("agent-r", "p-1", "106187721", "loop-1", DateTime.UtcNow);

        await Assert.ThrowsAsync<InvalidOperationException>(() => database.AgentService.RegisterPassingAsync(observation));
        Assert.Empty(await database.Storage.Set<Passing>().ToListAsync());

        database.Bus.Failure = null;
        Assert.Equal(PassingRegistrationOutcome.Recorded, (await database.AgentService.RegisterPassingAsync(observation)).Outcome);
        Assert.Single(await database.Storage.Set<Passing>().ToListAsync());
    }

    [Fact]
    public async Task AgentService_RejectsObservationsWithoutSourcePassingId()
    {
        await using var database = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            database.AgentService.RegisterPassingAsync(Observation("agent-x", "x", "106187721", "loop-1", DateTime.UtcNow) with { SourcePassingId = Guid.Empty }));
    }

    [Fact]
    public async Task AgentService_ResolvesTheSameProChipFromX2AndP3Installations()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.InstallationService.CreateInstallationForAgent("x2-agent", TimingSystem.MyLaps_X2);
        await database.InstallationService.CreateInstallationForAgent("p3-agent", TimingSystem.MyLaps_P3);
        var time = DateTime.UtcNow;

        var x2 = await database.AgentService.RegisterPassingAsync(Observation("x2-agent", "x-1", "106187718", "loop-1", time));
        var p3 = await database.AgentService.RegisterPassingAsync(Observation("p3-agent", "p-1", "106187718", "loop-1", time));
        var unknown = await database.AgentService.RegisterPassingAsync(Observation("new-agent", "n-1", "106187718", "loop-1", time));

        Assert.All(new[] { x2, p3, unknown }, result => Assert.Equal(PassingRegistrationOutcome.Recorded, result.Outcome));
        var transponder = Assert.Single(await database.Storage.Set<Transponder>().ToListAsync());
        Assert.IsType<MylapsProChipTransponder>(transponder);
        Assert.Equal(TransponderType.MylapsProChip, transponder.Type);
        Assert.All(new[] { x2, p3, unknown }, result => Assert.Equal(transponder.Id, result.Passing!.TransponderId));
        Assert.Equal(TimingSystem.Unknown, (await database.InstallationService.GetInstallationForAgent("new-agent"))!.TimingSystem);
    }

    [Theory]
    [InlineData("ProChip")]
    [InlineData("prochip")]
    public async Task AgentService_MatchesTheContractTypeCaseInsensitively(string type)
    {
        await using var database = await TestDatabase.CreateAsync();

        var result = await database.AgentService.RegisterPassingAsync(
            Observation("agent-case", "p-1", "106187718", "loop-1", DateTime.UtcNow) with { TransponderType = type });

        Assert.Equal(PassingRegistrationOutcome.Recorded, result.Outcome);
    }

    [Theory]
    [InlineData("X2", "106187718", PassingRejectionReason.UnsupportedTransponderType)]
    [InlineData("P3", "123456", PassingRejectionReason.UnsupportedTransponderType)]
    [InlineData("DummyType", "1000001", PassingRejectionReason.UnsupportedTransponderType)]
    [InlineData("ProChip", "123456", PassingRejectionReason.InvalidTransponderId)]
    [InlineData("ProChip", "HT-24422", PassingRejectionReason.InvalidTransponderId)]
    public async Task AgentService_StoresUnresolvableObservationsAsRejectedPassings(string type, string transponderId, PassingRejectionReason reason)
    {
        await using var database = await TestDatabase.CreateAsync();
        using var outcomes = new OutcomeListener("agent-reject");
        var observation = Observation("agent-reject", "p-1", transponderId, "loop-1", DateTime.UtcNow, lowBattery: true) with { TransponderType = type };

        var first = await database.AgentService.RegisterPassingAsync(observation);
        var redelivered = await database.AgentService.RegisterPassingAsync(observation);

        Assert.Equal(PassingRegistrationOutcome.Rejected, first.Outcome);
        Assert.Null(first.Passing);
        Assert.Equal(reason, first.Rejection!.Reason);
        Assert.Equal(PassingRegistrationOutcome.Rejected, redelivered.Outcome);
        var row = Assert.Single(await database.Storage.Set<RejectedPassing>().ToListAsync());
        Assert.Equal((type, transponderId, "loop-1", true, 2), (row.TransponderType, row.TransponderId, row.LoopId, row.LowBattery, row.Occurrences));
        Assert.Equal(Id("p-1"), row.SourcePassingId);
        // Nothing is resolved for a rejected observation: no configuration rows, no fact, no event.
        Assert.Empty(await database.Storage.Set<Passing>().ToListAsync());
        Assert.Empty(await database.Storage.Set<Transponder>().ToListAsync());
        Assert.Empty(await database.Storage.Set<TimingPoint>().ToListAsync());
        Assert.Empty(database.Bus.Published);
        Assert.Equal([("rejected", reason.ToString()), ("rejected", reason.ToString())], outcomes.Recorded);
    }

    [Fact]
    public async Task AgentService_RecordingAPassingRemovesItsEarlierRejection()
    {
        await using var database = await TestDatabase.CreateAsync();
        var observation = Observation("agent-fixed", "p-1", "106187718", "loop-1", DateTime.UtcNow);
        await database.AgentService.RegisterPassingAsync(observation with { TransponderType = "X2" });
        await database.AgentService.RegisterPassingAsync(Observation("agent-fixed", "p-2", "1", "loop-1", DateTime.UtcNow));

        var replayed = await database.AgentService.RegisterPassingAsync(observation);

        Assert.Equal(PassingRegistrationOutcome.Recorded, replayed.Outcome);
        Assert.Equal(Id("p-2"), Assert.Single(await database.Storage.Set<RejectedPassing>().ToListAsync()).SourcePassingId);
    }

    [Fact]
    public async Task RejectedPassingService_ReprocessesFixableRowsAndKeepsTheRest()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);
        await database.AgentService.RegisterPassingAsync(Observation("agent-p", "late", "106187718", "loop-1", time.AddSeconds(10)) with { TransponderType = "P3" });
        await database.AgentService.RegisterPassingAsync(Observation("agent-p", "early", "106187718", "loop-1", time) with { TransponderType = "P3" });
        await database.AgentService.RegisterPassingAsync(Observation("agent-p", "broken", "42", "loop-1", time.AddSeconds(20)));
        await database.AgentService.RegisterPassingAsync(Observation("agent-q", "other", "106187719", "loop-1", time) with { TransponderType = "P3" });
        // The cause is fixed for the P3 rows (as a code change adding the type would), so they now resolve.
        await database.Storage.Set<RejectedPassing>().Where(r => r.TransponderType == "P3").ExecuteUpdateAsync(set => set.SetProperty(r => r.TransponderType, "ProChip"));
        var service = new RejectedPassingService(database.Storage, database.AgentService);

        var result = await service.ReprocessAsync("agent-p", null, CancellationToken.None);

        Assert.Equal(new(Recorded: 2, Duplicate: 0, Conflict: 0, StillRejected: 1), result);
        Assert.Equal([Id("early"), Id("late")], await database.Storage.Set<Passing>().OrderBy(p => p.Time).Select(p => p.SourcePassingId).ToListAsync());
        var remaining = await database.Storage.Set<RejectedPassing>().OrderBy(r => r.AgentId).ToListAsync();
        Assert.Equal([("agent-p", Id("broken")), ("agent-q", Id("other"))], remaining.Select(r => (r.AgentId, r.SourcePassingId)));
        var page = await service.ListAsync(null, PassingRejectionReason.InvalidTransponderId, 0, 10, CancellationToken.None);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal("InvalidTransponderId", Assert.Single(page.Items).Reason);
        Assert.True(await service.DismissAsync(page.Items[0].Id, CancellationToken.None));
        Assert.False(await service.DismissAsync(page.Items[0].Id, CancellationToken.None));
    }

    [Fact]
    public async Task RejectedPassingService_ReprocessedConflictMovesToPassingConflicts()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = DateTime.UtcNow;
        await database.AgentService.RegisterPassingAsync(Observation("agent-c", "kept", "106187718", "loop-1", time));
        await database.AgentService.RegisterPassingAsync(Observation("agent-c", "again", "106187718", "loop-1", time) with { TransponderType = "P3" });
        await database.Storage.Set<RejectedPassing>().ExecuteUpdateAsync(set => set.SetProperty(r => r.TransponderType, "ProChip"));

        var result = await new RejectedPassingService(database.Storage, database.AgentService).ReprocessAsync(null, null, CancellationToken.None);

        Assert.Equal(1, result.Conflict);
        Assert.Empty(await database.Storage.Set<RejectedPassing>().ToListAsync());
        Assert.Single(await database.Storage.Set<PassingConflict>().ToListAsync());
    }

    /// <summary>Collects passing_processed outcome and reason tags for one agent.</summary>
    private sealed class OutcomeListener : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly string agent;
        public List<(string? Outcome, string? Reason)> Recorded { get; } = [];

        public OutcomeListener(string agent)
        {
            this.agent = agent;
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Name == "velotime.module.timing.passing_processed") meterListener.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<int>((_, _, tags, _) =>
            {
                string? tagAgent = null, outcome = null, reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "agent") tagAgent = tag.Value as string;
                    else if (tag.Key == "outcome") outcome = tag.Value as string;
                    else if (tag.Key == "reason") reason = tag.Value as string;
                }
                if (tagAgent == this.agent) lock (Recorded) Recorded.Add((outcome, reason));
            });
            listener.Start();
        }

        public void Dispose() => listener.Dispose();
    }

    private static async Task<PassingReplayRequest> SeedReplayAsync(TestDatabase database, string agentId)
    {
        var installation = await database.InstallationService.CreateInstallationForAgent(agentId);
        var replay = new PassingReplayRequest
        {
            Id = Guid.NewGuid(), InstallationId = installation.Id, AgentId = agentId, Mode = "AgentStore",
            FromUtc = DateTime.UtcNow.AddHours(-1), ToUtc = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15), UpdatedAt = DateTime.UtcNow
        };
        database.Storage.Add(replay);
        await database.Storage.SaveChangesAsync();
        database.Storage.ChangeTracker.Clear();
        return replay;
    }

    [Fact]
    public async Task ReplayedPassings_CarryTheReplayHeaderAndLivePassingsDoNot()
    {
        await using var database = await TestDatabase.CreateAsync();
        var replay = await SeedReplayAsync(database, "replay-agent");
        var time = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        database.Bus.Published.Clear();
        database.Bus.PublishedHeaders.Clear();

        await database.AgentService.RegisterPassingAsync(Observation("replay-agent", "live-1", "106187718", "loop-1", time));
        await database.AgentService.RegisterPassingAsync(
            Observation("replay-agent", "replay-1", "106187718", "loop-1", time.AddMinutes(1)) with { ReplayRequestId = replay.Id });

        Assert.Equal(2, database.Bus.Published.OfType<PassingRecordedV1>().Count());
        Assert.Null(database.Bus.PublishedHeaders[0]);
        var headers = Assert.IsAssignableFrom<IDictionary<string, object>>(database.Bus.PublishedHeaders[1]);
        Assert.Equal(replay.Id.ToString(), headers[PassingRecordedV1.ReplayHeader]);
    }

    [Fact]
    public async Task ReplayedPassings_CountEachOutcomeOnTheirReplayRequest()
    {
        await using var database = await TestDatabase.CreateAsync();
        var replay = await SeedReplayAsync(database, "replay-agent");
        var time = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        var live = Observation("replay-agent", "r-1", "106187718", "loop-1", time);
        await database.AgentService.RegisterPassingAsync(live);
        database.Bus.Published.Clear();

        // Replays of: a passing Timing has, one it lacks, a contradicting one, and an unreadable transponder.
        await database.AgentService.RegisterPassingAsync(live with { ReplayRequestId = replay.Id });
        await database.AgentService.RegisterPassingAsync(Observation("replay-agent", "r-2", "106187718", "loop-1", time.AddMinutes(1)) with { ReplayRequestId = replay.Id });
        await database.AgentService.RegisterPassingAsync(Observation("replay-agent", "r-1", "106187718", "loop-1", time, lowBattery: true) with { ReplayRequestId = replay.Id });
        await database.AgentService.RegisterPassingAsync(Observation("replay-agent", "r-3", "not-a-chip", "loop-1", time) with { ReplayRequestId = replay.Id });
        // A replay header naming another agent's request, or an unknown one, counts nothing.
        await database.AgentService.RegisterPassingAsync(Observation("other-agent", "o-1", "106187719", "loop-1", time) with { ReplayRequestId = replay.Id });
        await database.AgentService.RegisterPassingAsync(Observation("replay-agent", "r-4", "106187718", "loop-1", time.AddMinutes(2)) with { ReplayRequestId = Guid.NewGuid() });

        var stored = await database.Storage.Set<PassingReplayRequest>().AsNoTracking().SingleAsync();
        Assert.Equal((1, 1, 1, 1), (stored.Recorded, stored.Duplicate, stored.Conflict, stored.Rejected));
        // Only the passing Timing lacked (plus the unrelated ones) is recorded downstream.
        Assert.Equal(3, database.Bus.Published.OfType<PassingRecordedV1>().Count());
    }

    [Fact]
    public async Task ReplayStatus_IgnoresOlderAndUnknownReportsAndNeverReopensAFinishedReplay()
    {
        await using var database = await TestDatabase.CreateAsync();
        var replay = await SeedReplayAsync(database, "status-agent");
        var service = new PassingReplayRequestService(database.Storage);
        var t = DateTime.UtcNow;
        VeloTime.Agent.Interface.Messages.Events.PassingReplayStatusV1 Status(string state, DateTime at, int published, string? reason = null) =>
            new(replay.Id, at, state, published, published, 0, published / 100, reason);

        Assert.True(await service.ApplyStatusAsync("status-agent", Status("Running", t, 200), default));
        Assert.False(await service.ApplyStatusAsync("status-agent", Status("Accepted", t.AddSeconds(-1), 0), default));
        Assert.False(await service.ApplyStatusAsync("other-agent", Status("Completed", t.AddSeconds(5), 400), default));
        Assert.False(await service.ApplyStatusAsync("status-agent", Status("Completed", t, 400) with { RequestId = Guid.NewGuid() }, default));
        Assert.True(await service.ApplyStatusAsync("status-agent", Status("Completed", t.AddSeconds(2), 412), default));
        Assert.False(await service.ApplyStatusAsync("status-agent", Status("Running", t.AddSeconds(3), 300), default));

        database.Storage.ChangeTracker.Clear();
        var stored = await database.Storage.Set<PassingReplayRequest>().AsNoTracking().SingleAsync();
        Assert.Equal((PassingReplayRequestState.Completed, 412, 412, 4), (stored.State, stored.Read, stored.Published, stored.AgentRejected));
    }

    [Fact]
    public async Task ReplayStatus_KeepsTheAgentsRejectReasons()
    {
        await using var database = await TestDatabase.CreateAsync();
        var replay = await SeedReplayAsync(database, "reasons-agent");
        var service = new PassingReplayRequestService(database.Storage);
        var t = DateTime.UtcNow;
        VeloTime.Agent.Interface.Messages.Events.PassingReplayStatusV1 Status(DateTime at, string state,
            IReadOnlyList<VeloTime.Agent.Interface.Messages.Events.PassingReplayRejectReasonV1>? reasons) =>
            new(replay.Id, at, state, 10, 10, 0, 7, null, reasons);

        Assert.True(await service.ApplyStatusAsync("reasons-agent", Status(t, "Running",
            [new("no passing number", 2), new("Unsupported v1 timing system 3", 5), new(new string('x', 300), 1), new(" ", 4)]), default));
        // An agent that predates reasons sends none; what was reported stays.
        Assert.True(await service.ApplyStatusAsync("reasons-agent", Status(t.AddSeconds(1), "Completed", null), default));

        database.Storage.ChangeTracker.Clear();
        var stored = await database.Storage.Set<PassingReplayRequest>().AsNoTracking().SingleAsync();
        Assert.Equal([("Unsupported v1 timing system 3", 5), ("no passing number", 2), (new string('x', 200), 1)],
            stored.AgentRejectReasons.Select(r => (r.Reason, r.Count)));
        var dto = stored.ToDto();
        Assert.Equal("Unsupported v1 timing system 3", dto.AgentRejectReasons[0].Reason);
    }

    [Fact]
    public async Task ReplayExpiry_MarksOnlyUnansweredExpiredRequests()
    {
        await using var database = await TestDatabase.CreateAsync();
        var installation = await database.InstallationService.CreateInstallationForAgent("expiry-agent");
        PassingReplayRequest Request(PassingReplayRequestState state, DateTime expires) => new()
        {
            Id = Guid.NewGuid(), InstallationId = installation.Id, AgentId = "expiry-agent", Mode = "AgentStore",
            FromUtc = DateTime.UtcNow.AddHours(-1), ToUtc = DateTime.UtcNow, CreatedAt = DateTime.UtcNow, ExpiresAt = expires,
            UpdatedAt = DateTime.UtcNow, State = state
        };
        var unanswered = Request(PassingReplayRequestState.Pending, DateTime.UtcNow.AddMinutes(-1));
        var waiting = Request(PassingReplayRequestState.Pending, DateTime.UtcNow.AddMinutes(5));
        var running = Request(PassingReplayRequestState.Running, DateTime.UtcNow.AddMinutes(-1));
        database.Storage.AddRange(unanswered, waiting, running);
        await database.Storage.SaveChangesAsync();
        database.Storage.ChangeTracker.Clear();

        Assert.Equal(1, await new PassingReplayRequestService(database.Storage).ExpireUnansweredAsync(default));

        var states = await database.Storage.Set<PassingReplayRequest>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.State);
        Assert.Equal(PassingReplayRequestState.Expired, states[unanswered.Id]);
        Assert.Equal(PassingReplayRequestState.Pending, states[waiting.Id]);
        Assert.Equal(PassingReplayRequestState.Running, states[running.Id]);
    }

    private static PassingObservation Observation(string agentId, string sourcePassingId, string transponderId, string loopId,
        DateTime time, bool lowBattery = false, bool lowStrength = false, bool lowHits = false) =>
        new(agentId, Id(sourcePassingId), transponderId, "ProChip", loopId, time, lowBattery, lowStrength, lowHits);

    /// <summary>A stable UUID per readable test label.</summary>
    private static Guid Id(string label) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(label)));

    public class RecordingBus : DispatchProxy
    {
        public List<object?> Published { get; } = [];
        public List<IDictionary<string, object>?> PublishedHeaders { get; } = [];
        public List<bool> PublishedInTransaction { get; } = [];
        public Exception? Failure { get; set; }
        public TimingDbContext? Storage { get; set; }
        public IMessageBus AsBus() => (IMessageBus)(object)this;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != "Publish") throw new NotSupportedException(targetMethod?.Name);
            if (Failure is not null) return Task.FromException(Failure);
            Published.Add(args?.FirstOrDefault());
            PublishedHeaders.Add(args?.OfType<IDictionary<string, object>>().FirstOrDefault());
            PublishedInTransaction.Add(Storage?.Database.CurrentTransaction is not null);
            return Task.CompletedTask;
        }
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private readonly ServiceProvider services;

        private TestDatabase(SqliteConnection connection, TimingDbContext storage, ServiceProvider services)
        {
            this.connection = connection;
            this.services = services;
            Storage = storage;
            var cache = services.GetRequiredService<HybridCache>();
            InstallationService = new InstallationService(storage, cache);
            TransponderService = new TransponderService(storage, cache);
            var bus = DispatchProxy.Create<IMessageBus, RecordingBus>();
            Bus = (RecordingBus)(object)bus;
            Bus.Storage = storage;
            GatedAgentService = new AgentService(InstallationService, storage, bus, new Metrics(services.GetRequiredService<IMeterFactory>()));
            AgentService = new TimingTestAgents.RegisteringAgentService(GatedAgentService, storage);
            Registrations = new AgentRegistrationService(storage, cache);
        }

        public TimingDbContext Storage { get; }
        public InstallationService InstallationService { get; }
        public TransponderService TransponderService { get; }
        /// <summary>Registers each observation's agent first, as an administrator would.</summary>
        public IAgentService AgentService { get; }
        /// <summary>The service as the processor runs it: unregistered agents are refused.</summary>
        public AgentService GatedAgentService { get; }
        public AgentRegistrationService Registrations { get; }
        public RecordingBus Bus { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<TimingDbContext>().UseSqlite(connection).Options;
            var storage = new TimingDbContext(options);
            await storage.Database.EnsureCreatedAsync();
            var serviceCollection = new ServiceCollection();
            serviceCollection.AddMetrics();
            serviceCollection.AddFusionCache()
                .WithSerializer(new FusionCacheSystemTextJsonSerializer(new JsonSerializerOptions
                {
                    ReferenceHandler = ReferenceHandler.Preserve
                }))
                .AsHybridCache();
            var services = serviceCollection.BuildServiceProvider();
            return new TestDatabase(connection, storage, services);
        }

        public async ValueTask DisposeAsync()
        {
            await Storage.DisposeAsync();
            await services.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
