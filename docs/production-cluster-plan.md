# Plan: production cluster, zero-downtime upgrades, and a replay lane

Base: `v2` at `1e6abe7` (2.1.0-alpha.136) and `velotime-infra` `main` at `2abbd0d`.
Status: owner answered the open questions on 2026-12-02 (see Decisions); ready for review. Nothing here applies production; the production Terraform apply stays unapproved until the
owner says so.

Asked by the owner on 2026-12-02:

1. Start planning the production cluster setup.
2. Plan for services never losing their API backend during upgrades.
3. Consider routing replayed passings to a separate topic, with a replay processor that scales up when needed, so
   live data is not blocked.

## Summary of the recommendation

- **Production cluster.** Copy the development overlay to `clusters/production` in `velotime-infra`, with production
  hostnames, its own Key Vault and Service Bus namespace, no seed data, no Swagger, and a pinned release (an infra PR
  promotes a VeloTime tag). The approved sizing (3 × 2 vCPU/4 GB nodes, 1-node PostgreSQL) holds, but only if
  memory requests come down to measured use: with today's requests the cluster does not fit on two nodes while the
  third is being upgraded.
- **Zero-downtime upgrades.** The biggest gap is that Timing, Statistics, Facilities and WebUI expose no health
  endpoints outside `Development` and the shared Deployment template has no probes, so Kubernetes sends traffic to
  pods that have not started yet. Fix that, then run every HTTP service with 2 replicas, `maxUnavailable: 0`,
  a PodDisruptionBudget, spread over nodes, and a short `preStop` drain. Schema migrations already run before the
  new pods (hooks), so the old release runs against the new schema for a while: every migration and topology change
  must be backward compatible with the release before it (expand now, contract in the next release). A breaking
  release is still allowed, but as an announced maintenance release.
- **Replay lane.** Yes, split replays from live traffic, but the win is isolation, not autoscaling, and it has to
  hold at every hop (agent topic, Timing outbox, Statistics subscription, recompute queue). Route replays by the
  existing `ReplayRequestId` header to separate non-session subscriptions, processed by separate replay Deployments.
  No agent changes are needed, so the external X2/P3 agents and the legacy `velotimer-v1` agent work as they are.
  Add KEDA afterwards to scale the replay processors from 0 to at most 2 on subscription length. The single 2 vCPU
  PostgreSQL node is the real ceiling, so more replicas would not help.

## Part 1: Production cluster

### What exists today

| Area | Development | Production |
| --- | --- | --- |
| Terraform (`terraform/environments/*.tfvars`) | applied | `production.tfvars` ready (#162); plan passes with 52 resources to add; **not applied** |
| Flux bootstrap (`flux-bootstrap/environments/*.tfvars`) | applied | tfvars exist; runs after the core apply |
| Flux sync path | `clusters/development` (infrastructure, services, applications, three telemetry collectors) | `clusters/production` holds only `flux-system/flux-instance.yaml` |
| App source | `GitRepository velotime` tracks branch `v2`, interval 5 min | not defined |
| Service Bus | namespace created by hand (not in Terraform) | none |

### Production overlay (`velotime-infra/clusters/production`)

Mirror `clusters/development` file by file so the layout test (`tests/flux_layout_test.py`) covers both. Differences:

| Component | Production value | Why |
| --- | --- | --- |
| `infrastructure/cilium` | values captured from the production cluster's preinstalled Cilium release, as development did | UpCloud installs Cilium; Flux must adopt it with matching values |
| `infrastructure/gateway` | certificate for `production.veloti.me` (WebUI), `auth.veloti.me`, `api.veloti.me`; same Essentials LB annotations | production hostnames; the WebUI moves to `veloti.me` when v1 is replaced |
| `infrastructure/cert-manager-issuer` | same Let's Encrypt production issuer | |
| `infrastructure/external-secrets-crs` | store pointing at the production Key Vault from `terraform/keyvault` | one vault per environment |
| `infrastructure/external-dns` | same zone, production records only (`txtOwnerId` per environment) | two clusters must not fight over records |
| `infrastructure/keda` (new, Phase 5) | KEDA operator | replay lane autoscaling |
| `services/keycloak` | 2 instances, production hostname, tracing sample ratio 0.1 | sign-in survives a Keycloak restart; 100% tracing is a dev setting |
| `services/opentelemetry-collector` | same gateway, production destination/credentials | |
| `applications/velotime-namespace` | `GitRepository velotime` with `ref.tag: v2.x.y` (pinned), interval 1 h | production changes only through a reviewed infra PR |
| `applications/velotime` | see values below | |
| `applications/velotime-migration` | legacy agent enabled only for the cut-over, with `cutoverUtc` set | v1 history moves once |
| `applications/keycloak-realm` | production redirect URIs and audience | |
| telemetry collectors (database, node, cluster) | same as development | |

HelmRelease values that differ from development:

- `bootstrap.enabled: false` and no `velotime-bootstrap-secrets` Kustomization: production gets no seed data.
- `module-statistics-api.openApi.enabled: false`; keep the `api.veloti.me` route for third-party live lap times.
- `valkey.replicaCount: 0` (managed Valkey from Terraform), as in development.
- `messageBusTopology.topics`: the chart topology plus the production agents' control subscriptions (development lists
  `x2-sola-dev` and `velotimer-v1`). Keep the cluster patch in step with the chart, as for development.
- Replicas, PDBs and resources from Part 2.
- HelmRelease `timeout: 30m` (seven migration Jobs, 600 s deadline each, can exceed 10 min on a data migration) and
  `upgrade.remediation.retries: 3` with the default rollback, which is safe under the compatibility rule below.

### Release promotion

Development follows `v2` automatically. For production, the recommendation is:

1. A release is a tag on `master` from the publish workflow (until v2 merges to master, a `v2` prerelease tag).
2. Promotion is a PR in `velotime-infra` that changes `ref.tag` in the production `GitRepository` patch. The PR
   description lists the migrations and topology changes between the two tags, and says whether the release is
   expand-only or a maintenance release (Part 2).
3. Flux reconciles within the hour, or at once with `flux reconcile`.

A semver range on tags would deploy without review; it is not recommended while migrations can still break.

### Capacity check (3 × 4 GB nodes)

Each `CLOUDNATIVE-2xCPU-4GB` node gives roughly 3.3 GiB allocatable, about 10 GiB in total and 6.6 GiB while one node
is drained for an upgrade. Today's memory **requests** with the production replica counts below:

| Workload | Replicas | Request each | Total |
| --- | --- | --- | --- |
| WebUI | 2 | 1 Gi | 2 Gi |
| 7 APIs | 2 | 256 Mi | 3.5 Gi |
| Timing and Statistics processors | 1 | 256 Mi | 0.5 Gi |
| Keycloak | 2 | ~700 Mi | 1.4 Gi |
| Platform (Cilium, Flux, cert-manager, ESO, external-dns, OTel operator and 4 collectors) | | | ~1.5 Gi |
| **Total** | | | **~8.9 Gi** |

This fits on three nodes but not on two, so a node upgrade would leave pods Pending. Before production, measure real
use on development (the node and cluster collectors already report it) and set requests to it. Development runs
WebUI at 256 Mi, which suggests the APIs need far less than 256 Mi and WebUI far less than 1 Gi. Also set CPU
requests (none today, so every pod is BestEffort on CPU and the scheduler cannot spread load). If the measured total
stays above about 6 Gi, the options are a 4th node (+€15/month) or one replica for the less used APIs (Profiles,
Notifications, Displays, Access), accepting a short gap during their upgrades.

## Part 2: Upgrades without losing the API backend

### Who depends on what

| Client | Backend | Effect of an API gap |
| --- | --- | --- |
| Browsers (WebUI pages, BFF) | WebUI → Timing, Facilities, Statistics, Profiles, Notifications, Displays, Access APIs | errors on pages; interactive Blazor circuits drop when their WebUI pod stops |
| Info screens (`/display/{slug}`) | WebUI → Displays and Statistics | last-good panel fallback and offline banner already exist |
| Live lap times (SSE, apps) | Statistics API, WebUI BFF | stream closes; EventSource and the apps reconnect |
| Timing agents (X2, P3, legacy) | **Azure Service Bus only** | none: the agent outbox and Service Bus buffer passings; control commands wait |
| Processors | Service Bus, PostgreSQL | none: messages wait in the subscription |

So the APIs and WebUI need overlap during rollouts; processors only need not to lose messages, which Service Bus
already guarantees.

### Gaps found in the current chart and code

1. **No readiness on half the services.** `ServiceDefaults.MapDefaultEndpoints()` maps `/health` and `/alive` only when
   `IsDevelopment()`. Access, Displays, Notifications and Profiles map their own endpoints and have probes in their
   own Deployment templates. Timing, Statistics and Facilities APIs and WebUI use the shared
   `velotime-library` Deployment template, which has no probes, and their endpoints do not exist in production. A
   new pod is "Ready" as soon as its container starts, before Kestrel listens.
2. **One replica everywhere** (WebUI is patched to 2 in development only), no `strategy`, no PodDisruptionBudget, no
   spread over nodes. A rollout or node drain takes the only pod away.
3. **No drain on shutdown.** Pods get SIGTERM while the gateway may still route to them for a few seconds.
4. **Migrations run before the new pods, while old pods serve.** The hooks (topology -10, migrations 0..6,
   bootstrap 10) run `pre-upgrade`, so the old release keeps running against the new schema and topology until the
   rollout ends, and for good if the upgrade is rolled back.
5. **Blazor Server circuits with 2 WebUI replicas.** Interactive server components use SignalR. Without session
   affinity the negotiate request and the WebSocket can land on different pods. Development already runs 2 replicas,
   so check whether it works there (WebSockets may connect straight away) before relying on it.

### Changes

**Health and probes (VeloTimer, chart).**

- Map `/health` and `/alive` in every environment from `MapDefaultEndpoints()`, and drop the four services' own
  mappings. **As built (Phase 1):** readiness (`/health`) runs every registered check, as Access, Displays,
  Notifications and Profiles already did in production: their storage checks and the Aspire PostgreSQL and Redis
  client checks. This follows the existing convention instead of the lighter readiness first planned here: a pod
  that cannot reach the database or cache is taken out of the gateway. To keep a short blip from emptying the
  gateway, readiness needs 3 failures 5 s apart (15 s) before a pod leaves. Liveness (`/alive`) runs only checks
  tagged `live`, so a dependency outage never restarts a process.
- `startupProbe` (`/alive`, every 2 s, up to 60 s), `readinessProbe` (`/health`, every 5 s, 3 failures) and
  `livenessProbe` (`/alive`, every 10 s, 3 failures) are in `velotime.deployment` in `velotime-library`, on when the
  chart has an `http` port (`probes.enabled: false` turns them off), and the four hand-written templates now use the
  library template.
- `/health` is reachable through the WebUI route (`/`). The default response is the word `Healthy` with no details,
  so that is acceptable; API routes only match `/api/<domain>`, so the APIs' probes are not public.

**Rollout and disruption settings (chart, library template).**

| Setting | APIs and WebUI | Processors |
| --- | --- | --- |
| `replicaCount` (production) | 2 | 1 (Statistics recompute can run 2; see below) |
| `strategy.rollingUpdate` | `maxUnavailable: 0`, `maxSurge: 1` | `maxUnavailable: 0`, `maxSurge: 1` |
| `minReadySeconds` | 5 | 0 |
| PodDisruptionBudget | `maxUnavailable: 1`, rendered only when replicas > 1 | none (a PDB on 1 replica blocks node drains) |
| `topologySpreadConstraints` | `kubernetes.io/hostname`, `maxSkew: 1`, `nodeTaintsPolicy: Honor`; `DoNotSchedule` with more than one fixed replica, otherwise `ScheduleAnyway` (`rollout.spreadWhenUnsatisfiable` overrides) | same; KEDA-scaled replay lanes stay `ScheduleAnyway` |
| Node failure tolerations | `not-ready` and `unreachable` for `global.nodeFailureTolerationSeconds` (30; Kubernetes default 300) | same |
| `preStop` | `sleep 5` (needs `sleep` in the image, or the Kubernetes 1.30+ `sleep` action) | none |
| `terminationGracePeriodSeconds` | 30; WebUI and Statistics API 60 so SSE streams and circuits close cleanly | 60 so in-flight messages complete and the session lock is released |

Processors: two replicas of the session consumers are safe (Service Bus locks each session to one receiver), and the
recompute worker is built for several replicas (`FOR UPDATE SKIP LOCKED` plus the transponder lock). Two caveats if
they are scaled: the Timing processor's `LoopHealthMonitor` and the Statistics backlog monitor would report the same
gauge from each pod (alerts must use `max`, not `sum`), and the `PassingReplayExpiryWorker` sweep must be checked for
running twice. One replica with surge is enough, because messages wait in Service Bus during the few seconds of
overlap.

**Blazor circuits.** Verify on development with two replicas. If negotiate and connect can split, either configure
the Blazor client to skip negotiation and use WebSockets only, or add session persistence on the WebUI route if
Cilium's Gateway API supports it. A rolling WebUI upgrade still ends each circuit once; the reconnect UI reloads the
page, which is acceptable.

**Keycloak.** Two instances (the operator supports `instances: 2` with its own cache cluster). Without it, sign-in
and token refresh stop for about a minute on every Keycloak upgrade; signed-in users keep working until their access
token expires.

### Compatibility rule for migrations and topology

Every release must run correctly against the schema and topology of the **next** release, because the hooks apply
them first (expand/contract):

| Allowed in one release | Split over two releases |
| --- | --- |
| new table, new nullable column or column with a default, new index (`CONCURRENTLY` for large tables), new subscription or rule, data backfill queued as a recompute | drop or rename a column/table: release N stops using it, N+1 drops it |
| deleting derived data that is recomputed (Statistics projections) | make a column `NOT NULL`: N writes it everywhere and backfills, N+1 adds the constraint |
| new message type with a new consumer | change a message contract: add `V2` and consume both in N, stop publishing `V1` in N+1, remove the `V1` consumer in N+2 |
| | remove a subscription rule an old consumer still needs |

To keep this cheap for an alpha:

- Add a CI check that flags new migrations containing `DropColumn`, `DropTable`, `RenameColumn`, `RenameTable` or an
  `AlterColumn` to non-nullable, and topology diffs that remove a rule. The PR then needs a `contract` note in its
  description (a checkbox in the PR template), so the breaking step is a decision, not an accident.
- **Maintenance release** for the cases where two steps are not worth it (the owner accepts breaking changes): the
  promotion PR says so, and the release runs as: scale the APIs and processors to 0 (or a maintenance page on the
  WebUI route), upgrade (hooks migrate), scale back up. Agents keep buffering in Service Bus, so no passings are lost;
  the site is down for the length of the migrations. Announce it as a notice beforehand (Notifications).
- Development keeps applying every `v2` commit, so it exercises each step on real data before a production
  promotion.

### Verifying it

On development, after Phase 1: run a request loop against `/api/timing`, `/api/statistics`, a display page and a live
stream (for example `hey` or `k6` from inside the cluster) while (a) Flux upgrades the release and (b) a node is
drained. Pass: no 5xx from the gateway, streams reconnect within their retry time, no passing lost (Timing outcome
counters versus agent sent counts).

## Part 3: A replay lane that does not block live data

### Today's path and where replays and live traffic meet

```text
agent outbox ─▶ velotime-agent / timing  (session = "<type>_<transponder>", 32 session slots)
             ─▶ Timing processor ─▶ timing.smb_outbox (one FIFO, batches of 100)
             ─▶ velotime-timing / statistics (session = transponder, 32 slots)
             ─▶ Statistics processor ─▶ statistics.recompute_request (live-first: reason 'Passing' first)
```

A replay (AgentStore, Source, or the legacy `velotimer-v1` agent with 15.1M v1 passings) uses the same path:

1. **Agent topic.** Replayed and live passings of one transponder share a session, so a live passing waits behind
   that transponder's whole replay backlog. A replay touches many transponders at once and fills the 32 session
   slots, so live transponders also wait for a free slot. The agent paces on its own outbox
   (`Agent:Replay:MaxPendingOutbox`), not on the subscription, so the backlog in Service Bus can grow without bound
   (topic size limit 1 to 5 GB on Standard).
2. **Timing outbox.** Live `PassingRecordedV1` events queue behind replayed ones in `timing.smb_outbox`.
3. **Statistics subscription.** Same session sharing and slot starvation as step 1.
4. **Recompute queue.** Replayed passings are enqueued with reason `Passing`, so the live-first ordering does not
   tell them apart. Requests for one transponder are claimed together, so a replay coalesces well, but it competes
   with live riders for the workers.

Batching (#287) and 32 slots made each hop faster, but none of them separates the two kinds of traffic.

### Options considered

| Option | Live isolation | Cost and risk |
| --- | --- | --- |
| A. Priority only: mark replays in the recompute queue (`reason = 'Replay'`) | recompute only; hops 1 to 3 still shared | small |
| B. Separate topic `velotime-agent-replay`, agents publish replays there | full, own topic quota | every agent changes, including external X2/P3 agents |
| **C. Same topic, routed by the `ReplayRequestId` header to separate subscriptions and replay processors** | full at every hop | topology plus two consumer modes; no agent change |
| D. C plus KEDA scale-out of the replay processors | full, and replay processors cost nothing when idle | KEDA operator (~150 Mi), one more moving part |

**Recommendation: C now, D in a later phase.**

### Design (option C)

Timing and Statistics already handle passings in any order (Timing deduplicates on installation and
`SourcePassingId`; Statistics is a recomputable projection over passing facts), so the replay lane needs **no
sessions**. That is what makes it scale: plain competing consumers instead of one session per transponder.

1. **Topology** (`topology.json`, chart values, development patch):
   - `velotime-agent / timing`: rule becomes `MessageName = 'PassingObservedV1' AND ReplayRequestId IS NULL`.
   - new `velotime-agent / timing-replay`, `requiresSession: false`, rule
     `MessageName = 'PassingObservedV1' AND ReplayRequestId IS NOT NULL`, `lockDuration` 1 min.
   - `velotime-timing / statistics`: add `AND Replay IS NULL` to the `PassingRecordedV1` rule.
   - new `velotime-timing / statistics-replay`, `requiresSession: false`, rule
     `MessageName = 'PassingRecordedV1' AND Replay IS NOT NULL`.
   - Expand/contract: the new subscriptions and the narrowed rules land together in one topology change; existing
     messages already in the `timing` subscription are still processed there.
2. **Timing replay consumer.** A `Timing:Processor:Mode` setting (`Live` default, `Replay`) on the existing
   Timing.Processor image. `Replay` registers only the `timing-replay` consumer, without sessions, with
   `Instances(4)` and prefetch. It records passings exactly as today (the `ReplayRequestId` outcome counters stay)
   and sets the header `Replay=<ReplayRequestId>` on the `PassingRecordedV1` it enqueues.
3. **Timing outbox back-pressure.** Both lanes share `timing.smb_outbox`. Rather than a second outbox table (check
   whether SlimMessageBus supports one per child bus in the Phase 4 spike), the replay consumer waits while the
   outbox has more than `Timing:Replay:MaxPendingOutbox` (default 500) undelivered messages, using the pending count
   the outbox metrics already read. With batches of 100 that keeps live events at most about a second behind. While
   it waits, its messages stay locked; with prefetch kept small they are simply redelivered later.
4. **Statistics replay consumer.** A `Statistics:Processor:Mode` setting the same way. `Replay` consumes
   `statistics-replay` without sessions, stores the passing facts and enqueues recompute requests with a new reason
   `Replay`. The claim order becomes `ORDER BY (reason = 'Replay'), (reason <> 'Passing'), id`, so live passings go
   first, then configuration and admin work, then replays.
5. **Deployments** (chart): `module-timing-replay-processor` and `module-statistics-replay-processor`, the same images
   with `Mode=Replay`, 1 replica each in Phase 4 (0 to 2 with KEDA in Phase 5). The live processors keep their
   32 session slots for live riders only.
6. **Recompute capacity.** The live Statistics processor's recompute worker also drains `Replay` requests when it is
   idle. The replay Statistics processor runs a recompute worker too, so replays add workers rather than taking them.
   Both lanes stop at the database: with a single 2 vCPU PostgreSQL node, more than about 4 workers in total only
   adds lock waits.
7. **Agent pacing.** Add `Agent:Replay:MaxPassingsPerSecond` (default 200) so a long Source replay (legacy, 15M rows)
   cannot fill the topic quota faster than the replay lane drains it. At 200/s the legacy history takes about 21
   hours, which can run over a weekend night or two.
8. **Monitoring.** The dead-letter monitor and backlog gauges cover the two new subscriptions; the runbook's
   "follow the passing" section gets the replay lane.

### KEDA (option D)

- Install KEDA from its Helm chart in `infrastructure/keda` (both clusters).
- One `ScaledObject` per replay Deployment with the `azure-servicebus` trigger on its subscription
  (`topicName`, `subscriptionName`, `messageCount: 500`), `minReplicaCount: 0`, `maxReplicaCount: 2`,
  `cooldownPeriod: 600`. Authentication through a `TriggerAuthentication` reading a connection string from Key Vault
  with the rights KEDA needs to read subscription runtime properties (check whether Listen is enough; otherwise the
  Manage string the topology job already uses).
- Optional: scale the replay Statistics processor on the recompute queue instead, with KEDA's `postgresql` trigger on
  `SELECT count(*) FROM statistics.recompute_request WHERE reason = 'Replay'`, since that queue is where replay work
  piles up after Timing.
- Gain: about 0.5 to 1 GiB of memory free outside replays, which matters on this cluster (Part 1), and replays start
  without anyone scaling by hand. Cap at 2: the database, not the pods, limits the rate.

## Phased steps

Phase 1 status: health endpoints and chart rollout settings are in the Phase 1 PR; per-service replica values and
measured requests go in the cluster overlays (Phase 2 for development, Phase 6 for production), and the Blazor
circuit check runs on development.

Phase 3 status: the rule is in `AGENTS.md` and the pull request template; the
[release-compat workflow](../.github/workflows/release-compat.yml) runs
[check-release-compat.py](../.github/scripts/check-release-compat.py) on pull requests into `v2`, including description
edits, so ticking a box re-runs it. It reads `Up()` of new migrations only, so editing an old migration is not caught.
It is a separate workflow (not part of `ci-ok`) so a description edit does not re-run the whole suite; add
`release-compat` as a required check in the `v2` branch rules. The runbook is [Maintenance releases](../README.md#maintenance-releases).

Phase 4 status: as designed above, with these details. Both lanes run the same image; `{Timing,Statistics}:Processor:Mode`
(`Live` default, `Replay`) picks the consumers, and `ReplayConsumers` (4) and `ReplayPrefetch` (0) size the replay
lane. The replay hosts run no loop-health, replay-expiry, outbox or backlog monitors (the live hosts keep them) and
watch only their own dead-letter queue. The Statistics replay host runs a recompute worker. Each processor chart
renders `<processor>-replay` (Deployment, ConfigMap with the mode, PDB above one replica), sharing the processor's
Secret and ConfigMap; `replay.enabled`, `replay.replicaCount`, `replay.consumers` and `replay.prefetch` tune it. The
recompute claim order is `Passing`, then everything else, then `Replay`. The agent paces replays with
`Agent:Replay:MaxPassingsPerSecond` (default 200). Lock duration stays at the Service Bus default (1 minute); the replay consumers renew a held message's lock for up to
30 minutes, and prefetch is off by default because prefetched locks are not renewed. A second outbox table was not needed.

Phase 5 status: `replay.autoscaling.enabled` on a processor chart renders a KEDA `ScaledObject` (0 to `maxReplicas` 2,
one replica per 500 active messages on the replay subscription, `cooldownPeriod` 600 s, polling every 30 s) and a
`TriggerAuthentication` on the Manage-rights `velotime-messagebus-management` Secret the topology job already uses
(KEDA reads subscription runtime properties, which needs Manage). The replay Deployment then omits `replicas`. The
Statistics replay lane scales on its subscription only: once it is empty and the pod scales down, the live Statistics
worker drains the remaining `Replay` recomputes when it is idle, so the `postgresql` trigger was not needed. KEDA itself
is installed by infra (`infrastructure/keda`).

Background recompute lane (2026-12-09): one recompute step rebuilds one transponder's whole range in one transaction,
and the live processor ran a single recompute loop, so a full-history recompute after a configuration change, an admin
job or a migration held live passings behind it even though they claim first. `Statistics:Recompute:Claims`
(`RecomputeClaimScope`: `All`, `Live`, `Background`) now splits the queue by `claim_priority`: `Live` claims and
expands only `Passing` requests, `Background` everything else, and a step takes only the transponder's requests in its
own scope, so the live lane never takes on a full-history request and the background lane leaves a rider's live
passings alone. The Statistics replay lane is the background lane (`Background` in its ConfigMap). The chart sets
the live processor to `Live` when that lane drains background work: it always runs (no autoscaling), or
`replay.autoscaling.database.enabled` adds KEDA's `postgresql` trigger on
`SELECT count(*) FROM statistics.recompute_request WHERE claim_priority > 0 AND (not_before_utc IS NULL OR not_before_utc <= now())`
(one replica per `targetRows`, 100), read through a `TriggerAuthentication` on the processor Secret's
`VELOTIMEDB_URI`. Otherwise (development, no replay lane) the live processor keeps `All`; `recompute.claims`
overrides. A configuration or admin recompute then starts within one KEDA polling interval plus pod start-up
(about a minute). The PostgreSQL server stays shared, so this isolates the processors, not the database.

| Phase | Repo | Work | Depends on |
| --- | --- | --- | --- |
| 0 | — | Owner answers the open questions below | |
| 1 | VeloTimer | Health endpoints in every environment; probes, strategy, PDB, spread, `preStop`, grace period and CPU requests in `velotime-library`; per-service replica and resource values; check Blazor circuits with 2 replicas | |
| 2 | infra | Development: replicas 2, measured memory requests; run the upgrade and node-drain test from Part 2 | 1 |
| 3 | VeloTimer | Migration/topology compatibility rule in `AGENTS.md` and the PR template; CI check for destructive migrations and removed rules; maintenance-release runbook section | |
| 4 | VeloTimer + infra | Replay lane: topology, Timing and Statistics `Replay` modes, outbox back-pressure, `Replay` recompute reason, agent rate limit, two replay Deployments; development topology patch updated; test with an AgentStore replay during live dummy traffic | |
| 5 | infra (+ chart) | KEDA in `infrastructure/keda`, ScaledObjects and TriggerAuthentication, replay Deployments at 0 replicas when idle | 4 |
| 6 | infra | `clusters/production` overlay, production Service Bus namespace (both namespaces into Terraform) and Key Vault secrets, DNS for `production.veloti.me`, `auth.veloti.me` and `api.veloti.me`, Keycloak 2 instances, pinned `GitRepository` tag, PostgreSQL maintenance window 00:00 Oslo; layout tests | 1 |
| 7 | infra | **Owner-approved** production Terraform apply and Flux bootstrap; smoke test; then agents pointed at production, the legacy replay with `cutoverUtc`, and `veloti.me` moved from v1 to production | 6 |

Phases 1, 3 and 4 can run in parallel. Production can go live after Phase 2 and 6 with the replay lane still pending,
but the legacy history import (Phase 7) should wait for Phase 4 so it does not hold up live passings on day one.

## Decisions (owner, 2026-12-02)

Answered in the open questions doc (https://claude.ai/artifact/CPaQB87ZbStVc8FaJn2mUB). "OK" means the recommendation.

1. **Hostnames:** Keycloak at `auth.veloti.me` and the third-party API at `api.veloti.me` from the start. The WebUI
   runs at `production.veloti.me` until v1 (which still serves `veloti.me`) is replaced; moving it to `veloti.me` is
   part of the v1 cut-over (WebUI route, certificate, Keycloak redirect URIs and audience).
2. **Release promotion:** pin production to a release tag and promote through a velotime-infra PR.
3. **Service Bus:** a separate production namespace (Standard); move both namespaces into Terraform.
4. **Capacity:** measure on development first; if the requests do not fit on two nodes, add a 4th node.
5. **Keycloak:** two instances.
6. **Breaking releases:** expand/contract by default with the CI check; announced maintenance releases allowed.
7. **Replay lane:** same topic with header routing to replay subscriptions and processors; KEDA (0 to 2) in a later
   phase.
8. **Database maintenance window:** any weekday at 00:00 (midnight) Oslo time.
9. **Telemetry:** not answered; the plan follows the recommendation (same destination as development, kept apart by
   `deployment.environment.name`, the current OpenTelemetry semantic convention attribute) unless the owner says
   otherwise.

## Open questions as asked

1. **Production hostnames:** `veloti.me`, `auth.veloti.me` and `api.veloti.me`? (Answered: WebUI at `production.veloti.me` until v1 is replaced; auth and api at `veloti.me`.)
2. **Release promotion:** pin production to a tag and promote through an infra PR (recommended), or follow `master`
   automatically?
3. **Service Bus:** a separate production namespace (recommended), and should both namespaces move into Terraform
   (they are created by hand today)?
4. **Capacity:** if measured requests do not fit on two nodes, add a 4th node (+€15/month) or run the low-traffic
   APIs with one replica?
5. **Keycloak:** two instances (about 700 Mi more), or accept a sign-in pause during Keycloak upgrades?
6. **Breaking releases:** expand/contract by default, with announced maintenance releases allowed when two steps are
   not worth it (recommended)?
7. **Replay lane:** same topic with header routing (recommended) or a separate topic; and KEDA in a later phase, or
   fixed single replay replicas only?
8. **Database maintenance window:** which weekday and hour (local time) for UpCloud's PostgreSQL maintenance, outside
   track hours?
9. **Telemetry:** same destination as development, separated by `deployment.environment`?
