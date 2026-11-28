# TimescaleDB for loop status history

## Answer

No. TimescaleDB would not help with the loop status buckets on the database we actually run on. Keep the hand-written 5-minute rollup ([loop health plan](../loop-health-plan.md)).

Researched 2026-11-28 against `v2` at commit `a5e65a3d`.

## What we run

The VeloTimer database is UpCloud managed PostgreSQL. UpCloud lists `timescaledb` as a supported extension[^upcloud-ext], but publishes no version or edition. The owner checked the live database on 2026-11-28:

```text
velotimedb=> SHOW timescaledb.license;
 timescaledb.license
---------------------
 apache

velotimedb=> SELECT default_version FROM pg_available_extensions WHERE name = 'timescaledb';
 default_version
-----------------
 2.30.2
```

So the available build is **TimescaleDB 2.30.2, Apache-only edition**. That matches the evidence that UpCloud's managed PostgreSQL is Aiven-based: its extension list includes Aiven tooling (`aiven_extras`, `pglookout`, `pg_service_to_fork_from`)[^upcloud-ext], and Aiven states that its hosted TimescaleDB runs under the `ApacheOnly` license, because the Timescale License forbids offering those features as a database service[^aiven-tsdb].

## What the loop status buckets need, and what the Apache edition gives

Current design (`src/Module.Timing`):

- `loop_status` (`LoopStatusSample`) keeps every raw sample indefinitely, at about one sample per 5 s, or roughly 6M rows per loop per year. It has a UUID primary key and a unique natural key on (timing point, time), used with `ON CONFLICT DO NOTHING` for replay safety.
- `LoopStatusRollup` holds mergeable 5-minute aggregates (sums, counts, min/max), upserted in the same transaction as each newly inserted sample. Coarser buckets are aggregated from these rows at read time.

| TimescaleDB feature | Would help with | Apache edition |
|---|---|---|
| Continuous aggregates | Replacing the rollup table and its upsert | Not available |
| Native compression (columnstore) | Raw sample storage, the biggest potential win | Not available |
| Retention / refresh policies, background jobs | Dropping or archiving old raw samples | Not available |
| `time_bucket_gapfill` | Gap-filled chart series | Not available |
| Hypertables (chunked by time) | Cheap time-range drops, smaller indexes per chunk | Available |
| `time_bucket()` | Bucketing in queries | Available (the rollup already computes buckets) |
| `drop_chunks()` called manually | Retention | Available, but raw samples are kept indefinitely by decision |

What is left in the Apache edition is roughly what native PostgreSQL partitioning offers, and adopting it would still cost:

- Hypertable unique indexes must include the time column. The natural key already does, but the UUID primary key on `loop_status` would have to change.
- EF Core migrations would need raw SQL for `CREATE EXTENSION` and `create_hypertable`, and the model snapshot would not describe the hypertable.
- Tests that run on SQLite could no longer exercise the storage shape. Only `LoopStatusPostgreSqlTests` uses real PostgreSQL today.
- One more extension to keep compatible across UpCloud PostgreSQL major-version upgrades.

## If raw sample volume becomes a problem

Without TimescaleDB, plain PostgreSQL covers the useful part:

- Range-partition `loop_status` by month on `Time` (the natural key already includes it), with pg_partman if UpCloud offers it, or a small scheduled job.
- Use a BRIN index on `Time` for range scans over append-mostly data.
- Detach and archive or drop old partitions, if the "keep raw samples indefinitely" decision is ever revisited. The rollup keeps the long-term history either way.

## When to look again

Revisit if the database moves to a host offering the Community (Timescale License) edition, for example Timescale's own cloud or self-hosted PostgreSQL. Check with `SHOW timescaledb.license;`: `timescale` means compression, continuous aggregates and policies are available.

[^upcloud-ext]: UpCloud, [Managed PostgreSQL supported extensions](https://upcloud.com/docs/products/managed-postgresql/features/supported-extensions/), read 2026-11-28.
[^aiven-tsdb]: Aiven, [TimescaleDB on Aiven for PostgreSQL](https://aiven.io/docs/products/postgresql/concepts/timescaledb), read 2026-11-28.
