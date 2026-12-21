# Facility activity contract

The facility admin Overview ([docs/facility-admin-overview-plan.md](../docs/facility-admin-overview-plan.md)) shows how
busy a facility is: riders, sessions, distance and ride time over time, and when the track is busy. Both reads come
from `statistics.riding_session`.

## Counting

- Every session at the facility counts, **private profiles and unowned transponders included**, as numbers only (no
  names or ids are returned). This differs from the public `GET /api/statistics/activity` (public profiles only) on
  purpose: a facility admin needs the real load on the track.
- A rider is a statistics profile, or the transponder when the session has no owner.
- A session counts in the local bucket it **starts** in; a session over midnight counts on its first day.
- Buckets are local to the time zone the caller passes (the facility's IANA zone; the WebUI sends
  `FacilityDTO.TimeZone`). Weeks start on Monday, as PostgreSQL's `date_trunc`. Hours skipped by a daylight saving
  change have no bucket; a repeated hour is one bucket.
- Distances are in metres, ride time is the sum of the sessions' moving time, times are UTC instants.

## Access

Route group `/api/statistics/admin/facilities/{facilityId}/activity`, entry gate `Facility.Overview` (any
facility-scoped permission anywhere). Each read needs `facility.manage`, `timing.view` or `timing.manage` on the
facility (403 otherwise). Responses are `no-store`.

## Series

`GET /activity?bucket=hour|day|week&count=N&timeZone=Europe/Oslo[&from=…&to=…]` (`GetFacilityActivity`; defaults
`day`, 30, `Europe/Oslo`). With `from` and `to` (UTC instants, both or neither; the Overview's custom range sends the
local midnights starting the first day and the day after the last), the buckets run from the one holding `from` up to
`to` (exclusive) instead of ending now, and `count` is ignored.

Returns `FacilityActivitySeriesDTO(FacilityId, Bucket, TimeZone, Buckets, Previous, ActiveNow, LastPassingAt,
ActiveWindow, AsOfUtc)`:

- `Buckets`: the last `count` local buckets, oldest first, the last one holding now (or the dated buckets). Every bucket is listed, empty
  ones with zeros. Each is `FacilityActivityBucketDTO(Start, Riders, Sessions, DistanceMetres, RideTime)`.
- `Previous`: the `count` buckets before them, for the dashed "previous period" line.
- `ActiveNow`: distinct riders whose session at the facility ended at most `ActiveWindow` (2 minutes) before
  `AsOfUtc`. `LastPassingAt`: the latest session end at the facility, or null.

Limits (400 otherwise): `count` (or the dated buckets) 1-168 for hours, 1-92 for days, 1-60 for weeks; `to` after
`from`; `timeZone` must be an IANA id.

## Heatmap

`GET /activity/heatmap?timeZone=Europe/Oslo` with one way to give the period (`GetFacilityActivityHeatmap`):

- `from` and `to` (UTC instants, as on the series): that period, capped at now. At most 420 days (60 weeks).
- `bucket` and `count`: the series' period, from the first of the last `count` buckets up to now. Same limits as
  the series. The Overview sends the series' own period this way or with dates, so the heatmap follows the chart's
  range.
- `weeks` (1-26, default 8): the whole weeks up to today's local midnight. Kept for the release before; nothing in the
  WebUI sends it any more.

Returns `FacilityActivityHeatmapDTO(FacilityId, TimeZone, Weeks, From, To, Cells)`. `From` and `To` are the period as
UTC instants (`To` is now when capped); `Weeks` is only meaningful for the `weeks` read (the given weeks); for the
others it is the whole weeks the period spans, rounded down, and clients should use `From` and `To`. Each cell is
`FacilityActivityHeatmapCellDTO(DayOfWeek, Hour, AverageRiders)`, ISO weekday (1 = Monday) and local hour: the riders
on track in that hour (a session counts in every local hour it overlaps, each rider once per hour), summed over the
period and divided by how many times that local weekday and hour starts in it (by `weeks` for the whole-weeks read).
Only cells with riders are listed; the Overview shades the weekday hours the period never reaches (for example most of
the grid over 24 hours).

## Attention

`GET /api/statistics/admin/facilities/{facilityId}/attention?days=14` (`GetFacilityAttention`; `days` 1-30, same
access) feeds the Overview's Needs attention list. Returns `FacilityAttentionDTO(FacilityId, Days,
LowBatteryTransponders, RecomputeRequests, LastPassingAt, AsOfUtc)`:

- `LowBatteryTransponders`: transponder ids (no owners) whose latest session at the facility, ending within `days`,
  raised a low battery warning ([transponder battery warning](../docs/transponder-battery-warning.md)). A later good
  session clears it.
- `RecomputeRequests`: facility-wide recompute requests still queued for the facility (configuration changes);
  per-transponder requests are not counted.
- `LastPassingAt`: the latest session end at the facility, or null; the Overview uses it to tell whether riders were
  on track in the last hour.

## Implementation

On PostgreSQL both reads are one SQL statement each over `ix_riding_session_facility_time` (`facility_id`,
`time_end`), bounded on `time_end` below by the period's start and above by its end plus two days (the longest a
session is assumed to run), so a period far in the past reads only its own sessions. They group with `date_trunc`
and `AT TIME ZONE`; the heatmap spreads sessions over hours with `generate_series`. Other providers (SQLite test hosts) group the same rows in memory; the tests run the same
expectations on both.

## Caching

The grouped rows of both reads are reused through the module cache (HybridCache, Valkey), keyed by facility, zone,
bucket and period. Access, `ActiveNow`, `LastPassingAt` and the heatmap's averaging stay per request, so permissions
and "on track now" never come from the cache.

- A period running up to now: `Statistics:FacilityActivityCacheSeconds` (default 60 s). The heatmap keys such a period
  without its end, so it is reused for that window even though now moves.
- A period wholly in the past: `Statistics:FacilityActivityPastCacheSeconds` (default 1 h).
- Nothing evicts the rows: after a recompute, a passing replay or an agent's backlog they may be up to that old.
  0 disables reuse.

Responses stay `no-store` for browsers and the BFF.

The public busy hours ([statistics-public-patterns-contract.md](statistics-public-patterns-contract.md)) read the
same heatmap rows for the same whole-week period, so one grouping serves both.
