using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Mapping;
using VeloTime.Module.Displays.Model;
using VeloTime.Module.Displays.Storage;

/// <summary>
/// Dev info screens for Sola Arena matching the three v1 screens (docs/info-screens-plan.md, "What v1 does today"):
/// latest laps, records rotating through five periods, and the Sola 300 lap challenge.
/// </summary>
internal static class DisplaysData
{
    public const string LapsSlug = "sola-laps";
    public const string RecordsSlug = "sola-records";
    public const string LapChallengeSlug = "sola-lap-challenge";
    public const string Author = "bootstrap";

    private static readonly DisplayResultColumn[] TimeAndSpeed = [DisplayResultColumn.Time, DisplayResultColumn.Speed];

    /// <summary>The Statistics items the seeded panels reference.</summary>
    public sealed record Items(Guid Lap, Guid S200m, Guid S4000m);

    private const string Zone = "Europe/Oslo";

    /// <summary>
    /// The Christmas lap challenge window of the season around <paramref name="now"/>, as in v1's Sola 300: from
    /// 24 December 00:00 to 1 January 00:00 in Oslo (24–31 December inclusive). From July on it is this year's
    /// Christmas; before July, last year's, so a seed run in spring still shows the challenge that just ran.
    /// </summary>
    public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) ChristmasWindow(DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var year = local.Month >= 7 ? local.Year : local.Year - 1;
        return (Midnight(new DateTime(year, 12, 24), zone), Midnight(new DateTime(year + 1, 1, 1), zone));
    }

    private static DateTimeOffset Midnight(DateTime date, TimeZoneInfo zone) =>
        new DateTimeOffset(date, zone.GetUtcOffset(date)).ToUniversalTime();

    public static IReadOnlyList<DisplayDraftDTO> Drafts(Guid facilityId, Items items, DateTimeOffset now) =>
    [
        Draft(facilityId, LapsSlug, "Sola Arena – siste runder", refreshSeconds: 10,
        [
            // v1 LapTimes: the 35 latest results, rider, time and speed.
            new(DisplayPageLayout.Single, DisplayLimits.DefaultPageDurationSeconds,
                [new(0, DisplayPanelKind.LatestResults, new(items.Lap, Rows: 35, Columns: TimeAndSpeed, HighlightSeconds: 30), "Runde")],
                "Siste runder")
        ]),
        // v1 Records: top 5 per item for each period, plus "Rundejeger" (top 3 by laps), rotating every 12 s in
        // v1's order. A page has at most four panels, so 3000m is left out of v1's Runde, 200m, 3000m and 4000m.
        Draft(facilityId, RecordsSlug, "Sola Arena – rekorder", DisplayLimits.DefaultRefreshSeconds,
        [
            RecordsPage(items, DisplayPeriodKind.AllTime, "Rekorder"),
            RecordsPage(items, DisplayPeriodKind.Today, "Best i dag"),
            RecordsPage(items, DisplayPeriodKind.ThisMonth, "Best denne måneden"),
            RecordsPage(items, DisplayPeriodKind.Season, "Denne sesongen"),
            RecordsPage(items, DisplayPeriodKind.PreviousSeason, "Forrige sesong")
        ]),
        // v1 Sola300: 24 riders by lap count in two columns over the Christmas window (custom period).
        Draft(facilityId, LapChallengeSlug, "Sola Arena – rundeutfordring", refreshSeconds: 60,
        [
            new(DisplayPageLayout.Single, DisplayLimits.DefaultPageDurationSeconds,
                [new(0, DisplayPanelKind.LapTotals,
                    new(Period: Christmas(now), Rows: 24, Measure: DisplayLapMeasure.Laps, ColumnCount: 2))],
                "Sola 300 Challenge")
        ])
    ];

    private static DisplayPeriodDTO Christmas(DateTimeOffset now)
    {
        var (from, to) = ChristmasWindow(now);
        return new(DisplayPeriodKind.FixedWindow, FromUtc: from, ToUtc: to);
    }

    /// <summary>
    /// Adds each seeded display whose slug is absent, written as <c>DisplayService.CreateAsync</c> would: the
    /// normalised draft, version 1 and pages in list order. Existing displays are left as admins edited them.
    /// </summary>
    public static async Task SeedAsync(DisplaysDbContext db, Guid facilityId, Items items, DateTimeOffset now, CancellationToken ct)
    {
        var drafts = Drafts(facilityId, items, now);
        var slugs = drafts.Select(d => d.Slug).ToArray();
        var existing = (await db.Displays.Where(d => slugs.Contains(d.Slug)).Select(d => d.Slug).ToListAsync(ct)).ToHashSet();
        foreach (var draft in drafts.Where(d => !existing.Contains(d.Slug)))
        {
            var normalised = DisplayRules.Normalize(draft, out var errors)
                ?? throw new InvalidOperationException(
                    $"Seeded display '{draft.Slug}' is invalid: {string.Join(", ", errors.Select(e => $"{e.Key}={string.Join('|', e.Value)}"))}");
            var display = new Display { Id = Guid.CreateVersion7(), Slug = "", Name = "" };
            display.Apply(normalised);
            display.Pages = normalised.ToPages(display.Id, new HashSet<Guid>());
            display.UpdatedAtUtc = DisplayMapper.Microseconds(now);
            display.UpdatedBy = Author;
            db.Displays.Add(display);
        }
        await db.SaveChangesAsync(ct);
    }

    private static DisplayPageDTO RecordsPage(Items items, DisplayPeriodKind period, string title) =>
        new(DisplayPageLayout.Grid2x2, 12,
        [
            new(0, DisplayPanelKind.Leaderboard, new(items.Lap, new(period), 5, TimeAndSpeed), "Runde"),
            new(1, DisplayPanelKind.Leaderboard, new(items.S200m, new(period), 5, TimeAndSpeed), "200m"),
            new(2, DisplayPanelKind.Leaderboard, new(items.S4000m, new(period), 5, TimeAndSpeed), "4000m"),
            new(3, DisplayPanelKind.LapTotals, new(Period: new(period), Rows: 3, Measure: DisplayLapMeasure.Laps, ColumnCount: 1), "Rundejeger")
        ], title);

    private static DisplayDraftDTO Draft(Guid facilityId, string slug, string name, int refreshSeconds, IReadOnlyList<DisplayPageDTO> pages) =>
        new(facilityId, slug, name, IsEnabled: true, DisplayTheme.Dark, DisplayLanguage.NorwegianBokmal, Zone,
            DisplayLimits.DefaultSeasonStartMonth, DisplayLimits.DefaultSeasonEndMonth, refreshSeconds,
            new DisplayHeaderDTO(Title: "Sola Arena", ShowClock: true),
            new DisplayFooterDTO(Text: "Velkommen til Sola Arena"),
            pages);
}
