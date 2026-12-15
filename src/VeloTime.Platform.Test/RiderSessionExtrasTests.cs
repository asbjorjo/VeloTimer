using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class RiderSessionExtrasTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid Lap = Guid.NewGuid();

    [Fact]
    public void Consistency_UsesValidAttemptsOfTheItem()
    {
        var entries = new[] { Entry(Lap, 18, true), Entry(Lap, 20, true), Entry(Lap, 22, true), Entry(Lap, 10, false), Entry(Guid.NewGuid(), 5, true) };
        var spread = RiderSessionExtras.Consistency(entries, Lap)!;
        Assert.Equal(3, spread.Count);
        Assert.Equal(TimeSpan.FromSeconds(20), spread.Median);
        Assert.Equal(2, spread.StandardDeviationSeconds, 9);
        Assert.Equal(TimeSpan.FromSeconds(19), RiderSessionExtras.Consistency(entries.Take(2), Lap)!.Median);
        Assert.Null(RiderSessionExtras.Consistency(entries.Take(1), Lap));
    }

    [Fact]
    public void FastestFlying_FindsTheFastestRunWithoutCrossingPauses()
    {
        // 250 m laps: two slow, a pause, then three fast ones; and a gap that breaks the run.
        var samples = new List<RiderSessionSampleDTO>();
        var at = Start;
        void Add(double seconds, double metres = 250)
        {
            samples.Add(new(at, at.AddSeconds(seconds), TimeSpan.FromSeconds(seconds), metres, metres / seconds));
            at = at.AddSeconds(seconds);
        }
        Add(25); Add(25); Add(300, 10); Add(20); Add(16); Add(18);

        var half = RiderSessionExtras.FastestFlying(samples, 500)!;
        Assert.Equal(500 / 34.0, half.SpeedMetresPerSecond, 9); // 16 s + 18 s
        Assert.Equal(TimeSpan.FromSeconds(34), half.Time);
        var kilometre = RiderSessionExtras.FastestFlying(samples, 1000);
        Assert.Null(kilometre); // no 1 km run without the pause
        Add(18);
        Assert.Equal(TimeSpan.FromSeconds(72), RiderSessionExtras.FastestFlying(samples, 1000)!.Time); // 4 laps, 72 s
        Assert.Null(RiderSessionExtras.FastestFlying([], 500));
    }

    [Fact]
    public void FastestFlying_ProratesRunsThatOvershootTheDistance()
    {
        var samples = new[]
        {
            new RiderSessionSampleDTO(Start, Start.AddSeconds(30), TimeSpan.FromSeconds(30), 333.33, 333.33 / 30),
            new RiderSessionSampleDTO(Start.AddSeconds(30), Start.AddSeconds(60), TimeSpan.FromSeconds(30), 333.33, 333.33 / 30)
        };
        var effort = RiderSessionExtras.FastestFlying(samples, 500)!;
        Assert.Equal(45, effort.Time.TotalSeconds, 2);
    }

    [Fact]
    public void Gap_IsTheDifferenceToThePreviousBest()
    {
        var best = new RiderSessionItemBestDTO(Lap, "Lap", 250, Guid.NewGuid(), TimeSpan.FromSeconds(17.5), 14, Start, 1, 1,
            false, Guid.NewGuid(), Start.AddDays(-1), TimeSpan.FromSeconds(18));
        Assert.Equal(-0.5, RiderSessionExtras.GapToPreviousSeconds(best)!.Value, 9);
        Assert.Null(RiderSessionExtras.GapToPreviousSeconds(best with { PreviousBestDuration = null }));
        Assert.Null(RiderSessionExtras.GapToPreviousSeconds(best with { BestDuration = null }));
    }

    [Fact]
    public void TrendItems_PutSavedItemsFirstAndKeepTheRestInOrder()
    {
        var a = new RiderSessionItemDTO(Guid.NewGuid(), "A");
        var b = new RiderSessionItemDTO(Guid.NewGuid(), "B");
        var c = new RiderSessionItemDTO(Guid.NewGuid(), "C");
        var sessions = new[] { Summary([a, b]), Summary([b, c]) };
        Assert.Equal(["C", "A", "B"], RiderSessionExtras.TrendItems(sessions, [c.StatisticsItemId, Guid.NewGuid()]).Select(i => i.Name));
        Assert.Equal(["A", "B", "C"], RiderSessionExtras.TrendItems(sessions, []).Select(i => i.Name));

        // Within each group the lap comes first, then increasing distance.
        var lap = new RiderSessionItemDTO(Guid.NewGuid(), "Lap");
        var kilo = new RiderSessionItemDTO(Guid.NewGuid(), "1000m");
        var flying = new RiderSessionItemDTO(Guid.NewGuid(), "200m");
        Assert.Equal(["Lap", "200m", "1000m"], RiderSessionExtras.TrendItems([Summary([kilo, flying, lap])], []).Select(i => i.Name));
    }

    [Fact]
    public void TrendItems_PutTheLapItemFirstWhateverItsName()
    {
        var lap = new RiderSessionItemDTO(Guid.NewGuid(), "Runde", IsLap: true);
        var kilo = new RiderSessionItemDTO(Guid.NewGuid(), "1000m");
        var flying = new RiderSessionItemDTO(Guid.NewGuid(), "200m");
        Assert.Equal(["Runde", "200m", "1000m"], RiderSessionExtras.TrendItems([Summary([kilo, flying, lap])], []).Select(i => i.Name));
    }

    [Fact]
    public void Csv_WritesUtcSiRowsInTimeOrderAndEscapesNames()
    {
        var best = Guid.NewGuid();
        var detail = new RiderSessionDetailDTO(Summary([]),
            [new(Lap, "=Lap, \"fast\"", 250, best, TimeSpan.FromSeconds(17.5), 250 / 17.5, Start, 1, 2, true, null, null, null)]);
        var entries = new[]
        {
            new RiderSessionEntryDTO(Guid.NewGuid(), Lap, Start.AddSeconds(40), Start.AddSeconds(58), TimeSpan.FromSeconds(18), 250 / 18.0, null, false,
                StatisticsEntryInvalidReason.ManuallyInvalidated),
            new RiderSessionEntryDTO(best, Lap, Start.AddSeconds(2.5), Start.AddSeconds(20), TimeSpan.FromSeconds(17.5), 250 / 17.5, 250, true, null)
        };

        var lines = RiderSessionCsv.Write(detail, entries).Split("\r\n");

        Assert.Equal(RiderSessionCsv.Header, lines[0]);
        Assert.Equal("\"'=Lap, \"\"fast\"\"\",2026-11-28T17:00:02.500Z,2026-11-28T17:00:20.000Z,17.5,14.285714,250,true,,true", lines[1]);
        Assert.Equal("\"'=Lap, \"\"fast\"\"\",2026-11-28T17:00:40.000Z,2026-11-28T17:00:58.000Z,18,13.888889,,false,ManuallyInvalidated,false", lines[2]);
        Assert.Equal("", lines[3]);
    }

    private static RiderSessionEntryDTO Entry(Guid item, double seconds, bool valid) => new(
        Guid.NewGuid(), item, Start, Start.AddSeconds(seconds), TimeSpan.FromSeconds(seconds), 250 / seconds, 250, valid, null);

    private static RiderSessionSummaryDTO Summary(IReadOnlyList<RiderSessionItemDTO> items) => new(
        Guid.NewGuid(), Guid.NewGuid(), Start, Start.AddHours(1), TimeSpan.FromHours(1), TimeSpan.FromMinutes(50), 20000, 6.6, 15, 3, items);
}
