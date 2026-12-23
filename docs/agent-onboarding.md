# Agent onboarding runbook

How to connect a timing agent (an X2 or P3 decoder PC) to VeloTime, re-install one, and cut one
off. The design is in [agent-onboarding-plan.md](agent-onboarding-plan.md); the API details are in the README under
[agent enrollment and tokens](../README.md#agent-enrollment-and-tokens).

Timing only accepts messages from **enrolled** agents: an installation whose agent status is `Active`. Messages from
an unknown, pending or revoked agent are dead-lettered on the `timing` and `infrastructure` subscriptions with reason
`UnknownAgent`, `PendingAgent` or `RevokedAgent`, and counted in `velotime.module.timing.agent.rejected_messages`.

## Connect a new agent

1. **Register the installation.** Admin → Timing installations → New. Choose the agent ID (lowercase letters,
   digits and dashes, for example `x2-sola`); it names the agent's control subscription and cannot be changed later.
   Pick the timing system (**Atmospheric sensor** for an agent that only reads temperature, humidity and pressure)
   and, if known, the facility. The installation starts as **Waiting for enrollment**. The system is fixed once the
   agent has been seen, except that **Unknown** can still be changed.
2. **Issue a code.** Open the installation → **Agent access** → **New enrollment code**. The code
   (`VT1.<API address>.<secret>`, for example `VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2`) carries
   the address of the environment it was issued in; it is shown once and works once, for 48 hours.
3. **Set the agent's settings.** Give the installation its expected **Agent type** on the installation form (until the
   agent reports, its type's settings come from another agent of the type; the timing system suggests one: X2, P3 or
   Atmos), then fill in the **Configuration** tab.
   This can also wait until the agent has started: it enrolls and then waits for a saved version.
4. **Give the operator the agent image.** Under **Agent images** on the same tab, **Create registry login** issues a
   pull-only login to the agent image registry (shown once, valid for a year). The operator runs the
   `docker login <registry> --username agent-…` line shown there and pastes the password at its prompt, then pulls
   the image. **New password** adds a second password and leaves the older one working until it expires;
   **Revoke registry login** stops every password at once. See [agent-registry-access-plan.md](agent-registry-access-plan.md).
5. **Configure the agent.** Admin shows the two lines to paste (environment variables, or the same keys in
   `appsettings.json`); nothing else is local apart from the agent's own database:

   ```text
   VELOTIME_Agent__AgentId=x2-sola
   VELOTIME_Agent__EnrollmentCode=VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2
   ```

   Leave `ConnectionStrings__MessageBus` unset. The agent checks that the code belongs to its agent ID.

   For a docker compose deployment, **Download compose files** next to the code saves
   `velotime-agent-<agent-id>.zip`: a `velotime-agent-<agent-id>/` folder with the shared
   [agent/deploy/docker-compose.yml](../agent/deploy/docker-compose.yml), its collector config and a filled-in `.env`
   (`AGENT_TYPE` from the installation's agent type, `AGENT_ID`, `ENROLLMENT_CODE` and a new random
   `POSTGRES_PASSWORD`; the optional settings commented out at their defaults). **Download .env only** gives the same
   `.env` for an operator who already has the compose file. The password is generated in the browser and VeloTime does
   not keep it. The operator unzips the folder, runs `docker login velotimeagents.azurecr.io` with the registry login
   from step 4 and `docker compose up -d`. Keep the folder with the database volume: the database is created with
   that password.
6. **Start the agent.** It enrolls, stores its identity, secret and the API address in its own database
   (`agent.identity`, next to the outbox), fetches one-hour Service Bus tokens and its configuration. The installation turns **Enrolled**, and within 30 seconds the
   Timing processor creates its control subscription. The Agent access tab shows when the agent last fetched tokens;
   the installation page shows its capability report once it has sent one.

If start-up stops with "Enrollment failed: … Ask the administrator for a new code", the code is wrong, used or older
than 48 hours: issue a new one (step 2). "…is not https" means the code was altered or copied incompletely.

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

## Agents enrolled before codes carried the address

An agent enrolled with a bare `VT-…` code has no stored address. Either give it `VELOTIME_Agent__ApiUrl` for one start
(it stores the address, then the setting can go), or issue a new code and enroll it again.

## Agents not built on the library

Two HTTP calls, then plain Service Bus with SAS tokens, and optionally the settings calls:

1. Split a `VT1.` code at its dots: the middle part is the API root in base64url without padding (`{api}` below),
   the last part the secret. Refuse an address that is not `https` unless it is localhost or a dotless cluster host.
   `POST {api}/api/timing/agents/enroll` with `{"enrollmentCode": "<secret>"}` (the whole code works too) returns
   `agentId`, `agentSecret`, `fullyQualifiedNamespace`, `agentTopic`, `controlTopic` and `controlSubscription`.
   Store the secret and the address; the secret is returned once. 401 means the code was refused.
2. `POST {api}/api/timing/agents/token` with `Authorization: Bearer <agentSecret>` returns `send` and `listen`, each a
   `token` and `expiresAtUtc`. Use `send` for `agentTopic` and `listen` for `controlTopic`/`controlSubscription`
   (for example `new ServiceBusClient(namespace, new AzureSasCredential(token))`, one client per token). Fetch new
   tokens at half-life and update the credential in place. 401: the secret is unknown or revoked. 503: the token
   service is not configured; retry. 429: slow down.
3. Set the application properties `AgentId` (the enrolled ID) and `MessageName` (the message type name) on every
   message, as the library does. Don't create or change subscriptions; listen-only tokens can't.
4. **Settings** (optional, [agent-remote-configuration-plan.md](agent-remote-configuration-plan.md)), with the agent
   secret as bearer: `PUT {api}/api/timing/agents/configuration/schema` with the agent's settings schema
   (`AgentConfigurationSchemaReportV1`: agent type, version and one JSON Schema object per section, in the subset
   the plan describes; 422 lists what is outside it); `GET {api}/api/timing/agents/configuration` for the latest
   saved version (`AgentConfigurationV1`: version and values per section, secrets in clear; send `If-None-Match` with
   the last `ETag` to get 304; version 0 while nothing is saved; 503 while Timing cannot decrypt secrets); `POST
   {api}/api/timing/agents/configuration/status` with `AgentConfigurationStatusV1` (`Applied`, `Rejected` with errors,
   `RestartPending` or `WaitingForConfiguration`, plus any keys a local source overrides). Fetch again on
   `ConfigurationChangedV1` from the control subscription (report control protocol 2 or later in the capability
   report) and every few minutes.
