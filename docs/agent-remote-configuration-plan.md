# Plan: remote configuration for timing agents

Status: approved by the owner 2026-12-12 (see [confirmed decisions](#confirmed-decisions-owner-2026-12-12)); all four phases built.
The legacy agent (`velotimer-v1`) and the "In-cluster agent" codes (`Agents:InternalApiUrl`, `?inCluster=true`) it
needed were removed on 2026-12-13 ([legacy-statistics-migration-plan.md](legacy-statistics-migration-plan.md) is
superseded); the notes below about them are history.

### Phase 4 as built

- **Codes**: `AgentEnrollmentCode` in `Agent.Interface` builds and splits `VT1.<base64url API root>.<secret>`; the secret
  is the 20 base32 characters in groups (`ABCDE-FGHIJ-KLMNO-PQRS2`, without the old `VT-`). Timing puts
  `Agents:EnrollmentApiUrl` into new codes, or `Agents:InternalApiUrl` with `?inCluster=true` on
  `POST …/enrollment-code` and `…/reactivate` (409 when that setting is missing); without `EnrollmentApiUrl` it
  issues bare `VT-…` codes as before (AppHost, tests). `EnrollmentCodeDTO.ApiUrl` names the address. Enrollment hashes
  only the secret, so the whole code and the bare secret both work; the request limit went from 64 to 512 characters.
  Chart: `module-timing-api.agents.enrollmentApiUrl` (empty) and `.internalApiUrl` (`http://module-timing-api/`).
- **Admin**: Agent access has an **In-cluster agent** tick box next to the code buttons, and the issued code comes
  with the two lines to paste (`VELOTIME_Agent__AgentId`, `VELOTIME_Agent__EnrollmentCode`) and a copy button; a
  bare code says the agent also needs `VELOTIME_Agent__ApiUrl`.
- **Agent**: `Agent:AgentId` (`VELOTIME_AGENT` stays an alias) is required, and the enrolled ID must equal it. Static
  mode is now "a Service Bus connection string and neither `Agent:ApiUrl` nor `Agent:EnrollmentCode`"; anything else
  is enrolled mode, so a later start needs only the agent ID. The address comes from `Agent:ApiUrl` if set, else the
  stored one while the stored identity is reused, else the code (`https`, or `http` for localhost and dotless hosts).
  `agent.identity.api_url` stores it (migration `AgentIdentityApiUrl`); only the secret is sent to Timing.
- **Legacy**: no local `ConnectionStrings:velotimerdb` fallback; the v1 database is the `legacy.connectionString`
  secret. The chart sets `Agent__AgentId` (plus `extraEnv` for emergencies); the Secret holds the agent store and the
  code. For one transition release it also keeps `VELOTIME_AGENT` and `apiUrl` (`Agent__ApiUrl`,
  `http://module-timing-api/`), so the previous image still starts and the development agent, enrolled with a bare
  code, learns its address; drop both once the agent has run on a new image. The compose file is down to the agent ID, the code and the store.
- **Deviations**: AppHost has no dummy agent, and the local Service Bus has no token signing rules, so AppHost's
  legacy agent stays in static mode with `Legacy__ConnectionString` set locally. `LegacyDefaults` keeps only the
  legacy agent's library replay defaults (below every source, so the Configuration tab's `agent` section wins); its
  own settings use `LegacyOptions`' defaults. `Agent:ApiUrl` stays as an override, also for agents enrolled with a
  bare code before the address was stored (one start with it stores the address).

### Phase 3 as built

- **Expected agent type**: `SaveInstallationRequest.AgentType` (null keeps, empty clears, at most 64 characters) sets
  `installation.agent_type` until the agent's first capability report, which then wins; `InstallationDTO.AgentType`
  shows it. `GET /api/timing/admin/agent-types` lists the types that reported settings, offered as suggestions in the
  installation form. No migration: the column already held the reported type.
- **BFF**: `PUT /api/admin/timing/installations/{id}/configuration`, `GET …/configuration/versions` (platform
  administrators, `AccessPolicies.Timing`) and `GET /api/admin/timing/agent-types` (`AccessPolicies.Installations`).
  A 422 from Timing comes back as a problem whose detail holds one `path: message` per line.
- **Editor** (`AgentConfigurationForm` model, `AgentConfigurationEditor`): one expansion panel per section, the
  library's `agent` section last and collapsed ("Advanced") unless it has errors; groups as subheadings. Text, number
  (whole numbers kept as integers, `,` read as decimal point), On/Off/Agent default select for booleans, select for
  `enum` (numeric choices saved as numbers), UTC date-time text with the local time in the hint, `hh:mm:ss` durations
  saved in .NET constant format, URIs, lists one item per line, lists of records as one card per record. Empty means "leave it out", so the agent uses its
  default. A setting whose text is not edited is sent back exactly as saved (explicit nulls, empty values, padding,
  fractional seconds, list items with line breaks); edited text, URIs and choices are kept as typed, other kinds are
  trimmed. Choices keep their JSON type (numbers, booleans). Unsaved edits are guarded like other Admin forms. Hints show the description, default, limits, Required, restart and local-override notes. Secrets show
  Set/Not set with Replace, Clear and Keep current, never the value. Timing's `path: message` problems land on their
  fields; the rest show above the form. Saves send the version the edit started from (409 if another save came first).
- **Status**: a saved version newer than the agent's last report says it is waiting for the agent (or for its next poll
  when the agent is on protocol 1). Problems from a schema change still show as "needs attention".
- **History**: dialog of saved versions, newest first, each with a per-setting before/after table against the version
  before it (secrets as changed or removed); the oldest listed version is compared only when it is version 1. **Restore** loads an older version's values into the editor with the
  current secrets kept (only current secret values are stored) and a "Restored version N" comment; saving makes it a
  new version.
- **Deviations**: lists are edited one item per line instead of chips; date-times are typed as UTC text instead of a
  picker; the history shows when and the comment but not who saved (the user id is stored; no name lookup yet).

### Phase 2 as built

- **Declaring settings**: `builder.AddAgentSettings<T>(section, configurationPath, group)` after `ConfigureAgent`. A
  section is a root options class and/or named groups, each bound from its own configuration path; setting names are
  the camelCase property names (configuration keys are case-insensitive). `AgentSettingsSchema` turns a class into the
  dialect with System.Text.Json's schema exporter plus `Display`, `Description`, `Required`, `Range` (numbers),
  `StringLength`/`MinLength`/`MaxLength`, `RegularExpression`, `Url`, `AllowedValues` (enum), `[AgentSecret]` and
  `[RestartRequired]`; nested settings classes are validated with their paths; defaults come from a new instance (never for secrets). The checker moved to
  `Agent.Interface` (`AgentConfigurationSchemaValidator`), so Timing and the library check the same dialect, and
  `AddAgentSettings` throws at start-up for a class outside it.
- **Library section `agent`**: groups `reporting` (`Agent`), `configuration` (`Agent:Configuration`, poll interval,
  default 5 minutes), `replay` (`Agent:Replay`, live: the replay service reads `IOptionsMonitor`), `outbox`
  (`MessageBus` poll settings, restart) and `logging` (`Logging:LogLevel` `Default` and `VeloTime`, live), and
  `atmosphericSensor` (`Agent:AtmosphericSensor`, read interval, live), reported only by agents that register an
  `IAtmosphericSensor`.
- **Start-up** (enrolled mode): after enrollment the configuration is fetched once (5 seconds) and put into a
  `RemoteConfigurationProvider` inserted after the appsettings files and before environment variables and the
  command line, so the bus and other start-up settings see it. The fetched version is validated against the whole
  configuration before it is used; if it fails (or the fetch fails) the cached copy is tried, and the first failure is
  reported as `Rejected` (and stays the reported status when nothing else can run). The library section is checked in
  `ConfigureAgent`, and each agent section again in `AddAgentSettings`: a version that fails an agent section falls
  back to a cached one with the same library settings (those were already read for the bus and outbox). Nothing is cached until a version passes validation. Neither: no remote values and
  `WaitingForConfiguration`. Static mode takes no remote configuration and runs on local settings.
- **Cache**: `agent.configuration` (single row, migration `AgentConfigurationCache`): the whole configuration as
  AES-GCM with a key derived (HKDF) from the agent secret, so a re-enrolled agent starts without it.
- **`AgentConfigurationWorker`**: reports the schema on start, checks the starting version (valid opens
  `IAgentConfigurationGate`; none or invalid keeps it closed and reports `WaitingForConfiguration` or `Rejected`),
  then fetches on `ConfigurationChangedV1` (new control consumer) or every poll interval with `If-None-Match`. A new
  version is bound and validated (data annotations) against a preview of the whole configuration; invalid reports
  `Rejected` and keeps the running version (and is not reported again); a change to a restart setting stores it,
  reports `RestartPending` and stops the host with exit code 75; otherwise the provider reloads (`IOptionsMonitor`
  consumers see it), the gate opens and `Applied` is reported. Every status lists the remote settings a higher local
  source overrides. Failed reports are retried at the next tick (30 s at most).
- `AgentControl.ProtocolVersion` is 2, so Timing sends the change notice.
- **Dummy**: section `dummy` (`profile`, group `replaySource`), all restart; its workers wait for the gate.
- **Legacy**: section `legacy` with `connectionString` (secret, falls back to the local
  `ConnectionStrings:velotimerdb` until phase 4 trims the chart and compose file), `trackSlug`, `cutoverUtc`,
  `pageSize`, `startupRetry`, all restart. The v1 database is opened on first use, and the start-up worker waits for
  the gate, so an unconfigured legacy agent waits instead of failing.
- **Deviations**: no extra fetch after each token refresh (the notice and the poll cover it); the safe point before a
  restart is the host's graceful stop (hosted services stop at their own safe points); a remote `null` leaves an
  option at its code default (the configuration binder ignores null), so "off" values use 0 where the setting allows.
- **Lists**: list settings must default to empty in code. A remote list replaces the local one key by key, so a
  local list longer than the remote one is rejected with a message that names the local entries to remove.

### Lists of records (issue #440)

- **Dialect**: an array's `items` may be an object schema (`type` `object`, `properties`, `required`,
  `additionalProperties: false`). Item settings are scalars only (no nested groups or lists) and follow the scalar
  rules (types, `enum`, formats, ranges, lengths, `pattern`). Nullable items (`["object", "null"]`) are refused.
- **Secret and restart**: lists of records cannot hold secrets. Only string settings can be secret, so a list marked
  `x-velotime-secret` is refused like any other list, and so is an item setting marked secret (secrets are stored per
  setting path, and a record's path moves when records are reordered). Keep secrets in a separate string setting.
  Restart applies only to the whole list: an item setting marked `x-velotime-restart` is refused; mark the list
  `[RestartRequired]` when changing any record needs a restart. Either mistake fails `AddAgentSettings<T>` at agent
  start-up, as for any schema outside the dialect.
- **Schema export**: `AgentSettingsSchema.For` finishes the item class like a group (defaults from a new item instance,
  `required` from `[Required]`, data annotations mapped). `List<T>`, `T[]` and other `IEnumerable<T>` of a settings
  class count as lists of records. Item schemas are exported afresh per list, so a reused item type is not a `$ref`.
- **Timing**: values are checked record by record; errors name the record, `section.list[1].port: at least 1.` An
  empty record (`{}`) is refused, since configuration has no keys to deliver it with; the agent refuses one too.
- **Delivery**: record `n` binds as `Section:List:n:Key`. Settings a record leaves out are not written (a remote `null`
  would reset the binder's new item to the type's default), so the item class's own defaults apply. A local setting at
  `Section:List:n:Key` that the remote record does not set would merge into it, so such a version is rejected with
  `section.list[n].key: also set in the agent's local files; ...`; a longer local list is rejected as for other lists.
  The library validates each record's data annotations as `section.list[n]`.
- **Admin**: one card per record with its settings (same editors as fields, empty = item default), Add entry, move
  up/down and remove. A record setting whose text is unchanged is sent back as saved (explicit nulls, empty strings);
  item settings the agent no longer reports are dropped on save. Removing every record leaves the setting out.
  Timing's record errors show as "Row n, Setting: message" on the list. The saved-version table and the history diff
  show each record setting as `section.list[n].key`.
- **Live capability changes**: the AgentStore replay capability re-reports itself when `replay` settings change.
- **Note**: the first configuration of a waiting agent restarts it when it sets a restart setting, which every
  Dummy and Legacy setting is. Restart settings overridden by a local source do not trigger a restart.

### Phase 1 as built

- **Contract** (`src/Agent.Interface/AgentConfiguration.cs`): `AgentConfiguration` constants (section and key name
  patterns, the `x-velotime-*` keywords, formats, `States`, `MinimumProtocolVersion` 2, 64 KB schema limit), the DTOs
  `AgentConfigurationSchemaReportV1`, `AgentConfigurationV1` and `AgentConfigurationStatusV1`, and
  `ConfigurationChangedV1` in `Messages/Control`. `AgentControl.ProtocolVersion` stayed 1 until the library handled the
  hint (phase 2); Timing sends it only to agents that report protocol 2 or later.
- **Timing storage**: `timing.agent_configuration_schema` (by agent type and content hash, shared by agents of a type),
  `installation.configuration_schema_id`, `timing.agent_configuration_version` (values as `jsonb`, secret paths set and
  changed per version), `timing.agent_configuration_secret` (current value per `section.key`) and
  `timing.agent_configuration_status`.
- **Validation**: `AgentConfigurationSchemaValidator`, written for the subset instead of a general JSON Schema library.
  Schema reports outside the subset get 422 with one message per problem; saves are checked against the schema
  (unknown sections and keys, types, `enum`, ranges, lengths, `pattern`, formats, `required`, one level of groups,
  arrays of scalars). Only string settings can be secret.
- **Deviation, secrets**: AES-256-GCM with `Agents:ConfigurationKey` (32 random bytes in base64, Key Vault
  `velotime-agent-configuration-key`, made by Terraform in velotime-infra) instead of an ASP.NET Data Protection key
  ring. The installation and setting path are bound to each ciphertext; `Agents:PreviousConfigurationKeys` keeps
  rotated keys readable. Without a key, saves that set a secret answer 503 and Admin says so.
- **Deviation, durations**: format `time-span` is .NET's constant format (`00:00:30`, `1.00:00:00`), which
  configuration binding reads, instead of ISO 8601 `duration`.
- **Agent endpoints** (agent secret as bearer, rate limited like `/token`): `PUT /api/timing/agents/configuration/schema`,
  `GET /api/timing/agents/configuration` (secrets in clear, `ETag` of the version, `304` on `If-None-Match`, `503` if
  a secret cannot be decrypted) and `POST /api/timing/agents/configuration/status`.
- **Admin endpoints** (`AccessPolicies.Timing`, platform administrators): `GET` and `PUT
  /api/timing/admin/installations/{id}/configuration` (save with `expectedVersion`; 409 when another save came first
  or no schema exists, 422 with errors) and `GET …/configuration/versions`. The save request sets secrets under
  `secrets` (path to value) and removes them under `clearSecrets`; secrets it leaves out are kept, and secrets the
  schema no longer marks secret are listed as problems and removed by the next save. A save publishes `ConfigurationChangedV1`
  through the Timing outbox in the same transaction. An installation whose agent has not reported uses the latest
  schema of its reported agent type.
- **WebUI**: a read-only **Configuration** tab on the installation page for platform administrators: the schema's
  agent type and version, the saved version with its values (secrets as "Set (hidden)"), the agent's report, local
  overrides, and problems when the saved values no longer fit the schema. The editor is phase 3.
- **Not built in phase 1**: the API address in enrollment codes (phase 4).

## Goal

A timing agent on a venue PC (X2, P3), in the cluster (`velotimer-v1` legacy) or on a developer machine (dummy)
should need **only its agent ID and an onboarding key** in local configuration. Everything else, the library's own
settings and the settings specific to the decoder or source it talks to, is defined, validated, edited and versioned
on the platform, and reaches the agent after onboarding and whenever an administrator changes it, without anyone
touching the PC.

This builds on:

- [agent onboarding](agent-onboarding-plan.md): admin registration, one-time enrollment code, long-lived agent
  secret in `agent.identity`, Service Bus tokens from `POST /api/timing/agents/token`
  (runbook [agent-onboarding.md](agent-onboarding.md));
- [passing replays and capability reports](passing-replay-plan.md): `AgentCapabilitiesV1`, the per-agent control
  subscription on `velotime-agent-control`, `ReportCapabilitiesCommandV1`;
- the agent release train ([agent/README.md](../agent/README.md)): agents release apart from the platform and will
  move to their own repository, so every contract between them lives in `src/Agent.Interface` (and the Timing API's
  OpenAPI document), never in agent code the platform references.

## What happens today

Every setting is local, in `appsettings.json`, environment variables (`VELOTIME_` prefix) or code defaults:

| Owner | Settings | Where |
| --- | --- | --- |
| Library, bootstrap | `Agent:ApiUrl`, `Agent:EnrollmentCode`, `VELOTIME_AGENT` (optional check), `ConnectionStrings:AgentDb` | `AgentOptions`, `HostingExtensions.ConfigureAgent` |
| Library, behaviour | `Agent:AgentType`, `Agent:ReportCapabilities`, `Agent:ReportRetryDelay`, `Agent:Replay:*` (store on/off, max range, chunk size, rate, source max duration, progress interval), `MessageBus:Outbox*` | `AgentOptions`, `ReplayOptions`, `MessageBusOptions` |
| Library, static mode | `ConnectionStrings:MessageBus`, `MessageBus:TopicName`, `ControlTopicName` | development and tests only |
| Legacy agent | `Legacy:TrackSlug`, `CutoverUtc`, `PageSize`, `StartupRetry`, `ConnectionStrings:velotimerdb` (a secret) | `LegacyOptions`, `LegacyDefaults`, chart values and Key Vault |
| Dummy agent | `Dummy:Profile`, `Dummy:ReplaySource:{Enabled,Retention,MaxRange}` | `DummyOptions`, `DummyReplaySourceOptions` |
| X2 / P3 agents | their own (decoder or timing server address, credentials, decoder selection, ...) | outside this repository |
| Hosting | logging levels, `OTEL_*` | `ServiceDefaults`, environment |

Changing any of these means editing files or environment on the machine and restarting. The platform cannot see
what an agent runs with, and a setting that is wrong (a `CutoverUtc` typo, a decoder address) is found only in the
agent's own logs.

## Recommendation in short

1. **Local configuration shrinks to the bootstrap set**: `Agent:AgentId` and `Agent:EnrollmentCode`. The
   enrollment code carries the API address, so no environment needs `Agent:ApiUrl`;
   `ConnectionStrings:AgentDb` is part of the agent's packaging (container or compose file), not something an
   operator types.
2. **Each agent describes its own settings** with a JSON Schema generated from its options classes, and sends it to
   Timing after enrollment. The library's shared settings use the same mechanism with a schema the library owns.
   The platform needs no release to support a new agent type or a new setting.
3. **Timing stores versioned configuration per installation**, validates every edit against the schema the agent
   reported, encrypts secret values, and keeps history.
4. **Admin edits it in a form rendered from the schema**, on a new **Configuration** tab of the installation.
5. **Delivery is pull over HTTPS with the agent secret**, `GET /api/timing/agents/configuration`, at start-up, on a
   `ConfigurationChangedV1` hint on the agent's control subscription, and on a slow poll as a fallback. The agent
   caches the last applied configuration in `agent.configuration` so it starts without the platform.
6. **The agent applies changes live** through `IOptionsMonitor`; settings marked restart-required make the agent
   restart itself. It reports every version as `Applied`, `Rejected` (with errors, keeping the previous version) or
   `RestartPending`, and Admin shows it.

No new topic, subscription or topology rule: the change hint rides the existing control topic, everything else is HTTP.

## Design

### 1. Bootstrap settings (local only)

| Setting | Environment | Required | Notes |
| --- | --- | --- | --- |
| `Agent:AgentId` | `VELOTIME_Agent__AgentId` (`VELOTIME_AGENT` stays as an alias) | yes | Must equal the installation the code belongs to; enrollment and every later request check it. |
| `Agent:EnrollmentCode` | `VELOTIME_Agent__EnrollmentCode` | first start | Carries the API address (below). As today: ignored while it matches the stored identity, a new code re-enrolls. |
| `Agent:ApiUrl` | `VELOTIME_Agent__ApiUrl` | no | Override only, for an agent that must use another address than the one in the code (none planned). |
| `ConnectionStrings:AgentDb` | | packaging | The local outbox and identity store (PostgreSQL; SlimMessageBus has no SQLite outbox). The agent's compose file or chart sets it. |

Static mode (`ConnectionStrings:MessageBus`, no API) stays for unit tests only. AppHost's dummy agent moves to
enrolled mode against the local Timing API with a code Bootstrap seeds, so local development exercises remote
configuration end to end.

A bootstrap setting can never come from the platform: the agent needs it to reach the platform.

**The API address travels in the enrollment code.** The code Admin shows becomes
`VT1.<base64url of the API root>.<secret>`, where the secret is today's 20 base32 characters (100 bits, hashed at
rest, one use, 48 hours). For example `VT1.aHR0cHM6Ly9hcGkudmVsb3RpLm1lLw.ABCDE-FGHIJ-KLMNO-PQRS2` for
`https://api.veloti.me/`.

- Timing builds the prefix from a per-environment setting, `Agents:EnrollmentApiUrl` (production
  `https://api.veloti.me/`, development `https://api.development.veloti.me/`, AppHost the local Timing API). The
  `velotime-migration` chart's in-cluster legacy agent gets codes with the cluster-internal address: Admin offers
  "In-cluster agent" on the code dialog, which uses `Agents:InternalApiUrl` (`http://module-timing-api/`).
- The agent splits the code, decodes the address, enrolls there, and stores the address in `agent.identity` next to
  the secret, so later starts and token, configuration and status calls use it without the code. Only the secret
  part is sent and hashed; `POST /agents/enroll` still accepts a bare secret, so agents not built on the library
  can ignore the prefix.
- The agent refuses an address that is not `https`, unless its host is `localhost` or has no dots (a cluster
  service name), so a mistyped or altered code cannot send the agent secret in clear text.
- The address is not secret; the code stays one value to copy. It is too long to read out over the phone, so the
  code dialog keeps the copy button and adds the operator's two lines (`VELOTIME_Agent__AgentId=…`,
  `VELOTIME_Agent__EnrollmentCode=…`) ready to paste. `Agent:ApiUrl`, if set, wins over the code (development only).

### 2. Describing settings: agent-reported schemas

Every setting belongs to a **section**: `agent` (the library: replay, outbox tuning, capability reporting, logging
levels) or the agent type's own section (`x2`, `p3`, `legacy`, `dummy`). The agent declares sections from options
classes:

```csharp
builder.ConfigureAgent(agentType: "Legacy");
builder.AddAgentSettings<LegacyOptions>("legacy");          // the agent's own section
```

```csharp
internal sealed class LegacyOptions
{
    [Display(Name = "v1 database", Description = "Connection string of the VeloTimer v1 database.")]
    [Required, AgentSecret, RestartRequired]
    public string ConnectionString { get; set; } = "";

    [Display(Name = "Track", Description = "v1 track.slug whose passings are replayed.")]
    [Required, RegularExpression("^[a-z0-9-]+$")]
    public string TrackSlug { get; set; } = "sola-arena";

    [Display(Name = "Cut-over (UTC)", Description = "Nothing at or after this moment is read.")]
    public DateTime? CutoverUtc { get; set; }

    [Range(100, 10_000)]
    public int PageSize { get; set; } = 1000;
}
```

The library turns each section into a JSON Schema (System.Text.Json's `JsonSchemaExporter`, then data annotations
mapped onto it) and binds the section with `ValidateDataAnnotations()`. The schema dialect is a small, documented
subset so Admin can render every field:

- types `string`, `integer`, `number`, `boolean`, and arrays of those; `enum`; nested objects one level deep
  (rendered as a group); arrays of objects ("lists of records", issue #440), whose items hold only scalar settings
  (rendered as one card per record);
- `format`: `date-time` (UTC), `time-span` (.NET constant format, `[d.]hh:mm:ss[.fffffff]`, for `TimeSpan` values),
  `uri`, `hostname`;
- `minimum`/`maximum`, `minLength`/`maxLength`, `pattern`, `required`, `default`, `title`, `description`;
- VeloTime keywords, defined as constants in `Agent.Interface`: `x-velotime-secret` (write-only, encrypted,
  never returned to Admin), `x-velotime-restart` (applied by restarting), `x-velotime-order` (field order).

Anything outside the subset fails the agent's own start-up tests (a library helper asserts the schema is
renderable), not the admin form.

**Reporting.** After enrollment and on every start, the agent sends `PUT /api/timing/agents/configuration/schema`
with `{ agentType, agentVersion, sections: { name: schema } }`. Timing stores schemas by agent type and a hash of the
content (`timing.agent_configuration_schema`), and points the installation at the one its agent last reported. The
schema is not on Service Bus: it can be large, and the agent needs an answer before it applies anything.

**Before the agent has reported.** Admin can fill in the configuration of a pending installation using the latest
schema reported by any agent of the type chosen at registration (a second Sola X2 reuses the first one's). An
installation of a type that has never reported shows "Start the agent once to load its settings".

**Labels.** Titles and descriptions come from the agent in English. Admin is for platform operators, and agents
release separately, so they are not in the WebUI resource files. Fixed chrome around the form (tab, buttons, status)
is localized as usual.

### 3. Storing and validating (Timing)

- `timing.agent_configuration`: installation ID, version (per installation, increasing), section values as `jsonb`
  (non-secret values only), created by and at, comment. Every save is a new version; history is kept.
- `timing.agent_configuration_secret`: installation ID, section, key, value encrypted with ASP.NET Core Data
  Protection (purpose `VeloTime.Timing.AgentSecrets`, key ring in the `timing` schema, key-encryption key from Key
  Vault), set by and at. Versions reference secrets by key, so an edit that leaves a secret alone keeps it.
- `timing.agent_configuration_status`: the agent's last report per installation: applied version, state, errors,
  when, and the keys the agent overrides locally (see 6).
- **Validation on save**: values against the section schemas (JSON Schema validator, for example `JsonSchema.Net`,
  limited to the dialect above), unknown keys refused, required secrets present. A save that fails returns the
  field errors to the form.
- **When the schema changes** (a new agent version): stored values are validated against the new schema. Values
  that still validate are delivered unchanged; missing optional keys take the agent's defaults; if anything fails
  (a removed key, a new required one) the installation is flagged **Needs attention** in Admin and the agent keeps
  applying the last version it accepted. Unknown keys from an old version are dropped on the next save.
- Owned by the Timing module, like everything else about installations and agents. No other module reads it.

### 4. Delivery

- `GET /api/timing/agents/configuration` with the agent secret as bearer (the same check and rate limiting as
  `/token`). Returns `{ version, sections: { name: { key: value } } }` with secrets decrypted, an `ETag` of the
  version, and `304` for `If-None-Match`. Only over HTTPS outside the cluster; values never touch Service Bus or
  logs.
- `ConfigurationChangedV1(AgentId, Version)` on `velotime-agent-control` when an admin saves, through the Timing
  outbox. It carries no values; it only tells the agent to fetch now. The reconciler already routes the agent's
  subscription on `AgentId`, so no topology change.
- The agent also polls every 5 minutes (configurable in the `agent` section) and right after each token refresh,
  so a lost hint costs minutes, not a stale venue.
- `POST /api/timing/agents/configuration/status` with `{ version, state, errors[], localOverrides[] }`. The agent
  calls it after each attempt to apply. HTTP rather than an event, so Admin sees the result within a second and the
  Timing processor needs no new handler or rule.

### 5. Applying on the agent

- A `RemoteConfigurationProvider` (an `IConfigurationProvider`) sits in the agent's configuration above
  `appsettings.json` and code defaults. It maps `sections.agent.replay.chunkSize` to `Agent:Replay:ChunkSize`,
  `sections.legacy.trackSlug` to `Legacy:TrackSlug`, and so on, so existing options classes and `IOptionsMonitor`
  consumers keep working.
- On a new version the agent first validates it **as it will run**: builds each options type from a configuration
  snapshot with the new values and runs its validators. A failure reports `Rejected` with the errors and keeps the
  current version. This is the authoritative check; the platform's schema check catches most mistakes earlier.
- Accepted: the provider swaps its data and raises its reload token, `IOptionsMonitor` consumers see the new values,
  the agent stores the version in `agent.configuration` (single row: version, values, secrets protected with the
  agent secret as key material) and reports `Applied`.
- If a changed key is marked restart-required, the agent stores it, reports `RestartPending`, waits for in-flight
  work to reach a safe point (no replay chunk open, outbox flushed or not), and stops with exit code 75. The
  service manager restarts it (systemd `Restart=on-failure`, compose `restart: unless-stopped`, Kubernetes by
  default); on start it reports `Applied`.
- **Start-up**: load bootstrap settings, enroll if needed, fetch the configuration (5 second timeout). If the
  platform can't be reached, start with the cached version and log it; if there is no cache yet, start the library
  (so tokens, capability reports and the control consumer run) but hold the agent's own hosted services until a
  valid configuration arrives, and report `WaitingForConfiguration`. A brand-new agent therefore shows up in Admin
  right away with "Configure this agent" instead of crash-looping.
- **Implementation hooks**: agents read settings through `IOptionsMonitor<T>` and react in `OnChange` (an X2 agent
  reconnects when its server address changes). The library offers `IAgentConfigurationGate` for workers that must
  not start before the first configuration (`await gate.WaitForConfigurationAsync(ct)`).

### 6. Local overrides

Environment variables and the command line keep the highest precedence, above remote values, so a developer or an
operator in an emergency can still force a value. The agent reports every remote key that a local source overrides
(`localOverrides`), and Admin shows them on the Configuration tab ("set locally on the agent, the value here is not
used"). `appsettings.json` and code defaults sit below the remote layer and act only as defaults.

### 7. Admin UI (Admin → Timing installations → installation → Configuration)

- One group per section, the library's `agent` section collapsed by default ("Advanced"). Fields render from the
  schema: text, number, switch, select for `enum`, date-time picker in UTC with the local time shown, duration
  input, chips for arrays. Secrets show **Set** / **Not set** with Replace and Clear, never the value.
- Validation messages from the schema inline; the save button sends a new version with an optional comment.
- Status line: "Version 7 applied 2 minutes ago", "Version 8 waiting for the agent", "Version 8 rejected: ..." with
  the agent's errors, "Restart pending", or "Needs attention: the agent's new version changed its settings".
- **History** dialog like the statistics configuration history: versions with who, when, comment and a per-key diff
  (secrets shown as "changed"). **Restore** saves an old version as a new one.
- Registration (section 2 of the onboarding plan) gains an agent type field, so the right schema can be used
  before the agent first starts, and the "configure the agent" step in the code dialog shows only the agent ID and
  the code.
- Gated by `AccessPolicies.Installations`, like the rest of installation administration (see question 4).

### 8. Contract (`src/Agent.Interface`)

- `AgentConfiguration` constants: section name rules (`^[a-z][a-z0-9-]{1,31}$`), reserved section `agent`, the
  `x-velotime-*` keywords, `ConfigurationStates` (`Applied`, `Rejected`, `RestartPending`, `WaitingForConfiguration`).
- DTOs `AgentConfigurationSchemaReportV1`, `AgentConfigurationV1`, `AgentConfigurationStatusV1`, used by the
  agent library and by `Module.Timing.Api` (and so in `api/VeloTime.Module.Timing.Api.json` for agents not built on
  the library).
- Control message `ConfigurationChangedV1` in `Messages/Control`.
- `EnrollmentCodeFormat`: the `VT1.` prefix, the parser that splits address and secret, and the address rule (https,
  or `localhost` / a dotless cluster host), so Timing and every agent read codes the same way.
- `AgentControl.ProtocolVersion` becomes 2; agents report it in `AgentCapabilitiesV1` as today, and Timing sends
  `ConfigurationChangedV1` only to agents on protocol 2 or later.

The schema generator, provider and `AddAgentSettings` are library code in `agent/src/Agent`, not contract.

### 9. What moves where

| Setting | After |
| --- | --- |
| `Agent:AgentId`, `Agent:EnrollmentCode` (with the API address), `ConnectionStrings:AgentDb` | local |
| `Agent:ApiUrl` | from the enrollment code, stored in `agent.identity`; local override for development only |
| `Agent:AgentType`, `Agent:AgentVersion` | code (the agent knows what it is) |
| `Agent:ReportCapabilities`, `Agent:ReportRetryDelay`, `Agent:Replay:*`, `MessageBus:Outbox*`, logging levels, configuration poll interval, `Agent:AtmosphericSensor:Interval` | remote, section `agent` |
| `Legacy:*`, `ConnectionStrings:velotimerdb` | remote, section `legacy` (connection string as a secret) |
| `Dummy:*` | remote, section `dummy` |
| X2 / P3 settings | remote, sections `x2` / `p3`, defined by those agents |
| `ConnectionStrings:MessageBus`, `MessageBus:TopicName`, `ControlTopicName` | static mode (tests) only |
| `OTEL_*` exporter settings | local for now (they configure the host before configuration can be fetched) |

In the cluster the legacy agent's chart keeps only `Agent__AgentId` and the enrollment code (an in-cluster code);
`velotimerdb`, `CutoverUtc` and the rest move into its Configuration tab (velotime-infra drops the Key Vault entry
after cut-over). `LegacyDefaults` becomes the options classes' own defaults.

### 10. Security

- Configuration is served only to the agent whose secret is presented, over HTTPS (the in-cluster legacy agent uses
  the cluster-internal service, as for tokens). Revoking an agent stops delivery immediately.
- Secret values are encrypted at rest on both sides, never returned to Admin, never logged (the provider redacts
  `x-velotime-secret` keys in its diagnostics), and every change is audited with the admin's user ID.
- Schema reports are accepted only from enrolled agents and size-limited (64 KB); Admin renders titles and
  descriptions as text, never markup.

## Phases

1. **Contract and Timing storage**: `Agent.Interface` DTOs and constants, Timing tables and migration, schema,
   configuration, status endpoints, `ConfigurationChangedV1` publishing, Data Protection key ring, read-only status
   on the installation page. Platform release first, so agents built afterwards find the endpoints.
2. **Agent library**: `AddAgentSettings`, schema generation and the dialect check, `RemoteConfigurationProvider`,
   cache table and migration, hint consumer, poll, validation, restart-required handling, status reports, local
   override reporting, the configuration gate. Library sections for replay, outbox and logging. Dummy and Legacy move
   to remote settings. Agent release.
3. **Admin editor**: Configuration tab, schema-rendered form, secrets, history and restore, needs-attention flag,
   agent type at registration.
4. **Cut-over**: `Agent:AgentId` required in enrolled mode, the API address in enrollment codes (Timing
   `Agents:EnrollmentApiUrl`/`InternalApiUrl`, agent decoding and storing it), AppHost dummy enrolled with a
   Bootstrap code, chart and velotime-infra trimmed to the bootstrap set, runbook and app developer guide updated
   (including the HTTP contract for agents not built on the library). Owner: move `x2-sola-dev` and the external
   X2/P3 agents to `AddAgentSettings` and the new library version.

### Tests

- Schema generation: every annotation maps as documented; unsupported shapes fail the dialect check; the legacy and
  dummy schemas are snapshot-tested.
- Timing: validation on save, unknown keys, required secrets, schema change marks needs-attention, secrets never in
  admin responses, version and ETag handling, only the agent's own configuration is served, revoked agents get 401.
- Enrollment code: round trip of address and secret, bare secrets still accepted, `http` refused outside
  localhost and cluster hosts, address stored and reused on restart.
- Agent: provider mapping and reload, rejected version keeps the previous one, restart-required exits with 75 after
  the safe point, cached start when the API is down, waiting state with no cache, local overrides reported.
- PostgreSQL integration for the new Timing tables and the agent cache table.

## Confirmed decisions (owner, 2026-12-12)

1. **Setting definitions** are owned by the agents: each reports a schema generated from its options classes, and
   the platform renders and validates against it.
2. **Local overrides**: environment variables and the command line win over remote values, and the agent reports
   which keys are overridden so Admin shows them.
3. **Restart-required settings**: the agent restarts itself at a safe point and relies on its service manager.
4. **Editing** is for platform administrators only (`AccessPolicies.Installations`).
5. **API address**: encoded in the enrollment code (section 1), so no agent needs `Agent:ApiUrl`. Recommended was a
   built-in production default; the owner chose the code.

Not planned now, can follow: shared defaults per agent type or facility (few venues today), pushing the decoder's loop
layout from the platform instead of the agent reporting it, and remote `OTEL_*` settings.
