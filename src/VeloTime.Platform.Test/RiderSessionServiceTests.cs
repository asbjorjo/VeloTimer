using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

public sealed class RiderSessionServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task List_ForwardsFiltersAndMapsDurations()
    {
        var facility = Guid.NewGuid();
        var item = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, args) =>
        {
            Assert.Equal(nameof(IStatisticsClient.ListOwnRidingSessionsAsync), method.Name);
            Assert.Equal((facility, 20, 20), ((Guid?)args[0], (int?)args[3], (int?)args[4]));
            return new RiderSessionsPageDTO
            {
                NextOffset = 40,
                Sessions =
                [
                    new()
                    {
                        Id = Guid.NewGuid(), FacilityId = facility, TimeStart = Start, TimeEnd = Start.AddMinutes(40),
                        TimeOnTrack = "00:40:00", MovingTime = "00:31:12.5000000", DistanceMetres = 12000, AverageSpeed = 6.4,
                        MaxSpeed = 15.2, ValidEntryCount = 12, Items = [new() { StatisticsItemId = item, Name = "Runde", IsLap = true }]
                    }
                ]
            };
        });

        var page = await new RiderSessionService(statistics).ListAsync(null, facility, null, null, 20, 20);

        var session = Assert.Single(page.Sessions);
        Assert.Equal(TimeSpan.FromMinutes(40), session.TimeOnTrack);
        Assert.Equal(new TimeSpan(0, 0, 31, 12, 500), session.MovingTime);
        var lap = Assert.Single(session.Items);
        Assert.Equal("Runde", lap.Name);
        Assert.True(lap.IsLap);
        Assert.Equal(40, page.NextOffset);
    }

    [Fact]
    public async Task Get_ReturnsNullForAnotherRidersSessionAndMapsBests()
    {
        var mine = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, args) => (Guid)args[0]! == mine
            ? new RiderSessionDetailDTO
            {
                Session = new() { Id = mine, TimeStart = Start, TimeEnd = Start, TimeOnTrack = "00:00:00", MovingTime = "00:00:00" },
                Bests = [new() { StatisticsItemId = Guid.NewGuid(), Name = "Lap", BestDuration = "00:00:18.2000000", BestSpeed = 13.7, ValidCount = 2, TotalCount = 3, IsLap = true },
                         new() { StatisticsItemId = Guid.NewGuid(), Name = "Flying 200 m", BestDuration = null, ValidCount = 0, TotalCount = 1 }]
            }
            : throw new ApiException("Not found", 404, "", new Dictionary<string, IEnumerable<string>>(), null));
        var service = new RiderSessionService(statistics);

        Assert.Null(await service.GetAsync(null, Guid.NewGuid()));
        var detail = (await service.GetAsync(null, mine))!;
        Assert.Equal(TimeSpan.Zero, detail.Session.TimeOnTrack);
        Assert.Equal([TimeSpan.FromSeconds(18.2), null], detail.Bests.Select(b => b.BestDuration));
        Assert.Equal([true, false], detail.Bests.Select(b => b.IsLap));
    }

    [Fact]
    public void Intermediates_ShowEachTimeWithItsDistanceInTheRidersUnits()
    {
        var metric = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "UTC", "en-US");
        Contracts.StatisticsIntermediateTimeDTO[] times =
            [new(Guid.NewGuid(), 100, TimeSpan.FromSeconds(6.1)), new(Guid.NewGuid(), null, TimeSpan.FromSeconds(9.25))];
        Assert.Equal("100 m 0:06.100 · 0:09.250", RiderSessionFormat.Intermediates(metric, times));
        Assert.Equal("-", RiderSessionFormat.Intermediates(metric, []));
        Assert.Equal("-", RiderSessionFormat.Intermediates(metric, null));
    }

    [Fact]
    public void Selection_FallsBackToEveryItemAndKeepsOtherSessionsChoices()
    {
        Guid lap = Guid.NewGuid(), flying = Guid.NewGuid(), pursuit = Guid.NewGuid();
        Assert.Equal([lap, flying], RiderSessionFormat.Shown([], [lap, flying]));
        Assert.Equal([lap, flying], RiderSessionFormat.Shown([pursuit], [lap, flying]));
        Assert.Equal([flying], RiderSessionFormat.Shown([pursuit, flying], [lap, flying]));

        // Turning lap on in a session with lap and flying keeps the pursuit choice made elsewhere.
        Assert.Equal([lap, flying, pursuit], RiderSessionFormat.Save([flying, pursuit], [lap, flying], [flying, lap]));
        Assert.Equal([pursuit], RiderSessionFormat.Save([flying, pursuit], [lap, flying], []));
    }

    [Theory]
    [InlineData(18.234, "0:18.234")]
    [InlineData(3725.5, "1:02:05.500")]
    public void Result_UsesMinutesBelowAnHour(double seconds, string expected) =>
        Assert.Equal(expected, RiderSessionFormat.Result(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Span_ShowsHoursMinutesSeconds() =>
        Assert.Equal("1:05:09", RiderSessionFormat.Span(new TimeSpan(1, 5, 9)));
}
