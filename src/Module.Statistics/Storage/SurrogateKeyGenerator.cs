using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace VeloTime.Module.Statistics.Storage;

/// <summary>
/// Client-side surrogate keys for providers without identity columns on non-primary keys (SQLite in tests): the
/// largest stored or tracked key plus one. PostgreSQL uses identity columns instead.
/// </summary>
internal sealed class SurrogateKeyGenerator<TEntity, TKey> : ValueGenerator<TKey>
    where TEntity : class
    where TKey : struct
{
    public override bool GeneratesTemporaryValues => false;

    public override TKey Next(EntityEntry entry)
    {
        var context = entry.Context;
        var stored = Convert.ToInt32(context.Set<TEntity>().AsNoTracking()
            .Select(e => EF.Property<TKey>(e, "Key")).OrderByDescending(k => k).FirstOrDefault());
        var tracked = context.ChangeTracker.Entries<TEntity>()
            .Select(e => Convert.ToInt32(e.Property("Key").CurrentValue))
            .DefaultIfEmpty(0).Max();
        return (TKey)Convert.ChangeType(Math.Max(stored, tracked) + 1, typeof(TKey));
    }
}
