using VeloTime.Module.Statistics.Interface.Data;
using SlimMessageBus;
using VeloTime.Module.Facilities.Interface.Messages;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Handlers;

/// <summary>
/// A facility's sport changed over an interval (docs/multi-sport-plan.md). The sport is part of the facility's cached
/// course history, so this works like <see cref="CourseConfigChangedHandler"/>: evict the history strictly first, then
/// mark the interval dirty for the facility's transponders. A redelivery repeats both, which is harmless.
/// </summary>
public sealed class FacilitySportChangedHandler(
    StatisticsDbContext storage,
    StatisticsConfigurationHistory configuration,
    StatisticsRecomputeSignal signal,
    ILogger<FacilitySportChangedHandler> logger) : IConsumer<FacilitySportChangedV1>
{
    public async Task OnHandle(FacilitySportChangedV1 message, CancellationToken cancellationToken)
    {
        using var activity = Instrumentation.Source.StartActivity("OnHandle.FacilitySportChanged");
        activity?.SetTag("FacilityId", message.FacilityId);
        activity?.SetTag("ChangeId", message.ChangeId);
        if (message.EventId == Guid.Empty || message.ChangeId == Guid.Empty || message.FacilityId == Guid.Empty)
            throw new ArgumentException("FacilitySportChangedV1 requires nonempty EventId, ChangeId and FacilityId.", nameof(message));

        await configuration.EvictAsync([], [message.FacilityId]);

        var from = message.AffectedFromUtc?.UtcDateTime;
        var to = message.AffectedToUtc?.UtcDateTime;
        StatisticsRecomputeScheduler.Facility(storage, message.FacilityId, RecomputeReason.Configuration,
            new RecomputeCause(RecomputeJobTrigger.FacilitySport, message.ChangeId), from, to);
        await storage.SaveChangesAsync(cancellationToken);
        storage.ChangeTracker.Clear();
        signal.Notify();

        logger.LogInformation("Sport change {ChangeId} at facility {FacilityId} marked {From}..{To} dirty",
            message.ChangeId, message.FacilityId, from?.ToString("o") ?? "-inf", to?.ToString("o") ?? "+inf");
    }
}
