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
        if (message.Change == RidingSessionChange.Removed)
        {
            // Nothing left to read: what was sent no longer matches any session (docs/session-export-plan.md, phase 3).
            var at = time.GetUtcNow().UtcDateTime;
            await storage.Jobs.Where(j => j.SessionId == message.SessionId && j.UserId == message.RiderId && j.OutOfDateAt == null
                    && (j.Status == ExportJobStatus.Done || j.Status == ExportJobStatus.Duplicate))
                .ExecuteUpdateAsync(set => set.SetProperty(j => j.OutOfDateAt, at).SetProperty(j => j.UpdatedAt, at), cancellationToken);
            return;
        }
        var relevant = await storage.Connections.AnyAsync(c => c.UserId == message.RiderId && c.AutoExport
                && c.Status == ExportConnectionStatus.Connected, cancellationToken)
            || await storage.Jobs.AnyAsync(j => j.SessionId == message.SessionId && j.UserId == message.RiderId
                && (j.Status == ExportJobStatus.Done || j.Status == ExportJobStatus.Duplicate
                    || j.Status == ExportJobStatus.Queued || j.Status == ExportJobStatus.Processing), cancellationToken);
        if (!relevant) return;
        await WatchAsync(storage, message.SessionId, message.RiderId, message.OccurredAtUtc.UtcDateTime,
            message.ClosesAtUtc.UtcDateTime + options.Value.SettleDelay, time.GetUtcNow().UtcDateTime, cancellationToken);
    }

    /// <summary>Upserts the session's watch: the latest due time and the owner from the latest event win.</summary>
    internal static async Task WatchAsync(ExportDbContext storage, Guid sessionId, Guid riderId, DateTime ownerAt, DateTime due,
        DateTime now, CancellationToken cancellationToken)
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
                due_at = GREATEST(export.session_watch.due_at, EXCLUDED.due_at),
                attempts = 0,
                last_error = NULL,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);
    }
}
