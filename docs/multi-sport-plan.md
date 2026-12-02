# Multi-sport support per facility

Status: approved plan, not implemented. Decisions confirmed by the owner on 2026-11-29.

## Summary

Add a **sport profile** to each facility, held as dated assignments in Facilities like layouts are today, and let Statistics, the WebUI and Profiles read sport-specific behaviour from it instead of hard-coding cycling. The timing core (passings, transponders, layouts, distance rules, dated config, recompute) is already sport-neutral; what is cycling-shaped is a thin layer of defaults, labels and units around it.

- **Scope:** velodrome cycling (today), long-track and short-track speed skating, inline speed skating, indoor and outdoor running tracks, and other closed cycling courses (criterium circuits, BMX, MTB loops). One sport per facility at any instant, as a deliberate limitation. Indoor speed skating on a 400 m oval is the next sport after track cycling.
- **What a sport profile sets:** display vocabulary (lap, rider, session), the primary result metric (speed or pace), a default session gap, the seeded statistics items, and which transponder types are expected.
- **What stays as is:** layouts, timing points, passings, sessions and entries keep their shapes. Thresholds stay durations. Backend stays SI and UTC.
- **Alpha stance:** no compatibility layer. Existing facilities get the `TrackCycling` profile in a migration; anything derived is recomputed.

## What is cycling-specific today

Most of v2 is already neutral; the cycling assumptions sit in defaults, seed data and UI text. Surveyed on `v2` at 2.1.0-alpha.69.

| Area | Today | Sport-specific? | Where |
| --- | --- | --- | --- |
| Facility | `Id`, `Name`, layouts. No sport, no timezone, no surface | Missing field | `Module.Facilities/Model/Facility.cs` |
| Course layouts | Dated revisions and assignments; segments in metres; closed loops wrap, open courses are symmetric | Neutral. Works for any loop or straight | `CourseLayout.cs`, `CourseDistanceRules.cs` |
| Timing points | Named course points mapped to decoder loops over dated intervals | Neutral | `CoursePointTimingAssociation.cs`, `TimingPoint.cs` |
| Statistics items | Name, distance (Fixed or CourseLayout), min/max duration; Simple and Multi configs, required points | Neutral model, cycling seed: the bootstrap creates one `Lap` item for Sola Arena | `StatisticsItem.cs`, `Bootstrap/Worker.cs` |
| Thresholds | Stored as durations; UI lets admins enter speed or duration | Neutral storage; speed-only entry suits cycling and skating, not running | `StatisticsThresholdEditor.razor` |
| Session gap | One global option, 30 minutes | Yes. Runners and skaters rest differently; one value for all facilities | `StatisticsRecomputeService.cs` (`Statistics:Recompute:SessionGap`) |
| Riding session | `statistics.riding_session`, `RidingSession` | Name only | `RidingSession.cs` |
| Units | Backend m and m/s; display prefs km/h, mph, m/s per user | Partly: no pace (min/km, min/mile) and no per-sport default | `Profiles/Model/DisplayPreference.cs` |
| Public results | Default selection looks up the item named `Lap`; Hall of Fame aliases "lap"/"laps"; ranking by speed | Yes: name lookup and wording | `HallOfFameDTO.cs`, `Results.razor` |
| UI labels | "Lap", "rider", "Show global lap rankings", "MyLaps X2 transponder code" | Yes, and "X2" is wrong since #146 | `SharedResource*.resx` |
| Transponders | `TransponderType` is chip hardware (`MylapsProChip` only); `TimingSystem` is descriptive (X2, P3) | Hardware list is short; not sport-bound | `TransponderType.cs`, `Agent.Interface/TransponderTypes.cs` |
| Sessions grouping | Per (transponder, facility) | Neutral, but assumes one sport per facility at a time | `SessionBuilder.cs` |

## Proposed model

A facility gets dated **sport assignments**, each pointing at a **sport profile**: a code-defined sport type plus a small set of per-facility settings. Facilities owns both and publishes changes; Statistics keeps its own dated copy, as it already does for layouts.

### Sport type (code)

A closed enum in `Module.Facilities.Interface`, so behaviour can switch on it and translations exist for each value:

`TrackCycling`, `RoadCircuitCycling`, `Bmx`, `MountainBike`, `LongTrackSkating`, `ShortTrackSkating`, `InlineSkating`, `Running`, `Other`.

Each type carries code defaults (no database row): participant noun (rider, skater, runner), session noun, primary metric (`Speed` or `Pace`), default session gap, and suggested seed items.

| Sport type | Participant | Primary metric | Default session gap | Seed items |
| --- | --- | --- | --- | --- |
| TrackCycling | rider | speed | 30 min | Lap, 200 m flying, 1 km, 4 km |
| RoadCircuitCycling | rider | speed | 30 min | Lap |
| Bmx, MountainBike | rider | lap time | 20 min | Lap |
| LongTrackSkating | skater | lap time | 20 min | Lap (400 m), 500 m, 1000 m, 1500 m |
| ShortTrackSkating | skater | lap time | 20 min | Lap (111.12 m), 500 m |
| InlineSkating | skater | speed | 20 min | Lap, 1 km |
| Running | runner | pace | 15 min | Lap (400 m), 1 km, 5 km |
| Other | participant | speed | 30 min | Lap |

The numbers above are first guesses, to be tuned per sport when each sport is added (skating in phase 4).

### Facility sport assignment (database)

`facilities.facility_sport_assignment`: `Id`, `FacilityId`, `SportType`, `ValidFromUtc`, `ValidToUtc`, plus optional overrides: `SessionGap`, `PrimaryMetric`. Half-open UTC intervals, never overlapping per facility, edited by split/close like `FacilityLayoutAssignment`. Unset overrides fall back to the sport type's defaults.

- One sport per facility per instant, and assignments never overlap. This is a firm limitation, not a later extension: a venue that runs two sports at the same time is out of scope. A venue with two separate tracks can still be set up as two facilities.
- `Facility` gains no column; the current sport is read from the open-ended assignment, the same pattern as `Installation.Facility`.
- A new message `FacilitySportChangedV1` (facility, affected interval) goes through the Facilities outbox. Statistics stores it in its facility course history and queues a `Configuration` recompute for that facility and interval.

### Why facility, not layout or installation

The ask is per facility, and the facility is already the grouping unit for sessions, results and admin pages. Putting sport on layouts would let one facility mix sports, but sessions group by facility, so a skater and a cyclist on the same chip would still share sessions. Facility-level keeps one rule: a passing's sport is the sport of its facility at the passing's time.

## Effects on configuration

Most configuration needs no new shape; the sport only changes defaults, seeds and validation hints.

- **Course layouts.** No change to geometry or distance rules. For alpha the inner-lane distance is used; no `Lane` field (decision 3). Long-track ovals, short-track rinks and running tracks are plain closed loops.
- **Timing points.** No change. A sport may suggest point names in the layout editor ("finish", "200 m", "pursuit" for track cycling; "finish", "100 m" for skating).
- **Statistics items.** Items stay global, but gain an optional `SportType` filter: an item with a sport applies only to configurations at facilities of that sport, and the admin picker hides mismatches. Seeds are created per sport the first time a facility of that sport appears, not by the bootstrap's hard-coded `Lap`.
- **Default item.** Replace the name lookup for `Lap` with an `IsDefaultLap` flag (or a per-sport default item ID in the sport profile), so public results and Hall of Fame stop depending on English names.
- **Thresholds.** Storage stays min/max duration on item and configuration versions. The threshold editor offers speed, pace or duration depending on the facility's primary metric; conversion uses the configuration's distance, as today.
- **Units.** Backend stays metres, m/s and UTC. Add a separate `pace_unit` display preference (`min/km`, `min/mi`), used where the facility's metric is pace (decision 5). A user who never set a unit gets the sport's default; a stored preference wins.
- **Session gap.** Set per sport (decision 6) and resolved per passing from the facility's sport assignment (optional override, else sport default), replacing the global `Statistics:Recompute:SessionGap`. Keep the option only as the fallback when no assignment exists.

## Statistics recompute and replay

Sport becomes one more dated input to the recompute, handled the same way as layout and installation assignments.

1. **Facility history.** `StatisticsConfigurationHistory` already caches facility course history by facility. Add the sport assignments to that snapshot (a flat snapshot class, per the cache-serializer lesson from #172), keyed and invalidated by the same tag.
2. **Session building.** `SessionBuilder.Sessions` takes a gap resolver `(facilityId, time) -> TimeSpan` instead of one `TimeSpan`. A session uses the gap in effect at its previous passing's time, so the result is deterministic for any replay order.
3. **Sport boundary splits sessions.** If a facility's sport changes inside a session, the session ends at the boundary. This keeps every session, sample and entry under exactly one sport.
4. **Sessions record their sport.** `RidingSession` is renamed `ActivitySession` (table `statistics.activity_session`) and gains `SportType`, derived, never edited. Entries inherit it through `SessionId`; public queries filter on it without joining Facilities. Session IDs stay UUIDv5 over the first passing, so the rename does not change IDs.
5. **Change triggers.** `FacilitySportChangedV1` queues a `RecomputeReason.Configuration` request for that facility (all transponders, via the installations assigned to it) over the changed interval. A gap override change does the same.
6. **Item sport filter.** A configuration whose item's sport differs from its facility's sport at an entry's end time yields no entry; the rejection is counted as `SportMismatch`, like other derivation rejections, rather than stored as an invalid entry.
7. **Rollout.** One migration adds the table, seeds `TrackCycling` (unbounded) for every facility, renames the session table, and queues a full recompute if passing facts exist, the same as #175. No dual paths.

Replay (agent store and source) needs no change: it replays passings, and the recompute decides sport from facility history.

## Transponders and decoders

Transponder types stay about hardware and are not bound to a sport. A rider who also skates keeps one chip and one ownership record; sport comes from where the chip was read.

- **Today:** `TransponderType.MylapsProChip` only; X2 and P3 decoders both read it (#139, #146). That already covers MYLAPS-timed velodromes, ice rinks and inline tracks, including the planned 400 m indoor oval (P3).
- **Possible later additions,** each a new `TransponderType` value, an agent `TransponderTypes` constant, a factory branch and a display-code rule: MYLAPS ProChip Flex and ProChip Smart (if they report different IDs from ProChip; to confirm), MYLAPS BibTag (running, disposable), and RFID UHF tags from other vendors for running.
- **Disposable tags** (bib tags, mass-start events) are out of scope for now (decision 9).
- **Decoders:** `TimingSystem` stays descriptive. A new decoder family means a new external agent, not a Timing change.
- **Sport hint:** the sport profile lists expected transponder types, used only for warnings in the installation editor ("this facility is Running, but its installation reports only ProChip"). It never rejects passings.
- **Fix regardless:** the UI string "MyLaps X2 transponder code" should read "MYLAPS ProChip code".

## UI and API

The WebUI picks vocabulary and metric from the facility's current sport; nothing else in the page structure changes.

- **Facilities API.** `FacilityDTO` gains `CurrentSport` (type plus effective settings). New admin endpoints list, create, split and close sport assignments, mirroring the layout assignment endpoints. Public facility reads expose only the current sport.
- **Admin: facility details.** A "Sport" card with a dated history table and an editor that previews which interval will be recomputed. Seeding the sport's default items is an explicit button, not automatic.
- **Admin: statistics definitions.** Item editor gets an optional sport filter; the configuration picker shows the facility's sport and hides items for other sports. Threshold editor switches between speed, pace and duration by primary metric.
- **Public results and Hall of Fame.** Group by sport when more than one sport has facilities; rank by duration (fastest time) for every sport, showing speed or pace per the facility's metric. Ranking by speed and by time is the same order for one fixed distance, so no query change.
- **Labels.** Replace hard-coded "Lap", "rider" and "riding" strings with sport-keyed resources (`Participant.TrackCycling` = "Rider" / "Rytter", `Participant.LongTrackSkating` = "Skater" / "Skøyteløper", `Participant.Running` = "Runner" / "Løper"). Generic pages (profile, transponders) use neutral words: "athlete" / "utøver", "session".
- **Profiles.** Add a separate `pace_unit` preference (`min/km`, `min/mi`) next to `speed_unit`.
- **Sessions UI** (the rider sessions plan): keep `/sessions` and `/me/sessions`, add the sport column and sport-aware labels, and rename "rider sessions" to "sessions".

## Phased rollout

Each phase is a PR into `v2` that leaves the system working for track cycling. Phases 3 and 4 can run in parallel after phase 2.

1. **Phase 0: docs.** This plan.
2. **Phase 1: sport model in Facilities.** `SportType` enum, `facility_sport_assignment` table seeded with `TrackCycling`, admin endpoints, `FacilitySportChangedV1` through the outbox, infra topology update (velotime-infra dev patch overrides chart topology, so both change together). Requirement tests land skipped with the phases that fix them.
3. **Phase 2: Statistics consumes sport.** Sport history in the facility snapshot, per-facility session gap, sport boundary splits, `activity_session` rename with `SportType`, `SportMismatch` rejection, item sport filter, default item flag replacing the `Lap` name lookup. Migration queues a full recompute.
4. **Phase 3: UI and units.** Sport card and editor on facility details, sport-aware threshold editor, `pace_unit` in Profiles, sport-keyed labels in both resource files, public results grouped by sport, fix the X2 transponder label.
5. **Phase 4: seeds and the second sport.** Per-sport seed items and a dev-cluster `LongTrackSkating` facility (400 m indoor oval, P3 decoder, ProChip), exercised end to end with the dummy agent. Skating seed items, session gap and thresholds are tuned here.
6. **Phase 5 (later, separate plan): new transponder hardware.** Additional `TransponderType` values and agents, only when a facility needs them. Not needed for the skating oval.

Deploy note: run the topology job before restarting services in phases 1 and 2, as with earlier message changes.

## Decisions

All questions were answered by the owner on 2026-11-29.

1. **Second sport.** Indoor speed skating on a 400 m indoor oval (`LongTrackSkating`), timed with a MYLAPS P3 decoder. P3 reads ProChip, so no new transponder type or agent is needed.
2. **Multi-use venues.** Not supported. One sport per facility at a time is a deliberate limitation.
3. **Lanes.** Inner-lane distance is good enough for alpha; no `Lane` field.
4. **Item scope.** Statistics items stay global with an optional sport filter.
5. **Pace preference.** A separate `pace_unit` preference, used when the facility's metric is pace.
6. **Session gap.** Set per sport, from the sport type's defaults. The facility override stays optional.
7. **Timezone.** Out of scope here; added to `Facility` later, tracked in #206.
8. **Norwegian wording.** rytter, skøyteløper, løper, and utøver for generic pages.
9. **Disposable tags.** Event timing with bib tags and mass starts is out of scope; maybe later.
