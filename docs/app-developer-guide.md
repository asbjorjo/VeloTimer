# Building apps on VeloTime live lap times

For developers of pacing apps, watch faces, coach tools and scripts. You can sign a rider in, read their lap times
while they ride, and get each new time pushed within a few seconds of the passing. A coach can also follow the riders
they coach. Background: [live-rider-feed-plan.md](live-rider-feed-plan.md). The precise contract is in
[api/rider-sessions-contract.md](../api/rider-sessions-contract.md#live), and the full API is in
[api/VeloTime.Module.Statistics.Api.json](../api/VeloTime.Module.Statistics.Api.json). Track names and timing points
come from the Facilities API ([Tracks and timing points](#tracks-and-timing-points)).

Status: alpha. The API and its JSON can change without notice until VeloTime 2 is released.

## Environments

| | Development |
| --- | --- |
| API base | `https://api.development.veloti.me/api/statistics` |
| Facilities API base | `https://api.development.veloti.me/api/facilities` |
| Sign-in (OpenID Connect issuer) | `https://auth.development.veloti.me/realms/velotime` |
| Discovery | `https://auth.development.veloti.me/realms/velotime/.well-known/openid-configuration` |
| Client id | `velotime-apps` |
| API reference (Swagger UI) | `https://api.development.veloti.me/api/statistics/swagger/` |
| OpenAPI document | `https://api.development.veloti.me/api/statistics/openapi/v1.json` |
| Facilities API reference | `https://api.development.veloti.me/api/facilities/swagger/` |
| Facilities OpenAPI document | `https://api.development.veloti.me/api/facilities/openapi/v1.json` |

The API references list every endpoint, not only the ones this guide covers. Use **Authorize** with a bearer token to
try the signed-in Statistics endpoints. Of the Facilities API, only the reads in
[Tracks and timing points](#tracks-and-timing-points) are reachable from outside. The references are served on
development only (Helm values `module-statistics-api.openApi.enabled` and `module-facilities-api.openApi.enabled`);
running the APIs locally in Development serves them at the same paths. The Facilities API is not on the production
API host yet.

## Signing in

Apps sign the rider in with their own VeloTime account. Use OAuth 2.0 Authorization Code with PKCE through the
public client `velotime-apps`. There is no client secret, and riders see a consent screen the first time.

- **Code challenge:** `S256`, which is required.
- **Scopes:** `openid` is enough. Add `offline_access` for a refresh token that outlives the browser session, so a
  phone app keeps working across days.
- **Redirect URIs:**
  - Loopback (`http://127.0.0.1:<any port>/...`) works for every app. Use it for native, desktop and command-line apps
    (RFC 8252).
  - A custom scheme or an app link must be registered for your app first. Open an issue with the URI.
- **Access tokens:** they last 5 minutes. Refresh them with the refresh token. Send them as
  `Authorization: Bearer <token>`.
- **Who is signed in:** the token's `sub` is the rider's id.
- **Browser apps:** calling the API directly from a web page (CORS) is not supported yet. Use a native app, or your
  own backend.

## Personal access tokens

For scripts and your own tools, a rider can skip the sign-in flow and make a personal access token on VeloTime under
**Account, Security**. Send it like an access token: `Authorization: Bearer vt_pat_...`.

- **What it reads:** with **Live sessions** (scope `live:read`), the live endpoints only: `/me/live`,
  `/me/live/session`, `/me/coached-riders`, `/riders/{riderId}/live`, `/riders/{riderId}/live/session` and
  `/coach/live`. With **AI assistants** (scope `mcp:read`), the [VeloTime MCP server](#ai-assistants-mcp). Any other
  endpoint answers `403`.
- **Whose data:** the token's owner, and riders who invited the owner as their coach.
- **Lifetime:** until the rider revokes it, or until the end date they chose. A revoked or ended token gets `401`,
  and a stream opened with it ends within 5 minutes.
- **Outages:** `503` with `Retry-After` means VeloTime could not check the token just now. Keep the token and retry.
- **Keep it secret:** it is shown once. Don't put it in an app you publish; use sign-in for that.

## Reading the live session

`GET /me/live/session` returns the rider's live session, or `204 No Content` when they are not riding. A session is
live until an hour after the last passing. The response has the session summary, every sample (split or lap) and
every result, all in end-time order, plus `latest`. Pass `since=<latest>` to get only newer rows. The response has an
ETag; send `If-None-Match` and you get `304` while nothing has changed. This is the simplest client: poll it every few
seconds.

## Streaming new times

`GET /me/live` with `Accept: text/event-stream` is a [Server-Sent Events](https://html.spec.whatwg.org/multipage/server-sent-events.html)
stream. Every event's `data` is one JSON object (camelCase), and every event except `heartbeat` carries `riderId`.

| Event | Data | Meaning |
| --- | --- | --- |
| `session` | `{ riderId, session }` | The live session (`null` when none). Sent first and whenever it changes. A new `session.id` means a new session: drop what you hold for the rider |
| `sample` | `{ id, riderId, sessionId, coursePointStartId, coursePointEndId, timeStart, timeEnd, duration, distanceMetres, speed, closedLoopDistanceMetres }` | A new or changed split or lap. When start and end point are the same, it is a full lap |
| `entry` | `{ id, riderId, sessionId, statisticsItemId, itemName, itemDistanceMetres, timeStart, timeEnd, duration, speed, distanceMetres, isValid, invalidReason }` | A new or changed result, such as a 250 m lap or a flying 200 m |
| `revised` | `{ riderId, removedSampleIds, removedEntryIds }` | Rows sent earlier are gone (a late passing or a replay rebuilt them). Replacements follow as `sample` or `entry` |
| `heartbeat` | `{}` | Nothing new for 15 seconds |

Example:

```text
event: sample
id: 2026-11-30T18:04:12.4120000Z
data: {"id":"3f0c...","riderId":"8ebd...","sessionId":"1a2b...","coursePointStartId":"77aa...","coursePointEndId":"77aa...","timeStart":"2026-11-30T18:03:50.2100000+00:00","timeEnd":"2026-11-30T18:04:12.4120000+00:00","duration":"00:00:22.2020000","distanceMetres":250,"speed":11.26,"closedLoopDistanceMetres":250}
```

- **Units:** SI units and UTC throughout. Durations are `[d.]hh:mm:ss.fffffff`, speeds are metres per second and
  distances are metres. Format them for the rider yourself. For a pacing callout, "two two" for 22.2 s is the seconds'
  last digit and the tenths.
- **Reconnecting:** `sample` and `entry` events carry their end time as the event `id`. Reconnect with
  `Last-Event-ID` to skip what you already have. Streams end after at most 4 hours; reconnect after a 3-5 second pause.
- **Limits:** 3 open own streams per account, and more get `429`. Reading `/me/live/session` once after connecting
  gives you a full picture at once.

## Coach apps

A coach's account holds a coach grant for each rider who invited them on VeloTime.

- `GET /me/coached-riders`: the riders the signed-in coach may follow, with their names.
- `GET /riders/{riderId}/live` and `GET /riders/{riderId}/live/session`: the same stream and read as above, for one
  coached rider. Riders the coach doesn't coach get `403`.
- `GET /coach/live?riders=<id>,<id>`: one stream over up to 20 coached riders. Tell the riders apart by `riderId`.

Coach streams check the grants again every 5 minutes. They end when a rider removes the coach, and also when the
access token they were opened with expires, so reconnect with a fresh token. A coach can have 10 coach streams open.

## Everyone on track

`GET /public/facilities/{facilityId}/live` with `Accept: text/event-stream` streams every rider on track at one
facility. Any signed-in user may open it. Only riders with a public VeloTime profile are on it, by profile name.

| Event | Data | Meaning |
| --- | --- | --- |
| `snapshot` | `{ facilityId, asOfUtc, window, riders, samples, entries }` | Always first: everything from the last 2 minutes. Replace what you hold |
| `rider` | `{ sessionId, profileName, timeStart }` | A rider came on track, or changed name |
| `left` | `{ sessionId }` | The rider is off the track, or no longer public. Drop them |
| `sample` | `{ id, sessionId, coursePointStartId, coursePointEndId, timeStart, timeEnd, duration, distanceMetres, speed, courseLayoutId, closedLoopDistanceMetres }` | A new or changed split or lap. At `timeEnd` the rider was at `coursePointEndId` |
| `entry` | `{ id, sessionId, statisticsItemId, itemName, itemDistanceMetres, timeStart, timeEnd, duration, speed, distanceMetres, dernyPaced }` | A new or changed result |
| `revised` | `{ removedSampleIds, removedEntryIds }` | Rows sent earlier are gone |
| `heartbeat` | `{}` | Nothing new for 15 seconds |

- **Positions between timing points** are yours to estimate: move the rider on from `coursePointEndId` at `speed` until
  the next sample. Events arrive a second or two after the passing.
- **Reconnecting:** there is no `Last-Event-ID`; a new connection starts with a new `snapshot`.
- **Refusals:** `402` when the track has no active subscription, `403` with code `facility.live_timing_off` when the track
  has switched live timing off, and `429` when too many streams are open, in all or from your network address.
  Wait for `Retry-After`.
  An open stream ends when the track switches live timing off.

## Tracks and timing points

The Facilities API names the tracks and the timing points that samples refer to. These reads need no token.

| Endpoint | Returns |
| --- | --- |
| `GET /facility?feature=website` | The tracks VeloTime shows, ordered by name: `id`, `name`, `timeZone` (IANA id) and `currentSport` (for example `TrackCycling` or `LongTrackSkating`). Use it for a track picker. Without `feature` the list also holds tracks without a subscription, whose lap times the Statistics API refuses with `402` |
| `GET /facility/{id}/layouts` | The track's course layouts as they are now (`at=<UTC time>` for another instant). Each has `inUse` and `segments` with `order`, `length` (metres) and `start`/`end` course points (`id`, `name`). Follow `order` for track order; the layouts in use are the ones riders ride |
| `GET /coursepoint/{id}` | One course point: `id`, `name` |
| `GET /subscriptions` | The tracks with `website` in effect and when it ends, if you cache the track list |

Samples name their points by `coursePointStartId` and `coursePointEndId`, and the live session's `facilityId` names
the track. Cache names and layouts for a session; they change rarely. Unknown ids get `404`.

## Fair use

- Keep one stream per screen.
- Don't poll faster than every 2 seconds.
- Back off on `429` and `5xx`.
- Show riders only their own data, data of riders who invited the signed-in coach, or what the public endpoints return.
- Remove a rider from the screen on `left`: they may have made their profile private.

## AI assistants (MCP)

VeloTime runs a [Model Context Protocol](https://modelcontextprotocol.io) server so AI assistants can read a rider's
sessions, results, personal bests and conditions, a coached rider's too, and public track data. It is read-only.
Background: [mcp-server-plan.md](mcp-server-plan.md).

| | Development |
| --- | --- |
| MCP endpoint (Streamable HTTP) | `https://mcp.development.veloti.me/` |
| Public MCP endpoint, no sign-in | `https://mcp.development.veloti.me/public` |

**Public tracks without signing in.** The `/public` endpoint has the track tools only: tracks, best results in a
period (all time, or whole days from yesterday on), Hall of Fame, activity, busy hours, conditions and the density forecast. Add it as a connector with no
authentication. It allows 60 tool calls a minute, 5 at a time, per network address. Leaderboards, latest results and a
rider's own sessions and personal bests need the signed-in endpoint below.

**Sign in with your VeloTime account.** Clients that sign in by themselves find Keycloak from the server's Protected
Resource Metadata; enter the client id **`velotime-mcp`** (no secret) where they ask for one:

- **Claude** (claude.ai, Desktop, mobile): Settings → Connectors → Add custom connector, the endpoint above as the URL,
  and under Advanced settings OAuth Client ID `velotime-mcp`.
- **GitHub Copilot** in VS Code: add the server (`MCP: Add Server`, HTTP) with the endpoint; when VS Code asks for a
  client id, enter `velotime-mcp` and leave the secret empty.
- **Mistral** (Vibe, formerly Le Chat): Connectors → Add connector → Custom MCP Connector, the endpoint above as the
  server URL, and under OAuth2 Advanced Settings Client ID `velotime-mcp` with the secret empty. Mistral registers itself
  as a new client when the client id is missing, which VeloTime does not offer, so the sign-in then fails.
- **Mistral Vibe CLI**: an `[mcp_servers.auth]` table with `type = "oauth"` and `client_id = "velotime-mcp"`.

Keycloak asks once whether the assistant may read your lap times and the tracks. **Account → Security → Connected
assistants** shows that approval and the server address; **Remove access** withdraws it and signs every assistant out,
long-lived sign-ins included, so each must ask again (an assistant mid-conversation keeps its current access token for its last few minutes). A personal access token is removed under Personal access tokens
instead.

**Or use a personal access token.** Make one with **AI assistants** ticked and send it as a bearer header, for
example in Claude Code:

```text
claude mcp add --transport http velotime https://mcp.development.veloti.me/ --header "Authorization: Bearer vt_pat_..."
```

Besides the rider's own data, the tools read public track data: busy hours, the conditions a track usually has, and
the density forecast for the next 48 hours (`get_density_forecast`, from MET Norway's forecast, credit "MET Norway").

A token without `mcp:read` gets `403`. Each account can make 60 tool calls a minute, 5 at a time, and one network
address 120 requests a minute. An `mcp:read` token also works directly on the Statistics reads the server uses
(`/riders/{riderId}/...`), without those limits; it reads nothing there that the rider can't already see on the web.

## Timing agents

This guide is about apps that read lap times. Software that sends passings from a decoder is a timing agent; it
enrolls with a one-time code instead of signing in. See the [agent onboarding runbook](agent-onboarding.md#agents-not-built-on-the-library).
