# Timing agents

How agents deliver passings, take commands, enroll and get their settings. To connect one, follow the
[agent onboarding runbook](../agent-onboarding.md); the projects are in [agent/](../../agent/README.md).

## Agent Messaging and Outage Recovery

Concrete hardware agents live outside this solution and use
[ConfigureAgent()](../../agent/src/Agent/HostingExtensions.cs) and
[MessagingService](../../agent/src/Agent/Service/MessagingService.cs). `Agent.Dummy` is only a
local simulator. Keep `VELOTIME_AGENT` set: outbound events retain the `AgentId`
and `MessageName` headers, existing topics, and session correlation (agent ID for
configuration/status, transponder type and ID for passings).

A successful `MessagingService` call means **durable acceptance in AgentDb**, not
Service Bus delivery. Each call publishes individual events into the PostgreSQL
outbox in one transaction; passing row inserts share that transaction. Database,
serialization, and cancellation failures propagate and roll back the call. Empty
batches do nothing. Passing IDs are deduplicated within each batch and checked
against storage on every call; existing rows are never overwritten or re-enqueued.
Use a DI scope per operation and do not call a scoped service concurrently.

Delivery is **at least once**, in the background, and pending events resume after
restart. Consumers must tolerate duplicate delivery; acceptance does not guarantee
exactly-once processing. The outbox maintains sequence: each poll locks the oldest
pending events (`MessageBus:OutboxPollBatchSize`, default 100, at most 100) in
timestamp order and sends them as Service Bus batches. The bulk send stops at the
first failed batch and only the delivered prefix is marked sent, so the failed event
and every later one stay pending and a later event cannot overtake a failed oldest
event. Set the batch size to 1 for one send per event. The limit of 100 is one
Service Bus bulk chunk: SlimMessageBus sends a larger poll in several chunks and keeps
going after a failed chunk, which would break the order. Batches mix sessions, which
needs non-partitioned topics (the topology job does not enable partitioning). Delivery attempts use
`int.MaxValue` rather than the three-attempt default. A permanent transport error
or an unresolvable event type blocks the backlog with logged errors, rather than
dropping or quarantining the event; operators must repair the underlying cause.
This orders outbox dispatch, not processing across independent Service Bus sessions.

Idle polling defaults to five seconds. Set `MessageBus:OutboxPollIdleSleep`
(environment variable `VELOTIME_MessageBus__OutboxPollIdleSleep`, e.g. `00:00:05`)
to a positive duration. Azure SDK sends use exponential retries with two retries,
one-second initial delay, five-second maximum delay, and a ten-second timeout per
try. These bounded transport attempts run in the background, not hardware callbacks.
Delivered messages are deleted every ten minutes once they are an hour old (in batches of 1,000 until none are left); pending messages are kept.
Monitor PostgreSQL disk capacity and error logs during prolonged outages.

The agent reports its outbox on the `VeloTime.Agent` meter, with the same instrument
names as the server outboxes and the tag `outbox=agent`:
`velotime.messaging.outbox.pending`, `.oldest_age` (s) and `.aborted` (sampled from
AgentDb every `MessageBus:OutboxSampleInterval`, default 15 s),
`velotime.messaging.outbox.enqueued` (by `message_type`), `.sent`, `.send_failures`,
`.dispatch.size` (messages per poll) and `.dispatch.duration` (s, lock to outcome,
by `outcome`). Under track traffic, compare the enqueue and send rates: a pending
count that grows while sends succeed means delivery is too slow; a growing oldest age
with `send_failures` rising means delivery is blocked. See
[statistics-operations-runbook.md](../statistics-operations-runbook.md#signals).

Inspect the backlog in the AgentDb database (`ConnectionStrings__AgentDb`):

```sql
SELECT id, timestamp, message_type, delivery_attempt, delivery_complete, delivery_aborted
FROM agent.smb_outbox
WHERE NOT delivery_complete
ORDER BY timestamp;
```

**Upgrade:** bump the external concrete agent dependency to
`VeloTime.Agent` **2.1.0-alpha.25** or later and deploy it with persistent AgentDb
storage and the existing migrations. No new schema migration or event contract is
required for this fix. Previously bypassed collection events cannot be recovered
from the outbox; inspect any rows already marked `delivery_aborted` by older
versions, since this upgrade does not automatically reset them. Concrete agents
must still guard hardware SDK callbacks against propagated local persistence,
serialization, cancellation, and hardware failures, retaining data for retry rather
than treating a failed enqueue as successful. Do not directly publish event
collections via `IMessageBus`: SlimMessageBus 3.4 bulk publishing bypasses the outbox.
Existing public service methods remain available; cancellation-token overloads are
additive.

Agent outbox integration tests create/drop isolated PostgreSQL databases. Set
`VELOTIME_TEST_OUTBOX_POSTGRES` to a test connection with those privileges and run:

```sh
OIDC_AUDIENCE=https://build.invalid dotnet test src/VeloTime.Workers.Test --filter FullyQualifiedName~AgentOutboxTests
```

## Agent Control and Capability Reports

Commands to agents (`PauseAgentCommand`, `ResumeAgentCommand`,
`ReportCapabilitiesCommandV1`, and `ReplayPassingsCommandV1`) travel on
the `velotime-agent-control` topic, separate from the hardware traffic on
`velotime-agent`. The topology job declares the topic only. Each agent has its own
subscription, named after its agent ID, with one rule (`default`): a correlation filter
on the `AgentId` application property. Timing publishes commands through its outbox
with `AgentId` set and a 15-minute Service Bus time to live, so an agent that is
offline longer does not act on stale commands.

The live Timing processor owns these subscriptions when it has a Manage-rights
connection (`ConnectionStrings__MessageBusManagement`; chart value
`module-timing-processor.secrets.MessageBusManagement`). Every 30 seconds it reads the
agents' registration and, when it changed (and every 5 minutes anyway), makes the
subscriptions match: an `Active` agent gets one (an existing one is adopted and its
rules repaired), a revoked agent or a deleted installation loses it, `Pending` agents
are left alone, and a subscription that matches no installation and was not made by
the processor is logged and left alone. Subscriptions it made carry the user metadata
`velotime:agent-subscription`. Settings: `Timing:AgentSubscriptions:Enabled`,
`PollInterval`, `SweepInterval`. Without the connection, agents still provision their
own subscription at startup, which needs Manage rights on their runtime connection
(static mode, local development) ([agent-onboarding-plan.md](../agent-onboarding-plan.md)).

Every agent sends `AgentCapabilitiesV1` on `velotime-agent` at startup, when a
registered `IAgentCapabilityProvider` raises `CapabilityChanged`, and when asked with
`ReportCapabilitiesCommandV1`. Timing stores the latest report on the installation
(older reports are ignored) and shows it on the installation page, where an admin can
ask for a new one. Pass the agent type to `ConfigureAgent("P3")` (or set
`Agent:AgentType`); it should be the same constant the agent passes to
`PassingId.Create`. `Agent:AgentVersion` overrides the reported version, and
`Agent:ReportCapabilities=false` turns reports off. An agent advertises
`control.pause-resume` only when it registers an `IControlService`; without one the
pause and resume commands are logged and acknowledged. See
[passing-replay-plan.md](../passing-replay-plan.md) for the replay capabilities.

Agents export telemetry through `OTEL_EXPORTER_OTLP_ENDPOINT` like the services, and
send `service.version` from the same version as the capability report
(`Agent:AgentVersion`, else the entry assembly's version) unless
`OTEL_RESOURCE_ATTRIBUTES` already sets it. Set the environment there with the
current semantic convention attribute, for example
`OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=production`; the production
cluster collector adds the same attribute to every in-cluster signal.

Every agent that sends passings through `MessagingService` advertises `AgentStore`
passing replays: on `ReplayPassingsCommandV1` it re-sends the stored passings of a
range with the `ReplayRequestId` header and reports progress with
`PassingReplayStatusV1`. Set `Agent:Replay:AgentStoreEnabled=false` for an agent that
publishes passings some other way, since its store is empty. Replays go through the
same outbox in chunks and wait for it to drain, so live passings stay ahead, and are
paced to `Agent:Replay:MaxPassingsPerSecond` (default 200). On the platform they take a
separate replay lane (`timing-replay` and `statistics-replay` subscriptions and
processors). The operator procedure is in the
[operations runbook](../statistics-operations-runbook.md#replay-passings).

An agent that can read history from its decoder, timing server or database registers
one `IPassingReplaySource` singleton (`services.AddSingleton<IPassingReplaySource,
MySource>()`) and then also advertises `Source` replays, with the limits its
`Describe()` returns (`MaxRange = null` for none). Passings it reads are stored in the
agent store if missing and all of them are published. They must get the same passing
ID as when read live, or Timing records them as `DuplicateObservation` conflicts. Set
`ReadsInTimeOrder` when the source returns passings by ascending time, so a long
replay interrupted by a restart continues from its checkpoint. `ReadAsync` yields
`PassingReplayItem`s: a passing (it converts implicitly), or
`PassingReplayItem.Reject(reason)` for a record the agent cannot map, which is counted
as rejected instead of disappearing. The source must end the enumeration itself once
the range is covered (with its own idle timeout if the decoder has no end signal);
the library cancels it after `Agent:Replay:SourceMaxDuration` (default 6 hours) and
fails the replay as `Timeout`. Throw `PassingReplaySourceUnavailableException` when
the decoder or server drops, so the replay fails as `SourceUnavailable` rather than
with a generic error. Passings read before a failure are always published. An agent
with several sources, such as one decoder per loop, lists every configured loop in
`PassingReplayCapability.Loops` with its availability and, if they differ, its oldest
time. `Source` then stays advertised while any loop can be replayed, and a request that
covers an unavailable loop, or names no loops while one is unavailable, is rejected as
`LoopUnavailable`; one for several loops that starts before the oldest time of any of
them is rejected as `LoopsNotCovered`. The dummy agent's fake
source (`Dummy:ReplaySource:Enabled`, on in Development) shows both modes locally.

## Agent Enrollment and Tokens

Agents are registered by an administrator (Admin → Timing installations → **Agent access**), and Timing
dead-letters messages from agents that are unknown, not enrolled yet (`Pending`) or revoked. The operator procedure is
the [agent onboarding runbook](../agent-onboarding.md); the design is in
[agent-onboarding-plan.md](../agent-onboarding-plan.md). The Timing API trades the one-time enrollment code
for a long-lived agent secret and the secret for one-hour Service Bus SAS tokens:

- `POST /api/timing/agents/enroll` with `{ "enrollmentCode": "…" }` returns the agent ID, the agent secret
  (once), the namespace and the topic and subscription names. A code works once and for 48 hours; a new code
  replaces the agent secret when it is used. Codes are `VT1.<base64url API root>.<secret>` when the Timing API has
  `Agents:EnrollmentApiUrl` (chart `module-timing-api.agents.enrollmentApiUrl`), so the agent learns where to enroll from the code;
  the route accepts the whole code or only its secret. Without the setting, codes are bare `VT-…` secrets.
- `POST /api/timing/agents/token` with `Authorization: Bearer <agent secret>` returns a **send** token for
  `velotime-agent` and a **listen** token for `velotime-agent-control/subscriptions/<agentId>`.

Both routes are anonymous and rate limited per client address (`Agents:EnrollRequestsPerMinute`, default 10;
`Agents:TokenRequestsPerMinute`, default 60), taken from the last `X-Forwarded-For` entry the gateway adds. Tokens
are signed with two namespace shared access rules, configured on the Timing API as
`ConnectionStrings__AgentTokenSend` (a rule with **Send** only, `agent-token-send`) and
`ConnectionStrings__AgentTokenListen` (**Listen** only, `agent-token-listen`). Until both are set the token route
answers 503. Rotating a rule's key is the emergency stop: open links close within the hour, new ones fail at once,
and agents recover on their next token request. Metrics: `velotime.module.timing.agent.enrollments`,
`…agent.refused_credentials` (by endpoint and reason) and `…agent.tokens_issued`.

On the agent side, `VeloTime.Agent` needs only `Agent:AgentId` and, on the first start, `Agent:EnrollmentCode`
(environment `VELOTIME_Agent__AgentId` and `VELOTIME_Agent__EnrollmentCode`; `VELOTIME_AGENT` is an alias for the ID).
It enrolls at the address in the code (only `https`, or `http` for localhost and cluster service names), checks that
the code belongs to its agent ID, and stores the identity and the address in `agent.identity` next to its outbox; later
starts reuse them, and a different code enrolls again. `Agent:ApiUrl` overrides the address (development, or codes
without one). A used or expired code stops start-up with a message to ask for a new code. Tokens are refreshed at
half-life with backoff capped at one minute; while they are missing or expired, messages wait in the outbox and the
gauge `velotime.agent.token.expired` is 1. Publishing and the control consumer use separate buses, one token each,
and no agent provisions topology (the Timing processor creates each control subscription). With
`ConnectionStrings__MessageBus` and no enrollment settings the agent runs in static mode on that connection string and
`VELOTIME_AGENT`, as AppHost and the tests do.

### Agent image registry

Operators pull agent images with their installation's own login to the agent image registry, an Azure Container
Registry shared by all environments (development pulls `alpha` tags, production `latest`) and created by velotime-infra `terraform/agent-registry`
([agent-registry-access-plan.md](../agent-registry-access-plan.md)). Admins with `timing.manage` issue, renew and
revoke it on **Agent access** → **Agent images**; the Timing API calls Azure Resource Manager with its
Keycloak-brokered identity, which holds a custom role on that registry only. It needs `AgentRegistry__ResourceId`,
`AgentRegistry__LoginServer`, `AgentRegistry__TokenPrefix` (`agent-` on production, `agent-dev-` on development) and
optionally `AgentRegistry__Repositories` (vault `velotime-agent-registry-*`) plus
`AzureIdentity`; without them the tab says no registry is set up and issuing answers 503.

### Agent configuration

Agents describe their settings and fetch them from Timing instead of reading local files
([agent-remote-configuration-plan.md](../agent-remote-configuration-plan.md)). With the agent secret as bearer:
`PUT /api/timing/agents/configuration/schema` stores the agent's settings schema (one JSON Schema object per section,
in the subset the plan describes), `GET /api/timing/agents/configuration` returns the latest saved version with
secrets in clear (`ETag` per version, `304` when unchanged), and `POST /api/timing/agents/configuration/status`
records what the agent did with it. Platform administrators read and save versions through
`/api/timing/admin/installations/{id}/configuration`; a save sends `ConfigurationChangedV1` on the control topic to
agents on control protocol 2 or later. Secret settings are encrypted with `Agents__ConfigurationKey` on the Timing API
(32 random bytes in base64, vault secret `velotime-agent-configuration-key`); keep a rotated key readable in
`Agents__PreviousConfigurationKeys__0`. Without the key, Timing refuses to store secrets.

Agents built on the library declare their settings with `builder.AddAgentSettings<TOptions>(section, configurationPath)`
after `ConfigureAgent`; enrolled agents fetch their configuration at start-up (the last valid copy cached in
`agent.configuration` if Timing can't be reached or the new version is invalid), follow changes on `ConfigurationChangedV1` and every 5 minutes, and report `Applied`,
`Rejected`, `RestartPending` or `WaitingForConfiguration`. Workers that need the configuration await
`IAgentConfigurationGate`. A change to a `[RestartRequired]` setting makes the agent exit with code 75, so run it under a
service manager that restarts it (compose `restart: unless-stopped`, systemd `Restart=on-failure`, Kubernetes).
Environment variables and the command line still win over remote values and are reported as local overrides.

In Admin, platform administrators edit the settings on the installation's **Configuration** tab (form rendered from
the agent's schema, secrets write-only, **History** with per-setting changes and **Restore**). To set up an installation
before its agent first starts, give it the expected **Agent type** on the installation form; the settings of that type
(reported by any agent of it) can then be saved, and the agent finds them on its first start.
