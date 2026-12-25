# Statistics

The public results view and Hall of Fame. Operations are in the [statistics runbook](../statistics-operations-runbook.md).

## Public filtered statistics

The public Statistics results view uses `/statistics/{facilityId}/{itemId}/{configurationId}`.
The initial `/statistics` selection is the first alphabetical facility, item named
`Lap`, and first eligible configuration (stable ID tie-breakers). The existing
best-times homepage remains separate and unchanged.

Each row is an individual recorded result with public profile name, elapsed duration
and average speed in **km/h**. Private profiles and entries without a linked profile
are excluded in the Statistics database on every request; result responses are no-store.
Simple configurations resolve their two coursepoints to the same facility; Multi
configurations inherit their Simple parent's points. Discovery does not require results.
Each results request validates only its selected configuration/item and, for Multi,
the Simple parent and its item. It resolves each distinct selected endpoint's facility
once, without fetching coursepoint names or depending on unrelated discovery options.
Unavailable defaults, invalid explicit selections, legacy references and upstream failures
are explicit states rather than silent fallback.

Name search is a trimmed, case-insensitive **literal substring**. Optional minimum/
maximum duration and speed bounds are inclusive, nonnegative and ordered. Duration
filters use invariant `hh:mm:ss.fff`, or `d.hh:mm:ss.fff` beyond 24 hours; speed bounds
use finite invariant km/h numbers. Speed bounds compare against the same unrounded
`stored speed * 3.6` km/h value returned in each row, so round-tripped result speeds
remain included at either equal bound. Filtering, newest-first sorting and composite
completion-timestamp/UUID keyset paging execute in PostgreSQL. Pages contain 25 results,
Previous/Next cursors and no total count; no numbered offsets or client-side table paging.

Example shareable URL (replace the selection IDs with discovery IDs):

```text
/statistics/00000000-0000-0000-0000-000000000001/00000000-0000-0000-0000-000000000002/00000000-0000-0000-0000-000000000003?name=Alice&minTime=00%3A00%3A20.000&maxTime=00%3A01%3A00.000&minSpeed=20&maxSpeed=60
```

`GET /api/statistics/public/discovery` is anonymous on the API and browser BFF.
`GET /api/statistics/public/results` and the All results pages (`/results/...`) need a signed-in user (any
account; 401 otherwise, and the pages redirect to sign-in). Results require `facilityId`, `itemId` and
`configurationId`; the other filter keys match the example. Paging adds URL-encoded
`cursor=<UTC O timestamp>|<entry UUID>` and `direction=next` or `previous`. Preserve
all timestamp fractional digits and reset pagination when applying filters/selections.
Invalid/malformed queries return 400; Facilities dependency failures return explicit
502/503 errors. Existing admin routes remain authorized.

See [the public API contract and PostgreSQL query handoff](../../api/statistics-public-contract.md)
for exact DTOs, cursor encoding, Simple/Multi eligibility and index prerequisites.

### Statistics database deployment

The `statistics_public_indexes` migration adds a selection/keyset B-tree and a partial
public-profile name trigram GIN index to the **Statistics-owned database** only.

- PostgreSQL must provide `pg_trgm` installed in the **`public` schema**, or the
  migration role must have permission to install it there. Verify database/schema
  privileges, target-table ownership or equivalent index creation/drop authority,
  and that `gin_trgm_ops` resolves on the deployment search path. An extension already
  installed in another schema needs an approved prerequisite resolution:
  `CREATE EXTENSION IF NOT EXISTS` does not relocate it.
- The EF migration uses `CREATE INDEX CONCURRENTLY` with transaction suppression.
  Use the existing migration worker or an executor supporting nontransactional
  statements; **do not wrap the migration/script in an enclosing transaction**.
  Rollback (`Down`) drops the two indexes concurrently outside transactions and
  deliberately **retains `pg_trgm`**, which may have other dependants.
- Concurrent builds are not atomic. After a failed/cancelled build or migration-worker
  retry failure, **do not blindly retry**: inspect migration history and both indexes'
  `pg_index` validity/readiness flags. A build may leave an invalid index, or a valid
  index before history is recorded. If this migration remains pending, obtain operator
  approval for targeted concurrent cleanup of only its remnants before retrying:
  `statistics.ix_stats_profile_public_name_trgm` and
  `statistics.ix_statistics_entry_facility_item_config_time_end_id`.
  Cleanup must run outside a transaction; never remove unrelated indexes or add
  `IF NOT EXISTS` to the build to silently accept an invalid index.
- Check disk headroom, replication impact, long-lived transactions and statement
  timeouts before deployment. Concurrent DDL can still wait and consumes resources;
  these indexes add storage and write costs.

Isolated PostgreSQL validation used 1.2 million synthetic results with a warm local
cache and demonstrated ordered/keyset B-tree scans and reduced work for selective
trigram searches. This is **not a production performance guarantee**: short/broad name
terms may bypass GIN, and duration/speed bounds remain residual filters. Real writer
load, cancellation and replication behavior require deployment-specific validation.
Integrated API/browser verification remains a separate gate, not implied by compilation.

## Hall of Fame

The anonymous `/hall-of-fame` page, linked in navigation, has six fixed tabs:
Lap, 200m, 1000m, 3000m, 4000m, and Lap count. Rankings are all-time and global
by default; the facility selector filters entries before ranking. Tab and facility
selection are stored in the URL, so refresh, bookmarks, and browser history restore
the view (for example `/hall-of-fame?tab=1000m`). Repeated component parameter
updates for the same URL reuse the in-flight or displayed result instead of
issuing duplicate leaderboard requests; Retry explicitly reloads that view.

Timed tables show up to ten public profiles, with one personal best per profile
across linked transponders and configurations. Rows contain profile name, time,
speed, and the winning result's facility. Only valid entries linked to currently
public profiles qualify. Equal durations use earliest completion, then entry ID.

Gender and Age group selectors narrow every tab to riders who set those details
under Account → Privacy (`/hall-of-fame?gender=Female&ageGroup=40-49`). An age
group counts each result at the rider's race age in the year it was ridden; see
[docs/ranking-groups-plan.md](../ranking-groups-plan.md).

Lap count aggregates valid completed **Lap statistics entries**, not raw passings
or overlapping distance-event results. Rows show profile name, lap count, and
total distance, without facility names. Distance is count multiplied by the
**current** Lap definition's distance; changing that definition changes displayed
historical totals. Equal counts have a stable internal profile-identity tie-break.
All tables stop at ten rows, even for ties.

Fixed table headers and ten reserved rows use MudSkeleton while loading to
minimize layout shifts, including when fewer results arrive. Loading, no eligible
results, missing definitions, and retryable errors are distinct states.
The existing item names `Lap`, `200m`, `1000m`, `3000m`, and `4000m` define the
categories; there is no Hall of Fame administration editor.

The Statistics API and browser BFF expose
`GET /api/statistics/hall-of-fame?category=lap&facilityId=...`, with `category`
one of `lap`, `200m`, `1000m`, `3000m`, `4000m`, or `laps`.
Facility is optional. The new API uses metres and metres per second; the UI
formats values using locale and display preferences. Existing statistics endpoints
retain their contracts. See the [public API contract](../../api/statistics-public-contract.md).

The Today page ranks today's public riders by lap count or distance through the anonymous BFF route
`GET /api/statistics/lap-totals?from=...&facilityId=...&measure=laps|distance&limit=...`
(facility optional), which forwards to the Statistics lap-totals query for that facility or
`/api/statistics/public/lap-totals` across all facilities. Today's best results and activity summary are also read with
an open end. Windows running up to now are reused for `Statistics:PublicLiveTotalsCacheSeconds` (default 15) by lap
totals, best results and activity, so every open Today page shares one query per interval. The BFF also caches the
statistics item distances it uses to order best results (30 s, evicted by definition edits).
