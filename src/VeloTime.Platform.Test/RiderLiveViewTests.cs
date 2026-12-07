using System.Globalization;
using System.Text.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

/// <summary>The Live page's state from stream events and its spoken callouts (docs/live-rider-feed-plan.md phase 2).</summary>
public sealed class RiderLiveViewTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid Loop = Guid.NewGuid();
    private static readonly Guid Rider = Guid.NewGuid();
    private static readonly Guid LapItem = Guid.NewGuid();
    private static readonly Guid FlyingItem = Guid.NewGuid();

    [Fact]
    public void Events_BuildTheSessionAndANewSessionStartsOver()
    {
        var view = new RiderLiveView();
        var session = Guid.NewGuid();
        Assert.False(view.Known);

        view.Apply(SessionEvent(session));
        var first = Sample(session, 0, 22.4);
        var second = Sample(session, 22.4, 21.9);
        Assert.Equal([first.Id], view.Apply(Event(RiderLiveEvents.Sample, first)));
        Assert.Equal([second.Id], view.Apply(Event(RiderLiveEvents.Sample, second)));
        Assert.Empty(view.Apply(Event(RiderLiveEvents.Sample, second with { Duration = TimeSpan.FromSeconds(21.8) }))); // a change, not new
        view.Apply(Event(RiderLiveEvents.Entry, Entry(session, FlyingItem, "Flying 200 m", 200, 30, 13.1)));
        view.Apply(Event(RiderLiveEvents.Entry, Entry(session, LapItem, "Lap", 250, 44.3, 21.9)));

        Assert.True(view.Known);
        Assert.Equal(session, view.Session!.Id);
        Assert.Equal([second.Id, first.Id], view.Times(RiderLiveSource.Samples).Select(t => t.Id)); // newest first
        Assert.Equal(TimeSpan.FromSeconds(21.8), view.Best(RiderLiveSource.Samples)!.Duration);
        Assert.Equal(["Flying 200 m", "Lap"], view.Items.Select(i => i.Name)); // shortest first
        Assert.Equal(TimeSpan.FromSeconds(21.9), Assert.Single(view.Times(new RiderLiveSource(LapItem))).Duration);
        Assert.Equal(second.TimeEnd, view.LastPassing);

        view.Apply(Event(RiderLiveEvents.Revised, new RiderLiveRevisedDTO(Rider, [first.Id], [])));
        Assert.Equal([second.Id], view.Times(RiderLiveSource.Samples).Select(t => t.Id));

        view.Apply(SessionEvent(Guid.NewGuid()));
        Assert.Empty(view.Times(RiderLiveSource.Samples));
        Assert.Empty(view.Items);

        view.Apply(Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(Rider, null)));
        Assert.True(view.Known);
        Assert.Null(view.Session);
        view.Reset();
        Assert.False(view.Known);
    }

    [Fact]
    public void LiveTimingOff_IsKeptUntilASessionOrReset()
    {
        var view = new RiderLiveView();
        var facility = Guid.NewGuid();
        view.Apply(Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(Rider, null, facility)));
        Assert.True(view.Known);
        Assert.Null(view.Session);
        Assert.Equal(facility, view.LiveTimingOffFacilityId);

        var session = Guid.NewGuid();
        view.Apply(SessionEvent(session));
        Assert.Equal(session, view.Session!.Id);
        Assert.Null(view.LiveTimingOffFacilityId);

        view.Apply(Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(Rider, null, facility)));
        view.Reset();
        Assert.Null(view.LiveTimingOffFacilityId);
    }

    [Fact]
    public void Best_IgnoresInvalidResults()
    {
        var view = new RiderLiveView();
        var session = Guid.NewGuid();
        view.Apply(SessionEvent(session));
        view.Apply(Event(RiderLiveEvents.Entry, Entry(session, LapItem, "Lap", 250, 20, 18.0, valid: false)));
        view.Apply(Event(RiderLiveEvents.Entry, Entry(session, LapItem, "Lap", 250, 42, 22.0)));
        Assert.Equal(TimeSpan.FromSeconds(22), view.Best(new RiderLiveSource(LapItem))!.Duration);
    }

    [Fact]
    public void Squad_RoutesEachEventToItsRider()
    {
        var squad = new RiderLiveSquadView();
        var other = Guid.NewGuid();
        var session = Guid.NewGuid();
        Assert.False(squad.Known);

        Assert.Equal(Rider, squad.Apply(SessionEvent(session))?.RiderId);
        Assert.Equal(other, squad.Apply(Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(other, null)))?.RiderId);
        var sample = Sample(session, 0, 22.4);
        var applied = squad.Apply(Event(RiderLiveEvents.Sample, sample));
        Assert.Equal(Rider, applied!.Value.RiderId);
        Assert.Equal([sample.Id], applied.Value.Added);
        Assert.Null(squad.Apply(new RiderLiveMessage(RiderLiveEvents.Heartbeat, "{}")));

        Assert.True(squad.Known);
        Assert.Equal(session, squad.Rider(Rider).Session!.Id);
        Assert.Single(squad.Rider(Rider).Times(RiderLiveSource.Samples));
        Assert.True(squad.Rider(other).Known);
        Assert.Null(squad.Rider(other).Session);
        Assert.Empty(squad.Rider(other).Times(RiderLiveSource.Samples));

        squad.Reset();
        Assert.False(squad.Known);
    }

    [Theory]
    [InlineData(22.2, RiderLiveCalloutFormat.Short, "en", "2 2")]
    [InlineData(16.1, RiderLiveCalloutFormat.Short, "en", "6 1")]
    [InlineData(26.14, RiderLiveCalloutFormat.Short, "en", "6 1")]
    [InlineData(19.96, RiderLiveCalloutFormat.Short, "en", "0 0")] // rounds to 20.0
    [InlineData(22.25, RiderLiveCalloutFormat.Full, "en", "22.3")]
    [InlineData(22.2, RiderLiveCalloutFormat.Full, "nb-NO", "22,2")]
    [InlineData(65.31, RiderLiveCalloutFormat.Full, "en", "1 05.3")]
    public void Callout_SpeaksPacingDigitsOrTheFullTime(double seconds, RiderLiveCalloutFormat format, string culture, string expected) =>
        Assert.Equal(expected, RiderLiveCallout.Text(TimeSpan.FromSeconds(seconds), format, CultureInfo.GetCultureInfo(culture)));

    [Theory]
    [InlineData("TrackCycling", RiderLiveCalloutFormat.Short)]
    [InlineData("LongTrackSkating", RiderLiveCalloutFormat.Full)]
    [InlineData("ShortTrackSkating", RiderLiveCalloutFormat.Full)]
    [InlineData("Running", RiderLiveCalloutFormat.Short)]
    [InlineData(null, RiderLiveCalloutFormat.Short)]
    public void Callout_DefaultsToTheFullTimeWhereLapTimeComesFirst(string? sport, RiderLiveCalloutFormat expected) =>
        Assert.Equal(expected, RiderLiveCallout.DefaultFormat(sport));

    [Fact]
    public void SessionEvent_CarriesTheSessionSport()
    {
        var view = new RiderLiveView();
        var session = Guid.NewGuid();
        view.Apply(Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(Rider,
            new RiderSessionSummaryDTO(session, Guid.NewGuid(), T0, T0.AddMinutes(5), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5),
                1000, 11, 12, 1, [], "LongTrackSkating"))));
        Assert.Equal("LongTrackSkating", view.Session!.Sport);
    }

    private static RiderLiveMessage SessionEvent(Guid session) => Event(RiderLiveEvents.Session, new RiderLiveSessionStateDTO(Rider,
        new RiderSessionSummaryDTO(session, Guid.NewGuid(), T0, T0.AddMinutes(5), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5),
            1000, 11, 12, 1, [])));

    private static RiderLiveSampleDTO Sample(Guid session, double startSeconds, double seconds) => new(Guid.NewGuid(), Rider, session, Loop, Loop,
        T0.AddSeconds(startSeconds), T0.AddSeconds(startSeconds + seconds), TimeSpan.FromSeconds(seconds), 250, 250 / seconds, 250);

    private static RiderLiveEntryDTO Entry(Guid session, Guid item, string name, double metres, double endSeconds, double seconds,
        bool valid = true) => new(Guid.NewGuid(), Rider, session, item, name, metres, T0.AddSeconds(endSeconds - seconds), T0.AddSeconds(endSeconds),
        TimeSpan.FromSeconds(seconds), metres / seconds, metres, valid, valid ? null : StatisticsEntryInvalidReason.ManuallyInvalidated);

    private static RiderLiveMessage Event<T>(string type, T value) => new(type, JsonSerializer.Serialize(value, Json));
}
