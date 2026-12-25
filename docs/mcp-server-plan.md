# VeloTime MCP server

Owner request (2026-12-20): "start looking at adding an MCP to our project", and then "and about when facilities are
busy, usually have 'fast' conditions, etc". This plan reads that as: a remote [Model Context Protocol](https://modelcontextprotocol.io)
server that lets AI assistants (Claude, Claude Code, ChatGPT and other MCP clients) answer questions about a rider's
own lap times and about the tracks, such as "how did my flying 200 m develop this month?", "when is Sola Arena
quiet on a Tuesday?" or "which hours usually have the thinnest air?".

Status: plan approved by the owner on 2026-12-21 ("Mcp plan is good, merge and start phase 1"), recommendations
taken as decisions. Phase 1 is built: `src/Mcp/` (`VeloTime.Mcp`), chart `charts/velotime/charts/mcp` (off unless
`mcp.enabled`), development only. Phase 2 (sign-in through Keycloak, owner's go 2026-12-21) is built with one change
from this plan: clients enter a pre-registered client id instead of CIMD (see "Client registration").

## Summary

- A new stateless service, **`VeloTime.Mcp`** (`src/Mcp/`), serves MCP over Streamable HTTP at
  `https://mcp.veloti.me/` (`https://mcp.development.veloti.me/` on dev). It owns no database: every tool calls the
  existing APIs (Statistics, Facilities, Conditions, Access) through their NSwag clients, so all access rules stay
  where they are today.
- **Read-only.** About 15 tools, all marked `readOnlyHint`. Nothing in v1 changes data.
- **Two ways in.** OAuth through Keycloak for clients that sign in by themselves (claude.ai connectors, Claude
  Desktop, ChatGPT), and a personal access token with a new `mcp:read` scope for clients that take a static bearer
  header (Claude Code, Cursor, scripts).
- **Rider, coach and track tools.** Riders see their own data, coaches see the riders who invited them (as on
  `/riders/{id}/...` today), and everyone sees public track data.
- **Two new public reads** answer the owner's follow-up: a "when is the track busy" weekly profile and a "conditions
  profile" (typical air density by hour, weekday and month) per facility. A third, later read could forecast air
  density for the next two days from MET's forecast.
- **No Strava data**, ever. The Export module is not reachable from the MCP server.

## Why a separate service

| Option | Verdict |
| --- | --- |
| New `VeloTime.Mcp` service calling the APIs | **Recommended.** Same pattern as the WebUI BFF: one place for tool shapes, auth and rate limits; domain APIs don't change their hosts; scales on its own; easy to switch off. |
| Inside the WebUI host | No. WebUI is Blazor Server with sticky sessions and cookie auth; MCP traffic would share its pods and its outages. |
| An MCP endpoint in each domain API | No. Several MCP servers for one product, each with its own OAuth metadata, and tools that need two modules (a session plus its conditions) have no home. |

The server uses the official C# SDK (`ModelContextProtocol.AspNetCore`, v2.x, which implements MCP spec
**2026-07-28** and is stateless by default: no `initialize` handshake, no `Mcp-Session-Id`, any replica answers any
request). It follows the usual host layout: `ServiceDefaults`, OpenTelemetry under `VeloTime.Mcp`, service discovery
for the clients, a Helm subchart `velotime-mcp` and an `HTTPRoute` on the gateway.

## Signing in

The MCP authorization spec makes the server an OAuth 2.1 **resource server**. Keycloak stays the authorization
server.

### Discovery

- The server publishes Protected Resource Metadata (RFC 9728) at
  `/.well-known/oauth-protected-resource` naming `https://mcp.veloti.me/` as the resource and the `velotime` realm
  as the authorization server, and answers `401` with `WWW-Authenticate: Bearer resource_metadata=...`. The SDK's
  `AddMcp()` authentication handler does both.
- Tokens must carry `aud = https://mcp.veloti.me/`. A new Keycloak client scope `velotime-mcp` gets an audience mapper
  with that URL (Keycloak only honours the RFC 8707 `resource` parameter behind an experimental feature flag, so the
  scope does the job instead). The server rejects tokens for any other audience, as the spec requires.

### Client registration

MCP clients are not known in advance, so they have to register. The 2026-07-28 spec prefers **Client ID Metadata
Documents** (CIMD: the client id is an HTTPS URL to a JSON document) and deprecates Dynamic Client Registration
(DCR).

| Option | Keycloak today | Notes |
| --- | --- | --- |
| CIMD with an allow-list of client hosts | Experimental (`--features=cimd`, a client profile with a `client-id-uri` condition) | **Recommended.** No registration endpoint open to the internet, and we choose which clients may connect: start with `claude.ai` (Claude, Claude Desktop and Claude Code share it). ChatGPT's document is rejected by Keycloak without a custom executor. |
| DCR (anonymous) | Supported | Anyone can create clients in the realm; needs client registration policies (trusted hosts, redirect URI rules, max clients) and a cleanup job. Deprecated by the spec. |
| Pre-registered client per AI vendor | Supported | Only works for vendors that let a user paste a client id; most don't. |

**Built (phase 2): a pre-registered public client, `velotime-mcp`.** Claude's custom connector dialog (claude.ai,
Desktop, mobile), GitHub Copilot in VS Code and JetBrains, and Claude Code all take a client id when the server
offers no registration, so riders enter `velotime-mcp` once and nothing experimental runs in Keycloak. The client
has consent on, PKCE S256, and redirect URIs `https://claude.ai/api/mcp/auth_callback`,
`https://callback.mistral.ai/v1/integrations_auth/oauth2_callback` (Mistral), `https://vscode.dev/redirect` and the
loopback address on any port (`http://127.0.0.1/*`, `http://localhost/*`). Its default scopes are `basic`
(the rider's `sub`) and `velotime-mcp`; it carries no roles and no API audience. CIMD stays the later option once
Keycloak's support leaves experimental. Microsoft Copilot Studio needs a confidential client with a per-connector
callback URL, so it gets its own client when someone sets one up; the consumer Copilot app cannot add MCP servers.

Riders see the Keycloak consent screen the first time, naming the client (for example "Claude") and the scope
"Read your VeloTime lap times and the tracks". **Account → Security → Connected assistants** (phase 4) shows that
approval from Keycloak's account API (`GET account/applications`, the `velotime-mcp` entry: consent dates, offline
access) with the server address (WebUI `Mcp:Url`, chart `webui.mcpUrl`). **Remove access** calls `DELETE
account/applications/velotime-mcp/consent`, which drops the consent and revokes the client's offline tokens. Access tokens already issued (and the API tokens exchanged for them) run out on their own within minutes; Keycloak only stops the refreshes. All
assistants share the one client, so it signs every one out; the section is hidden where no server address is set and
nothing is connected.

### Calling the APIs

The domain APIs accept tokens for `https://veloti.me` only, and the spec forbids passing a token on to another
resource. The MCP server therefore swaps the caller's token for one the APIs accept with Keycloak's standard token
exchange (RFC 8693, supported since Keycloak 26.2) through a confidential client `velotime.mcp.server`, cached per
caller for the token's lifetime. The `velotime-mcp` scope adds that client to the token's audience, which Keycloak's
standard token exchange requires; the exchange client's own `velotime` scope gives the API audience. It
authenticates with the pod's service account token (`federated-jwt`, as the other service clients in development),
so it has no secret, and it carries no roles. Every API refuses (401) an exchanged token (`azp`
`velotime.mcp.server`, Module.Common `McpDelegatedTokens`) on any endpoint not marked `AllowPersonalToken(mcp:read)`,
so it reaches exactly what an `mcp:read` personal token reaches and a fault in the MCP server cannot write. When
Keycloak refuses or is down, the tool answers "try again later" and nothing reaches the APIs; when the rider's
sign-in has ended (`invalid_grant`), it asks them to sign in again. The exchanged token keeps the rider's `sub`, so Access grants, privacy and
subscription gates (`402`) apply unchanged.

### Personal access tokens

Personal access tokens (`vt_pat_...`, **Account → Security**) get a second scope, **`mcp:read`**. A rider ticks it when
creating a token, and pastes the token into a client's header setting, for example
`claude mcp add --transport http velotime https://mcp.veloti.me/ --header "Authorization: Bearer vt_pat_..."`. The MCP
server checks the token with Access (`GET /api/access/me/token`) and calls the APIs with it; each read endpoint a tool
uses is marked `AllowPersonalToken(mcp:read)`. This works with no Keycloak changes, so it ships first.

## Tools

Tool results are the APIs' own JSON (camelCase, nulls left out): SI units and UTC, durations as
`[d.]hh:mm:ss.fffffff`, speeds in m/s, distances in metres. The server instructions tell the assistant the units and
to show local times in the track's IANA time zone (`list_facilities`). Conditions results carry MET Norway's CC BY
4.0 attribution, and the instructions ask the assistant to credit it. Page sizes are capped below the APIs' own
limits.

Phase 1 reads every rider through `GET /riders/{riderId}/...` (the rider themself or their coach), with `riderId`
defaulting to the caller, so only those routes, `/riders/{riderId}/live/session` and `/me/coached-riders` accept
`mcp:read` (not the live streams). A per-address limit (120 requests a minute) runs before sign-in, so bad tokens
can't make the server ask Access without limit.

### Rider and coach

Every rider tool takes an optional `riderId`. Without it, the tool reads the signed-in rider; with it, the coached
rider (the API answers `403` when there is no coach grant, and the tool says so).

| Tool | Calls |
| --- | --- |
| `whoami` | Statistics `riders/{me}/profile`, `me/coached-riders`: name, visibility, riders I coach |
| `list_sessions` | `me/sessions` (`from`, `to`, `facilityId`): date, track, laps, distance, best results |
| `get_session` | `me/sessions/{id}` with `sets`, `entries` and `conditions`: the whole session in one call |
| `get_session_laps` | `me/sessions/{id}/samples`: every split and lap, for pacing questions |
| `get_personal_bests` | `me/personal-bests`, `me/items/{id}/personal-bests`: best per item, top 10 with when and where |
| `get_progress` | `me/items/{id}/session-bests` and `drop-off`: best per session over time, and how a sprint fades |
| `get_results_vs_conditions` | `me/items/{id}/conditions`: best per session against air density, with adjusted times normalised to the own track, another track (average or current) or custom altitude/temperature/pressure |
| `get_live_session` | `me/live/session`: the session running now, if any |
| `get_session_results` | `riding-sessions/{id}/entries`: every result in a session, optionally one item |
| `get_sprint_drop_off` | `items/{id}/drop-off`: how sprint efforts fade per session |

### Tracks (public)

| Tool | Calls |
| --- | --- |
| `list_facilities` | Facilities `facility?feature=website`: published tracks, time zone, sport, environment |
| `get_facility` | `facility/{id}`, `layouts`: track lengths, timing points |
| `get_current_conditions` | Conditions `facilities/{id}/current`: air density now and against the 30-day mean |
| `get_leaderboard` | Statistics `public/facilities/{id}/leaderboard` (signed-in endpoint only) |
| `get_latest_results` | `public/facilities/{id}/latest` (signed-in endpoint only) |
| `get_best_results` | `best-results`: best per item in a period; on `/public` all time or whole days from yesterday on |
| `get_hall_of_fame` | `hall-of-fame` and its categories |
| `get_activity` | public `activity`: sessions, riders and distance in a period, riders on track now |
| `list_statistics_items` | `public/discovery`: the result types (flying 200 m, 250 m lap, ...) and their ids |
| `get_busy_hours` | Statistics `public/facilities/{id}/busy-hours` (phase 3) in the track's time zone, plus riders on track now from `activity` |
| `get_conditions_profile` | Statistics `public/facilities/{id}/conditions-profile` (phase 3) in the track's time zone |
| `get_density_forecast` | Conditions `facilities/{id}/forecast` (phase 4): MET's next 48 hours against the 30-day mean |

Leaderboards show only public profiles, exactly as the website does. Private riders never appear by name in any tool.

### Public endpoint

`/public` on the same host (for example `https://mcp.veloti.me/public`) needs no sign-in and carries the track tools
only: every tool on `TrackTools`, which read public data without a token, except `get_leaderboard` and
`get_latest_results` (owner decision 2026-12-25: a track's results rider by rider need a sign-in, as on the website).
Those two and the rider tools are not listed there and are unknown if called by name. MCP checks sign-in per endpoint, not per tool, and clients start sign-in only when the
server refuses the connection, so one endpoint for both would leave an anonymous client unable to sign in later.

The server is stateless, so each request gets its own server options: on `/public` they drop those tools and carry
instructions that point to the signed-in endpoint. Calls are limited per client address (60 a minute, 5 at once,
inside the 120-a-minute address limit every request has). The signed-in endpoint `/`, its Protected Resource Metadata
and the OAuth resource are unchanged, so connected assistants keep working.

## The owner's follow-up: busy tracks and fast conditions

### When is the track busy

The facility admin heatmap (`GET /api/statistics/admin/facilities/{id}/activity/heatmap`) already computes the
average riders on track per local weekday and hour, but it is for facility admins only. A new public read
**`GET /api/statistics/public/facilities/{id}/busy-hours?weeks=8`** returns the same cells for published facilities:

- Counts only, no names or ids. **Recommended:** count every session (private riders and unowned transponders too),
  because riders asking "is it quiet now?" want the real load, as the admin view does. Averages are rounded to one
  decimal and only shown when the period has at least four weeks, so no single visit can be read from them.
- Plus "on track now" from the public `GET /api/statistics/activity`.

The assistant can then answer "Tuesday 19-21 is the busiest, Thursday mornings are almost empty".

**Built (phase 3):** as above, sharing the admin heatmap's cached rows. The period ends at this week's local Monday and
weekday-hours with fewer than 3 rider-hours are left out, so no single visit can be read or dated. Like every public
read it leaves out time before a facility's opening date: a facility that opened inside the period shows no hours until
four whole weeks have passed. Contract: [api/statistics-public-patterns-contract.md](../api/statistics-public-patterns-contract.md).

### When is the air fast

Lower air density means faster times; indoors it moves almost only with air pressure. Statistics already keeps an
hourly copy of each facility's conditions (`statistics.facility_conditions_hour`), and the Conditions module keeps
MET forecasts, Frost observations and track sensors. A new public read
**`GET /api/statistics/public/facilities/{id}/conditions-profile?from&to`** returns:

- mean, lowest and highest air density per local hour and weekday, and per month, over the period (default the last
  12 months, Frost backfill included where it exists);
- the share of hours below the facility's 30-day mean, and the fastest days in the period;
- whether the values are estimated (typical hall temperature) and the MET credit.

**Built (phase 3):** as above; "below the 30-day mean" compares each hour with the 30 days before it (the reference
Today uses), and the fastest days are the 5 local days with the lowest mean density and at least 12 hours of values.
Contract: [api/statistics-public-patterns-contract.md](../api/statistics-public-patterns-contract.md).

Later, **`get_density_forecast`** (phase 4): air density for the next 48 hours from MET's forecast. Today the
Conditions module stores only the current hour, so this needs it to keep the forecast's future timesteps. Indoors the
forecast pressure is good enough to say "Thursday evening looks fast: a low passes through".

**Built (phase 4):** each MET fetch now stores the hourly timesteps up to 48 hours ahead (it stored 3) in the same
readings, overwritten until each hour begins; every past-hour read already stops at now. `GET
/api/conditions/facilities/{id}/forecast` serves the hours after now from a forecast at most 3 hours old, worked out as
the conditions now are from MET and the facility's settings (a hall without typical values holds its sensor reading
steady). Contract: [api/conditions-contract.md](../api/conditions-contract.md#forecast).

Combined with the rider's own `get_results_vs_conditions`, the assistant can say how much faster the rider was on thin
air days, and when the next one is.

## Safety and limits

- **Read-only** in v1; every tool has `readOnlyHint: true` and `openWorldHint: false`. Writes (for example changing
  session items or marking a derny session) can come later, each with a confirmation through MCP elicitation.
- **Strava:** the Strava API agreement forbids using Strava data with AI tools, including prompts. The MCP server has
  no Export client, and no tool reads anything that came from Strava. Data a rider uploads themselves (FIT, if the
  sensor calibration plan ships) is theirs and may be added later.
- **Prompt injection:** rider-written text (profile names, session notes, facility notices) is returned as data
  fields, never as instructions, and is length-capped.
- **Rate limits:** per user, 60 tool calls a minute and 5 concurrent; `429` with `Retry-After`. Results go through the
  APIs' existing caches.
- **Access outage:** a personal token that could not be checked gets `503` with `Retry-After`, never `401`, so
  assistants keep it and don't ask the user to sign in again.
- **Audit and telemetry:** requests are traced like every service (ServiceDefaults: ASP.NET Core and HttpClient); no tool arguments or results in logs.
  A per-tool counter and an Access audit entry for coach reads through an assistant are left for a later phase.
- **Off switch:** `mcp.enabled` in the chart; the Keycloak client scope can be removed to cut every OAuth client at
  once, and the `mcp:read` scope can be refused in Access.

## Phases

| Phase | Content | Repos |
| --- | --- | --- |
| 0 | This plan (docs PR). | VeloTimer |
| 1 | `VeloTime.Mcp` host, personal token scope `mcp:read` (Access migration + `AllowPersonalToken` on the reads above), rider/coach and track tools over existing APIs, AppHost resource, chart subchart, tests (tool → client mapping, access matrix, Strava exclusion). Dev only. | VeloTimer, infra (route, DNS, values) |
| 2 | OAuth: Protected Resource Metadata, `velotime-mcp` client scope and audience, pre-registered public client `velotime-mcp` (CIMD later) in the realm reconciler, token exchange client, Keycloak consent text. Verify with claude.ai custom connector, Claude Desktop, Claude Code and GitHub Copilot in VS Code. | VeloTimer, infra |
| 3 | Public `busy-hours` and `conditions-profile` reads in Statistics, their tools, contracts in `api/`. **Built.** | VeloTimer |
| 4 | Density forecast (Conditions stores MET's future timesteps), Account → Security "Connected assistants", app developer guide section, What's new item, production rollout. **Built** in VeloTimer; production waits for a stable release that contains the MCP server. | VeloTimer, infra |

| 5 | Public endpoint `/public` without sign-in: track tools only, per-address limit, chart route (owner's go 2026-12-21). | VeloTimer |

## Acceptance

- A rider adds VeloTime as a custom connector on claude.ai, signs in with their VeloTime account, and gets correct
  answers about their sessions, personal bests and progress; a coach gets the same for a rider who invited them and a
  clear refusal for one who didn't.
- Claude Code with a personal access token (`mcp:read`) lists the rider's sessions; a token without `mcp:read` gets
  `403` from every tool.
- No tool returns a private rider's name, a hidden facility's data, or anything from Strava.
- "When is the track quiet" and "when is the air fast" questions are answered from the new public reads, with MET
  credit on conditions.
- Any replica answers any request; the server holds no per-client state.

## Open questions

1. **What "an MCP" means.** This plan reads it as an MCP server for VeloTime users. If you meant MCP tooling for
   developing the repo (for example a Keycloak, PostgreSQL or Kubernetes MCP for coding sessions), say so and this
   becomes a different, much smaller plan. **Recommended:** the user-facing server.
2. **Client registration.** CIMD with a `claude.ai` allow-list (experimental in Keycloak), open DCR, or personal
   tokens only for now? **Recommended:** personal tokens in phase 1, CIMD with an allow-list in phase 2. **Built:**
   a pre-registered public client (`velotime-mcp`) that riders enter in the client's dialog; CIMD later.
3. **Who may use it.** Every signed-in rider, or only riders at facilities with a subscription feature (for example a
   new `assistant` feature on the facility subscription)? **Recommended:** every rider in alpha; decide gating
   before production.
4. **Busy hours counting.** Count every session (real load, counts only) or public profiles only (like the public
   activity tile)? **Recommended:** every session, rounded, at least four weeks. **Built** that way.
5. **Host name.** `mcp.veloti.me` (own route and certificate) or a path on the API host
   (`api.veloti.me/mcp`)? **Recommended:** `mcp.veloti.me`, because clients show the host and metadata is simpler.
6. **Writes.** Keep v1 read-only? **Recommended:** yes.

## References

- MCP specification 2026-07-28, [authorization](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization)
- Keycloak, [Integrating with MCP](https://www.keycloak.org/securing-apps/mcp-authz-server) (CIMD and RFC 8707 experimental, DCR supported)
- [MCP C# SDK v2.0](https://devblogs.microsoft.com/dotnet/announcing-v20-of-the-official-mcp-csharp-sdk/) (stateless HTTP, 2026-07-28 spec)
- [docs/app-developer-guide.md](app-developer-guide.md) (personal access tokens, `velotime-apps`), [api/statistics-facility-activity-contract.md](../api/statistics-facility-activity-contract.md) (heatmap), [api/conditions-contract.md](../api/conditions-contract.md), [docs/atmospheric-conditions-plan.md](atmospheric-conditions-plan.md)
