namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// Disk use of the shared PostgreSQL database for capacity checks: the database total and every table in an
/// application schema, largest first. Sizes are bytes as PostgreSQL reports them (pg_total_relation_size,
/// pg_relation_size, pg_indexes_size); rows are the planner's estimate (reltuples, -1 before the first ANALYZE).
/// </summary>
public sealed record DatabaseStorageDTO(long DatabaseBytes, IReadOnlyList<DatabaseTableSizeDTO> Tables);

/// <summary>One table: total = heap + indexes + TOAST. Indexes are largest first.</summary>
public sealed record DatabaseTableSizeDTO(string Schema, string Table, long TotalBytes, long HeapBytes, long IndexBytes,
    long ToastBytes, long EstimatedRows, IReadOnlyList<DatabaseIndexSizeDTO> Indexes);

public sealed record DatabaseIndexSizeDTO(string Name, long Bytes);
