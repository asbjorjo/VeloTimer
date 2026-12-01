using System.Linq.Expressions;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Facility filters on rows that store <see cref="StatisticsFacility.Key"/> and have no facility navigation (the
/// trigger-kept rollups): the UUIDs become a key subquery, so the rollup's own key columns are compared.
/// </summary>
internal static class StatisticsKeyFilters
{
    internal static IQueryable<T> InFacilities<T>(this IQueryable<T> rows, StatisticsDbContext storage, Guid? facilityId,
        FacilityScope facilities, Expression<Func<T, short>> facilityKey)
    {
        if (facilityId is { } facility) rows = rows.Where(Contains(facilityKey, FacilityKeys(storage, [facility])));
        if (facilities.Visible is { } visible) rows = rows.Where(Contains(facilityKey, FacilityKeys(storage, visible)));
        return rows;
    }

    private static IQueryable<short> FacilityKeys(StatisticsDbContext storage, IReadOnlyCollection<Guid> ids) =>
        storage.Set<StatisticsFacility>().Where(f => ids.Contains(f.Id)).Select(f => f.Key);

    private static Expression<Func<T, bool>> Contains<T>(Expression<Func<T, short>> key, IQueryable<short> keys) =>
        Expression.Lambda<Func<T, bool>>(
            Expression.Call(typeof(Queryable), nameof(Queryable.Contains), [typeof(short)],
                Expression.Constant(keys), key.Body),
            key.Parameters);
}
