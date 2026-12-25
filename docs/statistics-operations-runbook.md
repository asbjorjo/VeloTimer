# Statistics operations runbook

This runbook covers the replay-safe Statistics pipeline (see [replay-safe-statistics-plan.md](replay-safe-statistics-plan.md), Phase 5). It explains the signals to watch, how to recompute a range, and what to do when each signal fires.

## How the pipeline can stall

```
Agent ─PassingObservedV1─▶ Timing.Processor ─timing.smb_outbox─▶ velotime-timing ─▶ Statistics.Processor
                                                                                    │ passing_fact + recompute_request
Facilities.Api ─facility.smb_outbox─▶ velotime-facilities ─────────────────────────▶│
Statistics.Api (definition edits, admin recompute jobs) ───────────────────────────▶│
                                                                                    ▼
                                                     recompute worker: samples, entries, unresolved passings
                                                                                    │ statistics.smb_outbox
                                                                                    ▼
                                              velotime-statistics (RidingSessionChangedV1) ─▶ Export.Api (auto-export)
```

Work can pile up in four places:

1. **A producer outbox.** Timing and Facilities write events to their PostgreSQL outbox in the same transaction as the change. The outbox delivers them in order, one at a time. While the oldest message keeps failing, nothing behind it is sent.
2. **A dead-letter queue.** Service Bus moves a message to the subscription's dead-letter queue (DLQ) after `maxDeliveryCount` failed deliveries (Service Bus default: 10). A dead-lettered event is not processed until someone resubmits it.
3. **The recompute queue** (`statistics.recompute_request`). Every result change goes through it: live and late passings, configuration changes, definition edits and admin recompute jobs. A failed recompute is retried with exponential backoff (5 s doubling to 5 min, from `Statistics:Recompute:FailureDelay` and `MaxFailureDelay`).
4. **Unresolved passings** (`statistics.unresolved_passing`). A passing that has no facility or course point at its time stays a fact but produces no results. This is not an error, but it usually means configuration is missing.

## Signals

All gauges are sampled from the database by a background monitor, so every replica reports the same value. Aggregate them with `max`, not `sum`. Gauges report nothing until the first sample after start-up.

| Instrument (meter) | Meaning | Suggested alert |
|---|---|---|
| `velotime.module.statistics.recompute.backlog` `{kind=transponder\|range}` (VeloTime.Module.Statistics) | Pending recompute requests (dirty backlog). Range requests are split into one transponder request each before they run. | Informational. Large after a bulk recompute, which is expected. |
| `velotime.module.statistics.recompute.oldest_request_age` (s) | Age of the oldest pending request (oldest dirty age). | Warn above 15 min, page above 1 h. A bulk recompute raises it legitimately; check for an active job first. |
| `velotime.module.statistics.recompute.failing_requests` | Requests retrying after an error. | Warn when above 0 for 10 min. |
| `velotime.module.statistics.recompute.failures` (counter) | Failed recompute attempts. | Rate above 0 for 10 min. |
| `velotime.module.statistics.unresolved_passings.backlog` | Passing facts without a facility or course point at their time. | Warn when it grows for 1 h. |
| `velotime.module.statistics.manual_decision_reviews.backlog` and `.oldest_age` (s) | Manual invalidations a recompute could not keep (plan §5.4). | Warn when the oldest is more than 7 days old. |
| `velotime.messaging.outbox.oldest_age` `{outbox=timing\|facility\|statistics}` (s) (VeloTime.Messaging) | Age of the oldest undelivered outbox message. | Warn above 5 min, page above 30 min. |
| `velotime.messaging.outbox.pending` and `.aborted` `{outbox}` | Undelivered and aborted outbox messages. | Any aborted message. |
| `velotime.messaging.outbox.sent` and `.send_failures` (counters) `{outbox=timing\|agent}` | Messages delivered, and messages left pending by a failed send. | `send_failures` rate above 0 for 10 min. |
| `velotime.messaging.outbox.dispatch.size` and `.dispatch.duration` (s) `{outbox, outcome}` | Messages per outbox poll (up to the poll batch size, default 100) and time from lock to outcome. | Informational. Polls that stay full mean the outbox is catching up. |
| `velotime.messaging.dead_letter.messages` `{topic, subscription}` | Messages in a subscription's DLQ, capped at the peek limit (default 1000). | Any value above 0. |
| `velotime.messaging.dead_letter.new` (counter) `{topic, subscription}` | Dead letters first seen since the host started. | Rate above 0. |

Every newly dead-lettered message is also logged once per process at **Error** level by `DeadLetterMonitor`, with its topic, subscription, message name, message ID, session, delivery count, and dead-letter reason and description. A log-based alert on that logger is the simplest DLQ alert. After a restart, messages that are still in the DLQ are logged again once.

Which host reports what:

| Host | Reports |
|---|---|
| Statistics.Processor | Statistics backlog gauges; outbox `statistics` (written by both lanes); DLQs `velotime-timing/statistics` and `velotime-facilities/statistics` |
| Export.Api | DLQ `velotime-statistics/export` (when the message bus is configured) |
| Timing.Processor | Outbox `timing` (shared with Timing.Api); DLQs `velotime-agent/timing` and `velotime-agent/infrastructure`; loop health gauges (see [timing-loop-health-runbook.md](timing-loop-health-runbook.md)) |
| Facilities.Api | Outbox `facility` |
| Agents (meter VeloTime.Agent) | Outbox `agent`: the gauges above plus `velotime.messaging.outbox.enqueued` `{message_type}`; one series per agent host |

### Statistics falls behind during track sessions

Passings travel agent outbox → `velotime-agent/timing` → Timing outbox → `velotime-timing/statistics` → recompute queue. Find the first hop whose backlog grows:

1. **Agent outbox** (`outbox=agent`): `pending` growing while `sent` keeps up with nothing failing means sends are too slow; check `dispatch.size` (polls of 1 mean `MessageBus:OutboxPollBatchSize` is 1).
2. **Timing outbox** (`outbox=timing`): the same, for `Messaging:Outbox:PollBatchSize` on Timing.Api and Timing.Processor.
3. **Processor sessions**: passings are sessioned per transponder, and a session processor keeps a session until no message arrives for `SessionIdleTimeout`. With too few slots, the first riders hold them and the rest wait. Timing.Processor and Statistics.Processor read `Messaging:Consumer:MaxConcurrentSessions` (default 32) and `Messaging:Consumer:SessionIdleTimeout` (default 1 s). Raise the slots when more riders than that are on track at once; each slot can hold a database connection.
4. **Recompute queue**: `recompute.oldest_request_age` growing means derivation is the bottleneck.

With an OTLP-to-Prometheus pipeline, dots become underscores and the unit is appended, for example `velotime_module_statistics_recompute_oldest_request_age_seconds`. An example rule:

```yaml
- alert: StatisticsRecomputeStalled
  expr: max(velotime_module_statistics_recompute_oldest_request_age_seconds) > 3600
  for: 10m
- alert: ServiceBusDeadLetters
  expr: max by (topic, subscription) (velotime_messaging_dead_letter_messages) > 0
  for: 5m
```

## Recompute a range

Recompute after you fix configuration, deploy a derivation fix, or repair data. Recomputing unchanged facts and configuration changes nothing, so a recompute is always safe. It only costs time.

**Admin UI:** go to *Statistics Administration → Recompute statistics* (`/admin/statistics/recompute`). Choose the range, and optionally one transponder or the transponders seen at one installation, then queue it. With no bounds and no scope you must confirm that you want to recompute all history. The page shows the backlog and the progress of the latest jobs, and it refreshes every 5 seconds while work is pending.

**API** (needs the Statistics administrator role):

```http
POST /api/statistics/admin/recompute/jobs
{ "fromUtc": "2026-11-20T00:00:00Z", "toUtc": "2026-11-21T00:00:00Z", "installationId": null, "transponderId": null, "note": "layout fix" }

GET /api/statistics/admin/recompute            # backlog and latest 20 jobs
GET /api/statistics/admin/recompute/jobs/{id}  # one job
```

What happens next:

- The job inserts one `Manual` recompute request, and the processor picks it up within `Statistics:Recompute:IdlePollInterval` (30 s by default). The API cannot wake the worker.
- The worker splits a range request into one request per transponder that has facts in the range. The job's total is set then, and the job shows as *Running*.
- Each transponder's range is widened to whole riding sessions (passings less than the facility sport's session gap, 1 hour by default, apart), so results just outside the range can change too.
- Live passings are always claimed before bulk work, so a large recompute does not delay live results.
- A job is *Completed* when none of its requests remain. *Retrying* counts transponders whose recompute failed and is waiting for its backoff, and the last error is shown.

### System recompute jobs

Every recompute the system queues after a change is a job too, shown on the same page with its reason under *Requested*: statistics configuration changes, course layout changes, facility sport changes, installations moved between facilities, transponder ownership changes, derny transponders added or removed, derny periods that moved during a configuration recompute, invalidated or restored results, and migrations. `trigger` names the reason and `causationId` what changed (configuration, event, transponder or result). Live and replayed passings are not jobs: follow them with the backlog tiles and the replay history.

A migration that changes how results are derived queues its full recompute as a job: copy the SQL from `StatisticsRecomputeScheduler.MigrationJobSql("<MigrationName>", "<optional condition>")` into the migration (do not call it from the migration, so an applied migration never changes).

### Overlapping requests

Pending requests for the same transponder are recomputed in one step: the worker takes every due request of a transponder in its lane and recomputes the union of their ranges.

## Database size

**Admin → Statistics → Database storage** (`/admin/statistics/storage`, Statistics admins) shows the database size and every application table with its heap, TOAST, index total and planner row estimate, largest first; select a table for its indexes. It reads `pg_database_size`, `pg_total_relation_size`, `pg_relation_size` and `pg_indexes_size` from the catalog, through `GET /api/statistics/admin/storage`, and is never cached. Use it before and after a replay or a full recompute to measure growth per passing; one synthetic year was ~29 GB of Statistics data (review 2026-12-01).

Derived rows (entries, samples, hour and total rollups, manual decision reviews) store small integer keys for the item, configuration, configuration version (`integer`) and facility (`smallint`, from `statistics.statistics_facility`) instead of UUIDs; APIs still take and return UUIDs. Join on `key` when querying these tables by hand. The release that introduced the keys deleted derived data, kept manual invalidations and reviews, and queued a full recompute.

## Procedures

### Recompute backlog is old or growing

1. Open the recompute page. If a large job is running and its remaining count keeps falling, the backlog is expected. Wait for it to finish. The background lane (the replay processor in production) also logs each finished transponder at Information: `Recomputed transponder … for Configuration (1 request(s)) in …: N passings in C chunk(s), R rows changed; P requests left in this lane` (counted up to 100,000). Live passing steps log the same at Debug only.
2. If requests are *retrying*, read the last error. The usual cause is that Facilities or Timing is unreachable. Configuration history is read through the shared cache, and on purpose there is no stale fallback (plan §4.3), so a recompute fails while the owner of the history is down. Fix the dependency. The requests then retry on their own.
3. To retry now instead of waiting for the backoff:

   ```sql
   UPDATE statistics.recompute_request SET not_before_utc = NULL WHERE attempts > 0;
   ```

4. If nothing is retrying and nothing progresses, check that Statistics.Processor is running and look for `Statistics recompute step failed before claiming work` in its logs. That message usually means the database is unavailable.

Inspect the queue:

```sql
SELECT reason, transponder_id IS NULL AS range_request, count(*), min(created_at_utc), max(attempts)
FROM statistics.recompute_request GROUP BY 1, 2;

SELECT transponder_id, attempts, not_before_utc, last_error
FROM statistics.recompute_request WHERE attempts > 0 ORDER BY not_before_utc DESC LIMIT 20;
```

A recompute holds its transponder's lock and the profile locks of the transponder's owners for its whole transaction, which can take minutes for a full history. A worker never waits for these locks: its claim skips a transponder whose transponder or owner lock another worker holds, and idles once it has skipped 16. See who holds advisory locks and for how long:

```sql
SELECT a.pid, a.application_name, a.state, now() - a.xact_start AS xact_age, l.objid, l.granted,
       left(a.query, 120) AS query
FROM pg_locks l JOIN pg_stat_activity a USING (pid)
WHERE l.locktype = 'advisory'
ORDER BY l.granted, xact_age DESC;
```

### Unresolved passings

A passing is unresolved when its installation had no facility assignment at its time (`NoFacility`), or its timing point had no course point association (`NoCoursePoint`).

```sql
SELECT installation_id, timing_point_id, facility_id, reason, count(*), min(time), max(time)
FROM statistics.unresolved_passing GROUP BY 1, 2, 3, 4 ORDER BY 5 DESC;
```

To fix it, add the missing installation-facility assignment (Timing) or timing-point association (Facilities), backdated to cover the passings. The change event recomputes the affected range, and the rows disappear. If they remain, queue a recompute for that installation and range.

The table is filled as each transponder is recomputed. **After deploying the release that adds it, queue one recompute of all history** so passings recorded earlier are included.

### Manual decision reviews

When a recompute changes or removes an entry that an administrator invalidated, the decision is kept in `statistics.manual_decision_review` instead of being moved to another entry. Open reviews show above the table on **Admin → Statistics entries**, for the page's facility, item, configuration and transponder filters, newest first. Facility moderators see their own facilities' reviews.

Each review shows the result as it was marked, the decision (who, when, note) and the result that is there now: the same entry when it still exists, otherwise the entry of the same configuration and transponder that overlaps it the longest.

- **Mark current result as invalid** applies the decision to that entry, with the original note and you as the actor, and closes the review. It is not offered when there is no such entry or it is already marked.
- **Dismiss** closes the review and changes no entry. When the decision belongs to another entry than the one shown, for example one of several results a late passing split it into, mark that entry in the table first, then dismiss.

Resolved reviews stay in the table with `resolution`, `resolved_by_user_id`, `resolved_at_utc` and `resolved_entry_id`. The backlog metrics and the recompute page count open reviews only.

### Replay passings

Use a replay when Timing is missing passings that an agent saw, for example after an agent outage, a dead-lettered
`PassingObservedV1`, or passings that were rejected before a transponder or timing point was set up. A replay sends
the passings of a time range again. Timing deduplicates them, so replaying a range Timing already has changes nothing.

1. Open *Timing installations*, choose the installation, and check *Agent capabilities*. Ask the agent for a new
   report if it is more than a day old. *Replay passings* appears only when the agent advertises a replay mode.
2. Pick the mode:
   - **From the agent's store** (`AgentStore`) re-sends what the agent already stored and sent once. Use it when the
     agent had the passings but Timing lost or rejected them. It covers at most 30 days per request and nothing older
     than the agent's oldest stored passing.
   - **From the timing source** (`Source`) reads the decoder or timing server again. Use it when the agent itself
     missed passings, for example while it was down. Only agents that implement it offer it, and the source sets its
     own limits: a decoder may keep only days, a database-backed source can have years and no range limit. What it
     reads is also added to the agent's store, so a later store replay covers it. For a long history, replay a month
     or a year per request so each request's counts are easy to check.
3. Pick the range (start inclusive, end exclusive) and, if offered, the loops. Add a note saying why.
4. Follow the request in the history list. It moves from *Pending* to *Accepted*, *Running* and *Completed*. One
   replay runs per agent at a time; a second request is refused as *Busy*. A request the agent does not answer
   within 15 minutes becomes *Expired*, usually because the agent is offline. Request it again once the agent is back.
   A paused agent refuses new requests as *Paused*. A replay that was already running when the agent was paused holds
   (shown as *Running: Paused*) and continues where it stopped when the agent is resumed, so pausing an agent stops
   replayed passings as well as live ones.
   When one of several decoders behind an agent is away, its loops are marked *not available now* in the form and the
   others are preselected. A request that covers such a loop, or that names no loops, is refused until the decoder is
   back: replay the available loops now and the rest later. Loops can also remember different periods. A request for
   several loops from the timing source is refused unless every one of them covers the whole range; start later or
   replay them one at a time. A replay from the agent's store is cut short instead.

The counts mean:

| Count | Meaning |
|---|---|
| read | passings the agent found in the range |
| new to the agent | `Source` only: passings the agent did not have in its store before. Passings it missed while down show up here. |
| rejected by the agent | `Source` only, shown when above 0: records the agent read from the source but could not turn into passings, for example a decoder record without a passing number. They were not sent. The reasons and their counts are listed under the counts (up to 20, the rest under "Other reasons"); the agent log has the same list. |
| recorded | new passings Timing stored. Statistics picks them up on its own; no recompute is needed. |
| duplicates | passings Timing already had. Expected for most of a replay. |
| conflicts | passings that contradict a recorded one; they are kept for review |
| rejected | passings Timing still cannot resolve, for example an unknown transponder |

A `Source` replay can also end *Failed*. Passings read before the failure were sent, and the replay is not resumed:
request it again for the same range (duplicates are harmless).

- *The timing source is not available to the agent* (`SourceUnavailable`): the decoder or timing server went away
  during the read, usually because it is offline or the connection dropped. Retry once it is back.
- *The replay ran longer than the agent allows* (`Timeout`): the agent stopped the replay after
  `Agent:Replay:SourceMaxDuration` (default 6 hours). Replay shorter ranges, or raise the setting for a
  database-backed source with years of history. A timeout that hits a short range points to a source that does not
  know when it is done; report it to the agent's implementer.
- Any other text is the agent's own error message.

Timing counts its outcomes as the replayed passings arrive, so they can lag *Completed* by a few seconds. Many
conflicts with reason `DuplicateObservation` from a `Source` replay mean the agent derives passing IDs differently
when it reads live and when it replays. Report that to the agent's implementer rather than replaying again.

Replayed passings take their own lane, so a long replay does not hold up riders on track. Timing and Statistics route
anything with the `ReplayRequestId` (Timing) or `Replay` (Statistics) message property to the session-free
`velotime-agent / timing-replay` and `velotime-timing / statistics-replay` subscriptions, consumed by the
`module-timing-processor-replay` and `module-statistics-processor-replay` Deployments. The Timing replay lane waits
while more than `Timing:Replay:MaxPendingOutbox` (default 500) events are undelivered in `timing.smb_outbox`, and
Statistics queues replayed passings with recompute reason `Replay`, claimed after live passings and configuration
work. Replayed passings of one transponder widen that transponder's pending `Replay` request instead of adding a row
each, so the queue holds about one row per replayed transponder however many passings arrive; a claim reads the first
row of the `ix_recompute_request_claim` index (`claim_priority`, `id`) instead of sorting the queue. Statistics does
not slow its replay intake when recompute lags: the passing facts are stored either way, and holding the backlog in
Service Bus instead would run into the topic size quota. Pace a long replay at the agent instead. The agent sends at most `Agent:Replay:MaxPassingsPerSecond` (default 200) replayed passings per second. A replay
that seems stuck usually means a replay Deployment is scaled to 0 or not running: check the two replay subscriptions'
active message counts and the replay pods. With KEDA autoscaling (`replay.autoscaling.enabled`) the replay pods are at
0 while nothing is replayed and start within about 30 seconds of the first replayed passing; `kubectl -n velotime get
scaledobject` shows whether KEDA can read the subscriptions.

The Statistics replay lane is also the background recompute lane: it claims every recompute request except live
passings (`Statistics:Recompute:Claims=Background`). Where it drains that work (it always runs, or
`replay.autoscaling.database.enabled` lets KEDA scale it on due background requests) the live processor claims only
live passings (`Live`), so configuration, admin, migration and replay recomputes never delay riders on track. A
configuration change or recompute job that does not progress then usually means the background lane is at 0 and KEDA
cannot read the database: check `kubectl -n velotime describe scaledobject velotime-module-statistics-processor-replay` and the
`-database` TriggerAuthentication's Secret key (`VELOTIMEDB_URI`).

A long range (a full-history recompute of a busy transponder) is rebuilt in chunks of
`Statistics:Recompute:ChunkPassings` (default 10,000) passings, each widened to whole clusters (runs of passings
less than a session gap apart), so a step's memory follows the chunk, not the transponder's history. One cluster is
never split: a transponder that is never away for a session gap (lying next to a loop, a test transponder) forms one
cluster as long as that stretch. A recompute that still fails with `OutOfMemoryException` usually means such a
cluster; find its size with:

```sql
WITH f AS (
  SELECT time, CASE WHEN time - lag(time) OVER (ORDER BY time) <= interval '30 minutes' THEN 0 ELSE 1 END AS starts
  FROM statistics.passing_fact WHERE transponder_id = '<transponder id>'),
g AS (SELECT time, sum(starts) OVER (ORDER BY time) AS cluster FROM f)
SELECT cluster, count(*) AS passings, min(time), max(time) FROM g GROUP BY cluster ORDER BY passings DESC LIMIT 5;
```

Inspect requests:

```sql
SELECT created_at, agent_id, mode, from_utc, to_utc, state, reason, read, published, agent_rejected, recorded, duplicate, conflict, rejected
FROM timing.passing_replay_request ORDER BY created_at DESC LIMIT 20;
```

On the agent, `agent.replay_request` holds each request it handled, so a redelivered command reports its earlier
result instead of running again. Replays are sent in chunks (`Agent:Replay:ChunkSize`, default 200) and each chunk
waits for the agent's outbox to drain, so live passings are not held behind a large replay. Each chunk also saves a
checkpoint, so a replay interrupted by an agent restart continues where it stopped. The exception is a `Source` replay
from a source that cannot read in time order: it starts the range again, and its counts start over.

A replay of a long history can run for hours. While it keeps reporting progress the platform refuses a second
request as *Busy* right away; if the agent has been silent for 15 minutes the request goes to the agent, which still
refuses it while its replay runs.

### Outbox is not draining

1. Check the host's logs (Timing.Processor or Timing.Api for `timing`, Facilities.Api for `facility`) for Service Bus send errors. Common causes are a wrong or expired connection string, a missing topic (the topology job did not run), or a namespace outage.
2. The outboxes retry without limit (`MaxDeliveryAttempts = int.MaxValue`), so they recover once the bus is reachable. They never skip a message.
3. Inspect:

   ```sql
   SELECT message_type, path, delivery_attempt, timestamp FROM timing.smb_outbox
   WHERE NOT delivery_complete AND NOT delivery_aborted ORDER BY timestamp LIMIT 20;
   ```

### Messages are dead-lettered

1. Open **Admin → Undelivered messages** ([guide](guides/administration.md#dead-lettered-messages)). It shows each message with its content and dead-letter reason; `DeadLetterMonitor` logs the same at Error level. `MaxDeliveryCountExceeded` means the handler failed on every delivery. Look up the handler's errors for that message ID in the consumer's logs.
2. Fix the cause. Typical causes: an invalid message (the handler rejects it), cache eviction failing (configuration change handlers retry rather than enqueue on a stale cache, plan §4.3), or the database being unavailable for longer than the redeliveries took.
3. Resubmit the message on the same page. All Statistics handlers are idempotent, so resubmitting a message that was partly processed is safe. A resubmitted configuration change queues its own recompute.
4. If a message cannot be fixed, delete it there. Then queue a recompute covering its time range, so the results reflect the facts and configuration Statistics has.

## Configuration

| Setting | Default | Host |
|---|---|---|
| `Statistics:Recompute:IdlePollInterval` | 00:00:30 | Statistics.Processor |
| `Statistics:Recompute:FailureDelay` / `MaxFailureDelay` | 00:00:05 / 00:05:00 | Statistics.Processor |

Riding sessions are stored in `statistics.riding_session` and rebuilt with each recompute. The session gap comes from each facility's sport (one hour by default, or the facility's override; docs/multi-sport-plan.md); changing a facility's sport or gap in Facilities queues the recompute of the interval it covers.
| `Statistics:Operations:SampleInterval` | 00:00:30 | Statistics.Processor |
| `Agent:Replay:AgentStoreEnabled` | true | agents |
| `Agent:Replay:ChunkSize` / `ChunkPause` | 200 / 00:00:00.5 | agents |
| `Agent:Replay:AgentStoreMaxRange` | 30.00:00:00 | agents |
| `Messaging:Monitoring:Enabled` | true | hosts with an outbox or DLQ monitor |
| `Messaging:Monitoring:OutboxSampleInterval` | 00:00:30 | Timing.Processor, Facilities.Api |
| `Messaging:Monitoring:DeadLetterSampleInterval` | 00:01:00 | Timing.Processor, Statistics.Processor |
| `Messaging:Monitoring:DeadLetterPeekLimit` | 1000 | Timing.Processor, Statistics.Processor |

The dead-letter monitor peeks with the host's runtime `ConnectionStrings:MessageBus`. Peeking needs only Listen rights, which the consumers already have. A host without that connection string, such as a local run without Service Bus, skips the monitor.
