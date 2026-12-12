using System.Net.Sockets;
using Npgsql;
using NpgsqlTypes;
using VeloTime.Agent.Replay;

namespace VeloTime.Agent.Legacy;

/// <summary>
/// Reads the v1 schema (<c>velotimer</c>, snake_case, as on the <c>master</c> branch) with plain SQL. Read-only: the
/// agent never writes to the v1 database.
/// </summary>
internal sealed class NpgsqlLegacyPassingStore(Func<NpgsqlDataSource> openDataSource) : ILegacyPassingStore
{
    private readonly Lazy<NpgsqlDataSource> source = new(openDataSource);

    public NpgsqlLegacyPassingStore(NpgsqlDataSource dataSource) : this(() => dataSource)
    {
    }

    private NpgsqlDataSource dataSource => source.Value;

    private const string TrackSql = """
        SELECT t.id, t.name, t.slug,
               (SELECT min(p.time) FROM velotimer.passing p
                  JOIN velotimer.timing_loop l ON l.id = p.loop_id
                 WHERE l.track_id = t.id) AS oldest
          FROM velotimer.track t
         WHERE t.slug = @slug
        """;

    private const string LoopsSql = """
        SELECT l.loop_id, l.description, l.distance
          FROM velotimer.timing_loop l
         WHERE l.track_id = @track
         ORDER BY l.loop_id
        """;

    // Keyset paging on (time, id) uses the index on passing.time and returns rows in time order, which lets an
    // interrupted replay resume from its checkpoint.
    private const string PageSql = """
        SELECT p.id, p.time, tr.timing_system, tr.system_id, l.loop_id
          FROM velotimer.passing p
          JOIN velotimer.timing_loop l ON l.id = p.loop_id
          JOIN velotimer.track t ON t.id = l.track_id
          JOIN velotimer.transponder tr ON tr.id = p.transponder_id
         WHERE t.slug = @slug
           AND p.time >= @from AND p.time < @to
           AND (@loops::integer[] IS NULL OR l.loop_id = ANY(@loops))
           AND (@after_time::timestamptz IS NULL OR (p.time, p.id) > (@after_time, @after_id))
         ORDER BY p.time, p.id
         LIMIT @limit
        """;

    public Task<LegacyTrack?> ReadTrackAsync(string trackSlug, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            long trackId;
            string name, slug;
            DateTime? oldest;
            await using (var command = new NpgsqlCommand(TrackSql, connection))
            {
                command.Parameters.AddWithValue("slug", trackSlug);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return null;
                trackId = reader.GetInt64(0);
                name = reader.GetString(1);
                slug = reader.GetString(2);
                oldest = reader.IsDBNull(3) ? null : AsUtc(reader.GetDateTime(3));
            }

            var loops = new List<LegacyLoop>();
            await using (var command = new NpgsqlCommand(LoopsSql, connection))
            {
                command.Parameters.AddWithValue("track", trackId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    loops.Add(new LegacyLoop(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetDouble(2)));
            }
            return new LegacyTrack(slug, name, loops, oldest);
        });

    public Task<IReadOnlyList<LegacyPassingRow>> ReadPageAsync(string trackSlug, DateTime fromUtc, DateTime toUtc,
        IReadOnlyCollection<int>? loopIds, LegacyKeyset? after, int limit, CancellationToken cancellationToken) =>
        GuardAsync<IReadOnlyList<LegacyPassingRow>>(async () =>
        {
            await using var command = dataSource.CreateCommand(PageSql);
            command.Parameters.AddWithValue("slug", trackSlug);
            command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.TimestampTz) { Value = AsUtc(fromUtc) });
            command.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.TimestampTz) { Value = AsUtc(toUtc) });
            command.Parameters.Add(new NpgsqlParameter("loops", NpgsqlDbType.Array | NpgsqlDbType.Integer)
            {
                Value = loopIds is { Count: > 0 } ? loopIds.ToArray() : DBNull.Value
            });
            command.Parameters.Add(new NpgsqlParameter("after_time", NpgsqlDbType.TimestampTz)
            {
                Value = after is { } a ? AsUtc(a.TimeUtc) : DBNull.Value
            });
            command.Parameters.Add(new NpgsqlParameter("after_id", NpgsqlDbType.Bigint) { Value = after?.Id ?? 0L });
            command.Parameters.AddWithValue("limit", limit);

            var rows = new List<LegacyPassingRow>(limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new LegacyPassingRow(reader.GetInt64(0), AsUtc(reader.GetDateTime(1)), reader.GetString(2),
                    reader.GetString(3), reader.GetInt32(4)));
            return rows;
        });

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    // Connection failures become SourceUnavailable, so the admin knows to retry; SQL errors stay generic failures.
    private static async Task<T> GuardAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            throw new PassingReplaySourceUnavailableException("The VeloTimer v1 database is not reachable.", exception);
        }
    }

    internal static bool IsUnavailable(Exception exception) => exception switch
    {
        PostgresException => false,
        NpgsqlException npgsql => npgsql.IsTransient || npgsql.InnerException is SocketException or TimeoutException or IOException,
        SocketException or TimeoutException => true,
        _ => false
    };
}
