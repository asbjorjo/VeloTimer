using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Service;

/// <summary>Transponder battery warnings (docs/transponder-battery-warning.md).</summary>
public sealed class BatteryWarningOptions
{
    public const string Section = "Statistics:BatteryWarning";

    public bool Enabled { get; set; } = true;

    /// <summary>A session warns when more than this share of its passings were read poorly.</summary>
    [Range(0.0, 1.0)]
    public double PoorShare { get; set; } = 0.5;

    /// <summary>Sessions with fewer passings never warn: a handful of reads says little.</summary>
    [Range(1, 10_000)]
    public int MinimumPassings { get; set; } = 10;

    /// <summary>Only sessions whose last passing is at most this old warn, so recomputes and replays of old history stay quiet.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "7.00:00:00")]
    public TimeSpan RecentWindow { get; set; } = TimeSpan.FromHours(3);

    /// <summary>At most one warning per transponder in this period.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "365.00:00:00")]
    public TimeSpan Cooldown { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long the notice stays active.</summary>
    [Range(typeof(TimeSpan), "01:00:00", "90.00:00:00")]
    public TimeSpan NoticeDuration { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Delivery stops retrying a warning this long after it was detected.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "7.00:00:00")]
    public TimeSpan DeliveryGiveUp { get; set; } = TimeSpan.FromDays(1);

    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan DeliveryPollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Delivered and abandoned rows older than this are deleted; keep it at least <see cref="Cooldown"/>.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(90);
}

/// <summary>How a session's passings were read.</summary>
public sealed record SessionSignal(int Passings, int Poor, int LowStrength, int LowHits, int LowBattery)
{
    public double PoorShare => Passings == 0 ? 0 : (double)Poor / Passings;
}

/// <summary>Pure rules for battery warnings.</summary>
public static class BatteryWarnings
{
    /// <summary>
    /// A poor read: the decoder flagged low strength, low hits or low battery. Each decoder applies its own thresholds,
    /// so the flags mean the same across systems; an agent that sends no flags never makes a read poor.
    /// </summary>
    public static bool IsPoor(PassingFact fact) => fact.LowStrength || fact.LowHits || fact.LowBattery;

    public static SessionSignal Count(IEnumerable<PassingFact> facts)
    {
        int passings = 0, poor = 0, strength = 0, hits = 0, battery = 0;
        foreach (var fact in facts)
        {
            passings++;
            if (IsPoor(fact)) poor++;
            if (fact.LowStrength) strength++;
            if (fact.LowHits) hits++;
            if (fact.LowBattery) battery++;
        }
        return new(passings, poor, strength, hits, battery);
    }

    /// <summary>True when the session has enough passings and strictly more than the poor share read poorly.</summary>
    public static bool Warns(SessionSignal signal, BatteryWarningOptions options) =>
        signal.Passings >= options.MinimumPassings && signal.Poor > signal.Passings * options.PoorShare;

    /// <summary>The share as a whole percentage, rounded down so "more than half" never prints as 50 %.</summary>
    public static int Percent(SessionSignal signal) => (int)Math.Floor(signal.PoorShare * 100);

    /// <summary>The notice text in English and Norwegian Bokmål. Plain text; no times, so no time zone is needed.</summary>
    public static ((string Title, string Body) English, (string Title, string Body) NorwegianBokmal) Text(TransponderBatteryWarning warning)
    {
        var signal = new SessionSignal(warning.Passings, warning.PoorPassings, warning.LowStrengthPassings, warning.LowHitsPassings,
            warning.LowBatteryPassings);
        var percent = Percent(signal);
        var english = (
            "Your transponder battery may be running low",
            $"In your latest riding session, {signal.Poor} of {signal.Passings} passings ({percent} %) were read with a poor signal. "
            + $"The timing decoder flagged low signal strength on {signal.LowStrength}, too few hits on {signal.LowHits} "
            + $"and a low battery on {signal.LowBattery} of them. When most passings read poorly, the transponder battery is "
            + "usually running low. Charge or replace the transponder (or its battery) so your laps keep being recorded. "
            + "If you mount it far from the ground or behind metal, move it closer to the track surface.");
        var norwegian = (
            "Batteriet i transponderen din kan være i ferd med å gå tomt",
            $"I den siste økten din ble {signal.Poor} av {signal.Passings} passeringer ({percent} %) lest med dårlig signal. "
            + $"Tidtakingsdekoderen meldte lav signalstyrke på {signal.LowStrength}, for få treff på {signal.LowHits} "
            + $"og lavt batteri på {signal.LowBattery} av dem. Når de fleste passeringene leses dårlig, er batteriet i "
            + "transponderen som regel i ferd med å gå tomt. Lad eller bytt transponderen (eller batteriet) så rundene dine "
            + "fortsatt blir registrert. Sitter den høyt over bakken eller bak metall, flytt den nærmere banedekket.");
        return (english, norwegian);
    }
}

/// <summary>
/// Finds the session to warn about during a recompute and adds its <see cref="TransponderBatteryWarning"/> row to the
/// caller's context (the caller saves, in the recompute transaction). Only the newest qualifying session that is
/// recent, owned and outside the transponder's cooldown warns, so recomputes and replays never warn twice.
/// </summary>
public sealed class BatteryWarningDetector(StatisticsDbContext storage, IOptions<BatteryWarningOptions> options)
{
    public async Task<TransponderBatteryWarning?> DetectAsync(Guid transponderId,
        IEnumerable<(RidingSession Session, IReadOnlyList<PassingFact> Facts)> sessions, DateTime now, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled) return null;
        var since = now - settings.RecentWindow;
        var candidate = sessions
            .Where(s => s.Session.StatsProfileUserId is not null && s.Session.TimeEnd >= since)
            .Select(s => (s.Session, Signal: BatteryWarnings.Count(s.Facts)))
            .Where(s => BatteryWarnings.Warns(s.Signal, settings))
            .OrderByDescending(s => s.Session.TimeEnd)
            .FirstOrDefault();
        if (candidate.Session is not { } session) return null;

        var cooldownStart = now - settings.Cooldown;
        var warned = await storage.Set<TransponderBatteryWarning>().AnyAsync(w => w.SessionId == session.Id || (w.TransponderId == transponderId && w.DetectedAtUtc > cooldownStart),
            cancellationToken);
        if (warned) return null;

        var signal = candidate.Signal;
        var warning = new TransponderBatteryWarning
        {
            Id = Guid.CreateVersion7(), SessionId = session.Id, TransponderId = transponderId, UserId = session.StatsProfileUserId!.Value,
            FacilityId = session.FacilityId, SessionStartUtc = session.TimeStart, SessionEndUtc = session.TimeEnd,
            Passings = signal.Passings, PoorPassings = signal.Poor, LowStrengthPassings = signal.LowStrength,
            LowHitsPassings = signal.LowHits, LowBatteryPassings = signal.LowBattery, DetectedAtUtc = now
        };
        storage.Add(warning);
        return warning;
    }
}
