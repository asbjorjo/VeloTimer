using VeloTime.Module.Statistics.Interface.Messages;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Which session changes become RidingSessionChangedV1 events (docs/session-export-plan.md, phase 3).</summary>
public sealed class RidingSessionChangesTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Owner = Guid.NewGuid();

    private static RidingSession Session(DateTime end, Guid? owner = null, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), TransponderId = Guid.Empty, StartPassingId = Guid.Empty, FacilityId = Guid.NewGuid(),
        TimeStart = end.AddMinutes(-30), TimeEnd = end, SessionGap = TimeSpan.FromHours(1), StatsProfileUserId = owner ?? Owner,
    };

    private static RidingSession Grown(RidingSession session, TimeSpan by, Guid? owner = null) => new()
    {
        Id = session.Id, TransponderId = session.TransponderId, StartPassingId = session.StartPassingId, FacilityId = session.FacilityId,
        TimeStart = session.TimeStart, TimeEnd = session.TimeEnd + by, SessionGap = session.SessionGap,
        StatsProfileUserId = owner ?? session.StatsProfileUserId, PassingCount = session.PassingCount + 1,
    };

    [Fact]
    public void ANewOwnedSessionIsAnnouncedWithWhenItCloses()
    {
        var session = Session(Now.AddMinutes(-5));
        var plan = RecomputeDiff.Sessions([], [session]);
        var created = Assert.Single(RidingSessionChanges.Select(plan, Now));
        Assert.Equal((RidingSessionChange.Created, session.Id, Owner), (created.Change, created.SessionId, created.RiderId));
        Assert.Equal(new DateTimeOffset(Now.AddMinutes(55)), created.ClosesAtUtc);
    }

    [Fact]
    public void SessionsWithoutAnOwnerAreNeverAnnounced()
    {
        var session = Session(Now.AddHours(-3));
        session.StatsProfileUserId = null;
        Assert.Empty(RidingSessionChanges.Select(RecomputeDiff.Sessions([], [session]), Now));
    }

    [Fact]
    public void AnOpenSessionGrowsQuietlyAndAClosedOneIsAnnouncedWhenItChanges()
    {
        var open = Session(Now.AddMinutes(-5));
        var closed = Session(Now.AddHours(-2));
        var plan = RecomputeDiff.Sessions([open, closed], [Grown(open, TimeSpan.FromMinutes(1)), Grown(closed, TimeSpan.FromSeconds(10))]);
        Assert.Equal(2, plan.Updated);
        var updated = Assert.Single(RidingSessionChanges.Select(plan, Now));
        Assert.Equal((RidingSessionChange.Updated, closed.Id), (updated.Change, updated.SessionId));
    }

    [Fact]
    public void ANewOwnerIsAnnouncedEvenWhileTheSessionIsOpen()
    {
        var open = Session(Now.AddMinutes(-5), Guid.NewGuid());
        var plan = RecomputeDiff.Sessions([open], [Grown(open, TimeSpan.Zero, Owner)]);
        var changed = Assert.Single(RidingSessionChanges.Select(plan, Now));
        Assert.Equal((RidingSessionChange.OwnerChanged, Owner), (changed.Change, changed.RiderId));
    }

    [Fact]
    public void AnUnchangedSessionIsNotAnnounced()
    {
        var closed = Session(Now.AddHours(-2));
        var plan = RecomputeDiff.Sessions([closed], [Grown(closed, TimeSpan.Zero) is var same ? Unchanged(closed, same) : same]);
        Assert.Equal(0, plan.Changed);
        Assert.Empty(RidingSessionChanges.Select(plan, Now));
    }

    private static RidingSession Unchanged(RidingSession stored, RidingSession derived)
    {
        derived.PassingCount = stored.PassingCount;
        return derived;
    }

    private static Sample Sample(Guid sessionId, Guid id, double distance) => new()
    {
        Id = id, SessionId = sessionId, TimeStart = Now.AddHours(-3), TimeEnd = Now.AddHours(-3).AddSeconds(20),
        Duration = TimeSpan.FromSeconds(20), Distance = distance, Speed = distance / 20,
    };

    [Fact]
    public void AClosedSessionWhoseSamplesAloneChangedIsAnnounced()
    {
        var closed = Session(Now.AddHours(-2));
        var open = Session(Now.AddMinutes(-5));
        var sessionPlan = RecomputeDiff.Sessions([closed, open], [closed, open]);
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var samples = RecomputeDiff.Samples([Sample(closed.Id, a, 250), Sample(closed.Id, b, 250), Sample(open.Id, c, 250)],
            [Sample(closed.Id, a, 200), Sample(closed.Id, b, 300), Sample(open.Id, c, 200)]);

        var updated = Assert.Single(RidingSessionChanges.Select(sessionPlan, Now, [closed, open], samples));
        Assert.Equal((RidingSessionChange.Updated, closed.Id), (updated.Change, updated.SessionId));
        Assert.Empty(RidingSessionChanges.Select(sessionPlan, Now, [closed, open],
            RecomputeDiff.Samples([Sample(closed.Id, a, 250)], [Sample(closed.Id, a, 250)])));
    }

    [Fact]
    public void AnOwnedSessionThatIsGoneIsAnnouncedAsRemoved()
    {
        var merged = Session(Now.AddHours(-2));
        var unowned = Session(Now.AddHours(-2));
        unowned.StatsProfileUserId = null;
        var removed = Assert.Single(RidingSessionChanges.Select(RecomputeDiff.Sessions([merged, unowned], []), Now));
        Assert.Equal((RidingSessionChange.Removed, merged.Id, Owner), (removed.Change, removed.SessionId, removed.RiderId));
    }
}
