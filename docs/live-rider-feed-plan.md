# Live rider lap times

Status: approved plan; all five phases implemented (contract in
[api/rider-sessions-contract.md](../api/rider-sessions-contract.md#live)), and the facility stream
([issue #251](https://github.com/asbjorjo/VeloTimer/issues/251), added 2026-12-23). Answers to issue
[#101](https://github.com/asbjorjo/VeloTimer/issues/101) (live passings for one rider, plus an API third parties can
use for pacing apps). Decisions confirmed by the owner on 2026-11-30. Surveyed `v2` at 2.1.0-alpha.111.

## Summary

Push a rider's new laps to their phone (or their coach's) within seconds of the passing, over a plain HTTP stream any
app can consume, and let third-party apps sign in on the rider's behalf.

- **Change hint:** after the Statistics recompute worker commits a transponder range, it publishes a small hint on
  Valkey pub/sub. The REST reads stay the source of truth, so a lost hint costs one refresh, never data.
- **Live stream:** Server-Sent Events in the Statistics API at `/me/live` and `/riders/{riderId}/live` (coach grant),
  pushing new samples (every split), new entries (statistics items such as a 250 m lap) and revisions.
- **Live session read:** the open riding session since a cursor, used at startup, after a reconnect, and as a polling
  fallback.
- **Third-party sign-in:** a Keycloak public client for apps (Authorization Code with PKCE), plus personal access
  tokens for scripts.
- **First-party consumer:** a WebUI Live page with optional spoken callouts ("two two" for 22.2 s).

## What v2 has today

- No live push. v1's SignalR `PassingHub` (on `master`) was not ported; Notifications and info screens poll.
- Passing flow: Timing outbox, `PassingRecordedV1`, Statistics `PassingRecordedHandler` stores `passing_fact`, marks the
  transponder range dirty and signals the recompute worker, which derives samples, entries and riding sessions. The
  worker is signal driven, so derivation is near real time.
- Reads: `/me/sessions/{id}/samples` and `/entries`, and the same under `/riders/{riderId}` for holders of the
  `RiderView` grant (Module.Access).
- The Statistics API validates Keycloak JWTs and its chart has an HTTPRoute for `/api/statistics`, but in the dev
  cluster only WebUI is attached to the shared gateway (`gateway-system`), so today third parties cannot reach it.
  Phase 4 attaches the route and sets stream timeouts.
- Valkey is deployed (distributed cache) and reachable from every module.

## Design

### Change hint

`StatisticsRecomputeService` publishes `RiderLiveHint(RiderId, LatestPassingUtc, FacilityId)` on the Valkey channel
`velotime:statistics:live` after the commit of each transponder recompute that changed rows, one per owner and
facility of a recomputed session that ended within `Statistics:Live:HintWindow` (6 h), so history recomputes and old replays stay
quiet. The hint carries no row data: each stream re-reads the live session and diffs it against what it already sent,
which also covers revisions and removals. Publish failures are logged and counted, never retried and never fail the
recompute; streams also re-read every 60 s.

Metrics: `velotime.module.statistics.live.hint_latency` (latest passing to hint publish), `live.hints`, `live.streams`.

### Stream

`GET /api/statistics/me/live` and `GET /api/statistics/riders/{riderId}/live`, `text/event-stream` via
`TypedResults.ServerSentEvents`. Each API replica subscribes once to the Valkey channel and fans out in process to the
streams whose caller may read that owner.

| Event | Data |
| --- | --- |
| `session` | Open session summary (start, facility, time on track, moving time) on connect and when it changes |
| `sample` | Sample: id, start and end timing point, time start/end, duration (s), distance (m), speed (m/s) |
| `entry` | Statistics entry: id, item id and name, duration, distance, speed, validity |
| `revised` | Ids of samples or entries replaced or removed (late passing, replay); replacements follow as `sample`/`entry` |
| `heartbeat` | Empty; sent when nothing else was for 15 s |

- SI units and UTC throughout; callouts are formatted in the client.
- Event ids are the sample/entry end time (ISO 8601 UTC), sent in end-time order; `Last-Event-ID` skips rows that
  ended at or before it.
- Streams close after 4 h; clients reconnect. A `session` event with a new id means start over.
- Limits per user and replica: 3 concurrent streams for `/me` (429 beyond), 10 for coach streams.
- Access: `/me/live` requires sign-in; `/riders/{riderId}/live` requires `RiderView` on the rider (re-checked on
  connect and every 5 min, so a revoked grant ends the stream).

### Live session read

`GET /api/statistics/me/live/session?since=<time>` (and under `/riders/{riderId}`): the open riding session (last
passing within the session gap) with its samples and entries ending after `since`, and `Latest` to use next. Returns
204 when no session is open. ETag so polling clients get 304.

### Squad stream (coach)

WebUI page `/live/squad` (Squad live): one card per coached rider (latest time, best, time since the last passing,
count), riders on track first, then by name so cards stay put; `?riders=` picks up to 20. A card opens that rider's
Live page.

`GET /api/statistics/coach/live?riders=<id>,<id>`: one stream over several riders, each event tagged with `riderId`.
It reuses the per-owner filter of the single-rider stream, so it is built in phase 3 with it. Capped at 20 riders;
each must pass the `RiderView` check.

### Facility stream

`GET /api/statistics/public/facilities/{facilityId}/live`: every public rider on track at one facility, in one
stream, for a track map, screens and third-party apps. Needs a sign-in from outside the cluster since 2026-12-25
([contract](../api/rider-sessions-contract.md#facility-live-stream)).

- **What it sends:** a `snapshot` on connect, then `rider`, `left`, `sample`, `entry` and `revised`. Samples say where a
  rider was, when and how fast, which is what a map needs. Entries are the valid results, every item; clients pick.
- **Who is on it:** riders with a public statistics profile whose last passing is at most 2 minutes old, the same rule
  as "on track now" on Today. Private riders and transponders without an owner are never sent, not even as a count. A
  profile made private leaves within 15 s. Riders are known by riding session, not by account id.
  When a transponder changes hands mid-session, the session stays with the earlier owner but its later splits are left
  out (`riding_session.owned_until`), and the new owner shows from their next session.
- **Facility rules:** 402 without Website in effect and 403 with the Live timing switch off, platform admins excepted,
  as for rider streams. Being a public read, it also leaves out times before the facility's opening date.
- **Cost:** each API replica keeps one feed per watched facility and sends its events to every viewer, so the
  database cost follows facilities, not viewers. A feed reads on a hint for its facility, at most every 500 ms, and
  every 15 s. The first viewer starts it. Without viewers it stops reading, and is dropped after 15 s, so reopening
  streams cannot make it read more often.
- **Lap counts:** each rider carries the laps of their session. The feed keeps the counts and counts a session again only
  when its laps in the two-minute window changed, other than by getting too old for it. The facility's lap item is looked
  up once a minute, and the riders wait for it at most two seconds.
- **Limits:** 500 facility streams per replica. There is a limit per client address too, off by default (as high as
  the total). It only works where the load balancer sends client addresses to the gateway (PROXY protocol, in the
  infrastructure repository); without that, every client appears to share one address. Such a cluster sets it with the
  chart value `module-statistics-api.live.maxFacilityStreamsPerAddress` (50, since a track's screens and visitors often
  share one address). Services inside the cluster do not pass the gateway, so each pod counts as its own address. A
  client that falls 64 batches behind is cut off and gets a fresh snapshot when it reconnects.

Next, and not:

- **Track map on an info screen** is the first consumer (owner, 2026-12-23), built the same day
  ([track-map-plan.md](track-map-plan.md#live-track-map-on-an-info-screen)). It brought the WebUI relay with it:
  `GET /bff/facilities/{facilityId}/live` holds one upstream stream per facility and replica and fans out, so browsers
  do not use up the stream limit.
- **Existing info screen panels keep polling.** Displays composes them from boards that refresh every 15-60 s, so a
  stream would not make them simpler or cheaper.

A map has to estimate between loops: the stream only says when a rider crossed a timing point, a second or two after
it happened. Place the rider at the sample's end point, and move them along the layout at the speed of their latest
sample until the next one arrives.

### Third-party sign-in

- Keycloak public client `velotime-apps` (Authorization Code with PKCE, refresh tokens, redirect URIs for registered
  apps, audience mapper for the API audience). Consent screen on.
- **Personal access tokens** in Module.Access: created and revoked in Account, shown once, stored as a hash, optional
  expiry, scope `live:read` (live stream and live session read, own data and granted riders only). Format
  `vt_pat_<id>_<secret>`. Statistics API adds a `PersonalToken` authentication scheme that resolves the token through
  the Access API (introspection cached 30 s, like the access snapshot). Use is audited in the access audit.
- Published guide for app developers: [app-developer-guide.md](app-developer-guide.md) (sign-in, endpoints, event
  shapes, limits). `GET /me/coached-riders` lets coach apps find the riders they may follow.
- In velotime-infra, Keycloak's `KeycloakOIDCClient` resource cannot declare a public client with consent, so a
  CronJob (`keycloak-app-clients`) keeps `velotime-apps` in shape through the admin API. In the development cluster
  the Statistics API is on its own host, `api.development.veloti.me`, because the WebUI host serves the BFF's
  `/api/statistics`. The live routes on both hosts have no request timeout (`timeouts.request: 0s`).

### WebUI Live page

`/live` under My riding; a coach picks a coached rider with the same switcher as My sessions (`/live?rider=`): the live session's last time in large type,
best of session, time since the last passing, time on track, distance, and the latest 30 times of the chosen source
(every split, or one statistics item ridden in the session) with the best highlighted. The page shows Reconnecting and
retries every 3 s when the stream drops; a reconnect replaces the state with the server's snapshot.

Spoken callouts use the browser's Web Speech API, **off by default** and saved per device (browser storage key
`velotime-live`, not a cookie): the pacing call is the seconds' last digit and the tenths ("two two" = 22.2 s, "six one"
= 16.1 or 26.1 s), or the full time; the speech engine reads the digits in the page's language. Only times that arrive
while the page is open are called out, the newest one when several arrive together.

The BFF route `GET /api/me/live` relays the Statistics stream with the user's token. Its HTTP client has no resilience
handler and no timeout, which would cut a stream that stays open for hours. The browser reads it with response
streaming on. Note for phase 4: the shared gateway's route timeouts must allow long-lived responses on `/api/me/live`.

## Phases

1. **Hint and stream.** Valkey hint from recompute, `/me/live` stream and live session read, latency metric,
   contract in `api/rider-sessions-contract.md`, tests.
2. **Live page.** WebUI Live page with callouts, BFF stream proxy, localization.
3. **Coach live.** `/riders/{riderId}/live`, squad stream, coach view in WebUI.
4. **Third-party access.** Keycloak `velotime-apps` client and the Statistics API route on the shared gateway with
   stream timeouts (velotime-infra and the chart's HTTPRoute), app developer guide. When it lands, reply on issue #101 with the guide.
5. **Personal access tokens.** Module.Access tokens, Account UI, `PersonalToken` scheme in Statistics API, audit.

## Out of scope

- Push notifications to phones and two-way messaging.
