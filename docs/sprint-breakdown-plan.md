# Sprint breakdown (200 m training analysis)

## Status

Plan, 2026-12-18. Owner answered the [questions](#owner-decisions) the same day; the plan follows the answers.
Mirrored as a Claude Doc for review.

## Ask

Riders and coaches training the flying 200 m want to see, for each effort:

1. the lap leading into the effort,
2. the entry speed from the finish line to the 200 m mark,
3. 200 m mark → Green,
4. 200 m mark → 100 m mark (the first 100 m),
5. the final 100 m (100 m mark → finish), with the drop-off from the first 100 m,

and the trend in drop-off over time.

At Sola Arena (metres after the finish line): Finish 0, 200m 50, Green 110, 100m 150, Red 235, lap 250. A 200 m result
runs 200m → Finish and passes Green, 100m and Red on the way.

## What exists

- Every passing of a loop is already a sample (`statistics.sample`: start/end course point, duration, distance,
  speed, session). So all the timings above are already stored; nothing new needs to be derived at recompute.
- Simple configurations have display-only `IntermediateCoursePointIds` (PR #424). `IntermediateTimes` reads the
  samples inside a result at read time and returns the elapsed time at each configured point. With Green and 100m
  configured on the 200 m, items 3 and 4 are already on the session page as intermediate times.
- The Sessions page has a per-item trend (best result in each of the latest 100 sessions, `.../session-bests`).
- Coaches see a rider's sessions through the `/riders/{riderId}/...` routes with the same DTOs.

Missing: anything before the result's start (lead-in lap, entry segment), the final segment, speeds per segment, the
drop-off, and a drop-off trend.

## Design

### Breakdown switch on Simple configurations

A new display-only `Breakdown` switch on Simple configurations ("Show sprint breakdown" in the configuration editor),
stored like `IntermediateCoursePointIds`: not versioned, never part of derivation, so turning it on needs no
recompute and applies to every past result. The drop-off needs at least one intermediate point, so the editor asks
for one when the switch is on.

### Breakdown of one result (read time)

`SprintBreakdown` in `Module.Statistics.Api` (next to `IntermediateTimes`, sharing its sample read) computes, from the
result's riding session samples:

| Field | Definition (200 m at Sola) |
| --- | --- |
| `LeadIn` | The finish-to-finish lap before the entry segment: the samples back from where `Entry` begins to the previous passing of that point, one closed loop of the layout (Finish → Finish, 250 m). Duration and speed. |
| `Entry` | The sample ending at the result's start (Finish → 200m, 50 m). Duration and speed. |
| `Segments` | Every sample inside the result in order (200m → Green, Green → 100m, 100m → Red, Red → Finish): points, distance, duration, speed. |
| `FirstPart` | Start → the drop-off point (200m → 100m). Elapsed time and average speed. |
| `FinalPart` | Drop-off point → finish (100m → Finish). Time and average speed. |
| `DropOff` | Speed lost in the final part, as a fraction of the first part's speed: `1 − v_final / v_first`. Positive means slower. Also the time difference when both parts have the same distance. |

The drop-off point is the configuration's last intermediate point (100m when Green and 100m are configured).
Cumulative times at each intermediate point stay as today (`Intermediates`), so "200m → Green" is the elapsed time at
Green.

Each part is null when its samples are missing, do not join end to start, or include a pause of
`SessionBuilder.MovingPause` (2 min) or longer; a lead-in without an entry segment or that starts before the session is null too.

Units follow the repository rule: durations as `TimeSpan`, distances in metres, speeds in m/s, drop-off as a
fraction. The WebUI formats them by the viewer's settings.

### API

- `RiderSessionEntryDTO` gains `Breakdown` (null unless the configuration's switch is on), on both the rider and the
  coach session entry routes.
- New trend: `GET /me/items/{statisticsItemId}/drop-off` and `GET /riders/{riderId}/items/{statisticsItemId}/drop-off`,
  latest 100 sessions oldest first. Per session: start time, number of efforts with a drop-off, the median drop-off,
  the drop-off and time of the session's fastest valid effort, and the median entry speed. Efforts are the valid
  results of configurations with the switch on, at most 500 per call (most recent first, like `IntermediateTimes`).
- `api/VeloTime.Module.Statistics.Api.json`, the NSwag client and the BFF routes regenerate/forward as usual.

Read time, not stored: one bounded query for the entries and one for their samples, read from the existing
`(transponder, facility, time_end, time_start)` index. If the trend proves slow on prod, a later change can store the
breakdown per entry at recompute.

### WebUI

- Session detail, entries table: for an item whose results carry a breakdown, rows expand to show the lead-in lap,
  entry speed, a segment strip (each segment's time and speed, coloured faster/slower than the effort's average) and
  the final 100 m with its drop-off. Phones get the same as a stacked list.
- Sessions page (`/me/sessions`, `/coach/riders/{id}/sessions`): when the chosen trend item has a breakdown, a
  "Drop-off" chart under the existing trend: median drop-off per session, plus the fastest effort's drop-off, with
  entry speed as an optional second series.
- Admin → Statistics configuration editor: the switch, with a hint that drop-off uses the last intermediate point.
- Strings in both `SharedResource` files; a What's new item.

### Longer efforts (owner ask 2026-12-18, continuation)

The switch is also allowed on Multi configurations (1000 m, 3000 m, 4000 m as lap repetitions). Their breakdown adds:

- `Laps`: every closed loop of the effort from its start point (time, speed), for a lap-time chart.
- `FirstPart` / `FinalPart`: split at the lap boundary nearest half the distance when the configuration (or its Simple
  parent) has no intermediate points; with intermediate points the last one still splits.
- `Fade`: the slowest lap after the first against the fastest lap after the first (a standing start's first lap is
  always slow), and the spread of lap times.
- Lead-in lap and entry as for sprints; both are empty for a standing start.
- `Segments` stay available, but the WebUI shows laps instead of the segment strip when there are more than two laps.

### Drill-down to passings (owner ask 2026-12-18, continuation)

Every result on the session page, with or without the switch, opens to its passing pairs (the samples inside it): from
and to point, when, time since the result started, time, distance, speed. Point names come from the facility's course
layout detail. Owner 2026-12-19: the page no longer reads every sample up front. Statistics returns the sets, their speed
lines and the flying efforts (`sessions/{id}/sets`), and the page reads one set's samples (`samples?from&to`) when the
set is opened, kept for the page's life; a result that started before its set reads its own range. Owner 2026-12-19: a
Multi result (laps of a parent item) opens first to its parts (`entries/{id}/parts`, each with intermediate times),
and each part opens to its passings.

### Not in scope

Live page and info screens (could show the breakdown later), personal bests page, exports.

## Owner decisions

Confirmed 2026-12-18:

1. **Lead-in lap**: the finish-to-finish lap before the entry segment (not the lap ending at the 200 m mark).
2. **Drop-off measure**: speed lost in the final 100 m as a percentage of the first 100 m, plus the time difference.
3. **Trend points**: per session, the median drop-off of all efforts plus the fastest effort's drop-off. Owner
   2026-12-19: the rider sets the slowest effort time that counts as a sprint (`maxSeconds`, applied to the 200 m time,
   kept per rider and item on their device), so rolling laps stay out. Each session gets an equal share of the 500 breakdowns
   (its fastest efforts, so cool-down laps stay out of the median), and the switch needs an intermediate point.
   Owner 2026-12-19: there is no easy lead-in to a meaningful effort, so a lead-in lap counts only up to twice the effort's
   own time; samples are read two minutes (the longest entry segment) plus twice the effort time back. The trend never shows
   the lead-in, so it reads only the two minutes for the entry segment.
4. **Who sees it**: the rider and their coaches (as sessions today), no public view.
5. **Switch**: opt-in per Simple configuration (on for the 200 m at Sola).

## Phases

1. **API**: config switch (additive migration, no recompute), `SprintBreakdown`, `Breakdown` on session entries,
   admin editor switch, OpenAPI/client, tests on PostgreSQL 18. Done.
2. **Session page**: breakdown rows, localization, What's new. Done.
3. **Trend**: drop-off endpoints and the Sessions page chart for sprints. Completes the sprint part. Done.

Continuation, after the owner has reviewed and tested the sprint part (owner 2026-12-18):

4. **Drill-down to passings** for every result, with sets from Statistics and samples read per set. Done.
5. **Longer efforts**: switch on Multi configurations, laps, half-distance split, fade, lap-time chart.

Deploy: Statistics migration before the API (additive column). No recompute.

## Data note

Segment names and distances come from the facility's course points. Where a loop was physically moved without
remapping (Sola's Green loop acting as the 200 m loop for a period), results from that time show the old point names
and distances; correcting that is a Facilities data fix, not part of this work.

## Acceptance criteria

- A 200 m result at Sola with the switch on shows lead-in lap, entry speed, 200m → Green, 200m → 100m, final 100 m and
  drop-off; each part is empty, not wrong, when a passing is missing.
- Turning the switch on or off changes past results without a recompute.
- The rider and their coaches see the same breakdown and trend; other users get 403 as for sessions.
- The drop-off trend shows up to 100 sessions and stays bounded in query cost.
