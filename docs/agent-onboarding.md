# Agent onboarding runbook

How to connect a timing agent (an X2 or P3 decoder PC, or an in-cluster agent) to VeloTime, re-install one, and cut one
off. The design is in [agent-onboarding-plan.md](agent-onboarding-plan.md); the API details are in the README under
[agent enrollment and tokens](../README.md#agent-enrollment-and-tokens).

Timing only accepts messages from **enrolled** agents: an installation whose agent status is `Active`. Messages from
an unknown, pending or revoked agent are dead-lettered on the `timing` and `infrastructure` subscriptions with reason
`UnknownAgent`, `PendingAgent` or `RevokedAgent`, and counted in `velotime.module.timing.agent.rejected_messages`.

## Connect a new agent

1. **Register the installation.** Admin → Timing installations → New. Choose the agent ID (lowercase letters,
   digits and dashes, for example `x2-sola`); it names the agent's control subscription and cannot be changed later.
   Pick the timing system and, if known, the facility. The installation starts as **Waiting for enrollment**.
2. **Issue a code.** Open the installation → **Agent access** → **New enrollment code**. Copy the code
   (`VT-XXXXX-XXXXX-XXXXX-XXXXX`); it is shown once and works once, for 48 hours.
3. **Send the operator the code and the API address.** Read it out or send it; case, spaces and dashes don't matter.
4. **Configure the agent** (environment variables, or the same keys in `appsettings.json`):

   ```text
   VELOTIME_Agent__ApiUrl=https://api.veloti.me/          # development: https://api.development.veloti.me/
   VELOTIME_Agent__EnrollmentCode=VT-ABCDE-FGHIJ-KLMNO-PQRS2
   ```

   Leave `ConnectionStrings__MessageBus` unset. `VELOTIME_AGENT` is optional; if set it must equal the agent ID.
5. **Start the agent.** It enrolls, stores its identity and secret in its own database (`agent.identity`, next to the
   outbox) and fetches one-hour Service Bus tokens. The installation turns **Enrolled**, and within 30 seconds the
   Timing processor creates its control subscription. The Agent access tab shows when the agent last fetched tokens;
   the installation page shows its capability report once it has sent one.

If start-up stops with "Enrollment failed: … Ask the administrator for a new code", the code is wrong, used or older
than 48 hours: issue a new one (step 2).

## Re-install or move an agent

- **Same machine, database kept:** nothing to do. The agent reuses its stored secret; the code in its configuration is
  ignored while it matches the stored one.
- **New machine or wiped database:** issue a new code and configure it. Enrolling with the new code replaces the
  secret, so a stale copy on the old machine stops working. Passings still waiting in a wiped database's outbox are
  lost; replay them from the decoder if it supports `Source` replays.
- **Agent offline for a while:** passings wait in its outbox and are sent in order when it is back. Tokens are fetched
  again automatically, also after the Timing API has been unavailable.

## Revoke an agent

Agent access → **Revoke**. The agent's secret and any unused code stop working at once, its control subscription is
deleted within 30 seconds, and from then on its messages are dead-lettered. Open Service Bus links close when its
current token expires, at most an hour later. Recorded passings and statistics stay.

**Reactivate** issues a fresh code; the agent needs that code in its configuration to enroll again.

## Emergency stop for every agent

Regenerate the keys of the `agent-token-send` and `agent-token-listen` shared access rules on the namespace, then
update the vault secrets `velotime-agent-token-send` and `velotime-agent-token-listen` (Terraform writes them; run the
Terraform apply) and restart the Timing API. New connections fail at once, open ones within the hour. Agents fetch new
tokens on their own once the Timing API has the new keys; their secrets stay valid.

## In-cluster agents

The legacy migration agent (`velotimer-v1`) enrolls like any other. The `velotime-migration` chart points it at
`http://module-timing-api/`; its code goes in the vault secret `velotime-agent-legacy-enrollment-code`. Its identity
lives in its agent schema in `velotimedb`, so restarts need no new code; dropping that schema does.

## Agents not built on the library

Two HTTP calls, then plain Service Bus with SAS tokens:

1. `POST {api}/api/timing/agents/enroll` with `{"enrollmentCode": "VT-…"}` returns `agentId`, `agentSecret`,
   `fullyQualifiedNamespace`, `agentTopic`, `controlTopic` and `controlSubscription`. Store the secret; it is returned
   once. 401 means the code was refused.
2. `POST {api}/api/timing/agents/token` with `Authorization: Bearer <agentSecret>` returns `send` and `listen`, each a
   `token` and `expiresAtUtc`. Use `send` for `agentTopic` and `listen` for `controlTopic`/`controlSubscription`
   (for example `new ServiceBusClient(namespace, new AzureSasCredential(token))`, one client per token). Fetch new
   tokens at half-life and update the credential in place. 401: the secret is unknown or revoked. 503: the token
   service is not configured; retry. 429: slow down.
3. Set the application properties `AgentId` (the enrolled ID) and `MessageName` (the message type name) on every
   message, as the library does. Don't create or change subscriptions; listen-only tokens can't.
