using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>Transaction-scoped PostgreSQL advisory locks shared by every writer of derived Statistics rows.</summary>
public static class StatisticsLocks
{
    /// <summary>Serializes recomputes and manual decisions for one transponder across replicas.</summary>
    public static Task LockTransponderAsync(StatisticsDbContext storage, Guid transponderId, CancellationToken cancellationToken) =>
        AdvisoryLockAsync(storage, $"statistics-transponder:{transponderId:D}", cancellationToken);

    /// <summary>
    /// Takes the transponder lock only if it is free right now. A worker that finds it held (another replica is
    /// recomputing that transponder, which can take minutes for a full history) moves on instead of waiting.
    /// </summary>
    public static Task<bool> TryLockTransponderAsync(StatisticsDbContext storage, Guid transponderId,
        CancellationToken cancellationToken) =>
        TryAdvisoryLockAsync(storage, $"statistics-transponder:{transponderId:D}", cancellationToken);

    /// <summary>
    /// Takes an owner profile's lock only if it is free right now. Every writer of an owner's derived rows (entries,
    /// sessions, and the per-owner totals and hourly rollups the entry triggers upsert) holds it, so a recompute of
    /// another transponder of the same owner would otherwise wait for the whole of a long recompute.
    /// </summary>
    public static Task<bool> TryLockProfileAsync(StatisticsDbContext storage, Guid ownerId, CancellationToken cancellationToken) =>
        TryAdvisoryLockAsync(storage, ProfileKey(ownerId), cancellationToken);

    /// <summary>The advisory lock key of an owner's profile, shared by the API's profile creation and the processor.</summary>
    public static string ProfileKey(Guid ownerId) => $"statistics-profile:{ownerId:D}";

    private static async Task<bool> TryAdvisoryLockAsync(StatisticsDbContext storage, string key, CancellationToken cancellationToken)
    {
        if (!storage.Database.IsNpgsql()) return true;
        return (await storage.Database.SqlQuery<bool>(
            $"""SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS "Value" """).ToListAsync(cancellationToken)).Single();
    }

    public static async Task AdvisoryLockAsync(StatisticsDbContext storage, string key, CancellationToken cancellationToken)
    {
        if (storage.Database.IsNpgsql())
            await storage.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }
}
