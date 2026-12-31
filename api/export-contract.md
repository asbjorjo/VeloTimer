# Export API contract

Phase 2 (Strava manual export) of [docs/session-export-plan.md](../docs/session-export-plan.md). The OpenAPI specification
is [specs/export.yaml](specs/export.yaml); the NSwag client is `Module.Export.Client`
(`AddExportClient()`, service `module-export-api`). DTOs and enums live in `Module.Export.Interface`
(`ExportContract.cs`), and the generated client uses them directly. Enums travel as snake_case codes.

## Routes

Every `/me` route acts only on the token's user (`sub`): their connections, their exports, sent to their own
connected account. A token without a user id gets 403.

| Route | Auth | Result |
| --- | --- | --- |
| `GET /api/export/me/connections` | user | `ExportConnectionDTO[]`, one per set-up service: `provider`, `status` (`not_connected`, `connected`, `reconnect_needed`), `connectedAt`, `remoteAccountId`, `autoExport`, `autoExportAvailable` (this deployment receives session events). Empty when no service is set up. `Cache-Control: no-store` |
| `PUT /api/export/me/connections/{provider}/auto-export` | user | `ExportConnectionDTO`; body `UpdateAutoExportRequest(enabled, text?)`. Turning it on needs `text` (`ExportTextSettings(language en/nb-NO, numberLocale, distanceUnit m/ft, speedUnit km/h/mph/m/s)`) and counts from now: sessions that started earlier are not sent. 409 `not_connected`, 409 `not_configured` (no message bus here), 400 `invalid` |
| `GET /api/export/me/lap-points` | user | `ExportLapPointsDTO(facilityId, coursePointIds)[]`: the facilities the rider saved [lap points](#laps) for. `Cache-Control: no-store` |
| `PUT /api/export/me/lap-points/{facilityId}` | user | `ExportLapPointsDTO`; body `UpdateExportLapPointsRequest(coursePointIds)` replaces the choice, an empty list removes it. Needs no connection. 400 `invalid`: over 20 points, an empty id, or over 100 facilities. The points are not checked against the course |
| `POST /api/export/me/connections/{provider}/authorize` | user | `ExportAuthorizeDTO(authorizeUrl)`; body `StartExportConnectionRequest(returnPath?)`. The URL carries a state bound to the user, the provider and the return path, valid 10 minutes. 404 when the provider is not set up |
| `POST /api/export/me/connections/{provider}/complete` | user | `ExportConnectionCompletedDTO(connection, returnPath)`; body `CompleteExportConnectionRequest(code, state, scope, error)` as the consent page returned them. 400 `invalid_state` (expired, another user or provider), `declined`, `scope_missing` (`activity:write` not granted); 502 `service_failed`. Once the state checks out, these problems carry `returnPath` too, so the rider returns to the page they started from |
| `DELETE /api/export/me/connections/{provider}` | user | 204 after revoking the grant at the service (best effort), deleting the tokens and failing waiting exports; 404 when not connected |
| `POST /api/export/me/sessions/{sessionId}/exports` | user | 202 `ExportJobDTO`; body `QueueSessionExportRequest(provider, format, file, name, description?, contentHash, hasPositions=false, again=false, text?)`; a valid `text` is kept on the connection for later title updates. Format `fit`, file at most 10 MB, name at most 255 characters, description at most 2,000. 409 `not_connected`, 409 `already_exported` (a job is queued or processing, or without `again` done or a duplicate), 400 `invalid`. `again` sends a done session once more, for an activity the rider deleted on the service without a delete event reaching us: the earlier `done`/`duplicate` jobs become `deleted` (on the rider's word) in the same transaction, so no status older releases can't read; if the activity still exists the service usually answers with a duplicate |
| `GET /api/export/me/sessions/{sessionId}/exports` | user | `ExportJobDTO[]` newest first, at most 20: `status` (`queued`, `processing`, `done`, `duplicate`, `failed`, `deleted`), `remoteUrl` for `done` and `duplicate`, `error` for `failed`, `automatic` (sent by auto-export), `outOfDate` (the session changed after it was sent; only the title and description followed). `Cache-Control: no-store` |
| `GET /api/export/webhooks/strava/{key}` | anonymous | `{"hub.challenge": …}` when `hub.mode=subscribe` and `hub.verify_token` matches; 403 otherwise |
| `POST /api/export/webhooks/strava/{key}` | anonymous, `{key}` = webhook verify token (404 otherwise) | 200 for every event. `athlete` with `updates.authorized=false` removes the athlete's connection; `activity` `delete` marks the matching job `deleted`. Nothing else changes, so an unsigned event can only remove data |

Problems use `ProblemDetails` with a `code` extension. The WebUI BFF keeps the code (`ExportFailure.Code`).

## WebUI routes

| Route | Auth | Purpose |
| --- | --- | --- |
| `GET /api/me/export/connections`, `POST …/{provider}/authorize`, `DELETE …/{provider}` | cookie, antiforgery on writes | Account › Security (`/me/account?tab=security`) connections |
| `PUT /api/me/export/connections/{provider}/auto-export` | cookie, antiforgery | Account › Security auto-export switch; passes `UpdateAutoExportRequest` through |
| `GET /api/me/export/lap-points`, `PUT …/{facilityId}` | cookie, antiforgery on writes | The saved lap points, for the session page and Account › Security |
| `POST /api/me/sessions/{id}/exports` | cookie, antiforgery | Body `SendSessionRequest(provider, name, description?, again=false, text?, lapPoints?)`; the BFF builds the FIT file from the rider's own session |
| `GET /api/me/sessions/{id}/exports` | cookie | Job status for the session page |
| `GET /export/strava/callback` | cookie | Strava's redirect URI: completes the connection and redirects to the local return path with `?export=connected` or the problem code |
| `GET`/`POST /webhooks/strava/{key}` | anonymous | Strava's push subscription callback, forwarded unchanged to the Export API (bodies over 16 KB are refused) |

## Upload worker

One job at a time, claimed with `FOR UPDATE SKIP LOCKED`: upload the FIT file (`external_id` is
`velotime-{sessionId:N}-{jobId last 8}`, `trainer=1` unless the request said `hasPositions`, since the trainer flag
hides the map of a session placed on the layout's outline), then poll the upload every 2 seconds for up to 2 minutes.
"duplicate of activity N" ends as `duplicate` with N. Failures retry 5 times with a backoff of 2^n minutes; a 401
marks the connection `reconnect_needed`; a 429, or usage above 80% of a Strava limit, pauses the queue until the next
15-minute window or midnight UTC. The file is deleted when the job ends.

The same worker also takes `done` jobs whose `update_due_at` has passed and updates the activity's name and
description (`PUT /api/v3/activities/{id}`); a 404 marks the job `deleted`.

## Auto-export (phase 3)

Only when `ConnectionStrings:MessageBus` (or the Azure identity namespace) is set: the API consumes
`RidingSessionChangedV1` from topic `velotime-statistics`, subscription `export`
([rider-sessions-contract.md](rider-sessions-contract.md#session-change-events)), and reads sessions with the Keycloak
service client `velotime.export.api` (federated: its pod's service account token, no secret) from Statistics (`/api/statistics/export/riders/...`),
Facilities (facility name) and Notifications (reconnect notice). An event for a rider with auto-export on, or for a
session with an earlier export, upserts `export.session_watch` (due = `closesAt` + `Export:AutoExport:SettleDelay`,
default 10 minutes; the latest due time wins). A manual send also adds a watch, due at once (the worker waits for the
session to close), and a `Removed` event for a session with an export makes its watch due at once. A 402 from
Statistics retries like other read failures (it can mean Facilities was briefly unreachable). A 404 (the session is
gone) flags its sent exports out of date, waits while one is still queued or processing, then drops the watch; the
worker reads the current state, so a late `Removed` for a session that came back changes nothing. The auto-export worker claims due watches with `FOR UPDATE SKIP LOCKED`:

- still open: look again when it closes;
- never exported, auto-export on and connected, started after `AutoExportFrom`, at least one valid entry, samples
  not truncated: queue one `automatic` job (the FIT file and a title and description written by Export from the
  stored text settings);
- exported before with another fingerprint (sport, sample times, distances, lap length, layout and course points; `v2` prefix, older samples-only hashes still compare): set `out_of_date_at`, and for a `done` job with changed text set
  `update_due_at`; the same fingerprint again clears the flag and restores the title and description. The watch keeps the owner from the latest event, so a late event never points it back at a previous owner.

A refused grant on a connection with auto-export on stores a reconnect notice id; the worker sends it as a warning
notice to the rider (`PUT /api/system/notifications/{id}`, 14 days), retrying 8 times.

## Laps

A lap in an activity file starts and ends where the rider passes a **lap point**, one of the layout's course points.

- **Default**: the layout's lap line, where its first segment starts in the revision in effect when the sample started.
- **Chosen points**: the rider (or coach, for downloads) picks up to 20 on the session page. Every passing of any of
  them starts a new lap: 200 m and Finish give each sprint as a lap and the way round to the next as another; Red alone
  gives red to red.
- **Saved choice**: the rider can save the chosen points for a facility (`export.lap_point_choice`, one row per rider and
  facility). It is saved only when they ask, so a one-off export changes nothing later. Their session pages at the
  facility start with it, and automatic Strava uploads use it when they build the file. Without one, both use the
  default. Account › Security lists the saved choices beside the auto-export switch, with a way back to the lap line.
  Coaches start at the lap line and can't read or change the rider's choice.
- **Chosen points the session never passed** (another layout, a loop that is gone): when none of them was, the laps are
  the default ones. The session page likewise starts at the lap line when none of the saved points can be chosen. It says
  when some saved points are not timed in the session, since saving there replaces the whole choice, and when the saved
  points could not be read.
- The stretch before the first lap point of a set and the one after the last are laps of their own, so the laps add up to
  the riding. A track exit of 2 minutes or more always ends the lap.
- Only recorded passings count: a lap point the timing missed is not made up. With chosen points that lap runs on to the
  next passing of one.
- **Default while the lap line is not read**: one missed read gives a double lap. When a lap starts and the lap line is
  not passed within two lap lengths before the next track exit (its loop is down or missing, or the course can't be
  read), laps are full closed-loop lengths instead, until a lap ends at the lap line again. Without a loop length each
  sample is a lap.
- A lap point recorded only as the start of a sample (Statistics left out the one before) ends the lap at the end of the
  sample before it.
- Lap points change only the laps, not records, totals or the content hash, so another choice never flags an export out of
  date. Strava can't replace an uploaded file: a new choice applies to later uploads and **Send again**.

`GET /api/facilities/{facilityId}/lap-points?at={instant}` (BFF, signed in) lists the points to choose from: the timed
points of the closed layouts the facility ran then, as `SessionLapPointView(id, name, isLapLine)` in riding order.
`GET /api/me/sessions/{id}/activity.{fit|tcx}` and `/api/riders/{riderId}/sessions/{id}/activity.{fit|tcx}` take them as
repeated `lap={coursePointId}`; more than 20 or an empty id is 400.

## Device data (Garmin plan phase 2)

When the session has device recordings ([device-recording-contract.md](device-recording-contract.md)), every file
VeloTime writes (FIT and TCX downloads, manual Strava send, automatic Strava upload) is the merged activity:

- **Timing stays the source of truth** for laps, distance, moving time and pauses.
- **Records**: every passing as today (exact time), plus one record per device second inside the session
  (`DeviceSampleDTO.Time`, shifted by the clock offset), in time order. The 1 Hz interpolated position points are
  not added for seconds a device sample already covers. Distance at a device second is the pinned
  `DistanceMetres` when the recording's speed was accepted, else interpolated between passings as today; speed
  likewise. Positions follow the distance along the layout as today.
- **Heart rate, power, cadence** on each device record; a passing record takes the nearest device second within 2 s.
  Pause seconds keep heart rate (timer stopped) but no speed.
- **FIT**: record `heart_rate`, `power`, `cadence`; lap and session average and maximum heart rate and power, average
  cadence (over records with a value). Record timestamps are whole seconds by format; a passing's record goes on its
  whole second (as today) and lap times keep milliseconds. Two records on one second: the passing wins.
- **TCX**: trackpoint `HeartRateBpm`, `Cadence`, and power as the `ns3:TPX/ns3:Watts` extension
  (`http://www.garmin.com/xmlschemas/ActivityExtension/v2`); lap `AverageHeartRateBpm` and `MaximumHeartRateBpm`.
  Times keep milliseconds.
- **Description**: one line naming the device, e.g. "Heart rate and power: Garmin Fenix 8" (localized; "Heart rate" /
  "Power" / "Cadence" only for channels present). No calibration figures. The line describes the file that was sent:
  when Export later updates a sent activity's title and description after a recompute, only the timing text follows
  the session; the device line (or its absence) is kept from the description the activity was sent with (written in
  the rider's current language), since a recording uploaded or deleted after the send is not in the activity until
  **Send again**.
- **Fingerprint**: when recordings exist, the content hash adds each recording's id, `UploadedAt` and
  `SpeedAvailable`, and the number of the session's device samples with the first and last sample `Time` (a re-upload
  that adds samples keeps the recording's id and upload time); with no recordings it is unchanged, so existing exports
  are not flagged. A recording uploaded, extended by a re-upload or deleted after a send therefore flags the export out
  of date and the session page offers **Send again**.
- **Reading the device data** (BFF, with the signed-in user's token): a successful read with no recordings is the
  timing-only file. Any other read failure differs by use: a **download** falls back to the timing-only file (a
  download can be repeated); a **manual Strava send** fails before anything is queued with a retryable
  `device_data_unavailable` problem (502 from the BFF; the session page says so and the rider tries again), since
  Strava cannot replace an uploaded activity's data and no later event would flag a timing-only send.
- **Auto-export** keeps its schedule (`closesAt` + settle delay) and reads device data when it sends. A device-data read
  failure retries like a session read failure; 404 means no device data is read (the session read decides).

## Conditions

The conditions during the session (`RiderSessionConditionsDTO`, [rider-sessions-contract.md](rider-sessions-contract.md#conditions))
go into what VeloTime sends:

- **FIT** (downloads, manual and automatic Strava uploads): `temperature` on records and `avg_temperature` on laps and
  the session, in whole degrees Celsius (all FIT holds). TCX has no field for it. The first of these that is known:
  1. the track's: the mean over the session from a sensor at the track, or from the weather data at an outdoor facility.
     The same value on every record. Neither a hall's typical value (for the session or any hour of it) nor the weather
     outside a hall counts;
  2. the device's own (`DeviceSampleDTO.Temperature`), as its heart rate: on each device second and on a passing within
     2 s of one, with the average over the device seconds on laps and the session.
- **Description**: one line, e.g. "Conditions: 21.4 °C, humidity 45 %, 1,013 hPa, air density 1.184 kg/m³. Weather data:
  MET Norway (CC BY 4.0)" (localized; only the values that are known). Typical temperatures say "(typical)" and densities
  resting on assumed values "(estimated)"; an assumed humidity is left out. Strava has no fields for these. After a recompute the line follows the session like the
  timing text.
- **Fingerprint**: unchanged. Restated conditions never flag an export out of date, nor do device temperatures added to
  a recording stored without them.
- **Reading them**: the session page and BFF make the text and file without conditions when they can't be read
  (the file then has the device's temperature, if any).
  Auto-export retries a failed read like a session read failure, but on its last attempt sends the session without
  conditions; for a session already sent it then leaves the text as it is. 404 means there are none.

## Configuration

`Export:Strava`: `ClientId`, `ClientSecret`, `RedirectUri` (all three needed to offer Strava), `WebhookVerifyToken`,
`WebhookSubscriptionId` (optional; events for other subscriptions are ignored). Tokens are encrypted with Data
Protection, keys in `export.data_protection_key`.
