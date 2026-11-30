using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>
/// "Transponders seen here" (docs/access-control-plan.md use case 4): transponders read at a facility's timing points in
/// a window. A passing belongs to the facility its installation was assigned to at the passing's own time, so moving an
/// installation does not move its history. One grouped query over <c>timing.passing</c>; it needs PostgreSQL.
/// </summary>
public class TranspondersSeenService(TimingDbContext storage)
{
    public const int MaxTransponders = 500;
    public const int DefaultDays = 7;
    public const int MaxDays = 30;

    /// <summary>Up to <see cref="MaxTransponders"/> transponders seen at the facility in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), newest first.</summary>
    public async Task<IReadOnlyList<TransponderSeenDTO>> ListAsync(Guid facilityId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc) throw new ArgumentException("The window must be given in UTC.");
        if (fromUtc >= toUtc) throw new ArgumentException("The window must start before it ends.");
        if (!storage.Database.IsNpgsql()) throw new NotSupportedException("Transponders seen needs PostgreSQL (DISTINCT ON).");

        // Driven by ix_passing_time over the window; the assignment join keeps passings made while the installation
        // served this facility. The owner is the ownership interval containing the last passing.
        var rows = await storage.Database.SqlQuery<SeenRow>($"""
            WITH seen AS (
                SELECT p.transponder_id, p.time, p.strength, p.hits, p.low_strength, p.low_hits
                FROM timing.passing p
                JOIN timing.installation_facility_assignment a ON a.installation_id = p.installation_id
                WHERE a.facility_id = {facilityId}
                  AND p.time >= {fromUtc} AND p.time < {toUtc}
                  AND (a.valid_from_utc IS NULL OR a.valid_from_utc <= p.time)
                  AND (a.valid_to_utc IS NULL OR p.time < a.valid_to_utc)
            ),
            grouped AS (
                SELECT transponder_id,
                       max(time) AS last_seen,
                       count(*)::int AS passings,
                       count(*) FILTER (WHERE low_strength)::int AS low_strength_passings,
                       count(*) FILTER (WHERE low_hits)::int AS low_hits_passings,
                       avg(strength)::double precision AS average_strength,
                       avg(hits)::double precision AS average_hits
                FROM seen
                GROUP BY transponder_id
                ORDER BY max(time) DESC, transponder_id
                LIMIT {MaxTransponders}
            ),
            latest AS (
                SELECT DISTINCT ON (s.transponder_id) s.transponder_id, s.strength AS last_strength, s.hits AS last_hits
                FROM seen s
                JOIN grouped g ON g.transponder_id = s.transponder_id AND s.time = g.last_seen
                ORDER BY s.transponder_id, s.strength DESC NULLS LAST
            )
            SELECT g.transponder_id, g.last_seen, g.passings, g.low_strength_passings, g.low_hits_passings,
                   l.last_strength, g.average_strength, l.last_hits, g.average_hits,
                   (SELECT o.owner_id FROM timing.transponder_owner o
                    WHERE o.transponder_id = g.transponder_id AND o.owned_from <= g.last_seen
                      AND (o.owned_to IS NULL OR o.owned_to > g.last_seen)
                    ORDER BY o.owned_from DESC
                    LIMIT 1) AS owner_user_id
            FROM grouped g
            JOIN latest l ON l.transponder_id = g.transponder_id
            ORDER BY g.last_seen DESC, g.transponder_id
            """).ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];

        var ids = rows.Select(r => r.TransponderId).ToList();
        var transponders = (await storage.Set<Transponder>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(cancellationToken))
            .ToDictionary(t => t.Id);
        return rows.Where(r => transponders.ContainsKey(r.TransponderId)).Select(r =>
        {
            var t = transponders[r.TransponderId];
            return new TransponderSeenDTO(t.Id, t.Type.ToString(), t.SystemId, t.DisplayCode, t.Label,
                new DateTimeOffset(DateTime.SpecifyKind(r.LastSeen, DateTimeKind.Utc), TimeSpan.Zero), r.Passings,
                r.LowStrengthPassings, r.LowHitsPassings, r.LastStrength, r.AverageStrength, r.LastHits, r.AverageHits, r.OwnerUserId);
        }).ToList();
    }

    private sealed class SeenRow
    {
        public Guid TransponderId { get; init; }
        public DateTime LastSeen { get; init; }
        public int Passings { get; init; }
        public int LowStrengthPassings { get; init; }
        public int LowHitsPassings { get; init; }
        public double? LastStrength { get; init; }
        public double? AverageStrength { get; init; }
        public int? LastHits { get; init; }
        public double? AverageHits { get; init; }
        public Guid? OwnerUserId { get; init; }
    }
}
