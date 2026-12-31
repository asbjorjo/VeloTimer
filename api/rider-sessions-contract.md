# Rider sessions API contract

The signed-in rider's own riding sessions (plan: [docs/rider-sessions-plan.md](../docs/rider-sessions-plan.md)).
Every `/me` route requires an authenticated user and reads the subject (`sub`, else the name identifier) from the token;
a missing or non-GUID subject returns 403. No `/me` route takes a user ID. Responses are `no-store`. Times have UTC
offsets; distances are metres, speeds metres per second, durations `TimeSpan`. The read routes also exist per rider for
coaches (see "Rider-scoped reads" below).

A session belongs to the transponder's owner at the session's start (`riding_session.stats_profile_user_id`, set by
the recompute). Inside a session the rider sees only what is theirs: their own entries, and samples and sets up to the
moment the transponder changed hands (`riding_session.owned_until`). Such a session ends at the rider's last passing in it,
and its times, distance, speeds and `ValidEntryCount` are of the rider's part only. Should the transponder come back to
them in the same session, their later samples and entries stay out of it; the results still count in personal bests,
trends and leaderboards. Device data and power bests keep the stored session's times, as they are the rider's own
recording. The live session, exports and the
activity series follow the same rule. Another rider's session, or an unknown one, returns 404.

## List

`GET /api/statistics/me/sessions?facilityId&from&to&offset=0&pageSize=20` (`ListOwnRidingSessions`)

Sessions with at least one valid entry (warm-ups with samples only are left out), newest `TimeStart` first.
`from` keeps sessions ending at or after it, `to` keeps sessions starting before it. `pageSize` is 1-100;
`NextOffset` is null on the last page. Invalid paging, an empty facility ID or `from >= to` returns 400.

## Detail

`GET /api/statistics/me/sessions/{id}` (`GetOwnRidingSession`)

The summary plus one `RiderSessionItemBestDTO` per statistics item the rider has an entry for in the session:
the best valid entry (shortest duration, then earliest end, then ID), and valid and total counts. Best fields are
null when every attempt was invalid. Items sort by item distance, then name. `IsLap` (on each best and each summary
item) marks the lap item, the one measured by the course layout, so clients can put it first whatever it is named.

`IsPersonalBest` is true when the session best is also the rider's all-time best valid result for the item (same
ordering, so the first time a time was reached keeps the PB). `PreviousSessionId`, `PreviousSessionStart` and
`PreviousBestDuration` describe the rider's latest earlier owned session with a valid result for the item; they are
null when there is none.

## Entries

`GET /api/statistics/me/sessions/{id}/entries?statisticsItemId` (`ListOwnRidingSessionEntries`)

The rider's entries in the session, valid or not, ordered by end time, optionally for one item.

`Intermediates` lists the times at the configuration's intermediate points. `Breakdown` is null unless the entry's
Simple configuration has `SprintBreakdown` on; then it holds the sprint breakdown read from the session's samples
(docs/sprint-breakdown-plan.md): `LeadIn` (the finish-to-finish lap before `Entry`), `Entry` (the passing pair ending
at the start), `Segments` (every passing pair inside), `FirstPart` and `FinalPart` (split at the configuration's last
intermediate point), `DropOff` (`1 - final speed / first speed`, positive is slower) and `DropOffTime` (final minus
first, only when both parts have the same distance). Each part is null when its passings are missing, do not join,
or include a stop of two minutes or more. `LeadIn` is also null when the lap took more than twice the effort's own time. Distances are metres and speeds metres
per second.

## Samples

`GET /api/statistics/me/sessions/{id}/samples` (`ListOwnRidingSessionSamples`)

The session's samples in start-time order, at most 5000; `Truncated` is true when there were more. Each sample
carries `ClosedLoopDistanceMetres`, the full lap length of the layout ridden, or null when Facilities has no
closed-loop evidence; session exports use it to split laps (docs/session-export-plan.md). It also carries
`CourseLayoutId` (null when unknown), `CoursePointStartId` and `CoursePointEndId`, which session exports use to place
the sample on the layout's map outline (docs/track-map-plan.md "Export with positions").

`?from&to` (either optional, `from` at or before `to`, else 400) keeps only the samples wholly inside that range. The
session page reads one set's samples this way when the set, or one of its results' passings, is first opened.

## Parts of a Multi result

Entries carry `PartCount` (the configuration's repetitions) on results of Multi configurations, null otherwise.
`GET /api/statistics/me/sessions/{id}/entries/{entryId}/parts` (`ListOwnRidingSessionEntryParts`) lists the parts of such
a result: the parent configuration's results of the same transponder and facility inside its span (the contributor
window the recompute uses), in completion order, at most 200, each with its `Intermediates`. 404 when the result is not
the rider's in that session or not a Multi result. The session page opens a Multi result to its parts, and each part to
its passings.

## Sets

`GET /api/statistics/me/sessions/{id}/sets` (`ListOwnRidingSessionSets`)

`RiderSessionSetsDTO`: the session's sets, worked out from all its samples (at most 50 000; `Truncated` when there were
more), and its fastest flying 500 m and 1000 m (`Flying`, an estimate over exactly the distance; left out when no run
without a pause is long enough). A set is riding between track exits: no passing for 2 minutes or more ends it.
Each set has `Number` (from 1), `Start`, `End`, `DistanceMetres`, `BreakBefore` (time off the track before it, null for the
first), `SampleCount`, `MaxSpeed` and `Speed`, the set's speed line in metres per second at each sample's end. `MaxSpeed`
and `Speed` leave out pauses and the samples of invalid efforts (the shortest results wholly covering a sample are all
invalid), so a double read does not show as a top speed. Over 600 moving samples in the session, `Speed` averages runs of
consecutive samples (distance over time) so the whole session has about 600 points.

## Trend

`GET /api/statistics/me/items/{statisticsItemId}/session-bests?limit=30&from&to` (`GetOwnItemSessionTrend`)

The rider's best valid result for the item in each of their latest `limit` owned sessions (1-100), oldest first,
as `RiderItemTrendDTO`. `from`/`to` keep only sessions that overlap the range, as in the session list, before `limit` picks
the latest. An item the rider never rode returns an empty list; an empty item ID, a bad limit or `from >= to` returns 400.

`GET /api/statistics/me/items/{statisticsItemId}/drop-off?limit=30&maxSeconds&from&to` (`GetOwnItemDropOffTrend`)

Sprint drop-off per session (docs/sprint-breakdown-plan.md) as `RiderDropOffTrendDTO`: the latest `limit` owned
sessions (1-100) with valid results of the item from Simple configurations with `SprintBreakdown` on, oldest first;
`from`/`to` keep only sessions that overlap the range (`from >= to` returns 400).
Each `RiderSessionDropOffPointDTO` has the number of efforts with a drop-off, their median drop-off, the drop-off and
time of the session's fastest valid effort (null drop-off when that effort has none), and the median entry speed.
Drop-offs are fractions, positive when the final part is slower. At most 500 efforts are broken down, shared equally
between the sessions: each session's fastest efforts, so a busy recent session never crowds out older ones and easy laps
stay out of the median. The median and the entry speed cover those efforts; the fastest is the session's fastest overall.
`maxSeconds` (optional, above 0 and at most 3600) keeps only efforts of at most that time, the rider's own threshold for
what counts as a sprint effort (so rolling laps drop out); sessions with no such effort are left out. Out of range is 400.
An item without switched-on configurations returns an empty list; an empty item ID or a bad limit returns 400.

## Conditions

Phase 3 of [docs/atmospheric-conditions-plan.md](../docs/atmospheric-conditions-plan.md). Both read Statistics' hourly
copy of each facility's effective conditions (`statistics.facility_conditions_hour`, copied from the Conditions API by
the live processor, see [conditions-contract.md](conditions-contract.md)), joined by the session's facility and hour.
Nothing here changes a result, and Hall of Fame and records stay on raw times. SI units: kg/m³, Pa, K, fraction.

`GET /api/statistics/me/sessions/{id}/conditions` (`GetOwnRidingSessionConditions`)

The conditions during the session as `RiderSessionConditionsDTO`: the means over the hours from the one the session
started in to the one it ended in (`Hours`), the lowest and highest hourly density, whether the density is estimated
(typical hall values), `TemperatureSource` (`Typical` as soon as one hour's temperature is, else the last hour's), and `AirDensityReference`, the facility's mean density over the 30 days before the session ended
(null with fewer than 24 hours). 404 for a session the rider does not own or one with no conditions hour; 402 for a
hidden facility, as the session detail.

`GET /api/statistics/me/items/{statisticsItemId}/conditions?limit=200&from&to&reference*` (`GetOwnItemConditionsAnalysis`)

The best valid result of each of the rider's latest `limit` sessions (1-500) with the item, `from`/`to` as in the
trend, against the density in the hour the result ended (else the nearest earlier hour of its session, up to 6), as
`RiderConditionsAnalysisDTO`. Results without a density count in `SessionsWithoutConditions` and are left out of `Points`. Each point carries `ReferenceAirDensity`, the mean
density of its facility over the analysed period (from `from` or the earliest result, at least 30 days, to `to` or now;
the points' own mean when that has fewer than 24 hours), and `AdjustedDuration = Duration · (ReferenceAirDensity /
AirDensity)^(1/3)`: the time at the reference density if speed is set by air drag at steady effort, an estimate the UI
labels as such. `Bands` holds the best result per 0.01 kg/m³ band (`[AirDensityFrom, AirDensityTo)`), densest first.
An empty item ID, a bad limit or `from >= to` returns 400.

The `reference*` parameters choose what the adjusted times are normalised to; `Reference`
(`RiderConditionsReferenceDTO`) says what was used (`Kind` `Own`, `Facility` or `Custom`; `AirDensity` when every point
shares one reference; `Facilities`, except for `Custom`, the values used at each facility, the one with the most points
first: density, whether it is estimated, pressure, temperature, relative humidity, `Average` or `Current`, and the hour
`Current` is from. Only the density enters the adjustment):

- `referenceFacilityId`: another facility instead of each result's own (402 when it is hidden). With
  `referenceConditions=Average` (default) its mean over the analysed period, at least 24 hours of it; with
  `Current` its latest hour with a density in the last day (`Reference.Time`). A chosen facility without that returns
  400. For each result's own facility, `Current` falls back to that facility's average when it has no recent hour
  (`Reference.AverageFallback`).
- Custom values (SI units), in these combinations only, else 400: `referenceAirDensity` alone (0.5-1.6 kg/m³);
  `referencePressure` (Pa at the track) with `referenceTemperature` (K); `referenceSeaLevelPressure` with
  `referenceElevation` (m) and `referenceTemperature`, reduced to the track as the Conditions module does; or
  `referenceElevation` with an optional `referenceTemperature`, using the standard atmosphere's pressure there (and its
  temperature when none is given). `referenceHumidity` (0-1) goes with any but the density; without it the air is dry.
  Custom values can't be combined with `referenceFacilityId` or `referenceConditions`.

## Personal bests

`GET /api/statistics/me/personal-bests` (`GetOwnPersonalBests`)

The rider's all-time best valid result for every statistics item they have a valid result for, at facilities in the
caller's scope (hidden facilities are left out), as `RiderPersonalBestsDTO`. Each `RiderPersonalBestDTO` carries the
item, the rider's valid result count, `RankBySpeed` and the best result (`RiderPersonalResultDTO`: entry, session,
facility, end time, duration, speed, distance), so the UI can say when and where. Fixed-distance items rank by
duration; course-layout items (a lap, whose length differs between facilities) rank by speed and come first, then
items by distance. `LapCount` and `LapDistanceMetres` are the rider's valid laps of the lap item of the facilities they rode (each
facility's lap from its layout, see the facility lap in statistics-public-contract.md) with the Hall of Fame lap rules,
private profiles included; both are null when there is no lap item or Facilities cannot answer.

`GET /api/statistics/me/items/{statisticsItemId}/personal-bests?limit=10` (`GetOwnItemTopResults`)

The rider's best valid results for one item, best first, as `RiderItemTopResultsDTO`, at most `limit` (1-50). Results
that overlap in time with a better one are skipped, so the sliding windows of one effort count once; consecutive
laps that only touch both count. Unknown item: 404; empty item ID or a bad limit: 400.

Both read the rider's (item, facility) pairs from the trigger-kept `statistics_entry_total` rows and probe
`ix_statistics_entry_rider_best` per pair (bests: LIMIT 1; top: LIMIT 300 per facility, merged in memory).

## Activity

`GET /api/statistics/me/activity?from&to&bucket=week&timeZone=UTC` (`GetOwnActivity`)

The rider's riding per calendar bucket for the My riding overview ([rider-overview-plan.md](../docs/rider-overview-plan.md)),
as `RiderActivitySeriesDTO(Bucket, TimeZone, Buckets)`. `bucket` is `day`, `week` (weeks start on Monday) or `month`;
`timeZone` is an IANA id and the buckets follow its local calendar, daylight saving included (a local midnight in a
gap moves to the first valid time after it). `to` defaults to now. The series has every bucket from the one holding
`from` to the one holding the instant before `to`, empty ones included, oldest first; each
`RiderActivityBucketDTO(Start, End, Sessions, DistanceMetres, MovingTime, TimeOnTrack)` gives its local bounds as UTC
instants and the totals of the sessions whose first passing falls in it. Only listed sessions count (at least one
valid result), at facilities in the caller's scope. An unknown bucket or zone, `from` not before `to`, or more than
100 buckets: 400. The read walks `ix_riding_session_owner_time` over the range and buckets the rows in memory.

## Selected items

`GET /api/statistics/me/session-items` (`GetOwnSessionItems`) returns the rider's saved selection as
`RiderSessionItemsDTO` (item IDs in display order; empty when nothing is saved, and the UI then shows every item).
`PUT /api/statistics/me/session-items` (`SaveOwnSessionItems`) replaces it. At most 50 distinct, non-empty IDs of
existing statistics items, otherwise 400. Deleting a statistics item removes it from every selection.

## Rider-scoped reads (coach access)

Every read above also exists under `/api/statistics/riders/{riderId}` with the same query parameters, validation,
`no-store` header and response shape, computed for `riderId` instead of the caller (see
[access-contract.md "Coach access (phase 3)"](access-contract.md#coach-access-phase-3)). The caller must be the
rider themself or hold `rider.view` on `rider/{riderId}` through a grant (`AccessSnapshotDTO.HasGrantOn`); platform
admins and platform-wide entries do not count. Anyone else, or a token without a GUID subject, gets 403. The
selection is read only (no PUT).

| Route | Operation | Same as |
| --- | --- | --- |
| `GET /riders/{riderId}/profile` | `GetRiderProfile` | `RiderProfileDTO(UserId, ProfileName, IsPublic)`, private or not; 404 when the rider has no statistics profile |
| `GET /riders/{riderId}/session-items` | `GetRiderSessionItems` | `GetOwnSessionItems` |
| `GET /riders/{riderId}/items/{statisticsItemId}/session-bests?limit=30&from&to` | `GetRiderItemSessionTrend` | `GetOwnItemSessionTrend` |
| `GET /riders/{riderId}/items/{statisticsItemId}/drop-off?limit=30&maxSeconds&from&to` | `GetRiderItemDropOffTrend` | `GetOwnItemDropOffTrend` |
| `GET /riders/{riderId}/items/{statisticsItemId}/conditions?limit=200&from&to&reference*` | `GetRiderItemConditionsAnalysis` | `GetOwnItemConditionsAnalysis` |
| `GET /riders/{riderId}/personal-bests` | `GetRiderPersonalBests` | `GetOwnPersonalBests` |
| `GET /riders/{riderId}/items/{statisticsItemId}/personal-bests?limit=10` | `GetRiderItemTopResults` | `GetOwnItemTopResults` |
| `GET /riders/{riderId}/activity?from&to&bucket&timeZone` | `GetRiderActivity` | `GetOwnActivity` |
| `GET /riders/{riderId}/riding-sessions?facilityId&from&to&offset=0&pageSize=20` | `ListRiderRidingSessions` | `ListOwnRidingSessions` |
| `GET /riders/{riderId}/riding-sessions/{id}` | `GetRiderRidingSession` | `GetOwnRidingSession` |
| `GET /riders/{riderId}/riding-sessions/{id}/entries?statisticsItemId` | `ListRiderRidingSessionEntries` | `ListOwnRidingSessionEntries` |
| `GET /riders/{riderId}/riding-sessions/{id}/samples?from&to` | `ListRiderRidingSessionSamples` | `ListOwnRidingSessionSamples` |
| `GET /riders/{riderId}/riding-sessions/{id}/entries/{entryId}/parts` | `ListRiderRidingSessionEntryParts` | `ListOwnRidingSessionEntryParts` |
| `GET /riders/{riderId}/riding-sessions/{id}/sets` | `ListRiderRidingSessionSets` | `ListOwnRidingSessionSets` |
| `GET /riders/{riderId}/riding-sessions/{id}/conditions` | `GetRiderRidingSessionConditions` | `GetOwnRidingSessionConditions` |

A session the rider does not own returns 404, as on the `/me` routes; the authorization check runs first, so a
caller without access gets 403 whether or not the session exists.

## Export reads (service only)

Phase 3 of [docs/session-export-plan.md](../docs/session-export-plan.md): the Export service sends a closed session to the
rider's connected service without the rider present, so it reads the session with its own service client
(`velotime.export.api`, realm role `export-api`).

| Route | Operation | Same as |
| --- | --- | --- |
| `GET /export/riders/{riderId}/riding-sessions/{id}` | `GetRidingSessionForExport` | `GetOwnRidingSession` for `riderId` |
| `GET /export/riders/{riderId}/riding-sessions/{id}/samples` | `ListRidingSessionSamplesForExport` | `ListOwnRidingSessionSamples` for `riderId` |
| `GET /export/riders/{riderId}/riding-sessions/{id}/conditions` | `GetRidingSessionConditionsForExport` | `GetOwnRidingSessionConditions` for `riderId` |

All need the `Statistics.Sessions.Export` policy (`statistics.sessions.export`) and a service account token, so a
platform admin's own token gets 403. The facility gate applies as for any non-admin caller (402 for a hidden facility).

## Session change events

The recompute worker enqueues `RidingSessionChangedV1` (`VeloTime.Module.Statistics.Interface.Messages`) through
`statistics.smb_outbox` in the recompute transaction, on topic `velotime-statistics` (subscription `export`, no
sessions). Only sessions with an owner: `Created` for a new session, `Updated` when a session changes after it closed
(`ClosesAtUtc` had passed) or its samples alone changed, `OwnerChanged` when it gets a new owner, `Removed` (with the
owner it had) when it is gone, merged into another by a late passing. A session growing while open sends nothing more,
so a live passing costs no event; consumers read the session again when it closes. Consumers must accept repeats and
any order.

## Live

Phases 1 and 3 of [docs/live-rider-feed-plan.md](../docs/live-rider-feed-plan.md). The **live session** is the rider's
latest owned session whose last passing is less than its session gap (the facility sport's gap, 1 hour by default) ago. Unlike the list, it
does not need a valid result: a warm-up is live too.

| Route | Operation | Returns |
| --- | --- | --- |
| `GET /me/live/session?since` | `GetOwnLiveSession` | `RiderLiveSessionDTO`: summary, samples and own results ordered by end time, `Latest` end time. 204 when no session is live. With `since`, only rows ending after it. ETag; `If-None-Match` gives 304 |
| `GET /me/live` | `StreamOwnLiveSession` | `text/event-stream` (below); 429 when the user already has `Statistics:Live:MaxStreamsPerUser` (3) streams open on the replica |
| `GET /riders/{riderId}/live/session?since` | `GetRiderLiveSession` | As `GetOwnLiveSession`, for the rider themself or a holder of `rider.view` on them; 403 otherwise |
| `GET /riders/{riderId}/live` | `StreamRiderLiveSession` | As `StreamOwnLiveSession`, same access rule. A coach's stream counts against `MaxCoachStreamsPerUser` (10) |
| `GET /me/coached-riders` | `ListCoachedRiders` | `RiderProfileDTO[]`: the riders the caller holds `rider.view` on, with profile names (empty when the rider has no statistics profile), by name |
| `GET /coach/live?riders=<id>,<id>` | `StreamSquadLiveSessions` | One stream over 1-20 riders (400 otherwise); 403 unless the caller may read every one. Counts as one coach stream |

**Live timing switch.** A facility admin (`facility.manage` on the facility) can switch live timing off for the
facility with `liveTiming: false` on `PUT /api/facilities/facility/{id}` (`SaveFacilityRequest`; left out, the setting is kept;
`FacilityDTO.liveTiming` reads it back). The switch travels in the facility visibility snapshot (`FacilityVisibilityEntry.liveTimingOff`), so it
reaches Statistics within the snapshot's 60 second lifetime or at once through the eviction on save. While it is off,
a live session at the facility is not shown to anyone but platform admins, who always see live times: the session reads answer 403 with
problem code `facility.live_timing_off` and `facilityId`, and streams send a `session` event with a null session and
`liveTimingOffFacilityId`. A live session at a facility without Website in effect answers 402
(`facility.subscription_inactive`) and streams a null session, as before. Passings, sessions and results are recorded
as usual either way and show in the rider's sessions.

Coach streams (another rider's, and squad streams) re-check the caller's grants every `GrantRecheckInterval` (5 min)
and end when one is gone. The check uses the caller's token, so it also ends the stream once that token has expired:
reconnect with a fresh token and `Last-Event-ID`.

Personal access tokens (`Authorization: Bearer vt_pat_...`, see
[access-contract.md](access-contract.md#personal-access-tokens)) with the `live:read` scope may call every route in
this table, and no other Statistics route (403 `insufficient_scope`). Tokens with `mcp:read` (the MCP server's,
docs/mcp-server-plan.md) may call `GET /riders/{riderId}/live/session`, `GET /me/coached-riders` and every other
`GET /riders/{riderId}/...` read, but not the streams, `/me/live/session` or any other `/me/...` read. Keycloak
tokens the MCP server got by token exchange (`azp` `velotime.mcp.server`) are held to the same endpoints in every
API (401 elsewhere). The `PersonalToken` scheme resolves a token
through Access (`GET /api/access/me/token`) and caches the answer for 30 seconds in the module cache; Access evicts
it when the token is revoked. The caller is the token's owner, with the owner's grants. A stream opened with a token
re-checks it every `GrantRecheckInterval` and ends once it is revoked or has ended.

Stream events (`event:` type, `data:` one JSON object, camelCase like the REST reads):

| Event | Data | When |
| --- | --- | --- |
| `session` | `RiderLiveSessionStateDTO` (`riderId`, `session` null when none is live or shown, `liveTimingOffFacilityId` set when the rider is riding at a facility with live timing off) | First (once per rider on a squad stream), then whenever the summary changes. A different session id means start over for that rider: drop rows held for the old one |
| `sample` | `RiderLiveSampleDTO` (id, course points, times, duration, metres, m/s) | A sample is new or changed; changed rows reuse their id |
| `entry` | `RiderLiveEntryDTO` (id, item id, name and distance, times, duration, m/s, validity) | A result is new or changed |
| `revised` | `RiderLiveRevisedDTO` (`riderId`, `removedSampleIds`, `removedEntryIds`) | Rows sent earlier no longer exist (a late passing or replay rebuilt them) |
| `heartbeat` | `{}` | Every `HeartbeatInterval` (15 s) without other events |

- Every event but `heartbeat` carries `riderId`, so a squad stream's events can be told apart.
- `sample` and `entry` events carry the row's end time (ISO 8601 UTC) as the event `id` and go out in end-time
  order (across all riders of a squad stream). Reconnecting with `Last-Event-ID` skips rows of the same live sessions
  that ended at or before it.
- The stream re-reads a rider on a live hint for them from the recompute worker (Valkey channel `velotime:statistics:live`, sent for
  sessions that ended within `Statistics:Live:HintWindow`, 6 h) and at least every `RefreshInterval` (60 s), so a
  lost hint delays an update but never drops it. It ends after `MaxStreamDuration` (4 h); clients reconnect.
- With two transponders ridden at once, only the session with the latest passing is live.

## Facility live stream

`GET /public/facilities/{facilityId}/live` (`StreamPublicFacilityLive`), `text/event-stream`, for any
signed-in user, and without a token only inside the cluster
([signed-out callers](statistics-public-contract.md#signed-out-callers)): the public riders on track at one facility ([docs/live-rider-feed-plan.md](../docs/live-rider-feed-plan.md#facility-stream)).

| Status | When |
| --- | --- |
| 200 | The stream |
| 402 `facility.subscription_inactive` | The facility has no Website in effect, or is unknown |
| 403 `facility.live_timing_off` | A facility admin switched live timing off |
| 429, `Retry-After: 30` | `Statistics:Live:MaxFacilityStreams` (500) open on the replica. Or `MaxFacilityStreamsPerAddress` open from one client address: 50 where the cluster's gateway sees client addresses, otherwise no limit of its own |

Platform admins skip the 402 and 403. An open stream checks both again every `FacilityRefreshInterval` (15 s) and ends when the
facility no longer shows live times.

| Event | Data | When |
| --- | --- | --- |
| `snapshot` | `FacilityLiveSnapshotDTO` (`facilityId`, `asOfUtc`, `window`, `riders`, `samples`, `entries`) | First, once. Replaces everything the client holds |
| `rider` | `FacilityLiveRiderDTO` (`sessionId`, `profileName`, `timeStart`, `lapCount?`) | A rider came on track, or their name or lap count changed |
| `left` | `FacilityLiveRiderLeftDTO` (`sessionId`) | No passing for `window`, or no longer public. Drop the rider and their rows |
| `sample` | `FacilityLiveSampleDTO` (id, session, course points, times, duration, metres, m/s, layout id, lap length) | A sample is new or changed; changed rows reuse their id |
| `entry` | `FacilityLiveEntryDTO` (id, session, item id, name and distance, times, duration, m/s, `dernyPaced`) | A valid result is new or changed |
| `revised` | `FacilityLiveRevisedDTO` (`removedSampleIds`, `removedEntryIds`) | Rows sent earlier no longer exist or are no longer valid |
| `heartbeat` | `{}` | Every `HeartbeatInterval` (15 s) without other events |

- A rider is on track while their last passing is at most `window` (2 minutes) old. The snapshot holds samples and
  entries that ended within it. Rows older than that are never revised, and clients may drop them.
- Only public statistics profiles are sent. `sessionId` identifies the rider on the stream; the account id is not sent.
  A rider with two transponders shows once, by the session that started last. Splits after the transponder changed hands
  mid-session are left out.
- `lapCount` is the rider's valid laps in the session, by the same rules as lap totals (the facility's lap item, derny-paced
  laps count). It is null when the facility has no lap item or its layouts could not be read. A lap older than `window`
  that is added or removed shows from the rider's next lap.
- Times that ended before the facility's opening date are left out, for platform admins too.
- Events have no ids: every connection starts with a snapshot, so `Last-Event-ID` is ignored.
- A new passing shows on a live hint for the facility, with at most one read per `FacilityReadDelay` (500 ms), and
  otherwise within `FacilityRefreshInterval`. The stream ends after `MaxStreamDuration` (4 h), and also when the client
  reads too slowly to keep up; reconnect.

Contracts are in `VeloTime.Module.Statistics.Interface.Data/FacilityLiveDTO.cs`.

Browsers on VeloTime's own pages use `GET /bff/facilities/{facilityId}/live` on the WebUI host instead: the same events
and statuses, fanned out from one stream per facility and WebUI replica. It is for signed-in users and for info screens: a
screen sends its slug in `screen` and its secret key, if any, in `k`, and gets 403 unless it is a screen of that facility
and the viewer passes the facility's [screen access](displays-contract.md#screen-access). It also answers 503 with
`Retry-After: 30` when no snapshot arrives within 10 s. Its 429 limits are its own: 1000 streams per
replica, and `FacilityLive:MaxStreamsPerAddress` per client address over all facilities where the cluster sets it. Its
`snapshot` can be one the relay composed for a browser that joined later.

## Summary fields

| Field | Meaning |
| --- | --- |
| `TimeOnTrack` | First to last passing |
| `MovingTime` | Sum of sample durations, leaving out samples of 2 minutes or more |
| `DistanceMetres` | Sum of sample distances |
| `AverageSpeed` | Distance over moving time; null when moving time is zero |
| `MaxSpeed` | Fastest sample; null when the session has no samples |
| `ValidEntryCount` | Valid Simple and Multi entries in the session (all owners) |
| `Items` | Items the rider has entries for, by item distance then name; `IsLap` marks the course-layout lap item |
| `Sport` | The facility's sport when the session started (Facilities `SportType` name, `TrackCycling` by default); the live page and exports follow it |
| `ClosesAt` | Last passing plus the sport's session gap: the session can still grow until then (Export sends automatic exports once it has passed) |

Contracts are in `VeloTime.Module.Statistics.Interface.Data/RiderSessionDTO.cs` and `RiderLiveDTO.cs`.
