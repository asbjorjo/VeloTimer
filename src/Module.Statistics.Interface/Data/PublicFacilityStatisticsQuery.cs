using System.Globalization;

namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Validation and URL encoding for the anonymous facility-scoped public endpoints (latest, leaderboard and
/// lap totals). Callers reject duplicate query keys before parsing. Timestamps must carry an explicit UTC
/// offset (for example the round-trip "O" format); they are normalized to UTC.
/// </summary>
public static class PublicFacilityStatisticsQuery
{
    public const int MaxLimit = 50;
    public const int DefaultLatestLimit = 15;
    public const int DefaultLeaderboardLimit = 10;
    public const int DefaultLapTotalsLimit = 10;
    /// <summary>Largest duration threshold in seconds (one day).</summary>
    public const double MaxThresholdSeconds = 86_400;

    public static string LatestPath(Guid facilityId) => $"/api/statistics/public/facilities/{facilityId:D}/latest";
    public static string LeaderboardPath(Guid facilityId) => $"/api/statistics/public/facilities/{facilityId:D}/leaderboard";
    public static string LapTotalsPath(Guid facilityId) => $"/api/statistics/public/facilities/{facilityId:D}/lap-totals";
    /// <summary>Lap totals over every facility (the Today page with all facilities selected).</summary>
    public const string AllFacilitiesLapTotalsPath = "/api/statistics/public/lap-totals";

    public static bool TryParseLatest(string? facilityId, IReadOnlyDictionary<string, string?> query,
        out PublicLatestRequest? request, out Dictionary<string, string[]> errors)
    {
        errors = Unsupported(query, "itemId", "limit", "durationBelow", "durationAbove", "excludeDernyPaced", "timeZone",
            "riderDayBest", "riderLapCount");
        var facility = Facility(facilityId, errors);
        var item = Item(query, errors);
        var limit = Limit(query, DefaultLatestLimit, errors);
        var threshold = Threshold(query, errors);
        var excludeDernyPaced = ExcludeDernyPaced(query, errors);
        var timeZone = TimeZone(query, errors);
        var riderDayBest = Flag(query, "riderDayBest", errors);
        var riderLapCount = Flag(query, "riderLapCount", errors);
        // "Today" needs a zone: the rider's best and laps today are only answered for one.
        foreach (var (name, on) in new[] { ("riderDayBest", riderDayBest), ("riderLapCount", riderLapCount) })
            if (on && !query.ContainsKey("timeZone") && !errors.ContainsKey(name)) errors[name] = ["Supply timeZone with this parameter."];
        request = errors.Count == 0
            ? new PublicLatestRequest(facility, item, limit, threshold, excludeDernyPaced, timeZone, riderDayBest, riderLapCount)
            : null;
        return request is not null;
    }

    public static bool TryParseLeaderboard(string? facilityId, IReadOnlyDictionary<string, string?> query,
        out PublicLeaderboardRequest? request, out Dictionary<string, string[]> errors)
    {
        errors = Unsupported(query, "itemId", "from", "to", "limit", "durationBelow", "durationAbove", "excludeDernyPaced", "timeZone");
        var facility = Facility(facilityId, errors);
        var item = Item(query, errors);
        var (from, to) = Window(query, errors);
        var limit = Limit(query, DefaultLeaderboardLimit, errors);
        var threshold = Threshold(query, errors);
        var excludeDernyPaced = ExcludeDernyPaced(query, errors);
        var timeZone = TimeZone(query, errors);
        request = errors.Count == 0
            ? new PublicLeaderboardRequest(facility, item, from, to, limit, threshold, excludeDernyPaced, timeZone)
            : null;
        return request is not null;
    }

    public static bool TryParseLapTotals(string? facilityId, IReadOnlyDictionary<string, string?> query,
        out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
        TryParseLapTotals(facilityId, true, query, out request, out errors);

    /// <summary>Lap totals across every facility: the same query without a facility.</summary>
    public static bool TryParseAllFacilityLapTotals(IReadOnlyDictionary<string, string?> query,
        out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors) =>
        TryParseLapTotals(null, false, query, out request, out errors);

    private static bool TryParseLapTotals(string? facilityId, bool facilityRequired, IReadOnlyDictionary<string, string?> query,
        out PublicLapTotalsRequest? request, out Dictionary<string, string[]> errors)
    {
        errors = facilityRequired ? Unsupported(query, "from", "to", "limit", "measure", "timeZone")
            : Unsupported(query, "from", "to", "limit", "measure", "sport");
        Guid? facility = facilityRequired ? Facility(facilityId, errors) : null;
        string? sport = null;
        if (!facilityRequired && query.TryGetValue("sport", out var sportText))
        {
            if (HallOfFameQuery.IsSportName(sportText)) sport = sportText;
            else errors["sport"] = ["Select a sport such as TrackCycling."];
        }
        var (from, to) = Window(query, errors);
        var limit = Limit(query, DefaultLapTotalsLimit, errors);
        var measure = PublicLapTotalsMeasure.Laps;
        if (query.TryGetValue("measure", out var text))
        {
            switch (text)
            {
                case "laps": measure = PublicLapTotalsMeasure.Laps; break;
                case "distance": measure = PublicLapTotalsMeasure.Distance; break;
                default: errors["measure"] = ["Measure must be laps or distance."]; break;
            }
        }
        var timeZone = facilityRequired ? TimeZone(query, errors) : null;
        request = errors.Count == 0 ? new PublicLapTotalsRequest(facility, from, to, limit, measure, sport, timeZone) : null;
        return request is not null;
    }

    /// <summary>Decoded query values (without the facility, which is a path segment).</summary>
    public static Dictionary<string, string> ToQuery(PublicLatestRequest request)
    {
        var values = new Dictionary<string, string>
        {
            ["itemId"] = request.StatisticsItemId.ToString("D"), ["limit"] = Format(request.Limit)
        };
        AddThreshold(values, request.Threshold);
        if (request.ExcludeDernyPaced) values["excludeDernyPaced"] = "true";
        if (request.TimeZone is { } latestZone) values["timeZone"] = latestZone;
        if (request.RiderDayBest) values["riderDayBest"] = "true";
        if (request.RiderLapCount) values["riderLapCount"] = "true";
        return Checked(values, query => TryParseLatest(request.FacilityId.ToString("D"), query, out _, out _));
    }

    public static Dictionary<string, string> ToQuery(PublicLeaderboardRequest request)
    {
        var values = new Dictionary<string, string>
        {
            ["itemId"] = request.StatisticsItemId.ToString("D"), ["limit"] = Format(request.Limit)
        };
        AddWindow(values, request.From, request.To);
        AddThreshold(values, request.Threshold);
        if (request.ExcludeDernyPaced) values["excludeDernyPaced"] = "true";
        if (request.TimeZone is { } leaderboardZone) values["timeZone"] = leaderboardZone;
        return Checked(values, query => TryParseLeaderboard(request.FacilityId.ToString("D"), query, out _, out _));
    }

    public static Dictionary<string, string> ToQuery(PublicLapTotalsRequest request)
    {
        var values = new Dictionary<string, string>
        {
            ["limit"] = Format(request.Limit),
            ["measure"] = request.Measure == PublicLapTotalsMeasure.Distance ? "distance" : "laps"
        };
        AddWindow(values, request.From, request.To);
        if (request.FacilityId is null && request.Sport is { } sport) values["sport"] = sport;
        if (request.FacilityId is not null && request.TimeZone is { } zone) values["timeZone"] = zone;
        return Checked(values, query => request.FacilityId is { } facility
            ? TryParseLapTotals(facility.ToString("D"), query, out _, out _)
            : TryParseAllFacilityLapTotals(query, out _, out _));
    }

    /// <summary>Accepts only timestamps with an explicit offset or Z; returns the UTC instant.</summary>
    public static bool TryParseTimestamp(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text) ||
            !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var kind) ||
            kind.Kind == DateTimeKind.Unspecified ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ||
            parsed == DateTimeOffset.MinValue || parsed == DateTimeOffset.MaxValue)
            return false;
        value = parsed.ToUniversalTime();
        return true;
    }

    private static Dictionary<string, string[]> Unsupported(IReadOnlyDictionary<string, string?> query, params string[] allowed)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var key in query.Keys.Where(key => !allowed.Contains(key, StringComparer.Ordinal)))
            errors[key] = ["Unsupported public statistics query parameter."];
        return errors;
    }

    private static Guid Facility(string? text, Dictionary<string, string[]> errors)
    {
        if (Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty) return id;
        errors["facilityId"] = ["A nonempty facility ID in UUID D format is required."];
        return Guid.Empty;
    }

    private static Guid Item(IReadOnlyDictionary<string, string?> query, Dictionary<string, string[]> errors)
    {
        if (query.TryGetValue("itemId", out var text) && Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty)
            return id;
        errors["itemId"] = ["A nonempty item ID in UUID D format is required."];
        return Guid.Empty;
    }

    private static int Limit(IReadOnlyDictionary<string, string?> query, int fallback, Dictionary<string, string[]> errors)
    {
        if (!query.TryGetValue("limit", out var text)) return fallback;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit is >= 1 and <= MaxLimit)
            return limit;
        errors["limit"] = [$"Limit must be a whole number from 1 to {MaxLimit}."];
        return fallback;
    }

    private static (DateTimeOffset? From, DateTimeOffset? To) Window(IReadOnlyDictionary<string, string?> query,
        Dictionary<string, string[]> errors)
    {
        DateTimeOffset? Bound(string key)
        {
            if (!query.TryGetValue(key, out var text)) return null;
            if (TryParseTimestamp(text, out var value)) return value;
            errors[key] = ["Use an ISO 8601 timestamp with an explicit UTC offset or Z."];
            return null;
        }
        var from = Bound("from");
        var to = Bound("to");
        if (from.HasValue && to.HasValue && from.Value >= to.Value)
            errors["to"] = ["The window end must be after its start."];
        return (from, to);
    }

    /// <summary>
    /// <c>durationBelow</c> and <c>durationAbove</c>: optional seconds (invariant decimal, above 0 and at most
    /// <see cref="MaxThresholdSeconds"/>); when both are given, durationAbove must be less than durationBelow.
    /// </summary>
    private static PublicDurationThreshold Threshold(IReadOnlyDictionary<string, string?> query, Dictionary<string, string[]> errors)
    {
        double? Seconds(string key)
        {
            if (!query.TryGetValue(key, out var text)) return null;
            if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value) && value > 0 && value <= MaxThresholdSeconds)
                return value;
            errors[key] = [$"Use a number of seconds above 0 and at most {Format((int)MaxThresholdSeconds)}."];
            return null;
        }
        var below = Seconds("durationBelow");
        var above = Seconds("durationAbove");
        if (below is { } b && above is { } a && a >= b)
            errors["durationAbove"] = ["durationAbove must be less than durationBelow."];
        return below is null && above is null ? PublicDurationThreshold.None : new PublicDurationThreshold(below, above);
    }

    /// <summary><c>excludeDernyPaced</c>: optional <c>true</c> or <c>false</c> (default false).</summary>
    private static bool ExcludeDernyPaced(IReadOnlyDictionary<string, string?> query, Dictionary<string, string[]> errors) =>
        Flag(query, "excludeDernyPaced", errors);

    /// <summary>An optional <c>true</c>/<c>false</c> query value; absent is false.</summary>
    private static bool Flag(IReadOnlyDictionary<string, string?> query, string name, Dictionary<string, string[]> errors)
    {
        if (!query.TryGetValue(name, out var text)) return false;
        if (text == "true") return true;
        if (text == "false") return false;
        errors[name] = ["Use true or false."];
        return false;
    }

    /// <summary>
    /// <c>timeZone</c>: optional IANA time zone id (for example <c>Europe/Oslo</c>) whose current day decides the
    /// birthday flags and, for latest entries, the best of the day. Without it no row is flagged.
    /// </summary>
    private static string? TimeZone(IReadOnlyDictionary<string, string?> query, Dictionary<string, string[]> errors)
    {
        if (!query.TryGetValue("timeZone", out var text)) return null;
        if (!string.IsNullOrWhiteSpace(text) && text.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(text, out var zone) &&
            zone.HasIanaId)
            return text;
        errors["timeZone"] = ["Use an IANA time zone id such as Europe/Oslo."];
        return null;
    }

    private static void AddThreshold(Dictionary<string, string> values, PublicDurationThreshold? threshold)
    {
        if (threshold?.Below is { } below) values["durationBelow"] = below.ToString("R", CultureInfo.InvariantCulture);
        if (threshold?.Above is { } above) values["durationAbove"] = above.ToString("R", CultureInfo.InvariantCulture);
    }

    private static void AddWindow(Dictionary<string, string> values, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start) values["from"] = start.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        if (to is { } end) values["to"] = end.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Checked(Dictionary<string, string> values,
        Func<IReadOnlyDictionary<string, string?>, bool> parse)
    {
        if (!parse(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value)))
            throw new ArgumentException("Invalid public facility statistics request.");
        return values;
    }
}
