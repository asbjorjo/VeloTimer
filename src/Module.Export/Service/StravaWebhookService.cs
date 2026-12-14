using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export.Service;

/// <summary>A Strava push event (developers.strava.com/docs/webhooks).</summary>
public sealed record StravaWebhookEvent(
    [property: JsonPropertyName("object_type")] string? ObjectType,
    [property: JsonPropertyName("object_id")] long? ObjectId,
    [property: JsonPropertyName("aspect_type")] string? AspectType,
    [property: JsonPropertyName("owner_id")] long? OwnerId,
    [property: JsonPropertyName("subscription_id")] long? SubscriptionId,
    [property: JsonPropertyName("updates")] Dictionary<string, JsonElement>? Updates);

/// <summary>
/// Strava's push subscription: a rider revoking VeloTime deletes their grant, and a deleted activity frees its
/// session to be sent again. Strava does not sign events, so an event only removes data (never adds or reveals
/// any), and events for another subscription are ignored when <see cref="StravaOptions.WebhookSubscriptionId"/> is set.
/// </summary>
public sealed class StravaWebhookService(ExportDbContext storage, ExportConnectionService connections, IOptions<StravaOptions> options,
    TimeProvider time)
{
    /// <summary>Whether the callback URL's key is the webhook verify token (compared in constant time).</summary>
    public bool Accepts(string? key) =>
        !string.IsNullOrEmpty(options.Value.WebhookVerifyToken) && key is not null
        && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(options.Value.WebhookVerifyToken));

    public string? Verify(string? mode, string? verifyToken, string? challenge) =>
        mode == "subscribe" && !string.IsNullOrEmpty(options.Value.WebhookVerifyToken) && verifyToken == options.Value.WebhookVerifyToken
            && !string.IsNullOrEmpty(challenge)
            ? challenge
            : null;

    public async Task HandleAsync(StravaWebhookEvent push, CancellationToken cancellationToken)
    {
        // A managed subscription can be replaced (new ID), so the static filter applies only to a hand-made one.
        if (!options.Value.ManageWebhookSubscription && options.Value.WebhookSubscriptionId is { } subscription
            && push.SubscriptionId != subscription) return;
        if (push.OwnerId is not { } owner) return;
        var athlete = owner.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (push.ObjectType == "athlete" && push.Updates?.TryGetValue("authorized", out var authorized) == true
            && authorized.ValueKind == JsonValueKind.String && authorized.GetString() == "false")
        {
            var users = await storage.Connections.AsNoTracking()
                .Where(c => c.Provider == ExportProviders.Strava && c.RemoteAccountId == athlete).Select(c => c.UserId).ToListAsync(cancellationToken);
            foreach (var user in users)
            {
                // Same lock as reconnect and the worker; a rider who reconnected another athlete meanwhile keeps the new grant.
                await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
                // Skip a connection someone else holds: the worker or a reconnect will find out about a real revoke.
                if (await connections.LockAsync(user, ExportProviders.Strava, skipLocked: true, cancellationToken) is { } connection
                    && connection.RemoteAccountId == athlete
                    && await connections.ConfirmRevokedAsync(connection, cancellationToken))
                    await connections.RemoveAsync(connection, "Strava access was revoked.", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
        }
        else if (push is { ObjectType: "activity", AspectType: "delete", ObjectId: { } activity })
        {
            var id = activity.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var owners = storage.Connections.Where(c => c.Provider == ExportProviders.Strava && c.RemoteAccountId == athlete).Select(c => c.UserId);
            var jobs = await storage.Jobs.Where(j => j.Provider == ExportProviders.Strava && j.RemoteActivityId == id && owners.Contains(j.UserId))
                .ToListAsync(cancellationToken);
            foreach (var job in jobs)
            {
                job.Status = ExportJobStatus.Deleted;
                job.UpdatedAt = time.GetUtcNow().UtcDateTime;
            }
            await storage.SaveChangesAsync(cancellationToken);
        }
    }
}
