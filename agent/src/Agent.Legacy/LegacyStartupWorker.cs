using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Model;
using VeloTime.Agent.Service;

namespace VeloTime.Agent.Legacy;

/// <summary>
/// Reads the v1 track once at startup, sends its loops as the installation layout (so Timing creates the timing points
/// and an admin can map them before the first replay), then advertises the replay. Retries while v1 is unreachable.
/// </summary>
internal sealed class LegacyStartupWorker(
    ILegacyPassingStore store,
    LegacyPassingSource source,
    IServiceScopeFactory scopes,
    IOptions<LegacyOptions> options,
    IAgentConfigurationGate gate,
    ILogger<LegacyStartupWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await gate.WaitForConfigurationAsync(stoppingToken);
        var settings = options.Value;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var track = await store.ReadTrackAsync(settings.TrackSlug, stoppingToken);
                if (track is null)
                {
                    logger.LogError("VeloTimer v1 has no track with slug {TrackSlug}; check Legacy:TrackSlug. Not advertising replays.", settings.TrackSlug);
                    return;
                }

                await using (var scope = scopes.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<MessagingService>()
                        .SendEventAsync(Layout(track, settings.TrackSlug), stoppingToken);

                source.SetTrack(track);
                logger.LogInformation(
                    "VeloTimer v1 track {TrackSlug} ({Name}) has {LoopCount} loops and passings from {OldestUtc:o}; cutover {CutoverUtc:o}.",
                    track.Slug, track.Name, track.Loops.Count, track.OldestPassingUtc, settings.CutoverUtc);
                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not read the VeloTimer v1 track; retrying in {Delay}.", settings.StartupRetry);
                await Task.Delay(settings.StartupRetry, time, stoppingToken);
            }
        }
    }

    /// <summary>One system with one loop per v1 timing loop; the loop number is the timing point ID.</summary>
    internal static InstallationConfig Layout(LegacyTrack track, string trackSlug)
    {
        var loops = track.Loops
            .Select((loop, order) => new LoopConfig
            {
                LoopId = LegacyPassingMapper.LoopId(loop.LoopId),
                Name = string.IsNullOrWhiteSpace(loop.Description) ? $"Loop {loop.LoopId}" : loop.Description!,
                Order = order,
                SystemId = trackSlug
            })
            .ToArray();
        return new InstallationConfig
        {
            Systems =
            [
                new SystemConfig
                {
                    SystemId = trackSlug,
                    Sport = "cycling",
                    Description = $"VeloTimer v1: {track.Name}",
                    Loops = loops
                }
            ]
        };
    }
}
