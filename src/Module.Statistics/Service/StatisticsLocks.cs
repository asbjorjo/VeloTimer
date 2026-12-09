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
    public static async Task<bool> TryLockTransponderAsync(StatisticsDbContext storage, Guid transponderId,
        CancellationToken cancellationToken)
    {
        if (!storage.Database.IsNpgsql()) return true;
        var key = $"statistics-transponder:{transponderId:D}";
        return (await storage.Database.SqlQuery<bool>(
            $"""SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS "Value" """).ToListAsync(cancellationToken)).Single();
    }

    public static async Task AdvisoryLockAsync(StatisticsDbContext storage, string key, CancellationToken cancellationToken)
    {
        if (storage.Database.IsNpgsql())
            await storage.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }
}
