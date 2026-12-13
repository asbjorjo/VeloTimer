using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Test;

/// <summary>The pure rules behind derny-paced marks (docs/derny-paced-plan.md).</summary>
public sealed class DernyPacingTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Derny = Guid.NewGuid();
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly Guid Elsewhere = Guid.NewGuid();

    private static SessionPassings Session(Guid facility, params int[] seconds) => new(Derny, facility,
        seconds.Select(s => new ResolvedPassing(Guid.NewGuid(), Derny, Guid.NewGuid(), T0.AddSeconds(s), facility, Guid.NewGuid())).ToList());

    private static DernyPresence Presence(int from, int to, Guid? facility = null) => new()
    {
        TransponderId = Derny, FacilityId = facility ?? Facility, TimeStart = T0.AddSeconds(from), TimeEnd = T0.AddSeconds(to)
    };

    [Fact]
    public void AGapLongerThanTheDernyGapEndsAPeriodAndOnlyDernyFacilitiesCount()
    {
        var presences = DernyPacing.Presences(
            [Session(Facility, 0, 20, 140, 400, 410), Session(Elsewhere, 0, 20)], new HashSet<Guid> { Facility }, TimeSpan.FromMinutes(2));
        // 20 -> 140 is exactly two minutes: still on track. 140 -> 400 is longer: a new period.
        Assert.Equal([(0, 140), (400, 410)], presences.Select(p => ((int)(p.TimeStart - T0).TotalSeconds, (int)(p.TimeEnd - T0).TotalSeconds)));
        Assert.All(presences, p => Assert.Equal((Derny, Facility), (p.TransponderId, p.FacilityId)));
    }

    [Fact]
    public void ADernyRidingOnChangesOnlyTheStretchSinceItsPreviousPassing()
    {
        var stored = Presence(0, 100);
        var plan = DernyPacing.Diff([stored], [Presence(0, 120)]);
        Assert.Empty(plan.Inserts);
        Assert.Empty(plan.Deletes);
        Assert.Equal(T0.AddSeconds(120), stored.TimeEnd);
        Assert.Equal([new DernyPacing.Span(Facility, T0.AddSeconds(100), T0.AddSeconds(120))], plan.Changed);
        Assert.Empty(DernyPacing.Diff([Presence(0, 120)], [Presence(0, 120)]).Changed);
    }

    [Fact]
    public void NewAndRemovedPeriodsChangeTheirWholeSpan()
    {
        var plan = DernyPacing.Diff([Presence(0, 40)], [Presence(400, 440)]);
        Assert.Single(plan.Inserts);
        Assert.Single(plan.Deletes);
        Assert.Equal([new DernyPacing.Span(Facility, T0.AddSeconds(400), T0.AddSeconds(440)),
            new DernyPacing.Span(Facility, T0, T0.AddSeconds(40))], plan.Changed);
    }

    [Theory]
    [InlineData(40, 60, true)]    // ends when the derny arrives
    [InlineData(100, 120, true)]  // starts when it leaves
    [InlineData(70, 90, true)]    // inside
    [InlineData(0, 59, false)]
    [InlineData(101, 120, false)]
    public void AnEntryIsPacedWhenItOverlapsAPeriodAtItsFacility(int start, int end, bool paced)
    {
        var presences = new[] { Presence(60, 100) };
        Assert.Equal(paced, DernyPacing.IsPaced(Facility, T0.AddSeconds(start), T0.AddSeconds(end), presences));
        Assert.False(DernyPacing.IsPaced(Elsewhere, T0.AddSeconds(start), T0.AddSeconds(end), presences));
    }
}
