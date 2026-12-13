using System.Globalization;

namespace VeloTime.Module.Export.Strava;

/// <summary>
/// Strava's app-wide limits, read from every response (developers.strava.com/docs/rate-limits): 15 minute windows
/// reset at :00, :15, :30 and :45, the daily window at midnight UTC. The worker waits once usage reaches
/// <see cref="Headroom"/> of a limit, or after a 429, so riders' own Strava apps are not starved. This is the replica's
/// own view; the worker shares it through <c>export.rate_limit</c> (<see cref="Service.ExportUploadWorker"/>), so a
/// pause seen by one replica holds for all of them.
/// </summary>
public sealed class StravaRateLimit(TimeProvider time)
{
    public const double Headroom = 0.8;
    public const string Provider = Interface.ExportProviders.Strava;
    private readonly Lock gate = new();
    private DateTimeOffset pausedUntil = DateTimeOffset.MinValue;

    /// <summary>When the worker may call Strava again; in the past when it may now.</summary>
    public DateTimeOffset PausedUntil { get { lock (gate) return pausedUntil; } }

    public bool Paused => PausedUntil > time.GetUtcNow();

    public void Observe(HttpResponseMessage response)
    {
        var now = time.GetUtcNow();
        // A 429 always waits for the next window; the headers below can stretch it to midnight when the day is used up.
        if ((int)response.StatusCode == 429) Pause(NextWindow(now));
        foreach (var (limitHeader, usageHeader) in new[] { ("X-RateLimit-Limit", "X-RateLimit-Usage"), ("X-ReadRateLimit-Limit", "X-ReadRateLimit-Usage") })
        {
            if (Pair(response, limitHeader) is not { } limit || Pair(response, usageHeader) is not { } usage) continue;
            if (limit.Daily > 0 && usage.Daily >= limit.Daily * Headroom) Pause(new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
            else if (limit.Window > 0 && usage.Window >= limit.Window * Headroom) Pause(NextWindow(now));
        }
    }

    internal static DateTimeOffset NextWindow(DateTimeOffset now)
    {
        var start = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute / 15 * 15, 0, TimeSpan.Zero);
        return start.AddMinutes(15);
    }

    /// <summary>Takes a pause seen elsewhere (another replica); a pause only ever moves forward.</summary>
    public void Pause(DateTimeOffset until)
    {
        lock (gate)
            if (until > pausedUntil) pausedUntil = until;
    }

    private static (int Window, int Daily)? Pair(HttpResponseMessage response, string header)
    {
        if (!response.Headers.TryGetValues(header, out var values)) return null;
        var parts = string.Join(',', values).Split(',', StringSplitOptions.TrimEntries);
        return parts.Length >= 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var window)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var daily)
            ? (window, daily)
            : null;
    }
}
