# Transponder Ownership Events

The Timing API queues [TransponderOwnershipChanged](../../src/Module.Timing.Interface/Messages/TransponderOwnershipChanged.cs)
in a PostgreSQL transactional outbox within the same transaction as the ownership
change. Either both commit or neither does. A committed request does not wait for
Azure Service Bus delivery, so broker outages do not prevent saving ownership.
Serialization/outbox persistence failures roll back the mutation and return HTTP
500; they are not reported as ownership conflicts.

Each event contains a stable `EventId`, `TransponderId`, and a `Changes` list
ordered by ownership record ID. Each change includes `Before` and `After`
snapshots with the record ID, transponder ID, owner ID, inclusive UTC start,
and optional exclusive UTC end. Creation has a null `Before`; deletion has a null
`After`. Registration/reconciliation, claiming, admin creation/editing, ending,
deletion, and the legacy add-owner endpoint queue one event per changed operation,
including historical and future periods. Reconciliation groups updates and
deletions into one event. No event is queued for unchanged saves, repeated
claims/registrations, confirmation previews, rejected requests, or failed
transactions. Reaching a period's start or end time does not itself queue an event.

The API host dispatches committed messages using SlimMessageBus's PostgreSQL
DbContext outbox integration. Messages go to the existing `velotime-timing-test`
topic as JSON, with `MessageName = TransponderOwnershipChanged`, the transponder
ID as `SessionId`, and `EventId` as `MessageId`. The topic must already exist;
the API does not provision Service Bus topology. Configure
`ConnectionStrings__MessageBus` for the Timing API. Aspire provides the
`MessageBus` reference; Helm exposes `secrets.MessageBus`. With `existingSecret`,
include the `ConnectionStrings__MessageBus` key in that secret.

Delivery is **at least once**: consumers must be idempotent or deduplicate by
`EventId`, which is preserved through retries and restarts. The Statistics
processor reconciles profile links against current ownership, making repeated
deliveries and replayed snapshots safe without a processed-event table. The outbox
preserves its sequence across API instances and dispatches one event at a time
to prevent later events overtaking a failed event. Timing.Processor enqueues
`PassingRecordedV1` into the same `timing.smb_outbox`, so both hosts register every
Timing producer, and a blocked event delays all Timing events. Idle polling is every
five seconds; the Service Bus client's retry policy applies to transport sends.
The library delivery-attempt limit is set to `int.MaxValue` rather than the
three-attempt default so ordinary outages do not exhaust retries.

## Statistics profile assignment

The Statistics processor consumes passing facts (`PassingRecordedV1`) and ownership
changes on `velotime-timing-test`, subscription `statistics`. If subscription filters
are managed externally, allow both message types (`MessageName`) and retain session
support. Statistics no longer publishes to itself: `SampleComplete` and `EntryCreated`
and the `statistics` subscription on `velotime-statistics` were removed in Phase 2 of
the replay-safe statistics plan. Before/after periods identify impacted entries, including
entries losing coverage after an ownership is shortened, moved, or deleted.
The processor reads all current ownership periods from
`GET /api/timing/ownerships/{transponderId}`; it does not apply stale event
snapshots as the desired state or access the Timing database.

An entry belongs to an owner only when one ownership period contains the entire
entry: `TimeStart >= OwnedFrom`, `TimeStart < OwnedTo`, and `TimeEnd <= OwnedTo`
for a bounded period. An entry ending exactly at the ownership end is included;
one starting at that instant is not. Open-ended periods have no upper bound.
Entries spanning ownership boundaries have no profile link. The processor clears
stale links but does not recalculate durations, speeds, or statistics definitions.
Simple and multi-entry creation use the same assignment rules, including when
the ownership event arrived before the entry existed.

Owners map to `StatsProfile.UserId`. WebUI creates a missing profile at sign-in, public
and named after the account (`NewRiderProfile`), so new riders normally have one before
their first result. The processor creates any profile still missing with the display name `Rider {owner GUID}` and **`IsPublic = true`**. This makes
their eligible results visible in public statistics. Existing profile names and
privacy settings are preserved. The processor does not look up names in Keycloak.

The processor serializes creation/reconciliation per transponder using a
Statistics-owned PostgreSQL transaction advisory lock, with ordered owner locks
to prevent duplicate profile creation across transponders/replicas. Profile
updates and entry creation commit together, before downstream entry messages are
published. Ownership changes in Timing remain independently transactional and
converge through subsequent events. Timing lookup failures fail processing for
normal message retry, rather than clearing links as if ownership were empty.

The read endpoint requires `timing.ownership.read` (or existing Timing/global
administration permission). The checked-in realm assigns the narrow
`statistics-processor` realm role to the
`velotime.statistics.processor` service account. For existing realms, create that
role and assign it to the processor service account; include realm roles and the
application audience in its access tokens. This role does not grant ownership
mutations or Timing administration. Configure the processor's existing
`CLIENT_SECRET` and Keycloak connection, plus Timing service discovery.
Aspire supplies the Timing API reference/readiness dependency; Helm supplies
`services__module-timing-api__http__0`. No Statistics schema migration is required.
This is not a blanket historical backfill: unaffected historical entries are
updated only by a relevant ownership event.

PostgreSQL ownership/concurrency tests create and drop uniquely named isolated
databases. Set `VELOTIME_TEST_STATISTICS_POSTGRES` to a test connection with
database create/drop privileges, then run:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/VeloTime.Workers.Test/VeloTime.Workers.Test.csproj --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
```

The same variable enables Statistics profile API concurrency tests:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/Module.Statistics.Api.Test/VeloTime.Module.Statistics.Api.Test.csproj --filter FullyQualifiedName~StatsProfile --logger "trx"
```

These tests verify concurrent ensure/create requests and API/processor profile-lock
interoperability against real PostgreSQL, using unique disposable databases. CI
sets the variable for its isolated PostgreSQL service. Without it, PostgreSQL tests
are explicitly skipped; ordinary endpoint tests still run on SQLite.

Run the existing Timing EF migration worker before starting the API so the
`timing` schema exists. At API startup, the library applies its supported outbox
migrations in that schema, creating `timing.smb_outbox`,
`timing."__EFMigrationsHistory"`, indexes, and its locking function. These are
separate from EF's module migration history in the `ef` schema; no EF model change
is needed. The API database role needs schema `USAGE`/`CREATE`, permission to
create the outbox tables/indexes/function, and read/write/delete/execute access
to those objects. Startup waits for outbox initialization and fails explicitly
if it cannot complete. Build-time OpenAPI generation skips messaging startup.

Delivery failures are logged by SlimMessageBus. Inspect `timing.smb_outbox`:
`delivery_complete = false AND delivery_aborted = false` is the pending backlog;
`timestamp` shows its age, `delivery_attempt` shows attempts, and
`delivery_aborted = true` requires operator investigation (for example an
unresolvable event type after a deployment). Keep event contracts compatible
across replicas and restarts. Fix the underlying cause before requeueing an
aborted message; do not generate a replacement event ID. Delivered messages older
than three days are cleaned hourly in batches of 100. Pending and aborted events
are not removed by that cleanup.

Outbox integration tests use real PostgreSQL and the real SlimMessageBus dispatcher
with a controlled Azure sender, without a live broker. Set
`VELOTIME_TEST_OUTBOX_POSTGRES` to a test PostgreSQL connection whose role can
create/drop databases, then run:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/Module.Timing.Api.Test/VeloTime.Module.Timing.Api.Test.csproj --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
```

Each outbox test uses a uniquely named temporary database and removes it afterward.
Without that variable the PostgreSQL tests are explicitly skipped, not replaced by
SQLite atomicity tests. CI supplies an isolated PostgreSQL service and runs them.
