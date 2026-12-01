using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Read-only database size report for capacity planning (statistics data model review, 2026-12-01). It reads only
/// catalog metadata (sizes and planner row estimates), never another module's rows, so every application schema of the
/// shared database is listed. PostgreSQL only: other providers answer 404.
/// </summary>
internal static class AdminStorageEndpoints
{
    internal static void MapAdminStorageEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/admin/storage", GetStorage)
            .RequireAuthorization(AccessPolicies.Statistics)
            .WithTags(["StatisticsStorage"])
            .WithName("GetDatabaseStorage")
            .WithSummary("Get the database size and the size of every application table and index, in bytes")
            .WithDescription("Tables are largest first; total = heap + indexes + TOAST. Rows are planner estimates (-1 before the first ANALYZE). Responses are no-store.")
            .Produces<DatabaseStorageDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    private const string TablesSql = """
        SELECT n.nspname AS schema, c.relname AS table, c.oid::bigint AS oid,
               pg_total_relation_size(c.oid) AS total_bytes, pg_relation_size(c.oid) AS heap_bytes,
               pg_indexes_size(c.oid) AS index_bytes,
               COALESCE(pg_total_relation_size(NULLIF(c.reltoastrelid, 0)), 0) AS toast_bytes,
               c.reltuples::bigint AS estimated_rows
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'm')
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
        """;

    private const string IndexesSql = """
        SELECT i.indrelid::bigint AS table_oid, ic.relname AS name, pg_relation_size(i.indexrelid) AS bytes
        FROM pg_index i
        JOIN pg_class ic ON ic.oid = i.indexrelid
        JOIN pg_class c ON c.oid = i.indrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
        """;

    private static async Task<Results<Ok<DatabaseStorageDTO>, NotFound>> GetStorage(HttpContext http, StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!storage.Database.IsNpgsql()) return TypedResults.NotFound();
        var database = await storage.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"")
            .SingleAsync(cancellationToken);
        var tables = await storage.Database.SqlQueryRaw<TableRow>(TablesSql).ToListAsync(cancellationToken);
        var indexes = (await storage.Database.SqlQueryRaw<IndexRow>(IndexesSql).ToListAsync(cancellationToken))
            .ToLookup(index => index.TableOid);
        return TypedResults.Ok(new DatabaseStorageDTO(database, tables
            .OrderByDescending(table => table.TotalBytes).ThenBy(table => table.Schema, StringComparer.Ordinal)
            .ThenBy(table => table.Table, StringComparer.Ordinal)
            .Select(table => new DatabaseTableSizeDTO(table.Schema, table.Table, table.TotalBytes, table.HeapBytes,
                table.IndexBytes, table.ToastBytes, table.EstimatedRows,
                indexes[table.Oid].OrderByDescending(index => index.Bytes).ThenBy(index => index.Name, StringComparer.Ordinal)
                    .Select(index => new DatabaseIndexSizeDTO(index.Name, index.Bytes)).ToList()))
            .ToList()));
    }

    // SqlQueryRaw maps snake_case columns (the context's naming convention) to these properties.
    private sealed class TableRow
    {
        public string Schema { get; init; } = "";
        public string Table { get; init; } = "";
        public long Oid { get; init; }
        public long TotalBytes { get; init; }
        public long HeapBytes { get; init; }
        public long IndexBytes { get; init; }
        public long ToastBytes { get; init; }
        public long EstimatedRows { get; init; }
    }

    private sealed class IndexRow
    {
        public long TableOid { get; init; }
        public string Name { get; init; } = "";
        public long Bytes { get; init; }
    }
}
