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

`GET /activity?bucket=hour|day|week&count=N&timeZone=Europe/Oslo` (`GetFacilityActivity`; defaults `day`, 30,
`Europe/Oslo`).

Returns `FacilityActivitySeriesDTO(FacilityId, Bucket, TimeZone, Buckets, Previous, ActiveNow, LastPassingAt,
ActiveWindow, AsOfUtc)`:

- `Buckets`: the last `count` local buckets, oldest first, the last one holding now. Every bucket is listed, empty
  ones with zeros. Each is `FacilityActivityBucketDTO(Start, Riders, Sessions, DistanceMetres, RideTime)`.
- `Previous`: the `count` buckets before them, for the dashed "previous period" line.
- `ActiveNow`: distinct riders whose session at the facility ended at most `ActiveWindow` (2 minutes) before
  `AsOfUtc`. `LastPassingAt`: the latest session end at the facility, or null.

Limits (400 otherwise): `count` 1-168 for hours, 1-92 for days, 1-60 for weeks; `timeZone` must be an IANA id.

## Heatmap

`GET /activity/heatmap?weeks=8&timeZone=Europe/Oslo` (`GetFacilityActivityHeatmap`; `weeks` 1-26).

Returns `FacilityActivityHeatmapDTO(FacilityId, TimeZone, Weeks, From, To, Cells)`. The window is the `weeks` whole
weeks up to today's local midnight (`From` and `To` are those local midnights as UTC instants), so every weekday counts
the same number of times. Each cell is `FacilityActivityHeatmapCellDTO(DayOfWeek, Hour, AverageRiders)`, ISO weekday
(1 = Monday) and local hour: the riders on track in that hour (a session counts in every local hour it overlaps, each
rider once per hour), summed over the window and divided by `weeks`. Only cells with riders are listed.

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
`time_end`), grouping with `date_trunc` and `AT TIME ZONE`; the heatmap spreads sessions over hours with
`generate_series`. Other providers (SQLite test hosts) group the same rows in memory; the tests run the same
expectations on both. No cache: only facility admins read these, and the Overview loads them once per facility or
range change.
