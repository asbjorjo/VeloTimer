using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>
/// Sample composed content for info-screen tests and the browser harness, plus a fake Displays API handler that
/// serves it with ETags the way the real content and asset routes do.
/// </summary>
internal static class DisplaySamples
{
    public static readonly Guid DisplayId = Guid.Parse("0000d15a-0000-0000-0000-000000000001");
    public static readonly Guid LeftLogo = Guid.Parse("0000a55e-0000-0000-0000-000000000001");
    public static readonly Guid RightLogo = Guid.Parse("0000a55e-0000-0000-0000-000000000002");
    /// <summary>A black logo on a transparent background: invisible on the standard dark header.</summary>
    public static readonly Guid DarkLogo = Guid.Parse("0000a55e-0000-0000-0000-000000000003");
    public static readonly Guid Poster = Guid.Parse("0000a55e-0000-0000-0000-000000000003");
    public static readonly Guid[] Sponsors =
    [
        Guid.Parse("0000a55e-0000-0000-0000-000000000011"), Guid.Parse("0000a55e-0000-0000-0000-000000000012"),
        Guid.Parse("0000a55e-0000-0000-0000-000000000013")
    ];

    private static readonly string[] Names =
    [
        "Kari Nordmann", "Ola Nordmann", "Ingrid Haugen", "Magnus Berg", "Sofie Johansen", "Henrik Larsen",
        "Emma Solberg", "Jonas Andersen", "Nora Kristiansen", "Elias Pedersen", "Sara Nilsen", "Oskar Hansen",
        "Maja Eriksen", "Filip Olsen", "Thea Bakken", "Lucas Moen", "Ella Lie", "Aksel Dahl", "Ida Strand",
        "Noah Lunde", "Selma Holm", "Isak Hagen", "Live Ruud", "William Aas"
    ];

    /// <summary>The challenge a panel names, from <see cref="FakeChallenges"/>, with a ranking made up for it.</summary>
    public static DisplayContentPanelDTO Challenge(DisplayContentPanelDTO panel, DateTimeOffset now)
    {
        var id = panel.Settings.ChallengeId ?? Guid.Empty;
        if (new FakeChallenges().Find(id) is not { } challenge)
            return panel with { Status = DisplayPanelStatus.NotConfigured, Reason = DisplayPanelStatusReason.ChallengeNotAvailable };
        var state = Enum.Parse<DisplayChallengeState>(challenge.State.ToString());
        var metric = Enum.Parse<DisplayChallengeMetric>(challenge.Metric.ToString());
        var best = metric == DisplayChallengeMetric.BestTime;
        var teams = panel.Settings.ChallengeTeams == true && challenge.Teams is not null;
        var goals = teams ? challenge.Teams!.Goals ?? [] : challenge.Goals;
        var top = goals[^1] * (best ? 0.95 : 1.08);
        string[] teamNames = ["Spin doctors", "Watt and see", "The sprinters", "Chain reaction", "Late starters"];
        var rows = state == DisplayChallengeState.Upcoming ? [] : (teams ? teamNames : Names).Take(panel.Settings.Rows ?? 10).Select((name, i) =>
        {
            var score = best ? top + i * 0.213 : Math.Round(top * Math.Pow(0.9, i));
            return new DisplayChallengeRowDTO(i + 1, name, score, goals.Count(goal => best ? score <= goal : score >= goal));
        }).ToArray();
        return panel with
        {
            Challenge = new(state, challenge.English.Name, challenge.Norwegian.Name, metric, challenge.ItemName, challenge.From, challenge.To,
                goals.Select((goal, i) => new DisplayChallengeGoalDTO(goal, rows.Count(r => r.GoalLevel > i))).ToArray(), Math.Max(challenge.RiderCount, rows.Length), rows,
                teams ? challenge.TeamCount : null)
        };
    }

    /// <summary>A screen of challenge panels: each view while one runs, the winners, before the start, and four at once.</summary>
    public static DisplayContentDTO Challenges(DateTimeOffset now, DisplayTheme theme)
    {
        var dark = theme == DisplayTheme.Dark;
        var content = Content(now, theme, dark ? DisplayLanguage.NorwegianBokmal : DisplayLanguage.English, slug: dark ? "sample-challenge-dark" : "sample-challenge");
        DisplayContentPanelDTO Panel(int page, int slot, Guid challenge, DisplayChallengeView view, int rows, int columns = 1, bool? teams = null) => Challenge(
            new(Guid.Parse($"0000d15a-0000-0000-00c{page}-{slot + 1:x12}"), slot, DisplayPanelKind.Challenge, null, new(Rows: rows, ColumnCount: columns, ChallengeId: challenge, ChallengeView: view,
                ChallengeTeams: teams),
                DisplayPanelStatus.Ok), now);
        DisplayContentPageDTO Page(int page, DisplayPageLayout layout, params DisplayContentPanelDTO[] panels) =>
            new(Guid.Parse($"0000d15a-0000-0000-00c{page}-000000000000"), page, null, 12, layout, panels);
        return content with
        {
            Pages =
            [
                Page(0, DisplayPageLayout.Single, Panel(0, 0, FakeChallenges.RunningId, DisplayChallengeView.Ranking, 24, 2)),
                Page(1, DisplayPageLayout.Single, Panel(1, 0, FakeChallenges.RunningId, DisplayChallengeView.Goals, 24, 2)),
                Page(2, DisplayPageLayout.Single, Panel(2, 0, FakeChallenges.FinalId, DisplayChallengeView.Ranking, 24, 2)),
                Page(3, DisplayPageLayout.TwoColumns, Panel(3, 0, FakeChallenges.BestTimeId, DisplayChallengeView.Goals, 12), Panel(3, 1, FakeChallenges.UpcomingId, DisplayChallengeView.Goals, 10)),
                Page(4, DisplayPageLayout.Grid2x2, Panel(4, 0, FakeChallenges.RunningId, DisplayChallengeView.Goals, 10), Panel(4, 1, FakeChallenges.FinalId, DisplayChallengeView.Ranking, 10),
                    Panel(4, 2, FakeChallenges.JoinedId, DisplayChallengeView.Ranking, 10, 2), Panel(4, 3, Guid.NewGuid(), DisplayChallengeView.Ranking, 10)),
                Page(5, DisplayPageLayout.TwoColumns, Panel(5, 0, FakeChallenges.TeamsRunningId, DisplayChallengeView.Ranking, 10, teams: true), Panel(5, 1, FakeChallenges.TeamsRunningId, DisplayChallengeView.Ranking, 10)),
                Page(6, DisplayPageLayout.Single, Panel(6, 0, FakeChallenges.TeamsRunningId, DisplayChallengeView.Goals, 10, teams: true))
            ]
        };
    }

    public static DisplayContentDTO Content(DateTimeOffset now, DisplayTheme theme = DisplayTheme.Light,
        DisplayLanguage language = DisplayLanguage.English, long version = 3, string slug = "sample")
    {
        var lap = Guid.Parse("000000a1-0000-0000-0000-000000000001");
        var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        DisplayResolvedPeriodDTO Today() => new(DisplayPeriodKind.Today, midnight, midnight.AddDays(1));
        var latest = new DisplayLatestResultsDTO(Enumerable.Range(0, 24).Select(i => new DisplayLatestResultRowDTO(
            Entry(1, i), Names[i % Names.Length], TimeSpan.FromMilliseconds(17_200 + i * 7 % 13 * 100), 250 / (17.2 + (i * 7 % 13) / 10.0),
            250, now.AddSeconds(-4 - i * 37), [TimeSpan.FromMilliseconds(8_400 + i % 5 * 100), TimeSpan.FromMilliseconds(8_800 + i % 3 * 100)], i < 2,
            IsBirthday: i == 2, IsBestOfDay: i == 0, DernyPaced: i is 0 or 2 or 3 or 5))
            .ToArray());
        var leaderboard = new DisplayLeaderboardDTO(Enumerable.Range(0, 10).Select(i => new DisplayLeaderboardRowDTO(
            i == 2 ? 2 : i + 1, Entry(2, i), Names[(i + 5) % Names.Length], TimeSpan.FromMilliseconds(11_410 + i * 230),
            200 / (11.41 + i * 0.23), now.AddMinutes(-20 - i * 9), IsBirthday: (i + 5) % Names.Length == 6, DernyPaced: i is 1 or 4)).ToArray());
        var laps = new DisplayLapTotalsDTO(true, DisplayLapMeasure.Laps, Enumerable.Range(0, 24).Select(i => new DisplayLapTotalsRowDTO(
            i + 1, Names[i], 412 - i * 13, (412 - i * 13) * 250.0, IsBirthday: i == 2)).ToArray());
        var columns = new[] { DisplayResultColumn.Time, DisplayResultColumn.Speed, DisplayResultColumn.Split, DisplayResultColumn.ClockTime };
        return new(DisplayId, version, slug, "Sola Arena lobby", theme, language, 10, "Europe/Oslo",
            new(Guid.Parse("000000f1-0000-0000-0000-000000000001"), "Sola Arena"),
            new(true, LeftLogo, "Sola Arena", null, "Velodrome results, live", RightLogo, ShowClock: true),
            new(true, "Open track every evening 17–21 · Velkommen!", Sponsors, true, true),
            [
                new(Guid.Parse("0000d15a-0000-0000-0001-000000000000"), 0, null, 12, DisplayPageLayout.TwoColumns,
                [
                    new(Guid.Parse("0000d15a-0000-0000-0001-000000000001"), 0, DisplayPanelKind.LatestResults, null,
                        new(lap, Rows: 20, Columns: columns, HighlightSeconds: 30), DisplayPanelStatus.Ok, ItemName: "Lap", LatestResults: latest),
                    new(Guid.Parse("0000d15a-0000-0000-0001-000000000002"), 1, DisplayPanelKind.Leaderboard, "200 m flying",
                        new(lap, new(DisplayPeriodKind.Today), 10, [DisplayResultColumn.Time, DisplayResultColumn.Speed]), DisplayPanelStatus.Ok,
                        Period: Today(), ItemName: "200m", Leaderboard: leaderboard)
                ]),
                new(Guid.Parse("0000d15a-0000-0000-0002-000000000000"), 1, "This season", 12, DisplayPageLayout.Grid2x2,
                [
                    new(Guid.Parse("0000d15a-0000-0000-0002-000000000001"), 0, DisplayPanelKind.Activity, null,
                        new(Period: new(DisplayPeriodKind.Today)), DisplayPanelStatus.Ok, Period: Today(),
                        Activity: new(7, 31, 24, 1_284_500, TimeSpan.FromMinutes(2))),
                    new(Guid.Parse("0000d15a-0000-0000-0002-000000000002"), 1, DisplayPanelKind.LapTotals, null,
                        new(Period: new(DisplayPeriodKind.Season), Rows: 24, Measure: DisplayLapMeasure.Laps, ColumnCount: 2), DisplayPanelStatus.Ok,
                        Period: new(DisplayPeriodKind.Season, new(2026, 8, 31, 22, 0, 0, TimeSpan.Zero), new(2027, 3, 31, 22, 0, 0, TimeSpan.Zero),
                            SeasonStartYear: 2026, SeasonEndYear: 2027), LapTotals: laps),
                    new(Guid.Parse("0000d15a-0000-0000-0002-000000000003"), 2, DisplayPanelKind.Text, "Notice",
                        new(Text: "**Track closed** Saturday 6 December.\nTiming resumes *Sunday*.\n<script>alert(1)</script>"),
                        DisplayPanelStatus.Ok, Text: new("**Track closed** Saturday 6 December.\nTiming resumes *Sunday*.\n<script>alert(1)</script>")),
                    new(Guid.Parse("0000d15a-0000-0000-0002-000000000004"), 3, DisplayPanelKind.Image, null,
                        new(AssetId: Poster, Fit: DisplayImageFit.Fit), DisplayPanelStatus.Ok, Image: new(Poster, DisplayImageFit.Fit))
                ]),
                new(Guid.Parse("0000d15a-0000-0000-0003-000000000000"), 2, "Jule 200", 12, DisplayPageLayout.Single,
                [
                    new(Guid.Parse("0000d15a-0000-0000-0003-000000000001"), 0, DisplayPanelKind.LapTotals, "Lap challenge",
                        new(Period: new(DisplayPeriodKind.FixedWindow), Rows: 24, Measure: DisplayLapMeasure.Laps, ColumnCount: 3), DisplayPanelStatus.Ok,
                        Period: new(DisplayPeriodKind.FixedWindow, new(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), new(2026, 12, 31, 23, 0, 0, TimeSpan.Zero)),
                        LapTotals: laps)
                ]),
                new(Guid.Parse("0000d15a-0000-0000-0004-000000000000"), 3, null, 8, DisplayPageLayout.ThreeColumns,
                [
                    new(Guid.Parse("0000d15a-0000-0000-0004-000000000001"), 0, DisplayPanelKind.LatestResults, null,
                        new(lap, Rows: 20, Columns: columns), DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed),
                    new(Guid.Parse("0000d15a-0000-0000-0004-000000000002"), 1, DisplayPanelKind.Activity, null,
                        new(Period: new(DisplayPeriodKind.AllTime)), DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.PeriodTooLong,
                        new(DisplayPeriodKind.AllTime, null, null)),
                    new(Guid.Parse("0000d15a-0000-0000-0004-000000000003"), 2, DisplayPanelKind.LapTotals, null,
                        new(Period: new(DisplayPeriodKind.ThisMonth), Rows: 10, Measure: DisplayLapMeasure.Distance, ColumnCount: 1),
                        DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoDefaultLapItem, new(DisplayPeriodKind.ThisMonth, null, null),
                        LapTotals: new(false, DisplayLapMeasure.Distance, []))
                ])
            ],
            now);
    }

    private static Guid Entry(int panel, int row) => new($"0000e000-0000-0000-{panel:x4}-{row:x12}");

    public static string Svg(Guid id) => id switch
    {
        _ when id == LeftLogo => Badge("SOLA ARENA", "#1F4FE0", 360, 120),
        _ when id == RightLogo => Badge("VELO CLUB", "#E5322D", 300, 120),
        _ when id == DarkLogo => """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 360 120"><circle cx="60" cy="60" r="44" fill="none" stroke="#111" stroke-width="12"/><circle cx="60" cy="60" r="10" fill="#111"/><text x="122" y="76" fill="#111" font-family="sans-serif" font-size="44" font-weight="800">SOLA CK</text></svg>""",
        _ when id == Poster => """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 800 600"><rect width="800" height="600" fill="#111827"/><rect y="540" width="267" height="60" fill="#1F4FE0"/><rect x="267" y="540" width="266" height="60" fill="#E5322D"/><rect x="533" y="540" width="267" height="60" fill="#12A5D6"/><text x="400" y="250" fill="#fff" font-family="sans-serif" font-size="96" font-weight="700" text-anchor="middle">JULE 200</text><text x="400" y="350" fill="#C3CAD6" font-family="sans-serif" font-size="44" text-anchor="middle">24.–31. desember</text></svg>""",
        _ => Badge("SPONSOR " + (Array.IndexOf(Sponsors, id) + 1), "#12A5D6", 300, 100)
    };

    private static string Badge(string text, string colour, int width, int height) =>
        $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}"><rect width="{width}" height="{height}" rx="16" fill="{colour}"/><text x="{width / 2}" y="{height / 2 + 14}" fill="#fff" font-family="sans-serif" font-size="40" font-weight="700" text-anchor="middle">{text}</text></svg>""";

    /// <summary>The Displays API's anonymous content and asset routes over in-memory content.</summary>
    public sealed class FakeDisplaysApi(Func<string, DisplayContentDTO?> content) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        public List<HttpRequestMessage> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }
        /// <summary>Further assets by id, e.g. uploads in the admin harness.</summary>
        public Func<Guid, (byte[] Bytes, string ContentType)?>? ExtraAssets { get; set; }
        /// <summary>Who may open a screen; without it the route answers 404, as a Displays release before it does.</summary>
        public Func<string, DisplayAccessRuleDTO?>? Access { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            if (Override?.Invoke(request) is { } overridden) return Task.FromResult(overridden);
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/api/displays/slug/", StringComparison.Ordinal) && path.EndsWith("/access", StringComparison.Ordinal))
                return Task.FromResult(Access?.Invoke(Uri.UnescapeDataString(path["/api/displays/slug/".Length..^"/access".Length])) is { } rule
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(rule, Json)) { Headers = { ContentType = new("application/json") } } }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            var ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out var values) ? string.Join(",", values) : null;
            if (path.StartsWith("/api/displays/slug/", StringComparison.Ordinal) && path.EndsWith("/content", StringComparison.Ordinal))
            {
                var slug = Uri.UnescapeDataString(path["/api/displays/slug/".Length..^"/content".Length]);
                if (content(slug) is not { } value) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var etag = "\"" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value with { GeneratedAtUtc = default }, Json)))[..32].ToLowerInvariant() + "\"";
                var response = Matches(ifNoneMatch, etag)
                    ? new HttpResponseMessage(HttpStatusCode.NotModified)
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value with { GeneratedAtUtc = DateTimeOffset.UtcNow }, Json))
                    };
                response.Content.Headers.ContentType ??= response.StatusCode == HttpStatusCode.OK ? new("application/json") : null;
                response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
                response.Headers.CacheControl = new() { NoCache = true };
                return Task.FromResult(response);
            }
            if (path.StartsWith("/api/displays/assets/", StringComparison.Ordinal) && Guid.TryParse(path["/api/displays/assets/".Length..], out var id))
            {
                var known = id == LeftLogo || id == RightLogo || id == DarkLogo || id == Poster || Sponsors.Contains(id);
                var extra = known ? null : ExtraAssets?.Invoke(id);
                if (!known && extra is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var bytes = extra?.Bytes ?? Encoding.UTF8.GetBytes(Svg(id));
                var etag = "\"" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + "\"";
                var response = Matches(ifNoneMatch, etag)
                    ? new HttpResponseMessage(HttpStatusCode.NotModified)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                if (response.StatusCode == HttpStatusCode.OK) response.Content.Headers.ContentType = new(extra?.ContentType ?? DisplayContentTypes.Svg);
                response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
                response.Headers.CacheControl = CacheControlHeaderValue.Parse("public, max-age=31536000, immutable");
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static bool Matches(string? ifNoneMatch, string etag) =>
            ifNoneMatch is not null && ifNoneMatch.Split(',').Any(tag => tag.Trim() is var t && (t == "*" || t == etag || t == "W/" + etag));
    }
}
