using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SlimMessageBus;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Statistics.Interface.Messages;

namespace VeloTime.Module.Export.Service;

/// <summary>
/// Notes a rider's session to look at once it closes (docs/session-export-plan.md, phase 3): when the rider has
/// auto-export on, or when the session was sent before (its export may now be out of date). Other events are dropped.
/// Repeats and any order are fine: the watch keeps the latest due time.
/// </summary>
public sealed class RidingSessionChangedHandler(ExportDbContext storage, IOptions<AutoExportOptions> options, TimeProvider time)
    : IConsumer<RidingSessionChangedV1>
{
    public async Task OnHandle(RidingSessionChangedV1 message, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var sent = storage.Jobs.Where(j => j.SessionId == message.SessionId && j.UserId == message.RiderId
            && (j.Status == ExportJobStatus.Done || j.Status == ExportJobStatus.Duplicate
                || j.Status == ExportJobStatus.Queued || j.Status == ExportJobStatus.Processing));
        if (message.Change == RidingSessionChange.Removed)
        {
            // Merged away: look now rather than flag from the event, so the worker reads the current state (a late event
            // for a session that came back changes nothing) under the watch's lock (no race with a look in progress).
            if (await sent.AnyAsync(cancellationToken))
                await WatchAsync(storage, message.SessionId, message.RiderId, message.OccurredAtUtc.UtcDateTime, now, now,
                    cancellationToken, bringForward: true);
            return;
        }
        var relevant = await storage.Connections.AnyAsync(c => c.UserId == message.RiderId && c.AutoExport
                && c.Status == ExportConnectionStatus.Connected, cancellationToken)
            || await sent.AnyAsync(cancellationToken);
        if (!relevant) return;
        await WatchAsync(storage, message.SessionId, message.RiderId, message.OccurredAtUtc.UtcDateTime,
            message.ClosesAtUtc.UtcDateTime + options.Value.SettleDelay, now, cancellationToken);
    }

    /// <summary>Upserts the session's watch: the latest due time and the owner from the latest event win. With
    /// <paramref name="bringForward"/> (a removal) the earliest due time wins instead, so the look happens now rather than
    /// at a close time the watch already had.</summary>
    internal static async Task WatchAsync(ExportDbContext storage, Guid sessionId, Guid riderId, DateTime ownerAt, DateTime due,
        DateTime now, CancellationToken cancellationToken, bool bringForward = false)
    {
        // Events can arrive out of order: the owner from the latest event wins, so a late event for the previous owner
        // never points the watch back at a rider who no longer owns the session.
        await storage.Database.ExecuteSqlAsync($"""
            INSERT INTO export.session_watch (session_id, user_id, owner_at, due_at, attempts, created_at, updated_at)
            VALUES ({sessionId}, {riderId}, {ownerAt}, {due}, 0, {now}, {now})
            ON CONFLICT (session_id) DO UPDATE SET
                user_id = CASE WHEN EXCLUDED.owner_at >= export.session_watch.owner_at
                    THEN EXCLUDED.user_id ELSE export.session_watch.user_id END,
                owner_at = GREATEST(export.session_watch.owner_at, EXCLUDED.owner_at),
                due_at = CASE WHEN {bringForward} THEN LEAST(export.session_watch.due_at, EXCLUDED.due_at)
                    ELSE GREATEST(export.session_watch.due_at, EXCLUDED.due_at) END,
                attempts = 0,
                last_error = NULL,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);
    }
}
