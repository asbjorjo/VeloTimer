using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SlimMessageBus;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing.Interface.Messages;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>A sensor reading as an agent sent it (<c>AtmosphericReadingV1</c>), in SI units.</summary>
public sealed record AtmosphericObservation(string AgentId, string SensorId, string Placement, DateTime Time,
    double? Temperature, double? RelativeHumidity, double? Pressure);

/// <summary>What became of a sensor reading.</summary>
public enum AtmosphericReadingOutcome
{
    Forwarded,
    /// <summary>No value inside its physical range, an unknown placement or sensor id, or a time far ahead.</summary>
    Invalid,
    /// <summary>The installation served no facility at the reading's time.</summary>
    NoFacility,
}

/// <summary>
/// Forwards agents' atmospheric sensor readings to Conditions (docs/atmospheric-conditions-plan.md, phase 4). Timing
/// knows the agent and which facility its installation served when, so it checks the agent is registered, resolves
/// the facility at the reading's time and enqueues <see cref="FacilityAtmosphericReadingV1"/> through its outbox. Values
/// outside physical ranges are dropped one by one. A valid reading advances the installation's LastSeen, with or without
/// a facility, so an agent that sends only readings shows as online; Timing stores nothing else.
/// </summary>
public sealed class AtmosphericReadingService(InstallationService installations, TimingDbContext storage, IMessageBus messageBus,
    TimeProvider? timeProvider = null, ILogger<AtmosphericReadingService>? logger = null)
{
    public const int MaxSensorIdLength = 64;
    /// <summary>Readings stamped further ahead than this are a clock error.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);
    /// <summary>
    /// Readings older than this are dropped, the time to live of the forwarded message: conditions are about now, and
    /// an agent must not rewrite days of stored readings or reach a facility its installation left long ago.
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    // Plausible air anywhere a track can be: −80..+60 °C, 300..1100 hPa.
    public const double MinTemperature = 193.15, MaxTemperature = 333.15;
    public const double MinPressure = 30_000, MaxPressure = 110_000;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<AtmosphericReadingService>.Instance;

    public async Task<AtmosphericReadingOutcome> ForwardAsync(AtmosphericObservation observation, CancellationToken cancellationToken)
    {
        // Throws for unknown, pending or revoked agents, as passings do.
        var installation = await installations.GetAllowedInstallationForAgent(observation.AgentId, cancellationToken);
        var time = DateTime.SpecifyKind(observation.Time, DateTimeKind.Utc);
        time = time.AddTicks(-(time.Ticks % TimeSpan.TicksPerSecond));
        var temperature = InRange(observation.Temperature, MinTemperature, MaxTemperature);
        var humidity = InRange(observation.RelativeHumidity, 0, 1);
        var pressure = InRange(observation.Pressure, MinPressure, MaxPressure);
        if (string.IsNullOrWhiteSpace(observation.SensorId) || observation.SensorId.Length > MaxSensorIdLength
            || !AtmosphericSensorPlacements.IsKnown(observation.Placement)
            || time > _time.GetUtcNow().UtcDateTime + MaxClockSkew
            || time < _time.GetUtcNow().UtcDateTime - MaxAge
            || temperature is null && humidity is null && pressure is null)
        {
            _logger.LogWarning("Dropped atmospheric reading from agent {AgentId}, sensor {SensorId}: invalid.",
                observation.AgentId, observation.SensorId);
            return AtmosphericReadingOutcome.Invalid;
        }

        var facility = await storage.Set<InstallationFacilityAssignment>().AsNoTracking()
            .Where(assignment => assignment.InstallationId == installation.Id
                && (assignment.ValidFromUtc == null || assignment.ValidFromUtc <= time)
                && (assignment.ValidToUtc == null || time < assignment.ValidToUtc))
            .Select(assignment => (Guid?)assignment.FacilityId)
            .FirstOrDefaultAsync(cancellationToken);
        if (facility is not { } facilityId || facilityId == Guid.Empty)
        {
            await installations.UpdateLastSeenAsync(installation, time, cancellationToken);
            return AtmosphericReadingOutcome.NoFacility;
        }

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        await messageBus.Publish(new FacilityAtmosphericReadingV1(facilityId, installation.Id, observation.SensorId.Trim(),
            observation.Placement, time, temperature, humidity, pressure), cancellationToken: cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await installations.UpdateLastSeenAsync(installation, time, cancellationToken);
        return AtmosphericReadingOutcome.Forwarded;
    }

    private static double? InRange(double? value, double min, double max) =>
        value is { } v && double.IsFinite(v) && v >= min && v <= max ? v : null;
}
