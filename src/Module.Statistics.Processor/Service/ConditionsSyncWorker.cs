using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

public sealed class ConditionsSyncOptions
{
    public const string Section = "Statistics:Conditions";

    /// <summary>Off leaves the copy as it is (the session page and analysis show what was copied).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often the recent hours are copied again.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "06:00:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How far back each round reaches: the hours that are still being fetched and confirmed.</summary>
    [Range(typeof(TimeSpan), "01:00:00", "31.00:00:00")]
    public TimeSpan RecentWindow { get; set; } = TimeSpan.FromHours(48);

    /// <summary>
    /// How often the whole history is copied again (restated elevations or hall values, backfills). Hourly, so a backfill
    /// shows within the hour; a round that changes nothing reads a few thousand rows a facility and writes none.
    /// </summary>
    [Range(typeof(TimeSpan), "00:15:00", "30.00:00:00")]
    public TimeSpan FullInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How many days back the whole-history round reaches.</summary>
    [Range(1, 3660)]
    public int FullDays { get; set; } = 400;
}

/// <summary>
/// Keeps Statistics' hourly copy of facility conditions (docs/atmospheric-conditions-plan.md, "Analysis") by reading
/// the Conditions API: the recent hours every <see cref="ConditionsSyncOptions.Interval"/>, and the whole history at
/// start and every <see cref="ConditionsSyncOptions.FullInterval"/>. Each range is replaced as a whole, so repeats and
/// several replicas are harmless. Runs in the live processor only. A failed round is logged and tried again next
/// round; nothing else waits for it.
/// </summary>
public sealed class ConditionsSyncWorker(IServiceScopeFactory scopes, IOptions<ConditionsSyncOptions> options, TimeProvider clock,
    ILogger<ConditionsSyncWorker> logger) : BackgroundService
{
    private DateTimeOffset? lastFull;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled) return;
        // Let the service settle (and Conditions start beside it) before the first round.
        await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
        using var timer = new PeriodicTimer(settings.Interval, clock);
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Copying conditions from the Conditions API failed; trying again next round.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One round: the whole history when it is due, otherwise the recent hours. Returns the rows changed.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var full = lastFull is not { } last || now - last >= settings.FullInterval;
        var from = Hour(now - (full ? TimeSpan.FromDays(settings.FullDays) : settings.RecentWindow));
        var to = Hour(now).AddHours(1);
        var changed = await CopyAsync(from, to, cancellationToken);
        if (full) lastFull = now;
        if (changed > 0 || full)
            logger.LogInformation("Copied {Changed} changed conditions hours from {From:u} to {To:u} ({Round} round).", changed,
                from, to, full ? "full" : "recent");
        return changed;
    }

    /// <summary>Copies [<paramref name="from"/>, <paramref name="to"/>) in ranges the Conditions API accepts.</summary>
    public async Task<int> CopyAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var changed = 0;
        for (var start = from; start < to; start += ConditionsRoutes.MaximumHoursRange)
        {
            var end = start + ConditionsRoutes.MaximumHoursRange < to ? start + ConditionsRoutes.MaximumHoursRange : to;
            await using var scope = scopes.CreateAsyncScope();
            var conditions = scope.ServiceProvider.GetRequiredService<IConditionsClient>();
            var hours = await conditions.ListConditionsHoursAsync(start, end, cancellationToken);
            var rows = hours.Where(hour => hour is not null).Select(Row).ToList();
            var copy = scope.ServiceProvider.GetRequiredService<FacilityConditionsCopy>();
            changed += await copy.ReplaceAsync(start.UtcDateTime, end.UtcDateTime, rows, cancellationToken);
        }
        return changed;
    }

    internal static FacilityConditionsHourRow Row(FacilityConditionsHourDTO hour) => new(hour.FacilityId, hour.Time.UtcDateTime,
        hour.Environment.ToString(), hour.Pressure, hour.Temperature, hour.RelativeHumidity, hour.TemperatureSource?.ToString(),
        hour.OutsideTemperature, hour.OutsideRelativeHumidity, hour.AirDensity, hour.AirDensityEstimated);

    private static DateTimeOffset Hour(DateTimeOffset time)
    {
        var utc = time.UtcDateTime;
        return new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }
}
