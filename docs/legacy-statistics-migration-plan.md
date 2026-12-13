# Plan: migrate legacy (v1) statistics by replaying v1 passings

Status: **superseded 2026-12-13, not run.** The X2 timing server at Sola Arena holds passing history back to the
facility's opening, so the X2 agent's `Source` replays cover v1's history and the legacy agent is no longer needed. The
`Agent.Legacy` project, its image, the `velotime-agent-legacy` chart and the Docker Compose deployment were removed;
this plan is kept as a record. (Before: approved 2026-11-28, phase 2 implemented.)
Replaces the earlier `docs/passing-migration-plan.md` (2026-11-01, deleted with this plan), which predates the replay-safe statistics pipeline and the
replay control plane and solved problems that no longer exist (sample boundaries, maintenance windows, non-idempotent
statistics).

## Summary

Treat every row in v1 `velotimer.passing` as a raw hardware passing and send it through Timing like any other
passing. v2 Statistics then rebuilds samples and entries from those facts with v2 rules. Nothing derived in v1 is
copied.

The refinement: build the migration agent as a **normal agent whose "decoder" is the legacy database**. It
implements `IPassingReplaySource` over `velotimer.passing`, advertises a `Source` replay capability, and the admin
runs the migration from the existing **Replay passings** dialog. That reuses everything Phases 1 to 3 of the passing
replay plan built or will build: request tracking, per-request Read/Published and Timing
Recorded/Duplicate/Conflict/Rejected counters, chunking with outbox back-pressure, resume after restart, and
idempotent re-runs. The migration needs no new ingestion path, no new Timing code and no Statistics change.

## What v1 has (master)

| Table (schema `velotimer`) | Content | Use in v2 |
|---|---|---|
| `passing` | `id` bigint, `time` timestamptz (UTC), `source_id` text (v1 Service Bus MessageId), `transponder_id`, `loop_id`. Unique on (`time`, `transponder_id`, `loop_id`). | **Migrate** (replay). |
| `transponder` | `system_id` (numeric MYLAPS chip ID as text), `timing_system` (only `Mylaps_X2`), `label`. | Map to v2 type `ProChip` with the same numeric ID. Timing auto-registers transponders on first passing. |
| `timing_loop` / `track` | One track, `sola-arena`, 250 m. Five loops: 0 Finish (250 m), 1 200m (50 m), 2 100m (150 m), 3 Red (235 m), 4 Green (110 m). | Loop ID as string becomes the timing point system ID; description becomes its name. |
| `track_segment`, `track_sector`, `track_layout`, `*_passing` | Derived per passing in v1 `PassingService`. | **Do not migrate.** |
| `statistics_item`, `track_statistics_item`, `transponder_statistics_item` | Items Runde, 200m, 250m, 500m, 750m, 1000m, 1500m, 2000m, 3000m, 4000m, and v1's computed results. | **Do not migrate** results. Configure the items by hand in v2 if missing. Use v1 results only as a reconciliation check. |
| `rider`, `transponder_ownership` (+ identity DB) | Riders, user accounts, dated ownership. | **Already handled by `Users.Migration`** (Keycloak users, Statistics profiles, Timing ownership). Not part of this work. |

v1 computed statistics with different rules (strictly consecutive loops, active layouts only, no session gap, no
dated thresholds), so v2 results will differ. That is intended: one set of rules for all history.

## Design

### 1. The legacy agent

New project `agent/src/Agent.Legacy` (`VeloTime.Agent.Legacy`), in this solution because it reads a database we own and
is used once. It calls `ConfigureAgent("VeloTimerV1")` and adds:

- **`LegacyPassingSource : IPassingReplaySource`.** Reads v1 with a minimal no-tracking EF model (or Dapper),
  filtered to the configured track slug, keyset paged by (`time`, `id`). Maps each row to an agent `Passing`:
  - `TransponderType = "ProChip"` (rows with any other timing system are yielded as `PassingReplayItem.Reject`, so
    they show as "rejected by the agent"; v1 has only X2).
  - `TransponderId = transponder.system_id` unchanged.
  - `LoopId = timing_loop.loop_id` as an invariant string.
  - `Time` = v1 `time` as UTC; Timing truncates to 1 µs anyway.
  - `LowBattery`, `LowStrength`, `LowHits` false; `Strength`, `Hits` null (v1 never stored them).
  - `HardwarePassingId = passing.id` for tracing.
  - `Id = PassingId.Create("VeloTimerV1", trackSlug, loopId, transponderSystemId, timeTicksUtc)`: canonical
    fields covered by v1's unique key, so IDs survive a dump and restore and never depend on row IDs.
- **`ReadsInTimeOrder = true`**: the keyset paging by (`time`, `id`) returns passings in time order, so a long
  replay interrupted by a restart continues from its last chunk instead of starting over (passing replay Phase 3).
- **`Describe()`** returns mode `Source`, `OldestAvailableUtc = min(time)`, `MaxRange = null`,
  `SupportsLoopFilter = true`. Ranges past `Legacy:CutoverUtc` (see §3) return nothing.
- **Layout on start.** Sends one `InstallationLayoutEvent` with the five loops (ID and description) so Timing creates
  the timing points before any passing, and an admin can map them to course points first.
- **`Agent:Replay:SourceMaxDuration`** raised (for example 24 hours) or off, since one request may replay years.
- No live passing loop, no `IControlService` (pause/resume not advertised), `Agent:Replay:AgentStoreEnabled = false`.

Configuration (as first planned; since remote configuration the v1 database, track and cut-over are set in Admin,
see [Running the migration](#running-the-migration)): `ConnectionStrings:velotimerdb`, the same legacy connection `Users.Migration` uses,
`ConnectionStrings:AgentDb` (its own small agent schema for outbox and store), `VELOTIME_AGENT=velotimer-v1`,
`Legacy:TrackSlug=sola-arena`, `Legacy:CutoverUtc`.

Delivered as an Aspire resource started explicitly, and as an opt-in Helm job or deployment (`replicas: 0` by
default), like `Users.Migration`.

### 2. Its own installation, not the live agent's

The legacy agent gets its own `AgentId` and so its own Timing installation and timing points. Alternatives
considered:

| Option | Verdict |
|---|---|
| Separate installation `velotimer-v1` | **Recommended.** No clash with the live X2 agent's control subscription, capability report or last-seen. Loop IDs need no mapping to whatever the v2 X2 agent sends. All legacy facts are identifiable by installation, so a redo is "delete them and replay". Cost: map five timing points to course points once. |
| Reuse the live X2 agent's `AgentId` | Rejected. Two processes would share one control subscription and overwrite each other's capability report, and v1 loop IDs must match the new X2 agent's exactly. Its one benefit, `DuplicateObservation` catching overlap, is replaced by the cutover rule below. |
| One-shot worker that publishes straight to the bus (the 2026-11-01 plan) | Rejected. Re-creates request tracking, counters, back-pressure and resume that the replay feature now provides. |
| Insert directly into `timing.passing` and its outbox | Rejected. Bypasses transponder validation, rejection and dedupe, and crosses the service boundary. |

v2 configuration the admin sets once, before the first replay:

1. Facility "Sola Arena" exists with a course layout whose course points match the five loops.
2. Installation `velotimer-v1` assigned to that facility over [unbounded, `CutoverUtc`), and the new X2 agent's
   installation from `CutoverUtc` (see §3).
3. The five `velotimer-v1` timing points associated with their course points, unbounded.
4. Statistics items for the distances wanted (at least the v1 list), created so they apply to all history.
5. `Users.Migration` has run (it runs in the chart), so ownership exists and entries are attributed to riders on
   first compute.

### 3. Overlap and cutover

Because the two installations have different timing points, Timing cannot see that a v1 passing and a live v2
passing are the same physical event. So the rule is: **legacy covers time before `CutoverUtc`, the live X2 agent
covers time from `CutoverUtc`.** `CutoverUtc` is the moment the X2 agent stops sending to v1 and starts sending to
v2. The source enforces it, so no request can replay past it.

Owner's situation (2026-11-28): v1 is live with its own legacy agent; v2 already receives passings from the new X2
agent at the same decoder but is not in production. So both systems hold the same physical passings for the period
since the new agent started, and that period must come from one source only.

Recommended: **v1 is the source of truth until v2 goes into production**, and the split is done with the dated
installation facility assignments that already exist (Phase 4 of the replay-safe statistics plan), so nothing has to
be deleted:

- `velotimer-v1` is assigned to Sola Arena over [unbounded, `CutoverUtc`).
- The new X2 agent's installation is assigned to Sola Arena over [`CutoverUtc`, unbounded). Its earlier passings stay
  in Timing but resolve to no facility, so Statistics ignores them (they show as unresolved passings, which is
  expected and can be deleted later if wanted).
- Changing either assignment publishes `InstallationFacilityChangedV1` and Statistics recomputes the affected range
  by itself, so the cutover moment can be set or moved at any time.

Sequence:

1. Now: configure the assignments with a provisional `CutoverUtc` far in the future, replay all v1 history, and
   repeat the replay whenever wanted (re-runs are duplicates).
2. At production cutover: stop sending to v1, set the real `CutoverUtc` on both assignments and in
   `Legacy:CutoverUtc`, and replay [last replayed end, `CutoverUtc`) to catch the tail.
3. Afterwards: stop the legacy agent; keep a read-only dump of the v1 database.

Alternative: use the new agent's data from its first passing (set `CutoverUtc` there). Only sensible if the new
agent has run without gaps since then, which is unlikely for a non-production setup.

### 4. Throughput

Unknown until we count rows (§5). Likely a few million to tens of millions. Things to measure on a one-month replay
in dev before the full run:

- **Agent outbox.** It is sequenced with `PollBatchSize = 1`, which suits live traffic but may be slow for bulk.
  If needed, make it configurable (`Agent:Messaging:OutboxPollBatchSize`, default 1) and raise it only for the
  legacy agent; replay order does not matter to Timing or Statistics.
- **Replay chunking.** `Agent:Replay:ChunkSize` and `ChunkPause` defaults (200, 500 ms) cap a replay near 400
  passings per second; raise them for the legacy agent.
- **Statistics recompute.** Each recorded passing marks its transponder dirty; the worker recomputes whole sessions
  per transponder. Replaying in time order keeps dirty ranges small. If the backlog gauges show it falling far
  behind, it is fine to let it catch up after the replay; no manual recompute is needed.
- Replay by month or year rather than all history in one request, so each request's counters are easy to check and
  a failure costs little.

### 5. Preflight queries (run on the v1 database first)

- Row count per year and in total; min and max `time`.
- Count by `transponder.timing_system`; transponder `system_id`s outside the ProChip code range (Timing would
  reject those, and the replay would count them as `Rejected`).
- Tracks and loops actually present in `passing` (expect only `sola-arena`, loops 0 to 4).
- A sanity check that times are UTC: the December 2022 column change to `timestamptz` interpreted old values in the
  server's time zone. Compare the hour-of-day distribution before and after that date; a one or two hour shift
  means pre-2023 rows need correcting in the source mapping.

Results (owner, 2026-11-29):

- 15,127,851 passings from 2020-08-12 to now (v1 is live): 2020 13.6k, 2021 541k, 2022 3.02M, 2023 3.36M,
  2024 3.07M, 2025 2.79M, 2026 2.33M so far. Recent months range from 48k (July 2026) to 463k (January 2026).
- All rows are `Mylaps_X2` (673 transponders), and every `system_id` is numeric, so nothing should be rejected.
- Only `sola-arena`, loops 0 to 4, about 3M passings each.
- No time zone shift: before and after 2023 the activity ends at the same UTC hour (20:00 to 21:00) and peaks at
  17:00. Only the morning start differs, which looks like a schedule change rather than a shift. The source keeps
  v1 times as they are.
- Throughput is the open question: 15M passings is about 42 hours at 100 per second. Measure it in the dev run
  (Phase 3) with a quiet month (July 2026) and then a busy one (January 2026) before the full replay.

### 6. Reconciliation

Per replay request, from the replay history panel: `Read` = selected v1 rows, and
`Recorded + Duplicate + Conflict + Rejected = Published = Read`. First run should be all `Recorded`; a re-run all
`Duplicate`. Then:

- Timing passing count for `velotimer-v1` equals v1 rows minus rejected.
- Statistics `unresolved_passing` for that installation is empty (else a timing point is not mapped).
- For each item, compare v2 best times and entry counts per rider with v1 `transponder_statistics_item`. Expect
  differences from the rule changes; investigate only large ones.

## Phases

| Phase | Content | Depends on |
|---|---|---|
| 0 | **Done 2026-11-29.** Run preflight queries (§5, [`agent/src/Agent.Legacy/preflight.sql`](../agent/src/Agent.Legacy/preflight.sql)) and share the numbers. | Access to v1 database (the `Users.Migration` connection) |
| 1 | Passing replay Phase 3: `Source` mode in the shared agent library, with resume checkpoints. | Done (passing replay Phase 3) |
| 2 | **Done.** `Agent.Legacy` project: source, mapping, ID derivation, layout event, config, Aspire resource, Helm opt-in job, tests (mapping, ID stability, keyset paging, cutover cap, skipped systems). Make outbox batch size configurable if Phase 0 numbers call for it. | 1 |
| 3 | Dev run: configure v2 (§2), replay one month, measure throughput and recompute lag, reconcile. Tune. | 2 |
| 4 | Full replay in production by year, reconcile (§6). | 3 |
| 5 | Cutover tail replay, stop the legacy agent, archive the v1 dump. | 4 and X2 agent on v2 |

## Running the migration

What Phase 2 built, and how to use it:

- **Agent.** `agent/src/Agent.Legacy` (`ConfigureAgent("VeloTimerV1")`). `LegacyStartupWorker` reads the track, sends its
  loops as the installation layout (timing point ID = v1 loop number, name = loop description) and only then
  advertises the `Source` replay (no `MaxRange`, oldest = first v1 passing). It retries every
  `Legacy:StartupRetry` while v1 is unreachable. `LegacyPassingSource` keyset pages `velotimer.passing` by
  (`time`, `id`), `Legacy:PageSize` rows per query, and never reads at or past `Legacy:CutoverUtc`. Rows whose
  timing system is not `Mylaps_X2` are counted as rejected (`Unsupported v1 timing system ...`). A lost database
  connection fails the replay as `SourceUnavailable`.
- **Passing IDs** are `PassingId.Create("VeloTimerV1", trackSlug, loopId, chipId, timeTicksUtc)`, pinned by a test.
  Never change the agent type or the parts.
- **Settings** on the installation's Configuration tab in Admin ([remote configuration](agent-remote-configuration-plan.md)):
  section `legacy` (v1 database as a secret, `trackSlug` default `sola-arena`, `cutoverUtc`, `pageSize`,
  `startupRetry`) and the library's `agent` section. The legacy library defaults (`LegacyDefaults`, below every
  source): `Agent:Replay:AgentStoreEnabled=false`, `ChunkSize=500`, `ChunkPause=100ms`, `SourceMaxDuration=1 day`.
- **Connections:** the v1 database (read-only) from the Configuration tab, `ConnectionStrings:AgentDb` (agent store;
  the chart and AppHost use `velotimedb`, schema `agent`). In the cluster the agent enrolls with `Agent:AgentId`
  (`velotimer-v1`, set by the chart) and an "In-cluster agent" `Agent:EnrollmentCode` from the secret; see
  [agent-onboarding.md](agent-onboarding.md). AppHost runs it in static mode with `ConnectionStrings:MessageBus` and
  `Legacy__ConnectionString` set locally.
- **Local:** AppHost resource `agent-legacy`, started by hand.
- **Standalone:** [agent/deploy/agent-legacy](../agent/deploy/agent-legacy/README.md) runs the agent with Docker Compose and its own agent store database, outside the cluster.
- **Cluster:** `velotime-migration` chart, `velotime-agent-legacy.enabled=true` (off by default), with the agent
  store connection and enrollment code in secret `velotime-agent-legacy`; the cut-over is on the Configuration tab. The
  `velotimer-v1` control subscription must exist on `velotime-agent-control` if the runtime bus connection
  cannot manage topology (the development cluster declares it in its topology patch).

Steps:

1. Run `preflight.sql` against v1 and check the numbers (§5). If pre-2023 times are shifted, stop and fix the
   mapping first.
2. Deploy, run the topology job, then enable the agent. The installation `velotimer-v1` and its five timing points
   appear in Timing admin.
3. Configure v2 as in §2: facility assignments split at the provisional cutover, the five timing points associated
   with course points, statistics items.
4. In Timing admin, open the `velotimer-v1` installation and run **Replay passings** in `Source` mode, one month
   first, then by year. Check each request's counters (§6).

## Owner answers (2026-11-28)

1. v1 is live with its own legacy agent; v2 gets passings from the new agent but is not in production. Handled in §3.
2. `Users.Migration` runs in the chart.
3. Separate agent ID and installation `velotimer-v1`: confirmed.
4. The legacy agent lives in this solution.
5. The legacy database connection is the same one `Users.Migration` uses.
