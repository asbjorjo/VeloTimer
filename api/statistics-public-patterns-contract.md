# Public facility patterns contract

Two anonymous Statistics reads answer "when is the track busy" and "when is the air fast" for a published facility
([docs/mcp-server-plan.md](../docs/mcp-server-plan.md), "busy tracks and fast conditions"). The MCP tools
`get_busy_hours` and `get_conditions_profile` call them; anyone else may too. Both return counts and air density only,
never names or ids.

## Common rules

- Route group `/api/statistics/public/facilities/{facilityId:guid}`, anonymous (tag `PublicFacilityPatterns`).
- A facility without the Website feature in effect answers `402` with problem code `facility.subscription_inactive`,
  like every public facility read ([statistics-public-contract.md](statistics-public-contract.md)); platform admins
  see every facility.
- `timeZone` is the facility's IANA zone (default `Europe/Oslo`; the MCP tools send `FacilityDTO.TimeZone`). An
  unknown zone is `400`. Weekdays are ISO: 1 = Monday, 7 = Sunday. Times are UTC instants, densities kg/m³.
- Responses are `no-store`. The grouped rows are reused through the facility activity cache
  (`Statistics:FacilityActivityCacheSeconds`, default 60 s, and `Statistics:FacilityActivityPastCacheSeconds`,
  default 1 h, for a period wholly in the past; see
  [statistics-facility-activity-contract.md](statistics-facility-activity-contract.md#caching)).

## Busy hours

`GET /busy-hours?weeks=8&timeZone=Europe/Oslo` (`GetPublicFacilityBusyHours`) → `PublicBusyHoursDTO`.

- The same counting as the admin heatmap (`GET /admin/facilities/{id}/activity/heatmap?weeks=N`) and the same cached
  rows: **every session counts**, private profiles and unowned transponders included (owner decision on the plan's
  question 4: riders asking "is it quiet now?" want the real load). A rider is on track in every local hour their
  session overlaps, once per hour.
- `weeks` is 4 to 26 (default 8) whole ISO weeks up to **this week's local Monday** 00:00; fewer than 4 is `400`. The
  window moves once a week, not daily, so its edges cannot date a visit to the day.
- A weekday and hour with **fewer than 3 rider-hours** in the period is left out, so no single visit (or two) can be
  read from the answer, even by comparing periods or with the public activity read.
- Each cell's average is rider-hours divided by how often its weekday and hour falls in the period (the weeks, or one
  less or more around a daylight saving change), **rounded to one decimal** (half away from zero). Cells that round to
  0 are left out; a weekday and hour that is not listed was (almost) empty.
- **Opening date:** like every public read, nothing before the facility's official start counts. When the opening
  falls inside the period, the period starts at the first local midnight at or after it and `weeks` in the answer is
  the whole weeks left. With fewer than 4 whole weeks since the opening, `hours` is empty. The opening comes from the
  facility snapshot; while no snapshot was ever read the facility gate already answers `402` to everyone but
  platform admins.
- Riders on track now are not part of this read: the MCP tool adds `ridersOnTrackNow` (the `activeNow` of the public
  `GET /api/statistics/activity`, public profiles only).

```json
{ "facilityId": "…", "timeZone": "Europe/Oslo", "weeks": 8,
  "from": "2026-10-04T22:00:00Z", "to": "2026-11-28T23:00:00Z",
  "hours": [ { "dayOfWeek": 2, "hour": 18, "averageRiders": 6.4 } ] }
```

## Conditions profile

`GET /conditions-profile?from&to&timeZone=Europe/Oslo` (`GetPublicFacilityConditionsProfile`) →
`PublicConditionsProfileDTO`.

- Read from Statistics' hourly copy of the facility's effective conditions (`statistics.facility_conditions_hour`,
  pulled from Conditions: MET forecast, Frost observations where backfilled, track sensors), hours with an air density
  only.
- The period is `from` to `to`, both rounded down to whole UTC hours (so requests in the same hour share cached rows),
  with `to` capped at now. Without `to` it ends at the start of the current UTC hour; without `from` it starts 365
  days before the end. At most 400 days; `from` at or after the end is `400`.
- `byWeekdayHour`: per local weekday and hour, the hours with a value and their mean, lowest and highest density.
- `byMonth`: the same per local calendar month.
- `fastestDays`: up to 5 local days with at least 12 hours of values, lowest mean density first (ties by date).
- `meanAirDensity`, `lowestAirDensity`, `highestAirDensity`: over the whole period; null without hours.
- `shareBelowRecentMean`: the share (0 to 1, three decimals) of the period's hours whose density was below the mean of
  the 30 days before that hour, not including the hour itself (Today and the session page include the end hour in
  their 30-day reference; the difference is one hour in 720). Hours with fewer than 24 hours of
  values before them are not compared; null when none was.
- `estimated`: true when any hour rests on typical hall values rather than a measurement.
- `environment`: `Indoor` or `Outdoor` as the latest hour reported; null without hours.
- `attribution`: the MET Norway credit (`MET Norway`, CC BY 4.0) to show wherever the values are shown; null without
  hours. The hourly copy does not record which source gave the pressure, and MET gives it unless a track sensor does,
  so every profile with values carries the credit.
- Densities are rounded to 0.0001 kg/m³.
- Times ridden are not involved, so the facility's opening date does not apply.

```json
{ "facilityId": "…", "timeZone": "Europe/Oslo", "from": "2025-11-29T12:00:00Z", "to": "2026-11-29T12:00:00Z",
  "environment": "Indoor", "hours": 8772, "estimated": true,
  "meanAirDensity": 1.1912, "lowestAirDensity": 1.1504, "highestAirDensity": 1.2377, "shareBelowRecentMean": 0.486,
  "byWeekdayHour": [ { "dayOfWeek": 1, "hour": 0, "hours": 52, "meanAirDensity": 1.1915,
                       "lowestAirDensity": 1.1561, "highestAirDensity": 1.2301 } ],
  "byMonth": [ { "year": 2026, "month": 1, "hours": 744, "meanAirDensity": 1.2001,
                 "lowestAirDensity": 1.1504, "highestAirDensity": 1.2377 } ],
  "fastestDays": [ { "date": "2026-02-11", "hours": 24, "meanAirDensity": 1.1532, "lowestAirDensity": 1.1504 } ],
  "attribution": { "text": "MET Norway", "url": "https://www.met.no/en",
                   "licenseUrl": "https://creativecommons.org/licenses/by/4.0/" } }
```
