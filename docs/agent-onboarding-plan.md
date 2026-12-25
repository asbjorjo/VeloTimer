# Plan: agent onboarding

Status: approved by the owner 2026-12-02; phases 1 to 5 built (see the "as built" notes below).
The legacy `velotimer-v1` agent mentioned below was removed on 2026-12-13 without being run.

### Phase 1 as built

- `Installation.AgentStatus` (`Pending`, `Active`, `Revoked`, stored as text) and a unique index on `agent_id`. The
  migration defaults the column to `Active`, so existing installations, and any the previous release creates during
  the rollout, stay in use. `timing.agent_credential` holds hashed enrollment codes; agent credentials arrive in phase 2.
- `AgentRegistrationService` and admin routes `POST /admin/installations/{id}/enrollment-code`, `/revoke` and
  `/reactivate`. A new code revokes the previous one; revoking revokes every credential. The admin list carries
  `agentStatus` and `enrollmentCodeExpiresAtUtc`.
- Timing never creates installations from agent messages any more. `InstallationService.GetAllowedInstallationForAgent`
  throws `AgentNotAllowedException` for unknown and revoked agents, and the Timing processor runs `AgentGateInterceptor`
  before every agent message handler; `AgentGateErrorHandler` dead-letters those messages with reason `UnknownAgent`
  or `RevokedAgent` and counts them (`velotime.module.timing.agent.rejected_messages`).
- **Deviation:** phase 1 lets `Pending` agents through as well as `Active` ones, because nothing can enroll before
  phases 2 and 4. Phase 5 (cut-over) tightens the gate to `Active` only.
- Admin → Timing installations shows the agent status; the installation's **Agent access** tab issues a code (shown
  once, with copy), revokes and reactivates.
- Bootstrap seeds `x2-sola-dev` and `velotimer-v1` as `Active`, so local AppHost agents keep working.

### Phase 2 as built

- `POST /api/timing/agents/enroll` and `POST /api/timing/agents/token` on the Timing API (`AgentEndpoints`), anonymous
  and rate limited per client address (last `X-Forwarded-For` entry; 10 and 60 requests a minute by default). They
  live under the API's existing `/api/timing` route, so no gateway change is needed.
- Enrollment uses the code with a conditional update, so it works once also under concurrency, revokes any earlier
  agent secret, stores the new one hashed (`vta_` and 32 random bytes in base64url) and sets the installation
  `Active`. Refusals are a plain 401 for the caller and are logged and counted by reason.
- `AgentTokenIssuer` signs the two tokens with `ConnectionStrings:AgentTokenSend` and `ConnectionStrings:AgentTokenListen`
  (both rules on the same namespace; the token route answers 503 until both are set). Each token use stamps the agent
  credential, and Admin shows when the agent last fetched tokens.
- Metrics `velotime.module.timing.agent.enrollments`, `agent.refused_credentials` and `agent.tokens_issued`.
- **Not built:** the token response does not say whether the control subscription exists. The reconciler (phase 3)
  creates it within 30 seconds of enrollment, and the agent's control consumer retries until it is there.

### Phase 3 as built

- `AgentSubscriptionReconciler` runs in the live Timing processor when `ConnectionStrings:MessageBusManagement` is set
  (`Timing:AgentSubscriptions:Enabled` turns it off). **Deviation:** instead of an `AgentRegistrationChanged` outbox
  event it reads the installations' agent status every 30 seconds and reconciles when it changed, plus a full sweep
  every 5 minutes. That keeps the reaction within 30 seconds without a new message, topic rule or subscription.
- Active agents get a subscription with one rule, `default`, a correlation filter on `AgentId` (the same rule
  SlimMessageBus makes, so self-provisioned subscriptions already match). Existing subscriptions of active agents are
  adopted: marked with user metadata `velotime:agent-subscription` and their rules repaired (the agent filter is added
  before catch-all or per-message rules are removed). Revoked agents and removed installations lose theirs; pending
  agents and unknown, unmarked subscriptions are left alone (unknown ones are logged once).
- The chart's `module-timing-processor.secrets.MessageBusManagement` (or `ConnectionStrings__MessageBusManagement` in
  its existing Secret) turns it on. Infra gives the dev and production processors the management connection and
  drops the hand-declared control subscriptions from the dev topology patch.

### Phase 4 as built

- `agent.identity` (one row, `id = 1`) in the agent's own database holds the agent ID, the agent secret, a SHA-256 of
  the enrollment code it came from, the namespace and the topic and subscription names.
- With `Agent:ApiUrl` set, `ConfigureAgent` applies the agent store migrations and enrolls before it configures the
  bus, because the agent ID and entity names are part of the bus configuration. A restart reuses the stored identity
  and calls nothing. A configured code that differs from the stored one (case, spaces and dashes ignored) enrolls
  again, so a re-install or a reactivated agent needs only the new code, not a wiped database. A refused code, or no
  code and no identity, fails start-up with a message for the operator. If `VELOTIME_AGENT` is also set it must match
  the enrolled ID (the legacy agent chart keeps it as that check).
- `AgentTokenProvider` (hosted, registered before the bus) fetches both tokens, waits up to 15 seconds for the first one
  at start-up, then refreshes at half-life and backs off 1, 2, 4 … 60 seconds after failures. It updates two
  `AzureSasCredential`s in place; until the first token they hold a placeholder that Service Bus refuses, so messages
  wait in the outbox. `velotime.agent.token.expired` is 1 while tokens are missing or expired. A refused secret is
  logged as an error and retried at the cap, since an administrator may reactivate the agent.
- Two child buses: `agent-send` (producers, outbox) and `agent-control` (control consumers), each with its own
  `ServiceBusClient` and token, neither provisioning topology. Outbox messages are routed to `agent-send` when locked,
  so messages left pending from static mode are sent, not aborted for having no matching bus.
- Static mode (`ConnectionStrings:MessageBus` and `VELOTIME_AGENT`, no `ApiUrl`) keeps one bus on the connection
  string for AppHost and the tests, but no longer provisions the control subscription: with phase 3 merged, the
  Timing processor's reconciler owns it in every mode. AppHost passes `MessageBusManagement`, when configured, to the
  Timing processor as well as the topology job.
- The `velotime-migration` chart sets `Agent__ApiUrl` to `http://module-timing-api/` for the legacy agent, whose Secret
  now carries `Agent__EnrollmentCode` instead of the message bus connection string (velotime-infra).

### Phase 5 as built

- The gate accepts `Active` agents only: `Pending` agents are dead-lettered with reason `PendingAgent`, ending the
  phase 1 deviation. Bootstrap still seeds `x2-sola-dev` and `velotimer-v1` as `Active` for local AppHost runs.
- Operator runbook [agent-onboarding.md](agent-onboarding.md), including the contract for agents not built on the
  library; the app developer guide links to it.
- Owner steps in dev: enroll `velotimer-v1` (its code is in the vault) and `x2-sola-dev` (rebuilt on the phase 4
  library, keeping its database so its outbox survives), then regenerate the `velotime` runtime rule key, update
  `velotime-messagebus` and restart the services, so copies of the old key on venue PCs stop working.

## Goal

Bringing a new timing agent (X2, P3, the `velotimer-v1` legacy agent, the dummy agent) online should be a short,
safe routine: no hand-edited Service Bus topology, no namespace credential copied onto a venue PC, and an
administrator who can see, and switch off, every agent that is allowed to talk to VeloTime.

The owner asked to compare two shapes:

- **(a) Self-registration.** The agent starts for the first time, calls a service, and the service creates the
  control plane and the agent record.
- **(b) Admin registration.** An administrator registers the agent in Admin and hands the operator a secret.

## Recommendation

**Option (b), with the service doing all the provisioning.** The administrator registers the agent in
Admin → Timing installations and gets a one-time **enrollment code**. The operator puts the API address and that code
into the agent's configuration. On first start the agent trades the code for its own long-lived credential, and from
then on it asks the Timing API for **short-lived Service Bus tokens** that only let it send to the agent topic and
read its own control subscription. The Timing processor creates and deletes the per-agent control subscriptions.

So the agent never holds a namespace key or Manage rights, a leaked enrollment code is worthless after first use
or 48 hours, revoking an agent takes effect within the token lifetime (one hour), and the operator copies one value.
This is the "security token service" pattern Microsoft recommends for Service Bus clients that are not trusted
services ([Service Bus SAS](https://learn.microsoft.com/azure/service-bus-messaging/service-bus-sas)).

## What happens today

- Every agent is configured with `VELOTIME_AGENT` (its ID) and `ConnectionStrings__MessageBus`, the runtime
  namespace connection string (`velotime-messagebus` in Key Vault).
- The agent provisions its own control subscription on `velotime-agent-control`, named after its agent ID with an
  `AgentId` correlation filter (`agent/src/Agent/HostingExtensions.cs`, `ConsumeControl`). Creating a subscription needs
  **Manage** rights, so every agent, including one on a PC at a velodrome, holds a credential that can delete or
  rewrite any topic in the namespace.
- The agent's identity is just the `AgentId` application property it stamps on its own messages. Nothing checks it.
- Timing creates an `Installation` the first time it sees an unknown `AgentId`
  (`InstallationLayoutHandler`, `GetInstallationForAgent ?? CreateInstallationForAgent`). Admins can also create an
  installation with an agent ID in Admin.
- The dev topology patch in velotime-infra still declares `x2-sola-dev` and `velotimer-v1` control subscriptions by
  hand, though the comment above them says agents provision their own.
- The research note `docs/research/messaging-infrastructure-provisioning.md` §6 already flagged that dynamic agents
  need an explicit onboarding owner and that agent-side provisioning should be narrow and deliberate.

## Options compared

| | (a) Self-registration on first start | (b) Admin registers, operator gets a code (recommended) |
|---|---|---|
| Operator steps | Install, set API URL and a bootstrap secret, start | Install, set API URL and enrollment code, start |
| Admin steps | Approve the pending agent afterwards (needed, see below) | Register first, copy the code to the operator |
| What proves the agent is legitimate | A shared bootstrap secret plus admin approval | A one-time code bound to one registration |
| Leaked secret | A shared bootstrap secret lets anyone queue registrations until it is rotated for every venue | Useless after first use or expiry; affects one agent |
| Agent ID | Chosen by the operator, collisions and typos land in Timing | Chosen by the admin, checked unique at registration |
| Matching a pending agent to a venue | Admin guesses from host name, agent type, first loop layout | Not needed: the admin created it for that venue |
| Facility assignment | After approval | Can be set at registration, so the first passing lands in the right facility |
| Control plane provisioning | Service, on approval | Service, on registration |
| Extra moving parts | Pending queue, approval UI, spam limits on an anonymous endpoint | Enrollment code issue and show-once UI |

Without an approval step, (a) means anyone who can reach the API and knows the bootstrap secret can feed passings into
statistics. With approval, (a) becomes (b) with the steps in the other order, plus a matching problem and an
anonymous endpoint to protect. The venues are few and every agent is set up deliberately by someone talking to the
owner, so the extra step in (b) costs little.

Two other shapes were considered and set aside:

- **Agents as Keycloak clients** (client credentials). Standard, but Admin would have to drive the Keycloak admin
  API, and the agent still needs a Service Bus token, so the token service is needed anyway. Our own agent
  credential, stored hashed like personal access tokens, is less to run.
- **Keep shared connection strings, but Send/Listen only.** Removes Manage, but every agent can still read every
  other agent's commands and nothing can be revoked per agent.

## Design

### 1. Agent registration (Timing)

`Installation` gains an enrollment lifecycle. The agent record stays the installation: Timing already owns it, Admin
already lists it, and capabilities, loop health and facility assignments hang off it.

- `Status`: `Pending` (registered, not enrolled), `Active`, `Revoked`.
- `AgentId` becomes required, unique and admin-chosen at registration: lowercase slug, 3 to 50 characters, the same
  shape as today's IDs (`x2-sola-dev`, `velotimer-v1`). It names the control subscription, so it must stay within
  Service Bus subscription name rules.
- New table `timing.agent_credential`: installation ID, kind (`Enrollment` or `Agent`), SHA-256 hash of the secret,
  created, expires (enrollment only), used/last used, revoked. At most one live enrollment code and one live agent
  credential per installation.
- Timing **stops creating installations from messages**. A message whose `AgentId` is not an `Active` installation is
  dead-lettered with reason `UnknownAgent` or `RevokedAgent` and counted (`timing.agent.rejected_messages`), so a
  misconfigured agent shows up in metrics instead of as a stray installation.

### 2. Admin flow (WebUI, Admin → Timing installations)

- **Register agent**: agent ID, description, timing system, optional facility (with the usual dated assignment).
  Saves a `Pending` installation and shows the enrollment code once, with a copy button and the two configuration
  lines the operator needs.
- **New enrollment code** on an existing installation: for re-installs or a wiped agent database. Using it replaces
  the agent credential, so the old copy stops working.
- **Revoke**: marks the installation `Revoked`, revokes its credentials, deletes its control subscription. History
  (passings, statistics) stays. **Reactivate** issues a fresh enrollment code.
- The installation list shows the status, when the agent last fetched a token, and its last capability report.
- Gated by the existing `AccessPolicies.Installations` policy.

### 3. Enrollment and tokens (Timing API, public route)

Two anonymous-but-secret-protected endpoints on the Timing API's existing HTTPRoute, rate limited per IP:

- `POST /agents/enroll` with `{ enrollmentCode }`. Returns `{ agentId, agentSecret, namespace, topics }`. Marks the
  code used and the installation `Active`. The agent secret is 32 random bytes, returned once, stored hashed.
- `POST /agents/token` with the agent secret as a bearer header. Returns two SAS tokens and their expiry:
  - **send**: `sr = sb://<ns>/velotime-agent`, signed with a namespace rule that has **Send** only;
  - **listen**: `sr = sb://<ns>/velotime-agent-control/subscriptions/<agentId>`, signed with a namespace rule that
    has **Listen** only. The `sr` scope limits it to the agent's own subscription.

  Token lifetime one hour, the agent refreshes at half-life. The response also says whether the control subscription
  exists yet, so the agent can log "waiting for provisioning" instead of failing.

**When the token service is unavailable.** Nothing is lost; delivery is delayed:

- The agent refreshes at half-life (30 minutes before expiry) and retries with backoff (capped at one minute) until it gets a token, using its long-lived agent credential, so the
  Timing API can be down for 30 minutes without any effect on the agent.
- Past expiry, Service Bus closes the agent's links. Passings keep landing in the agent's local outbox, exactly as
  during a Service Bus or network outage today ([agent messaging and outage recovery](guides/agents.md#agent-messaging-and-outage-recovery)),
  and are sent in order once a token arrives. The control consumer reconnects at the same time.
- An agent whose credential is fine but whose last token has expired logs a warning and reports
  `velotime.agent.token.expired` (gauge), so a long outage is visible.
- Upgrades don't cause this: the Timing API runs with the zero-downtime settings from the production cluster plan.

Enrollment codes: 20 base32 characters in groups (`VT-XXXXX-XXXXX-XXXXX-XXXXX`), 100 bits, 48 hour expiry, hashed
at rest. Easy to read over the phone, impossible to guess within the rate limit.

The two signing rules (`agent-token-send`, `agent-token-listen`) live on the namespace, and only the Timing API gets
their keys. Rotating a rule's key cuts every agent off within seconds for new connections and within the hour for
open ones, and agents recover by themselves on their next token request: a cheap emergency stop.

### 4. Control plane provisioning (Timing processor)

A `AgentSubscriptionReconciler` hosted service in the Timing processor, with the management connection string
(`velotime-messagebus-management`, already used by the topology job):

- on an `AgentRegistrationChanged` outbox event, and on a five-minute sweep, makes the set of subscriptions on
  `velotime-agent-control` match the `Active` installations: creates `<agentId>` with the `AgentId` correlation
  filter, deletes subscriptions of revoked or deleted installations;
- leaves subscriptions it does not recognise alone, but logs them, so a hand-made subscription is noticed.

The topology job keeps owning the static topology (topics, service subscriptions). Per-agent subscriptions are
the reconciler's alone, and come out of the dev topology patch in velotime-infra.

### 5. Agent library (`VeloTime.Agent`)

- New configuration: `Agent:ApiUrl` and `Agent:EnrollmentCode` (environment `VELOTIME_Agent__ApiUrl`,
  `VELOTIME_Agent__EnrollmentCode`). `VELOTIME_AGENT` and `ConnectionStrings__MessageBus` go away in this mode; the
  agent ID comes from enrollment.
- On start: if `agent.identity` (new table in the agent's own database, next to its outbox) holds no credential,
  enroll with the code and store the result. A used or expired code fails start-up with a clear message telling the
  operator to ask for a new code.
- `AgentTokenProvider` fetches and refreshes tokens; the bus is built with `AzureSasCredential` and updates it in
  place on refresh (`ServiceBusClient(fullyQualifiedNamespace, AzureSasCredential)`). Publishing and the control
  consumer use separate SlimMessageBus child buses, because one SAS token cannot cover both entities.
- The agent **no longer provisions** its control subscription (`SubscriptionName` stays, the topology call goes).
- **Static mode** stays for local development and tests: if `ConnectionStrings__MessageBus` is set and no
  `ApiUrl`, the agent behaves as today. AppHost and Workers.Test use it; the chart and production do not.
- Agents not built on the library follow the same contract: two HTTP calls, then plain Service Bus with SAS. The
  contract goes into `docs/app-developer-guide.md`.

### 6. In-cluster agents

The legacy agent (`velotime-agent-legacy`) enrolls like any other: its Secret carries `Agent__ApiUrl` (the internal
Timing API service) and an enrollment code instead of `ConnectionStrings__MessageBus`. Its credential lives in its
agent schema in `velotimedb`, so restarts don't need a new code. Dropping that schema means issuing a new code.

### 7. Infra (velotime-infra)

- Namespace SAS rules `agent-token-send` (Send) and `agent-token-listen` (Listen) per environment, keys in Key Vault,
  synced to the Timing API secret. Hand-made for now; they move into Terraform with the namespaces (production
  cluster plan, phase 6).
- Remove the hand-declared `x2-sola-dev` and `velotimer-v1` control subscriptions from the dev topology patch.
- `velotime-agent-legacy` Secret: drop the message bus connection string, add the enrollment code.
- After rollout, rotate the namespace key that agents held (`velotime-messagebus`) so old copies on venue PCs stop
  working, and confirm only cluster services use it.

### 8. Runbook

`docs/agent-onboarding.md` for operators: register, send code, configure, start, check the installation turns
`Active` and reports capabilities; re-installing; revoking; the emergency key rotation.

## Phases

1. **Registration and gate.** Installation status, `agent_credential`, Admin register / new code / revoke, Timing
   stops auto-creating installations and dead-letters unknown and revoked agents. Existing installations migrate to
   `Active` (alpha: no other compatibility).
2. **Enrollment and token service.** `/agents/enroll`, `/agents/token`, rate limits, SAS signing, metrics. Infra: the
   two namespace rules and Timing API secret keys.
3. **Subscription reconciler.** Timing processor reconciler and event; infra removes the hand-declared control
   subscriptions.
4. **Agent library.** Identity table, enrollment, token refresh, child buses, no self-provisioning, static mode for
   dev. Legacy agent and its chart move to enrollment; infra Secret change.
5. **Cut-over.** Enroll `x2-sola-dev` and `velotimer-v1` in dev, rotate the runtime key away from agents, runbook,
   app developer guide, "What's new" not needed (admin-only).

### Tests

- Enrollment: single use under concurrency, expiry, replacing a credential, revoked installation.
- Token service: `sr` scopes and rights (unit, against the documented signing format), refresh, revoked credential
  gets 401.
- Timing gate: unknown and revoked agents dead-lettered, active passes.
- Reconciler: creates, deletes, leaves unknown subscriptions alone (fake administration client).
- Agent: enroll-once, restart reuses credential, refresh updates the credential in place, static mode unchanged.

## Confirmed decisions (owner, 2026-12-02)

1. **Option (b)**: admin registers the agent and hands the operator a one-time enrollment code.
2. **X2 and P3 agents use the `VeloTime.Agent` library**, so enrollment and token refresh live there. The HTTP plus SAS
   contract is still written down in the app developer guide.
3. **Token lifetime one hour**, refreshed at half-life. The owner asked what happens when the service is unavailable
   before the agent can refresh: see "When the token service is unavailable" under section 3 (outbox buffers, nothing
   is lost).
4. **Spoofing between enrolled agents is accepted for now** and noted here; revisit with more venues or unknown
   operators.
5. **Enrollment codes expire after 48 hours.**
6. **Signing rules by hand in dev now**, moved into Terraform with the namespace work (production cluster plan, phase 6).
