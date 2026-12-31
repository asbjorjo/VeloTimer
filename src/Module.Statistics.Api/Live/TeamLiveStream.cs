using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Live;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// One live stream over a riding team. Like <see cref="RiderLiveStream"/> it reads again on every hint for one of the riders, and
/// every <see cref="RiderLiveOptions.RefreshInterval"/>; it sends the whole state when that changed.
/// </summary>
/// <param name="read">Works out the state for the team.</param>
/// <param name="recheck">Asks Access for the team again: null when the caller is not in it (or may no longer ask). Throws when Access can't be reached.</param>
internal sealed class TeamLiveStream(RidingTeamDTO team, Func<CancellationToken, Task<TeamLiveDTO>> read,
    Func<CancellationToken, Task<RidingTeamDTO?>> recheck, RiderLiveSubscription subscription, RiderLiveOptions options, JsonSerializerOptions json,
    Metrics metrics, TimeProvider time)
{
    /// <summary>How long Access gets to answer: the riders keep passing meanwhile, and nothing is sent.</summary>
    internal static readonly TimeSpan RecheckBudget = TimeSpan.FromSeconds(3);

    public async IAsyncEnumerable<SseItem<string>> RunAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        metrics.LiveStreamOpened();
        try
        {
            var started = time.GetUtcNow();
            var (asked, confirmed, refreshed, spoke) = (started, started, started, started);
            var sent = JsonSerializer.Serialize(await read(cancellationToken), json);
            yield return new(sent, TeamLiveEvents.Team);
            while (time.GetUtcNow() - started < options.MaxStreamDuration)
            {
                var untilRecheck = asked + options.TeamRecheckInterval - time.GetUtcNow();
                var hinted = await subscription.WaitAsync(untilRecheck < options.HeartbeatInterval
                    ? untilRecheck > TimeSpan.Zero ? untilRecheck : TimeSpan.Zero : options.HeartbeatInterval, cancellationToken);
                if (time.GetUtcNow() - asked >= options.TeamRecheckInterval)
                {
                    asked = time.GetUtcNow();
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    budget.CancelAfter(RecheckBudget);
                    try
                    {
                        // The stream is worked out for these riders and what they shared when it began; the client opens a new one.
                        if (await recheck(budget.Token) is not { } now || !Shares(now).SetEquals(Shares(team))) yield break;
                        confirmed = asked;
                    }
                    // Access is away for a moment; not for so long that nobody can leave the team.
                    catch (Exception) when (!cancellationToken.IsCancellationRequested && asked - confirmed < options.GrantRecheckInterval) { }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested) { yield break; }
                }
                if (hinted && options.CoalesceDelay > TimeSpan.Zero) await Task.Delay(options.CoalesceDelay, time, cancellationToken);
                if (hinted || time.GetUtcNow() - refreshed >= options.RefreshInterval)
                {
                    subscription.TakeHinted();
                    refreshed = time.GetUtcNow();
                    var state = JsonSerializer.Serialize(await read(cancellationToken), json);
                    if (state != sent)
                    {
                        (sent, spoke) = (state, time.GetUtcNow());
                        yield return new(sent, TeamLiveEvents.Team);
                        continue;
                    }
                }
                // Riders who warm up on their own give hints all the time and nothing to send.
                if (hinted && time.GetUtcNow() - spoke < options.HeartbeatInterval) continue;
                spoke = time.GetUtcNow();
                yield return new("{}", TeamLiveEvents.Heartbeat);
            }
        }
        finally
        {
            subscription.Dispose();
            metrics.LiveStreamClosed();
        }
    }

    /// <summary>Who shares their riding with the team, and from when.</summary>
    private static HashSet<(Guid, DateTimeOffset, DateTimeOffset?)> Shares(RidingTeamDTO team) =>
        team.People.Where(p => p.Role == RidingTeamRoles.Rider).Select(p => (p.UserId, p.JoinedAt, p.SharesAfter)).ToHashSet();
}
