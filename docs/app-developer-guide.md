# Building apps on VeloTime live lap times

For developers of pacing apps, watch faces, coach tools and scripts. You can sign a rider in, read their lap times
while they ride, and get each new time pushed within a few seconds of the passing. A coach can also follow the riders
they coach. Background: [live-rider-feed-plan.md](live-rider-feed-plan.md). The precise contract is in
[api/rider-sessions-contract.md](../api/rider-sessions-contract.md#live), and the full API is in
[api/VeloTime.Module.Statistics.Api.json](../api/VeloTime.Module.Statistics.Api.json).

Status: alpha. The API and its JSON can change without notice until VeloTime 2 is released.

## Environments

| | Development |
| --- | --- |
| API base | `https://api.development.veloti.me/api/statistics` |
| Sign-in (OpenID Connect issuer) | `https://auth.development.veloti.me/realms/velotime` |
| Discovery | `https://auth.development.veloti.me/realms/velotime/.well-known/openid-configuration` |
| Client id | `velotime-apps` |
| API reference (Swagger UI) | `https://api.development.veloti.me/api/statistics/swagger/` |
| OpenAPI document | `https://api.development.veloti.me/api/statistics/openapi/v1.json` |

The API reference lists every Statistics endpoint, not only the ones this guide covers. Use **Authorize** with a
bearer token to try the signed-in endpoints. It is served on development only (Helm value
`module-statistics-api.openApi.enabled`); running the API locally in Development serves it at the same paths.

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

Personal access tokens for scripts are planned (phase 5 of the plan).

## Local live-feed test viewer

The standalone .NET 10 console viewer signs in with the development `velotime-apps` client and displays raw SSE
events from the development API. Run it on a machine with a browser, a VeloTime account, and a loopback interface:

```sh
dotnet run --project src/LiveFeed.TestApp -- me
dotnet run --project src/LiveFeed.TestApp -- coached
dotnet run --project src/LiveFeed.TestApp -- rider 12345678-1234-1234-1234-123456789abc
dotnet run --project src/LiveFeed.TestApp -- squad 12345678-1234-1234-1234-123456789abc,23456789-1234-1234-1234-123456789abc
```

Replace the example GUIDs with real rider IDs. For coaches, `coached` lists rider IDs (`userId`) from
`GET /me/coached-riders`; every selected rider must have granted you access.
The squad accepts 1-20 distinct IDs. Follow the browser sign-in (or open the printed URL on the same machine), and
stop with Ctrl+C. Each line shows the receipt time, SSE event type, optional event ID, and JSON data. Tokens are held
only in memory. Treat console output as private: event data can contain rider information.

For temporary troubleshooting of certificate errors, add `--ignore-ssl-errors`, for example
`dotnet run --project src/LiveFeed.TestApp -- --ignore-ssl-errors me`. This disables certificate validation for the
development API and sign-in requests made by the viewer, exposing tokens and data to interception; prefer fixing the
system certificate trust instead. The flag does not change certificate checks in the browser used for sign-in.

The viewer refreshes its sign-in and reconnects on interruptions, with backoff for throttling or server errors.
Each connection starts a fresh snapshot, so previously printed rows can appear again. A `session` event with a null
session and subsequent heartbeats verify the connection, but a real live ride is needed to verify new sample or entry
events. This tool does not generate passings.

## Reading the live session

`GET /me/live/session` returns the rider's live session, or `204 No Content` when they are not riding. A session is
live until 30 minutes after the last passing. The response has the session summary, every sample (split or lap) and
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

## Fair use

- Keep one stream per screen.
- Don't poll faster than every 2 seconds.
- Back off on `429` and `5xx`.
- Show riders only their own data, or data of riders who invited the signed-in coach.
