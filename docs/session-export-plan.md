# Session export (Strava, other services, files)

Status: approved plan; phase 1 (FIT and TCX downloads) is implemented and phase 2 (Strava manual export) is implemented. Decisions confirmed by the owner on 2026-11-30. The working plan lives in the
project's "Session export plan" document; this file records what the code follows.

## Summary

A new **Export** module turns a rider's riding sessions into activities and sends them to services (Strava first,
intervals.icu next) or serves them as files (FIT, TCX, CSV). Statistics stays the only owner of session data.

- **Files first.** FIT and TCX downloads need no third-party approval and prove the activity mapping.
- **Separate Strava consent.** Riders grant `activity:write` to the Export module in its own OAuth flow. The
  Keycloak Strava identity provider stays login only.
- **Manual by default.** Auto-export is an opt-in per connection, off by default, sent once a session has settled.
- **Strava cannot replace an upload.** After a recompute changes an exported session, only the title and
  description are updated; the session page flags the activity as out of date with a delete-then-re-export how-to.
- **Own sessions only.** A rider sends their own sessions. A coach with `rider.view` may download files of that
  rider's sessions, never send them to a service.

## Decisions (owner, 2026-11-30)

- Separate Strava consent owned by Export, rather than storing tokens in Keycloak. The Keycloak Strava provider
  has no explicit scopes and does not store tokens; it stays as is.
- Register the Strava API app now under the VeloTime name and request the 10-athlete upgrade and app review early,
  since athlete capacity gates the rollout (new apps accept 1 athlete).
- Auto-export is offered, default off per connection, sent 30 minutes after the session ends.
- Strava re-export: accept that activity data cannot be replaced; update title and description, flag out of date.
  Alternative kept in reserve: only export sessions older than a day.
- Activity content as below, facility name in the title on by default.
- Coaches: file downloads only.
- Next target after Strava: intervals.icu.
- A new `Module.Export` service, not code inside Statistics: it holds third-party tokens and runs its own
  rate-limited worker.

## Why not the Keycloak link

Keycloak can store provider tokens (`Store Token`) and return them at `GET /realms/velotime/broker/strava/token`
to clients holding `broker/read-token`, but it never refreshes them. Strava access tokens expire after 6 hours, and
Keycloak's only refresh path is re-running account linking in the browser, which rules out auto-export. Asking
every Strava login for `activity:write` would also over-ask riders who only sign in. The link is still used to show
"signed in with Strava, export not connected" on the Account page.

## Activity mapping (indoor track)

One in-memory `ExportActivity` is built from Statistics data; every format is written from it.

- Start = session `time_start` (UTC). Elapsed time = time on track. Timer time = moving time (pauses of 2 minutes or
  more left out, as on the sessions page).
- Records: one point per passing with timestamp, cumulative distance (m) and the speed (m/s) of the sample ending
  there. Positions came later with the track map (docs/track-map-plan.md "Export with positions"): when the layout
  has a map outline, points every second along it and `trainer=1` dropped on Strava.
- Laps: from lap point to lap point (api/export-contract.md "Laps"): the layout's lap line, or the course points the
  rider picked on the session page (2026-12-22) and may save per facility for automatic uploads (2026-12-25). First built as one per closed loop from the first passing (consecutive
  samples summing to `closed_loop_distance_metres`), which is still the fallback without a lap line. Each has start,
  elapsed and moving time, distance, average and max speed. Track exits (sets) become timer stop/start events, not
  laps.
- Sport from the session's sport (multi-sport plan, `ExportSport`): track cycling is FIT cycling / track cycling and TCX Biking; speed skating is FIT ice skating and TCX Other; running is FIT running / track and TCX Running; others map to their nearest FIT sport or generic. Strava upload sets `trainer=1`; its upload API takes no sport, so Strava
  picks the activity type from the FIT file's sport.
- Name "Track session at {facility}" ("Skating session at {facility}" for skating sports); description lists best valid results and links back to VeloTime. Invalid
  results stay in the record stream and out of the description.

| Format | Use | Library |
| --- | --- | --- |
| FIT | Strava, intervals.icu, Garmin, TrainingPeaks, download | Garmin FIT C# SDK |
| TCX | Fallback upload, download | Hand-written XML |
| CSV | Download | Existing entries CSV plus a samples CSV |

## Design

Phase 1 note: file downloads need no tokens or state, so the `Module.Export` library (activity builder and FIT/TCX
writers) runs inside the WebUI BFF, which already reads the session, its samples and the coach grant from
Statistics. The `Module.Export` service (API, worker, schema) arrives with phase 2, when it holds tokens; downloads
can stay in the BFF. Statistics samples carry `ClosedLoopDistanceMetres` for the lap split instead of a separate
export read route.

- Statistics gains, in phase 3, a `RidingSessionChanged` event from its outbox after each
  recompute commit that touches a session.
- `Module.Export`: `ExportActivityBuilder`, `IActivityFileWriter` (FIT, TCX, CSV), `IExportTarget` per service
  (accepted formats, can replace or delete, OAuth endpoints, rate limit policy), `export.connection` (encrypted
  tokens via Data Protection) and `export.export_job` (session, target, rider, status, remote id, content hash,
  attempts, last error).
- Routes (BFF passes through with the user's token; the Export API contract is
  [api/export-contract.md](../api/export-contract.md)):

| Route | Purpose |
| --- | --- |
| `GET /api/me/sessions/{id}/activity.fit` (`.tcx`), BFF | Download, built on request (phase 1) |
| `GET /api/riders/{riderId}/sessions/{id}/activity.fit` (`.tcx`), BFF | Coach download, `rider.view` grant (phase 1) |
| `GET /api/export/me/connections` | Set-up services and the rider's connection to each |
| `POST /api/export/me/connections/{provider}/authorize` | Consent page URL with a signed state |
| `POST /api/export/me/connections/{provider}/complete` | Exchange the code; the BFF calls it from `GET /export/strava/callback` |
| `DELETE /api/export/me/connections/{provider}` | Disconnect and deauthorize |
| `POST /api/export/me/sessions/{id}/exports` | Queue an export (the BFF builds the FIT file from the own session) |
| `GET /api/export/me/sessions/{id}/exports` | Job status and remote links |
| `GET`/`POST /api/export/webhooks/strava/{key}` | Subscription check, deauthorization and activity-deleted events; the WebUI forwards its public `/webhooks/strava` |

Phase 2 notes:

- The BFF builds the FIT file from the rider's own session (read from Statistics with their token) and passes it to
  the Export API, so Export needs no Statistics route and only ever uploads a rider's own data to their own account.
  The file is dropped once the job finishes.
- The OAuth state is a 10-minute Data Protection token bound to the rider, the provider and the return path, so no
  state cookie is needed. The Data Protection key ring lives in the `export` schema, encrypted with AES-GCM under
  `Export:KeyRingKey` from the vault, so the database alone can't reveal tokens.
- Strava's usage headers are read per replica, and a pause (429 or headroom reached) is written to
  `export.rate_limit` with `GREATEST`, so every replica waits for the latest pause. The Export API can run several
  replicas; production runs two like the other HTTP services. Jobs are claimed with `FOR UPDATE SKIP LOCKED`.
- A Strava athlete deauthorization removes the connection and fails waiting jobs; an activity deleted on Strava marks
  its job `deleted`, and the rider can send the session again. The event is missing without a push subscription
  (dev, or before one exists) and can be lost, and Strava's `read`/`activity:write` scopes can't look an activity up,
  so a done session also offers **Send again** behind a confirmation: the request carries `again`, earlier done jobs
  become `deleted` on the rider's word, and if the activity still exists Strava usually reports a duplicate and the session links to it. The webhook is unsigned, so its URL carries the verify token as a secret path segment and events without it are refused; it can only remove data, and a revoke is acted on only after Strava refuses a token refresh, so a forged event changes nothing.
- Backfills (up to 50 sessions) wait for phase 3.

Phase 3 notes:

- Statistics announces `RidingSessionChangedV1` (topic `velotime-statistics`, subscription `export`) through a new
  Statistics outbox (`statistics` schema) in the same transaction as the recompute chunk that changed the session:
  `Created` when an owned session is first stored, `Updated` when a session that had already closed changes (a
  recompute, including sample-only changes), `OwnerChanged` when its rider changes, `Removed` when it is merged away
  (its watch becomes due at once; a 404 then flags its exports out of date, once none is still being sent). A session still open grows without events; its close time
  (`ClosesAt`, last passing plus the sport's session gap, one hour by default) is in the event and on the session DTO.
- Export keeps a watch row per session (`export.session_watch`) for riders with auto-export on, for sessions sent by
  hand (so one sent while still open is checked once it closes), and for sessions sent
  before. The auto-export worker looks at it ten minutes after the session closes (settle delay for late agent
  passings), re-reading the session from Statistics as the service client `velotime.export.api` (realm role
  `export-api`, permission `statistics.sessions.export`, service-only routes under
  `/api/statistics/export/riders/{riderId}/riding-sessions`). A session that grew since is looked at again when it
  closes. Reads that fail retry with backoff (8 attempts).
- A session is sent automatically once: only when the rider has auto-export on, is connected, has never exported it,
  and it started after auto-export was turned on (no silent backfill). Export writes the title and description itself
  in the rider's language and units, captured when they turned auto-export on or last sent a session by hand.
- After a recompute, a sent export whose sample hash differs is flagged out of date, and a done activity gets its title
  and description updated on Strava (`PUT /activities/{id}`, same queue and rate limit as uploads). The data on Strava
  stays as sent; the session page says so and the rider can delete the activity and send again.
- Tokens are refreshed when used (see Strava specifics). When a refused grant marks a connection with auto-export on
  for reconnecting, the rider gets a warning notice through Notifications (`notifications.send` on the `export-api`
  role), once per reconnect.
- Left for later: the backfill picker (send up to 50 earlier sessions); for now riders send earlier sessions by hand.

## Strava specifics

- Upload: `POST /api/v3/uploads` with the FIT file, `data_type=fit`, `external_id=velotime-{sessionId}-{hash8}`,
  name, description, `trainer=1`. Poll `GET /uploads/{id}` at most once a second until `activity_id` or `error`.
  "duplicate of activity N" marks the job `duplicate` and stores N.
- Tokens: refresh when expiring within 5 minutes; a new refresh token replaces the old in the same transaction. A
  `401` or revoked grant marks the connection "reconnect needed" and notifies the rider.
- Rate limits: 200 requests per 15 minutes and 2,000 per day overall (uploads count here); read 100 / 1,000.
  Windows reset at :00, :15, :30, :45 and midnight UTC. The worker reads `X-RateLimit-Usage`, keeps 20% headroom,
  pauses the queue on `429`, and runs backfills and recompute updates in a lower priority lane.
- Strava has no delete-activity endpoint; `PUT /activities/{id}` updates metadata only.

## Privacy and access

- Connecting a service is the consent; VeloTime says what is sent before the provider's OAuth screen. Disconnect
  and Strava's `athlete.deauthorized` webhook delete tokens. Account deletion cascades to Export; remote activities
  are left alone.
- No cookie: the OAuth state is a signed token bound to the rider (see phase 2 notes). The privacy page names each
  connector, what is stored and how to revoke.
- Own routes check the session's `stats_profile_user_id` against the caller. Coach routes check `rider.view` on the
  rider. No administrator can send to a rider's service.

## Phases

1. **Activity model and FIT/TCX download (done).** `Module.Export` library with the builder and FIT and TCX writers,
   lap length on Statistics samples, BFF download routes and buttons on the session page (rider and coach). The
   results CSV stays as it was; a samples CSV waits until someone asks. Left for the owner: check a real file by
   manual upload to Strava and intervals.icu.
2. **Strava manual export (done).** App registration and capacity request, connect and disconnect on Account › Security,
   encrypted tokens and refresh, upload worker with rate limiting, job status on the session page, deauthorization
   webhook and privacy page. Infra: Strava client ID and secret, webhook verify token, webhook route through the
   WebUI. No message bus topology. Left for the owner: the vault secrets. The Export API creates the push subscription itself in
   production only (`manageWebhookSubscription`, [session export guide](guides/session-export.md)). One Strava app serves sign-in and export.
3. **Auto-export and re-export (in progress).** `RidingSessionChanged`, settled-session rule, auto-export toggle,
   out-of-date flag with title and description updates, reconnect notice (see phase 3 notes). Infra: topic and
   subscription, Keycloak client `velotime.export.api`, the Export API's bus connection and client secret. Backfill
   picker deferred.
4. **intervals.icu**, then other targets on demand.
