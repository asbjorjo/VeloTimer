# Public Statistics contract-first gate

## Additive Hall of Fame contract

`GET /api/statistics/hall-of-fame` is anonymous on the Statistics API and browser
BFF. It does not change chronological results, discovery, samples, or best-results
contracts described below.

- `category`: optional; defaults to `lap`. A slug of 1 to 32 lowercase letters, digits or hyphens. `lap`
  (lap times) and `laps` (lap totals) use each facility's lap item, resolved from its layout (see
  [Facility lap](#facility-lap)). Any other slug ranks the statistics item whose `HallOfFameCategory` is that slug
  in the board's sport: the item for that sport, else the item for every sport (a category is unique per sport; the
  migration gave `200m`, `1000m`, `3000m` and `4000m` to the items with those names). The Hall of Fame page offers
  `lap`, `200m`, `1000m`, `3000m`, `4000m` and `laps`; `GET /api/statistics/hall-of-fame/categories` lists each
  sport's categories (below).
- `facilityId`: optional nonempty UUID. Omission means global; filter entries
  before selecting personal bests or aggregating lap counts.
- `sport`: optional Facilities `SportType` name such as `TrackCycling` (case-sensitive; unknown names return 400).
  Each board is for one sport ([multi-sport plan](../docs/multi-sport-plan.md)): it picks the item ranking in the
  category and, without `facilityId`, compares only the visible facilities whose current sport it is. Omitted means
  the facility's current sport, or `TrackCycling` without a facility. 503 when Facilities cannot answer.
- `gender`: optional, `Female` or `Male` (case-sensitive). Keeps only public profiles with that ranking category
  ([ranking groups plan](../docs/ranking-groups-plan.md)).
- `ageGroup`: optional slug from `RankingGroups.AgeGroups`: `u17`, `junior`, `u23`, `senior`, `30-39`, `40-49`,
  `50-59`, `60-69`, `70+`. Keeps only public profiles with a date of birth, and only entries whose UTC end year minus
  the year of birth (race age) is in the group, for times and lap totals alike. Neither filter changes the response
  shape, and no response carries a date of birth or gender. `GET /hall-of-fame/categories` rejects both.
- Unsupported, malformed, empty, or duplicate query parameters return 400. A well-formed slug no item carries
  returns `IsAvailable=false`.
- Only `IsValid` entries with a currently linked public StatsProfile contribute.
  Profiles are grouped by identity across transponders/configurations, not by name.
- Timed categories leave out derny-paced entries (`DernyPaced`, see
  [statistics-derny-contract.md](statistics-derny-contract.md)): each profile's best unpaced time ranks, and a
  profile with only paced times is left out. Lap counts (`laps`) still count derny-paced laps.
- Timed categories also leave out entries in a period the facility keeps off leaderboards
  ([statistics-leaderboard-exclusions-contract.md](statistics-leaderboard-exclusions-contract.md)); `laps` counts them.
- Other timed categories retain shortest-duration selection and ordering: per profile, then earliest
  completion, then native UUID entry order. Facility-filtered timed Lap also retains
  shortest-duration selection and ordering. Global timed Lap instead selects each profile's highest
  positive finite metres-per-second speed, then earliest completion, then native UUID entry order;
  global winners are ranked by that same descending speed order and capped at ten without expanding
  ties.
- Lap count groups valid entries of the lap item per profile when each has a positive finite snapshot. It sorts count descending and
  internal profile UUID ascending, and takes at most ten. No raw passing or other distance-item
  entries contribute.

`GET /api/statistics/hall-of-fame/categories?sport=&facilityId=` (anonymous, no-store) returns
`HallOfFameCategoriesDTO(Sport, Categories)`: the resolved sport (same rules as above) and its categories in page
order: `lap`, then the categories of items for that sport or for every sport by item distance (then slug), then
`laps`. A hidden facility returns 402, an unknown sport or any other parameter 400, and 503 when Facilities cannot answer.
The WebUI BFF serves the same path anonymously and the public Hall of Fame page builds its tabs from it per facility,
falling back to the cycling list when the call fails.

The API returns `HallOfFameDTO(IsAvailable, Times, Laps)`.
Timed rows contain `ProfileName`, `Duration` (TimeSpan), `SpeedMetresPerSecond`,
and `FacilityId`. Count rows contain `ProfileName`, `LapCount` (64-bit), and
`TotalDistanceMetres`. Lap count and total distance use exactly the same eligible entries. The SQL sum
uses each positive finite distance snapshot. The lap item always takes its distance from the layout and
never falls back to its zero sentinel: a missing or invalid snapshot on an otherwise eligible row
returns 409. Only the applicable collection is populated. No profile-user or transponder identifiers
are exposed.

Missing item definitions return `IsAvailable=false`; existing definitions without
eligible rows return `IsAvailable=true` with empty collections. No lap configuration on the layout's lap line
means no lap item (`IsAvailable=false`); 503 when Facilities cannot answer for the facility layouts. API and BFF responses are no-store. The Statistics API reuses a
computed leaderboard (per sport, category and facility selection) for `Statistics:PublicLeaderboardCacheSeconds`
(default 300; 0 disables) through the shared HybridCache, so new results can take up to that long to
appear. Statistics definition edits and stats-profile updates or deletes (name, visibility) evict the
cached leaderboards immediately.

Each timed leaderboard selects every public profile's best entry with correlated `LIMIT 1` probes, never a window
over the item's whole history. Time categories (and the lap category at one facility) probe each (profile,
facility) pair of `statistics_entry_total` on the partial index `ix_statistics_entry_rider_best` (item, profile,
facility, duration, end, id) and keep each profile's best across the selected or visible facilities in memory; the
all-facility lap category ranks by speed and probes each profile on `ix_statistics_entry_hall_of_fame_speed`. All-time lap
totals never pass over the laps: on PostgreSQL they sum `statistics.statistics_entry_total`, one row per item,
profile and facility of valid profile-linked entries (count, null-snapshot count, positive finite snapshot count and
exact sum, bad-snapshot count). AFTER statement triggers on `statistics_entry` keep it in the writer's transaction
(`Storage/StatisticsEntryTotals.cs`, installed and backfilled by migration `AddStatisticsEntryTotals`). The read
joins public profiles and keeps only the selected or visible facilities, so profile visibility and facility
Website changes apply on the next read. The item's Fixed or CourseLayout rule is applied when reading, and the
uncountable check uses the same counts. SQLite test hosts have no triggers and fall back to one grouped pass.

The WebUI server maps generated NSwag types to `HallOfFameView`, resolving each
distinct timed-row facility through the existing Facilities client/cache and
replacing its ID with `FacilityName`. Count rows require no result-level facility
lookups. Both server and browser transports return the same view. Dependency
failures remain explicit errors (502/503), and definition errors retain 409;
no dependency error becomes a successful empty leaderboard.

The UI route is `/hall-of-fame?tab=lap&facilityId=...` (note `tab`, not the API's
`category`). Absent tab means Lap and absent facility means global. URL-backed
selection supports refresh and history. The fixed table uses ten skeleton/filler
rows and stable columns, with accessible loading state and reduced-motion support.
Presentation converts SI speed using the existing km/h-based display helper only
at the UI boundary.

No schema migration is required for the existing fixed-tab implementation. PostgreSQL
tests exercise bounded SQL grouped (windowed per-profile) personal-best selection and
grouped lap totals, including exact ten-row cutoffs.

## Facility info-screen reads

Three `no-store` Statistics API reads under
`/api/statistics/public/facilities/{facilityId}/` serve the info screens planned in
[docs/info-screens-plan.md](../docs/info-screens-plan.md#data-from-statistics). Only `IsValid` entries at the
facility with a currently linked public StatsProfile count; profile-user and transponder identifiers are never
exposed. All quantities are SI (durations as TimeSpan, distances in metres, speeds in metres per second, unlike
the km/h `SpeedKmh` of chronological results) and all times are UTC. Parsing and URL formatting are shared in
`Module.Statistics.Interface/Data/PublicFacilityStatisticsQuery.cs`; DTOs are in `PublicFacilityStatisticsDTO.cs`.

### Signed-out callers

Signed-out visitors must not learn the exact date and time of a rider's result. Services inside the cluster (info
screens, the WebUI's live relay, the MCP server) also call without a token, so requests made for a visitor carry
`X-VeloTime-Outside` (`StatisticsCallers.OutsideHeader`): the API host's gateway route sets it on every request, replacing
a value the caller sent, the WebUI sets it on requests without a token, and the public MCP endpoint on all of its reads.
A gateway route without that filter leaves these reads open. For a request with the header and without a sign-in:

- `latest`, `leaderboard` and the facility live stream answer 401. Any account may read them.
- `best-results` and both `lap-totals` reads show no times, but a free window would give them away. They answer 400 unless
  the request has no window, or `from` is a local midnight at most three days ago and `to`, when given, is a later local
  midnight. Midnight is in the facility's time zone; without a `facilityId`, in that of any visible facility.

Common validation (400 ValidationProblem): `facilityId` is a nonempty UUID in D format; `itemId`, where
required, likewise; every query parameter is single-valued and known to the endpoint; `limit` is a whole number
from 1 to 50; `from` and `to` are ISO 8601 timestamps with an explicit offset or `Z` (normalized to UTC; a local
time without offset is rejected), and when both are given `from < to`. The window is `[from, to)` on the
entry's `TimeEnd`; an omitted bound is open. An unknown item at the facility returns 200 with an empty list.
`latest` and `leaderboard` also take optional duration thresholds `durationBelow` and `durationAbove`: seconds as
an invariant decimal (`12` or `12.5`, no exponent), above 0 and at most 86 400, strict (`durationBelow=12` keeps
11.999 s, not 12 s); with both, `durationAbove < durationBelow`. Info screen panels use them for "better than" and
"worse than" result thresholds. Both also take `excludeDernyPaced` (`true` or `false`, default `false`; any other
value is a 400): `true` leaves out entries ridden while a derny was on track (latest filters before the limit; a
leaderboard ranks each profile's best unpaced time, a residual filter on the same probe). The cached all-time
leaderboard keys on it.

A leaderboard, `best-results` and `IsBestOfDay` never use entries in a period the facility keeps off leaderboards
([statistics-leaderboard-exclusions-contract.md](statistics-leaderboard-exclusions-contract.md)); `latest` still lists them.

All three facility reads take an optional `timeZone` (an IANA id such as `Europe/Oslo`; anything else is a 400) that
turns on request-time highlights for "today" in that zone (issue #406); without it every flag is false. Info screens
send the display's time zone.

- `IsBirthday` on every row: today is the rider's birthday (29 February counts on 28 February in other years), the
  profile is public, has a date of birth and its owner has not turned off `ShowBirthday` (on by default, see
  `RankingProfileDTO`). It is read after any cache from at most one profile per row, so cached boards flag the right
  riders and no birth date leaves the service.
- `IsBestOfDay` on `latest` rows: the entry ended today and no valid public entry of the item at the facility that
  ended today is faster (ties all count). It honours `excludeDernyPaced` and ignores the duration thresholds. One
  `MIN(duration)` over today's slice of the `(facility, item, time)` index, asked only when a row is from today.

`DernyPaced` on `latest` and `leaderboard` rows marks a time ridden while a derny was on track
([statistics-derny-contract.md](statistics-derny-contract.md)); it needs no parameter and defaults to false.

`latest` also takes `riderDayBest` and `riderLapCount` (`true` or `false`, default `false`; any other value, or `true`
without `timeZone`, is a 400). Info screens ask for them when a latest results panel shows the `dayBest` or
`lapsToday` column. Both are filled only on rows that ended today in the zone; older rows get null, so both read only
today's slice of the `(facility, item, time)` index with constant keys, and neither read runs without a row from today.

- `RiderDayBest`: the rider's fastest valid entry of the item at the facility that ended today (official start
  applies, `excludeDernyPaced` applies, the thresholds do not); null when the rider has none today. One grouped
  `MIN(duration)` over today's slice of the index for the riders on today's rows.
- `RiderLapCount`: a running count per row: the rider's valid entries of the facility's lap item (its course-layout
  item, as lap totals count) at the facility that ended today, up to and including the row's end; 0 when none. A rider
  shown several times counts up row by row. One range read of today's lap ends for the riders on today's rows. Derny-paced laps count, as in lap totals. Null when the facility's
  lap cannot be resolved (no lap item or Facilities unavailable); the rest of the response is unaffected.

- `GET latest?itemId&limit&durationBelow&durationAbove` (operation `GetPublicFacilityLatestEntries`, default limit
  15) returns `PublicLatestEntriesDTO(Entries)`, newest first across all the item's configurations at the facility
  (`TimeEnd` descending, then entry UUID descending). Thresholds filter the entries before the limit, so a page
  stays full when enough entries qualify. Each `PublicLatestEntryDTO` has `Id`, `ProfileName`,
  `Duration`, `SpeedMetresPerSecond`, `DistanceMetres` (the recorded snapshot, null when none), `TimeEnd` and
  `SplitDurations`. Splits are the contributing parent-configuration entries' durations of a Multi entry in
  completion order, read with the same contributor window as Multi validity (same transponder and facility, inside
  the Multi span). They are empty for Simple entries, and empty for a Multi entry whose window no longer holds
  exactly `Repetitions` valid contributors, rather than showing partial splits. `Intermediates` lists a Simple
  entry's intermediate times (`StatisticsIntermediateTimeDTO(CoursePointId, DistanceMetres?, Elapsed)`): each
  passing of one of its configuration's `IntermediateCoursePointIds` strictly between the entry's start and finish,
  in passing order, with the time and distance from the start. They are read from the entry's samples (same
  transponder and facility), so they follow the configuration's current points with no recompute. The distance is
  null when the samples from the start do not join end to start. Empty for Multi entries and configurations without
  intermediate points. Rider session results and personal bests carry the same `Intermediates`.
- `GET leaderboard?itemId&from&to&limit&durationBelow&durationAbove` (operation `GetPublicFacilityLeaderboard`,
  default limit 10) returns
  `PublicLeaderboardDTO(Rows)` with each public profile's best entry in the window: shortest `Duration`, then
  earliest `TimeEnd`, then entry UUID, grouped by profile identity across configurations and transponders. Rows are
  ordered the same way and cut at the limit without expanding ties. `PublicLeaderboardRowDTO` has `Rank`
  (competition rank by duration: 1, 1, 3), `EntryId`, `ProfileName`, `Duration`, `SpeedMetresPerSecond` and
  `TimeEnd`. Every window, open or bounded, is one correlated `LIMIT 1` probe per public profile with entries at the
  facility, on `ix_statistics_entry_rider_best` in duration order with the window checked inside the probe, as in the
  Hall of Fame; the cost grows with profiles, not with the window or the item's history (synthetic 24M entries:
  6-month window 190-530 ms to ~7 ms, today ~16 ms). The cut at the limit runs in memory over one row per profile.
  SQLite test hosts take the (profile, facility) pairs from the entries. Thresholds keep only profiles whose best
  in the window is inside them: `durationBelow` bounds the probe (the best under a bound is the overall best when
  there is one), `durationAbove` filters the per-profile bests in memory, so a profile with a faster best is left
  out rather than shown with a slower entry. Ranks count the rows shown.
- `GET lap-totals?from&to&limit&measure` (operation `GetPublicFacilityLapTotals`, default limit 10, `measure` is
  `laps` (default) or `distance`) returns `PublicLapTotalsDTO(IsAvailable, StatisticsItemId, Rows)` for the
  facility's lap item ([Facility lap](#facility-lap)), with the Hall of Fame lap rules shared in `LapDistance`: no
  lap item gives `IsAvailable=false` with no rows; Facilities unreachable gives 503; an eligible entry in the
  window with a missing, nonpositive or nonfinite snapshot gives 409. `PublicLapTotalsRowDTO` has `Rank` (competition rank by the
  selected measure), `ProfileName`, `LapCount` (64-bit) and `TotalDistanceMetres`. `laps` orders by count
  descending, then distance descending; `distance` orders by distance descending, then count descending; both then
  by profile name and internal profile UUID. Windowed counts, sums and the uncountable-snapshot check run as one
  grouped SQL pass per profile over the partial edge hours, added to the hourly rollup's sums for the whole hours
  (a window without a whole hour is one pass over its entries); all-time requests read the running totals described
  under Hall of Fame. Ranking and the limit run in memory over the per-profile totals.

### Facility lap

A lap belongs to the facility's layout, not to an item name or a sport (docs/multi-sport-plan.md, phase 1). A
layout's lap line is the start point of its first segment; the lap is the Simple configuration from the lap line to
itself, and its item is the facility's lap item. The Statistics API reads each facility's course history from
Facilities through the configuration cache the recompute shares (evicted on course changes), takes the lap lines of
every layout revision the facility has run, and looks up the Simple configurations with start = end at one of them.
There is one lap item and it always takes its distance from the layout (CourseLayout), so it serves facilities of
any lap length; Fixed-distance items on a lap line (a pursuit loop) are not laps. All-facility boards use the
visible facilities (every facility with results for platform admins). Should several CourseLayout items loop on lap
lines, the one with the lowest key is the lap. Hall of
Fame `lap`/`laps`, lap totals (Today, info screens) and the personal bests lap count use it.

Hourly rollup: `statistics.statistics_entry_hour` holds one row per item, facility, UTC hour (of `TimeEnd`) and
profile of valid profile-linked entries with the lap-total counters of `statistics_entry_total`. AFTER statement
triggers on `statistics_entry` (`Storage/StatisticsEntryHours.cs`, migration `ProbeLeaderboardsSlimEntryHours`)
add each statement's deltas in the writer's transaction and delete hours that reach zero; they never read the
entries. A season or custom period's lap totals then read rider-hours instead of every entry (synthetic 7M entries,
laps over a seven-month season: 250 ms to 15 ms). Leaderboards do not use it.

All-time requests (neither `from` nor `to`) for `leaderboard` and `lap-totals` reuse the computed result per
facility, item or measure, limit and thresholds for `Statistics:PublicLeaderboardCacheSeconds` (default 300; 0 disables), the
same setting and eviction tags as the Hall of Fame, so new results can take up to that long to appear there.
`lap-totals` with `from` and no `to` (a window running up to now, such as today) reuses its result per start,
facility selection, measure and limit for `Statistics:PublicLiveTotalsCacheSeconds` (default 15; 0 disables), so
pages polled by many viewers cost one grouped pass per interval. Other windowed requests and `latest` are always
computed live.

`GET /public/lap-totals?from&to&limit&measure` (operation `GetPublicLapTotals`) is the same lap-totals query over
every facility: same validation, rules, ordering and caching, without the facility filter. The WebUI Today page
reads it (or the facility route) through the BFF `GET /api/statistics/lap-totals?from&facilityId&measure&limit`
for today's lap count and distance ranking.

The Displays module (phase 3) consumes the facility endpoints through the generated Statistics client.

## Facility-specific Lap distance and Statistics definition contract

Statistics API and UI now support explicit Fixed and CourseLayout item modes. The Statistics storage
migration adds nullable entry/sample evidence and snapshots existing Lap rows while leaving
pre-existing definitions Fixed. A separate activation migration performs the final catch-up/backfill
and opts the existing Lap item into CourseLayout. For an existing installation, the administrator
scales the deployed Statistics processor to zero before the normal Helm upgrade, waits for its pods
to terminate, and uses the release's intended nonzero processor replica count so the upgraded
processor starts after the pre-upgrade migration succeeds; see the [Lap distance rollout](../src/Module.Statistics/Storage/LapDistanceRollout.md).

`StatisticsItemDTO` and `SaveStatisticsItemRequest` retain their existing positional fields and add
optional `DistanceMode` metadata (`Fixed = 0`, `CourseLayout = 1`, numeric enum JSON). A current
response supplies the stored mode. An omitted or null mode in a legacy response means Fixed.

For `SaveStatisticsItemRequest`, omitted/null mode on POST creates a Fixed item. Omitted/null mode
on PUT preserves the stored mode; it is not a reset to Fixed, so a legacy client cannot accidentally
switch a CourseLayout item back to Fixed. Validation still applies to the preserved mode. Send an
explicit mode to request a mode change; changes to mode or numeric distance conflict when recorded
entries depend on the definition.

`Distance` remains a base-metre `float` and is authoritative and finite-positive only in Fixed mode.
For CourseLayout, saves and responses use zero only as a compatibility sentinel; clients MUST ignore
it and MUST NOT use it as an actual or fallback distance. A CourseLayout definition uses unique
Simple loop configurations with identical nonempty start/end coursepoints and cannot have Multi
configurations. Duration bounds and item/configuration IDs remain unchanged.

The Facilities timing-point distance response has optional `CourseLayoutId` and
`ClosedLoopDistanceMetres` evidence. The two values must be paired and identify one unambiguous
layout whose ordered segments form a continuous closed path with a finite positive full length in
metres; the value is the whole loop, not endpoint `Distance`. Equal endpoints alone do not prove a
loop, and no geometry revision is available. The timing-point endpoint populates this evidence for
valid closed layouts. Statistics persists available evidence with Samples, and the lap attempt reader
rejects missing or conflicting evidence rather than inventing a distance. No timing-message contract
change is needed because persisted Sample evidence is the attempt reader source.

Stage one, `20261118121122_statistics_lap_distance_storage`, leaves existing definitions Fixed and backfills
existing unsnapshotted Lap entries from the actual configured Statistics Lap distance, including
entries across validity, visibility, facility, and linkage states. Positive-duration legacy speeds
are recomputed from that baseline. Old writers can still add null-snapshot rows during rollout;
while the item remains Fixed, Hall of Fame uses the configured fixed distance only for such null
snapshots. It uses persisted snapshots when present. The fallback is never valid for CourseLayout
mode.

The normal Helm pre-upgrade activation transaction performs the final backfill and switches the
same intended Lap definition to CourseLayout with Distance = 0 after the deployed Statistics
processor has been scaled to zero and its pods have terminated. It must ensure no Lap snapshots
remain null. After activation, every counted CourseLayout result requires a positive finite stored
distance snapshot; missing or invalid evidence is an error, never a fixed-distance fallback. Preserve
entry identities and moderation/profile decisions. Pre-upgrade in-flight Samples without persisted
layout and closed-loop evidence cannot be reconstructed by the migration and must not be assigned an
invented fallback. Do not treat the stage-one migration as activation or enable the sentinel early.

Global timed Lap selects and ranks by descending positive finite speed, with earliest completion and
entry ID tie-breaks. Facility-filtered timed Lap and other timed categories retain duration ranking.
Fixed-distance pursuit and Multi semantics do not change. Generated OpenAPI/client updates are
produced by the existing build; consumers must understand DistanceMode before CourseLayout is
enabled.
## Chronological public results

This is the frozen implementation handoff for the approved public filtered results plan.
The API/service phase implements the anonymous API/BFF routes, discovery resolver,
SQL query and both transports and refreshes OpenAPI/NSwag through the build pipeline.
UI, indexing migration and runtime regression/query-plan validation are separate gates.
Existing best-results, samples, and admin contracts/authorization remain unchanged.

## Activity summary (Today page)

`GET /api/statistics/activity?from=&to=&facilityId=` is anonymous and returns `ActivitySummaryDTO`. The WebUI BFF proxies it at `/api/statistics/activity` with the same query and `Cache-Control: no-store`.

- `from` is required and `to` defaults to now. The range must be non-empty and at most 31 days. `facilityId`, when given, must not be the empty UUID. Anything else is `400`.
- Without `to` (a window running up to now, such as Today and info screens), the summary is reused per `from`, facility (or visible facilities and sport) for `Statistics:PublicLiveTotalsCacheSeconds` (default 15; 0 disables), the same reuse as lap totals. `AsOfUtc` is the time it was computed, so riders on track now can lag by that interval. Requests with `to` are always computed live.
- The summary covers riding sessions linked to **public** statistics profiles only. Sessions without a profile, or with a private one, are never counted, so the counts cannot reveal a private rider at a track.
- `Sessions` counts sessions that overlap `[from, to)`, using `TimeEnd >= from` and `TimeStart < to`. `Riders` counts distinct profiles among them, and `DistanceMetres` sums their distance in metres.
- `ActiveNow` counts distinct profiles among those sessions whose latest passing (`TimeEnd`) is at most `ActiveWindow` (2 minutes) before `AsOfUtc`. `AsOfUtc` is the server's UTC time.
- The UI computes the local day's start in the viewer's time zone and sends it as UTC. The server never receives a local time.

## Owned artifacts and transport

- `Module.Statistics.Interface/Data/PublicStatisticsDTO.cs`: public DTOs.
- `Module.Statistics.Interface/Data/PublicStatisticsQuery.cs`: fixed limits, route
  constants, normalization, typed validation, decoded query parsing/formatting.
- `WebUI.Mud.Client/Services/IStatisticsService.cs`: additive signatures:
  - `Task<PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken = default)`
  - `Task<PublicStatisticsResultsPageDTO> GetPublicResultsAsync(GetPublicStatisticsResultsRequest, CancellationToken = default)`

UI and BFF use these shared DTOs directly; no parallel view/request types or duplicated
unit/range rules are needed. Generated NSwag DTOs will be mapped by the API/transport
owner at the service boundary, including invariant TimeSpan parsing and lossless UTC
timestamps. Both methods are now abstract and implemented on server/browser services;
the gate's temporary throwing default bodies have been removed without signature changes.

## Discovery and results routes

Both the Statistics API and WebUI BFF expose:

- `GET /api/statistics/public/discovery` → `PublicStatisticsDiscoveryDTO`
  (anonymous; no request parameters).
- `GET /api/statistics/public/results` → `PublicStatisticsResultsPageDTO`,
  with the query parameters below. Needs a signed-in user (any account), else 401. It still returns
  public riders only.

OpenAPI operation IDs: `GetPublicStatisticsDiscovery` and
`GetPublicStatisticsResults`. Existing `/api/statistics/admin/...` groups retain
their policies; add separate anonymous read-only routes rather than reuse admin routes.
Invalid query/selection produces 400 ValidationProblem/ProblemDetails. Genuine Facilities
lookup failures produce explicit upstream errors (502 for failed/malformed dependency
responses, 503 for an identified temporary outage), never empty successful discovery.
Results and BFF responses are no-store and must observe current visibility on every request.
Every anonymous route leaves out times that end before their facility's opening date; see
[facility-subscription-contract.md](facility-subscription-contract.md#opening-date).

## Discovery, configuration labels, and defaults

`PublicStatisticsDiscoveryDTO` contains:

- `Items`: existing read-only `StatisticsItemDTO` (Id, Name, Description, Distance).
- `Configurations`: `PublicStatisticsConfigurationDTO` with Id, StatisticsItemId,
  resolved FacilityId, Type, resolved CoursePointStart/End and their display names,
  nullable ParentConfigId and Repetitions.
- `UnavailableConfigurations`: existing `StatisticsConfigurationDTO` plus a typed
  reason (`MissingItem`, `MissingSimpleParent`, `MissingCoursePoint`, `MissingFacility`,
  `DifferentFacilities`, `InvalidDefinition`). This is a legacy inconsistency, not
  a successful empty result masquerading as an upstream outage. Log inconsistencies.

Simple options have null parent/repetitions. Multi options require a valid Simple parent
and positive repetitions and inherit **both** endpoint IDs/names from that parent.
Empty configuration/item/parent IDs or endpoint IDs are `InvalidDefinition`, not
selectable options; nonempty missing references retain their specific unavailable reason.
Check item existence and both endpoints' facility equality; do not derive eligibility
from entries. Resolve each unique coursepoint/facility/name once per request via
Facilities HTTP (existing `ICoursePointReferences` for membership and public
`/api/facilities/coursepoint/{id}` for names via `IPublicCoursePointNames`), never cross-service database access.
Do not expose coursepoint timing-point IDs. Empty endpoint names remain explicit empty
names for localized unnamed-point presentation, not raw IDs as primary labels.
Missing membership/point/parent is unavailable; non-404 upstream failures are errors.

Results use `PublicStatisticsDiscovery.IsSelectionAvailableAsync`, not full
`GetAsync` discovery. Fetch only the selected configuration, its Simple parent when
Multi, and existence of their referenced items. Reuse the discovery definition and
facility validation rules. Resolve only the distinct selected start/end coursepoints'
facility references (at most two membership HTTP calls per request, one if identical).
Do not fetch names or unrelated catalogue definitions/items/coursepoints; unrelated
invalid options or failing name/catalogue dependencies must not block a valid selection.
Missing membership makes the selection unavailable without a separate name lookup.
Invalid/mismatched selections return 400 and are logged; selected membership dependency
failures retain explicit 502/503 handling and caller cancellation propagation.
Full UI discovery still resolves names and reports unavailable options. Neither path
caches result visibility; every results page queries current public-profile membership.

UI labels use Simple start/end names, or Multi repetitions plus its Simple-parent label.
Use configuration ID only as a stable secondary discriminator for ambiguous labels.
Return items ordered by name ordinal then native UUID ascending; configurations by
native UUID ascending. UI obtains facility names via existing public facilities service:
first alphabetically with canonical UUID ordinal tie-break; select the item named
exactly `Lap` with canonical UUID ordinal tie-break, then all of its configurations at
that facility (available when at least one is). Canonical UUID `D` text ordinal ordering matches native UUID
byte order for non-result discovery/default tie-breaks.
Missing defaults/invalid explicit selections never silently fall back.
On intentional facility/item changes select all configurations and reset paging.

## Filters and URL contract

`GetPublicStatisticsResultsRequest` requires nonempty FacilityId and StatisticsItemId.
StatisticsItemConfigId is optional: absent reads every available configuration of the
item at the facility (each validated as for a single selection; none available is 400),
present must be nonempty. Optional fields: Name, MinDuration/MaxDuration (`TimeSpan`),
MinSpeedKmh/MaxSpeedKmh (`double`), Cursor and Direction. Fixed page size is **25**,
lookahead is **26**, with no client-selectable size, offset, page number, or total count.

Decoded query keys:

| Key | Wire format |
| --- | --- |
| `facilityId`, `itemId` | Required UUID `D` format |
| `configurationId` | Optional UUID `D` format; absent means all available configurations |
| `name` | Trimmed; empty/whitespace means no name predicate |
| `minTime`, `maxTime` | Invariant `hh:mm:ss.fff`, or `d.hh:mm:ss.fff` for ≥24 hours |
| `minSpeed`, `maxSpeed` | Finite nonnegative invariant km/h number; round-trip `R` formatting |
| `cursor` | UTC round-trip `O` timestamp + literal `|` + UUID `D` |
| `direction` | Exactly `next` or `previous`; required iff cursor is supplied |

All bounds inclusive/nonnegative, min ≤ max. Typed duration filter bounds are whole
milliseconds; result durations retain full precision and are displayed at milliseconds.
No rounding of input bounds. Omitted bound differs from present-but-empty (invalid).
Cursor timestamp has seven fractional digits and `+00:00` from the shared formatter;
it must be finite UTC and whole PostgreSQL microseconds (ticks divisible by 10).
Use database-returned TimeEnd, never browser milliseconds/Unix milliseconds, and never
round a cursor. GUID is a native uuid parameter, not a string comparison in result SQL.
Enums retain the existing serializer conventions in JSON; query directions are the
explicit strings above, not enum numbers.

`PublicStatisticsQuery.TryParse` handles decoded single-valued API/BFF/page parameters
and applies shared typed validation; `Normalize`, `Validate`, `ToQuery`,
`TryParseDuration`, `FormatDuration`, `TryParseCursor`, `FormatCursor` are reusable.
Surfaces must reject duplicate query keys before parsing. Unknown keys (including
pageSize/count/offset) are rejected. Selection consistency requires targeted discovery validation
on the server and is deliberately not a contract-helper database concern.
Use FormUrlEncodedContent/equivalent escaping (especially `+`, `|`, `%`, `&`, and spaces).
For `/results/{facilityId}/{itemId}/{configurationId}` and `/results/{facilityId}/{itemId}`
(all configurations), merge path IDs into the parser's keys and omit those keys from the page query on formatting; reject
conflicting query selection IDs. UI resets cursor/direction on applied-filter changes.

`PublicStatisticsResultDTO`: Id, ProfileName, StatisticsItemId, StatisticsItemConfigId,
FacilityId, Duration, SpeedKmh, TimeEnd. No account/user/transponder/profile identifiers.
`PublicStatisticsResultsPageDTO`: Items, Previous, Next. Rows always newest-first;
Previous/Next are exclusive cursors for their corresponding direction, not opaque
server sessions and not dependent on an anchor row existing or remaining public.
Normal nonempty pages derive Previous from the first row, Next from the last row;
set each only when an eligible row exists on that side.

## Exact PostgreSQL query shape for API and data owners

Production execution is EF Core LINQ with the Npgsql provider, including
`EF.Functions.ILike` and translated tuple `LessThan`/`GreaterThan`. The SQL below
describes the provider query shape for indexing/verification; it is not handwritten
SQL executed by the API.

Current physical relations: `statistics.statistics_entry` (`duration` interval,
`speed` double precision m/s, `time_end` timestamptz, `id` uuid) and
`statistics.stats_profile` (`user_id` uuid, `profile_name` text, `is_public` boolean).

Validate the selected configuration/item/facility **before** executing entries queries,
without loading full discovery. Build an
AsNoTracking IQueryable, applying only supplied optional predicates (do not implement
`@param IS NULL OR ...` catch-all predicates). The logical parameterized SQL is:

```sql
SELECT e.id, p.profile_name, i.id, c.id, f.id, e.duration, e.speed * 3.6 AS speed_kmh, e.time_end
FROM statistics.statistics_entry AS e
JOIN statistics.stats_profile AS p ON p.user_id = e.stats_profile_user_id
JOIN statistics.statistics_item AS i ON i.key = e.statistics_item_key
JOIN statistics.statistics_item_config AS c ON c.key = e.statistics_item_config_key
JOIN statistics.statistics_facility AS f ON f.key = e.facility_key
WHERE p.is_public = TRUE
  -- Entries store integer keys; the UUIDs resolve through scalar subqueries so the index is probed directly.
  AND e.facility_key = (SELECT key FROM statistics.statistics_facility WHERE id = @facility_id::uuid)
  AND e.statistics_item_key = (SELECT key FROM statistics.statistics_item WHERE id = @item_id::uuid)
  -- Keys of the available selected configuration(s), resolved before the query; checked on the index's INCLUDE column.
  AND e.statistics_item_config_key = ANY (@configuration_keys::integer[])
  -- only append each following predicate when its bound/search is supplied:
  AND p.profile_name ILIKE @escaped_contains_pattern ESCAPE '\'
  AND e.duration >= @min_duration::interval
  AND e.duration <= @max_duration::interval
  AND e.speed * 3.6::double precision >= @min_speed_kmh::double precision
  AND e.speed * 3.6::double precision <= @max_speed_kmh::double precision
  -- Next only; omit for initial page:
  AND (e.time_end, e.id) < (@cursor_time::timestamptz, @cursor_id::uuid)
ORDER BY e.time_end DESC, e.id DESC
LIMIT 26;
```

Compare validated km/h bounds directly against `entry.Speed * 3.6d` in the EF
IQueryable, the same double-precision expression used for projected `SpeedKmh`.
Do not divide bounds by 3.6 or round either operand: multiply/divide floating-point
round trips can exclude an exact returned speed at an inclusive bound.
Escape name `\` → `\\`, `%` → `\%`, `_` → `\_` in that order, then surround
with `%`; parameterize the resulting pattern. Case insensitivity is PostgreSQL ILIKE
under the database collation, not an in-memory .NET comparison. Literal substring
semantics include punctuation and SQL wildcards. No lower()/unaccent() semantic change.

**Previous:** use tuple `>` and `ORDER BY e.time_end ASC, e.id ASC LIMIT 26`.
Drop the furthest lookahead row, then reverse only the retained ≤25 rows for display.
**Next/initial:** trim only the 26th bounded row. No in-memory filtering or sorting;
no Skip, offset, full-table enumeration, aggregate/best-per-profile or count.

Determine missing/opposite-side availability using bounded `SELECT EXISTS(SELECT 1
FROM ... WHERE <identical privacy/selection/optional filters> AND
(e.time_end,e.id) > (@first_time,@first_id))` for Previous, and tuple `<` the last
row for Next. The lookahead may replace the existence query for its own direction.
An empty page under concurrent mutations can use the supplied cursor as an inversion
boundary only if a bounded strict-side existence query finds eligible rows; otherwise
both cursors are null. Empty first-page results have both null. This is current-dataset
keyset navigation, not snapshot paging; no anchor-row lookup or visibility bypass.

### Mandatory UUID/EF strategy

Use Npgsql's translated row comparison:
`EF.Functions.LessThan(ValueTuple.Create(e.TimeEnd, e.Id),
ValueTuple.Create(cursor.TimeEnd.UtcDateTime, cursor.Id))` for Next,
and `EF.Functions.GreaterThan(...)` for Previous, with matching two-column ordering.
Verify generated SQL uses native timestamptz/uuid tuple comparison before acceptance.
PostgreSQL compares UUID's 16 bytes in network/canonical order; never implement this
with .NET Guid.CompareTo, ToByteArray, GUID-as-text casts, or client evaluation.
If the installed provider cannot translate this exact shape, stop and return to the
contract/query owner; do not silently switch to client-side comparison.
Anchor timestamps must originate from persisted PostgreSQL values.

### Index ownership/prerequisite

Data owner: the focused B-tree
`(facility_key, statistics_item_key, time_end DESC, id DESC) INCLUDE (statistics_item_config_key)`
(`ix_statistics_entry_facility_item_time_end_id`) serves the equality prefix, both scan
directions, one or all configurations, and the info screen latest results. Consider covering the
profile foreign key/duration/speed only on measured evidence, not as new data fields.
For name search evaluate a partial GIN trigram index on `profile_name gin_trgm_ops
WHERE is_public = TRUE` matching the exact ILIKE expression above. A plain name B-tree
does not accelerate contains. `pg_trgm`, deployment permissions, concurrent index
creation/transaction suppression, history/snapshot conventions, upgrade/rollback,
and representative EXPLAIN (ANALYZE, BUFFERS) evidence belong to Data & Migrations.
Short/broad search terms can still scan; report measured limits, not synthetic
small-fixture latency as scalability proof. Do not change query semantics or contracts
independently if an index/query incompatibility is found.

## Next owners and acceptance scenarios

Coordinator can now route API endpoint/service/client/BFF implementation, data
indexing and UI work with non-overlapping ownership from the plan. API owns shared
contracts and transports; Data owns DbContext indexing/migrations; UI consumes these
types without redefining them. New NSwag operations are generated from the specification.

The Statistics OpenAPI specification ([specs/statistics.yaml](specs/statistics.yaml)) is edited by hand, and the
NSwag client source under the client project's `obj/` is generated from it. Do not hand-edit generated files.

Tester owns regressions: shared query/DTO JSON round trips; day durations and exact
milliseconds; malformed/negative/reversed/nonfinite bounds; duplicate/unknown keys;
partial/invalid cursor/direction and PostgreSQL microsecond precision; literal
wildcard name search; anonymous/public-only reads and unchanged admin authorization;
Simple/Multi and explicit unavailable discovery without results; selection mismatches;
25/26 boundaries and equal-timestamp native UUID order; Previous/Next round trips and
deleted/private anchors; no identifiers; current privacy and all predicates/limits in
SQL. Also verify both transports forward all units/cancellation and preserve URL state.
For results selection, verify Simple and Multi fetch only selected definitions/items,
deduplicate identical endpoints, perform no name lookups, and ignore unrelated
definitions and unrelated failing dependencies. Cover missing/invalid selected item,
parent and endpoints, missing/different facilities, malformed/failed selected membership
responses and logging. Full discovery's names/unavailable behavior must remain unchanged.
Update captured SQL assertions to expect multiplication by double-precision 3.6
in both inclusive speed predicates, in the row projection and in filtered side-existence
queries, with km/h bound parameters (no pre-divided m/s bounds). Seed stored speeds
computed as `250d / 19.1d` and `250d / 10.449d`; obtain each returned `SpeedKmh`,
round-trip it through query formatting/parsing, and verify inclusion at the exact
maximum and minimum respectively (and both equal bounds). All optional predicates,
sort, keyset tuples, limits and privacy checks must still execute in PostgreSQL.
Server transport dependency timeouts (cancellation without caller cancellation) map
to explicit 503; caller cancellation continues to propagate unchanged. Include both
cases, and empty legacy IDs/nonpositive Multi repetitions, in regression coverage.
PostgreSQL translation/order/index/query-plan checks, runtime UI navigation and full
regression validation remain later gates, not claims of the API/service compile checks.

## Sport filter on all-facility lists

`GET /api/statistics/best-results`, `GET /api/statistics/activity` and the all-facility
`GET /api/statistics/public/lap-totals` take an optional `sport` (a Facilities `SportType` name, docs/multi-sport-plan.md
"Default sport per host"). Without a facility, best results and lap totals keep only the visible facilities currently in
that sport, and activity counts only sessions ridden in it. With a facility the sport is ignored, because the facility's
own sport wins. An unknown sport returns 400, and 503 is returned when the facilities' sports cannot be read. The WebUI
BFF passes the same parameter through.

`best-results` with `from` and no `to` (Today) reuses its winners per `from` and facility (or visible facilities in the
sport) for `Statistics:PublicLiveTotalsCacheSeconds` (default 15; 0 disables), like activity and lap totals, so a new
day's best can take up to that long to appear. Requests with `to`, or without `from`, are computed live.
