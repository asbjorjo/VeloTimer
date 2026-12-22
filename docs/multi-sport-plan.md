# Multi-sport support per facility

Status: approved plan; phases 1 (#350), 2 (#352) and 3 (#357, #359) implemented; phase 4 in progress (4a #362, 4b #363 and 4c #365 merged; 4d dev ice oval and skating distances). Decisions confirmed by the owner on 2026-11-29; revised 2026-12-06 against `develop` after 2.3.0.

## Summary

Add a **sport profile** to each facility, held as dated assignments in Facilities like layouts are today, and let Statistics, the WebUI and Profiles read sport-specific behaviour from it instead of hard-coding cycling. The timing core (passings, transponders, layouts, distance rules, dated config, recompute) is already sport-neutral; what is cycling-shaped is a thin layer of defaults, labels and units around it.

- **Scope:** velodrome cycling (today), long-track and short-track speed skating, inline speed skating, indoor and outdoor running tracks, and other closed cycling courses (criterium circuits, BMX, MTB loops). One sport per facility at any instant, as a deliberate limitation. Indoor speed skating on a 400 m oval is the next sport after track cycling.
- **What a sport profile sets:** display vocabulary (lap, rider, session), the primary result metric (speed or pace), a default session gap, the seeded statistics items, and which transponder types are expected.
- **What stays as is:** layouts, timing points, passings, sessions and entries keep their shapes. Thresholds stay durations. Backend stays SI and UTC.
- **Alpha stance:** still no compatibility layer, but production now runs 2.3.0 with the full legacy history, so the rollout is designed to need no full recompute: existing facilities become `TrackCycling` with today's values and nothing derived changes.

## What is cycling-specific today

Re-surveyed on `develop` after 2.3.0 (2026-12-06). The core is still sport-neutral, but recent features added more cycling assumptions, mostly lookups of items by English name and fixed cycling labels. Rows marked **new** did not exist when the plan was first written.

| Area | Today | Sport-specific? | Where |
| --- | --- | --- | --- |
| Facility | `Name`, `TimeZone` (IANA, #226), `LiveTiming` switch, layouts. No sport | Missing field | `Module.Facilities/Model/Facility.cs` |
| Course layouts, timing points | Dated revisions, assignments and timing links; metres; closed loops wrap | Neutral | `CourseLayout.cs`, `CourseDistanceRules.cs` |
| Statistics items | Name, distance, min/max duration; Simple and Multi configs, `SetBestOnly` on Multi (#293) | Neutral model; bootstrap seeds Sola's Lap, 200m and 250m pursuit lines | `StatisticsItem.cs`, `Bootstrap/Worker.cs` |
| Default lap item (**new usage**) | Found by the name `Lap` via `LapDistance.DefaultItemName`, whose comment already waits for "the multi-sport default-lap flag" | Yes. Used by Hall of Fame laps, facility lap totals (Today, most laps), personal bests lap count, info screens (`NoDefaultLapItem`) | `LapDistance.cs`, `HallOfFameEndpoints.cs`, `PublicFacilityStatisticsEndpoints.cs`, `RiderPersonalBestEndpoints.cs`, `DisplayContentComposer.cs` |
| Hall of Fame categories (**new**) | Fixed list: lap, 200m, 1000m, 3000m, 4000m, laps, mapped to item names | Yes: track cycling distances | `HallOfFameDTO.cs` |
| Session gap | One global option, now 1 hour (#295); also used by the live feed | Yes, one value for every facility | `SessionBuilder.cs`, `StatisticsRecomputeService.cs`, `RiderLiveOptions.cs` |
| Derny pacing (**new**, #337) | Facility admins mark derny transponders; paced times leave the Hall of Fame | Track cycling only | `DernyTransponder.cs`, Admin → Transponders seen here |
| Riding sessions | `statistics.riding_session` with owner, moving time, session API and UI (#176, #185), per-rider item preferences | Name only, but now used widely | `RidingSession.cs`, `Pages/Sessions/` |
| Session export (**new**, #240) | FIT sport Cycling / sub-sport TrackCycling; TCX sport Biking | Yes, hard-coded | `FitActivityWriter.cs`, `TcxActivityWriter.cs` |
| Live page (**new**, #255) | Lap times with spoken callouts in the page language | Wording only | `Live.razor`, `wwwroot/live.js` |
| Info screens (**new**, Displays) | Per-facility panels: latest results, leaderboards, lap totals, speed format | Labels and default lap item | `Module.Displays`, `DisplayFormat.cs` |
| Units | Backend m and m/s; display prefs km/h, mph, m/s | No pace unit | `Profiles/Model/DisplayPreference.cs` |
| UI labels | About 48 of 3,460 English strings say rider, riders or riding | Yes | `SharedResource*.resx` |
| Transponders | `MylapsProChip` only; X2 and P3 decoders read it | Not sport-bound | `TransponderType.cs`, `Agent.Interface/TransponderTypes.cs` |

## Proposed model

A facility gets dated **sport assignments**, each pointing at a **sport profile**: a code-defined sport type plus a small set of per-facility settings. Facilities owns both and publishes changes; Statistics keeps its own dated copy, as it already does for layouts.

### Sport type (code)

A closed enum in `Module.Facilities.Interface`, so behaviour can switch on it and translations exist for each value:

`TrackCycling`, `RoadCircuitCycling`, `Bmx`, `MountainBike`, `LongTrackSkating`, `ShortTrackSkating`, `InlineSkating`, `Running`, `Other`.

Each type carries code defaults (no database row): participant noun, primary metric (`Speed` or `Pace`), default session gap, seed items with their Hall of Fame categories, whether derny pacing applies, and the export sport. Only the first two sports get real values now; the others stay in the enum with generic defaults until a facility needs them.

| Sport type | Participant (en / nb) | Metric | Session gap | Seed items and Hall of Fame categories | Derny | Export (FIT / TCX) |
| --- | --- | --- | --- | --- | --- | --- |
| TrackCycling | rider / rytter | speed | 60 min (today's value) | Lap, 200m, 250m pursuit, 1000m, 3000m, 4000m (today's list) | yes | Cycling, TrackCycling / Biking |
| LongTrackSkating | skater / skøyteløper | lap time, with speed | 60 min, tune in phase 4 | Lap (400 m), 500m, 1000m, 1500m, 3000m, 5000m | no | ice skating / Other (check the FIT SDK enum when building) |
| Other types | participant / utøver | speed | 60 min | Lap | no | Generic / Other |

Track cycling values copy what production does today, so assigning `TrackCycling` to existing facilities changes no result. Skating values are first guesses to tune with real data in phase 4.

### Facility sport assignment (database)

`facility.facility_sport_assignment`: `Id`, `FacilityId`, `SportType`, `ValidFromUtc`, `ValidToUtc`, plus optional overrides: `SessionGap`, `PrimaryMetric`. Half-open UTC intervals, never overlapping per facility, edited by split/close like `FacilityLayoutAssignment`. Unset overrides fall back to the sport type's defaults.

- One sport per facility per instant, and assignments never overlap. This is a firm limitation, not a later extension: a venue that runs two sports at the same time is out of scope. A venue with two separate tracks can still be set up as two facilities.
- `Facility` gains no column; the current sport is read from the open-ended assignment, the same pattern as `Installation.Facility`.
- A new message `FacilitySportChangedV1` (facility, affected interval) goes through the Facilities outbox. Statistics stores it in its facility course history and queues a `Configuration` recompute for that facility and interval.

### Why facility, not layout or installation

The ask is per facility, and the facility is already the grouping unit for sessions, results and admin pages. Putting sport on layouts would let one facility mix sports, but sessions group by facility, so a skater and a cyclist on the same chip would still share sessions. Facility-level keeps one rule: a passing's sport is the sport of its facility at the passing's time.

## Effects on configuration

Most configuration needs no new shape; the sport only changes defaults, seeds and validation hints.

- **Course layouts and timing points.** No change. Inner-lane distance for alpha, no `Lane` field (decision 3). A 400 m oval is a plain closed loop.
- **Statistics items.** Items stay global with an optional `SportType` filter (decision 4); the admin picker hides items for other sports.
- **Lap.** A lap is a property of the facility's active layout, not of the sport (revised 2026-12-06). The layout's lap line is the start of its first segment, which for Sola is `Finish`. The facility's lap at an instant is the Simple configuration whose start and end are that point in the layout in use then, with a `CourseLayout`-distance item, so its length follows the layout (250 m velodrome, 400 m oval). Statistics already has the dated layout geometry, so this needs no new Facilities field or message. It replaces every lookup of the item named `Lap`: Hall of Fame laps, lap totals, Today's most laps, personal bests and info screens. As built in phase 1: the Statistics API reads course histories through the shared configuration cache and takes the lap lines of every layout revision a facility has run (so all-time totals keep earlier layouts). There is one lap item and it always takes its distance from the layout (owner, 2026-12-06), so laps count their recorded distance snapshots and Fixed-distance items on a lap line are not laps; 503 when Facilities cannot answer.
- **Hall of Fame categories.** Replace the fixed category list in `HallOfFameDTO` with a `HallOfFameCategory` slug on items, listed per sport. Track cycling keeps today's slugs (lap, 200m, 1000m, 3000m, 4000m, laps), so links keep working.
- **Derny pacing.** Offered only at facilities whose sport allows it. Existing derny marks stay; at a skating facility the admin page hides the derny option.
- **Thresholds.** Storage stays min/max duration. The editor offers speed, pace or duration by the facility's primary metric.
- **Units.** Backend stays metres, m/s and UTC. A separate `pace_unit` preference (decision 5) is only needed once a pace sport arrives; skating shows lap time plus speed, so it can wait.
- **Session gap.** Per sport (decision 6), resolved from the facility's sport assignment, with an optional facility override. Both the recompute and the live feed (`RiderLiveOptions`) read it, replacing the global `Statistics:Recompute:SessionGap`.

## Statistics recompute and replay

Sport becomes one more dated input to the recompute, handled the same way as layout and installation assignments.

1. **Facility history.** Add sport assignments to the facility snapshot that `StatisticsConfigurationHistory` caches (a flat snapshot class, per #172), invalidated by the same tag.
2. **Session building.** `SessionBuilder.Sessions` takes a gap resolver `(facilityId, time) -> TimeSpan` instead of one `TimeSpan`, using the gap in effect at the previous passing, so any replay order gives the same result.
3. **Sport boundary splits sessions.** A sport change inside a session ends the session at the boundary, so every session, sample and entry has exactly one sport.
4. **Sessions record their sport.** Keep the name `RidingSession` and its table: the rename proposed in the first draft now touches the session API, UI, export and item preferences for no user-facing gain. Add a derived `SportType` column; user-facing text says "session".
5. **Change triggers.** `FacilitySportChangedV1` queues a `RecomputeReason.Configuration` request scoped to that facility and interval, using the facility-scoped recompute from #223.
6. **Item sport filter.** A configuration whose item's sport differs from the facility's sport at an entry's end yields no entry, counted as a `SportMismatch` rejection.
7. **Rollout without a full recompute.** Production now runs 2.3.0 and holds the legacy history (about 15M passings). Every existing facility becomes `TrackCycling` with today's gap, so nothing derived changes: the migration seeds the assignments and backfills `riding_session.sport_type` with `TrackCycling` in SQL instead of queuing a full recompute.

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

The WebUI picks vocabulary, metric and categories from the facility's current sport; page structure does not change.

- **Facilities API.** `FacilityDTO` and the app facility reads from #339 gain `CurrentSport`. Admin endpoints list, create, split and close sport assignments, like layout assignments.
- **Admin: facility details.** A Sport card with the dated history and an editor that previews the recompute interval. Seeding the sport's default items is an explicit button.
- **Admin: statistics definitions.** Optional sport filter and Hall of Fame category on items; the configuration picker hides other sports' items.
- **Public pages.** Hall of Fame, All results, Today and personal bests take the lap from the facility's active layout and the categories from its sport. Hall of Fame groups by sport once more than one sport has facilities.
- **Info screens.** Panels follow their facility's sport for labels and its layout for the lap; no new settings.
- **Live page.** Spoken callouts and labels use the sport's participant noun.
- **Session export.** FIT and TCX writers take the session's sport instead of hard-coded cycling values.
- **Labels.** The roughly 48 strings that say rider or riding become sport-keyed (rider, skater) or neutral ("athlete" / "utøver"), in both resource files.

## Default sport per host

Each public hostname gets a default sport, set by the gateway in a request header, so skati.me opens on skating and veloti.me on cycling from the same deployment. Requested 2026-12-06.

- **Header.** The gateway's HTTPRoute for each hostname sets `X-VeloTime-Sport: <SportType>` with a `RequestHeaderModifier` `set`, which overwrites any value a client sent. With no header, the WebUI uses `WebUI:DefaultSport` from configuration (`TrackCycling`).
- **Trust.** The header only chooses what to show first; it grants nothing. The WebUI still accepts only known `SportType` values and ignores anything else, so a forged header changes nothing but the visitor's own view.
- **WebUI.** A scoped `SiteSport` service reads the header once per request in the server and BFF, and is passed to the WebAssembly client with persisted component state, the same way display preferences are today.
- **What it changes.** Public facility lists, Today, All results and the Hall of Fame default to facilities of that sport. Labels and nouns before a facility is picked use that sport. The colour scheme follows it (an ice-skating palette on skati.me); the VeloTime name and logo stay (decision 15). A small switcher on public pages lets visitors pick the other sport, remembered per device (decision 16).
- **What it does not change.** Once a page is about one facility, that facility's sport wins. A signed-in user's home facility still opens, whatever the host. Admin pages ignore the header.
- **APIs.** Public Statistics and Facilities list endpoints gain an optional `sport` filter; the BFF fills it from `SiteSport`. Backend services never read the header themselves.
- **Infra (velotime-infra).** A route and certificate for skati.me with the header filter, the header on the existing veloti.me route, external-dns for the new name, and skati.me redirect URIs on the Keycloak clients. Sign-in cookies are per host, so a user signs in separately on each host.
- **Chart.** Hostname-to-sport pairs live in chart values next to the existing hostnames, so the header filter and hostname list stay in one place.

## Phased rollout

Five phases, each a PR into `develop` that leaves track cycling working unchanged. Phase 1 can land on its own value: it removes the name lookups even before a second sport exists.

1. **Phase 0: docs.** This plan.
2. **Phase 1: lap and categories, no sport yet.** Resolve each facility's lap from its active layout's lap line (start of the first segment) instead of the item name `Lap`, add a `HallOfFameCategory` slug on statistics items (set on Sola's items by a migration), and move Hall of Fame, lap totals, personal bests and info screens onto both. No sport model; a pure refactor with no visible change apart from a Hall of Fame category field in the item editor. Any slug an item carries is a Hall of Fame category; the page keeps today's tabs until categories are listed per sport (phase 3).
3. **Phase 2: sport model in Facilities.** `SportType`, `facility_sport_assignment` seeded `TrackCycling`, admin endpoints, `CurrentSport` on facility reads, sports in the course history, `FacilitySportChangedV1` through the outbox. As built: `PUT .../sports` sets a sport over an interval (there is no delete; time no assignment covers counts as `TrackCycling`), and the subscription rule waits for its consumer in phase 3. Contract: [api/facility-sport-contract.md](../api/facility-sport-contract.md).
4. **Phase 3: Statistics consumes sport.** The Statistics `velotime-facilities` rule for `FacilitySportChangedV1` (topology, chart values and the velotime-infra dev patch) with its consumer, sport in the facility snapshot, per-sport session gap for recompute and live feed, sport boundary splits, `riding_session.sport_type` (SQL backfill), item sport filter, categories listed per sport, derny gated by sport. As built in two PRs: (a) sessions and recompute: `riding_session.sport_type` and `session_gap` (column defaults are the backfill), `Statistics:Recompute:SessionGap` and `Statistics:Live:SessionGap` removed (the live session stays open for its own stored gap), the recompute cluster widens to the longest gap of the facilities it reaches, derny pacing only where the sport's profile allows it (track cycling); (b) item sport filter and categories per sport: `statistics_item.sport` (null for every sport; not dated, so a change queues an all-history recompute), sessions in another sport derive no entries for the item (each completion counts as a sport-mismatch rejection), Hall of Fame categories unique per sport (`ux_statistics_item_sport_hall_of_fame_category`, nulls not distinct), `GET /api/statistics/hall-of-fame/categories` per sport, and a `sport` parameter on the Hall of Fame that picks the sport's item and, across facilities, compares only those currently in that sport. The admin item editor has the sport field; the public page moves onto the per-sport categories in phase 4.
5. **Phase 4: UI, export and the skating facility.** Sport card and editors, sport-keyed labels, live callouts, export sport mapping, the per-host default sport (header, SiteSport, sport filters, skati.me route in infra), then a dev `LongTrackSkating` facility (400 m oval, P3, ProChip) driven by the dummy agent to tune skating items, gap and thresholds. As built in parts: (a) the facility Sport card on the admin facility page (history, set a sport and optional session gap over an interval through the BFF) and Hall of Fame tabs from the facility's sport categories; (b) the export sport (FIT/TCX from `RiderSessionSummaryDTO.Sport`), participant words (rider, skater, runner, athlete) on Today and on info screens from the facility's sport, neutral wording on the Live page, and Live callouts defaulting to the full time where lap time comes first; account-wide wording waits for the per-host sport; (c) the per-host default sport: `SiteSport` resolves the visit's sport from the `velotime-sport` cookie (the switcher's pick, kept until the browser closes), then the gateway's `X-VeloTime-Sport` header, then `WebUI:DefaultSport`; public facility pickers, Today, All results and the Hall of Fame default to that sport's facilities, the all-facility best results, activity and lap totals take a `sport` filter, account pages use skating words on a skating site (`{key}_Skating` strings), the theme switches to the ice palette (`data-vt-sport="skating"`), and the webui chart's `sportHosts` adds one HTTPRoute per sport host that sets the header; the infra route, certificate, DNS and Keycloak redirects follow in velotime-infra; (d) the dev skating facility: Bootstrap seeds installation `p3-oval-dev` (MyLaps P3, loops `oval-0`..`oval-3` 100 m apart), facility "Dev Ice Oval" in `LongTrackSkating` for all time with a 400 m layout, and the shared Lap item finish to finish on it; the dummy agent drives it with `Dummy:Profile=Skating` (`VELOTIME_AGENT=p3-oval-dev`), five skaters lapping in 30 s and up on their own transponders. Skating distances are distance windows: a Fixed item whose distance is its start-to-end path plus whole laps of the closed loop is measured back over unbroken samples from each finish (500 m = 100 m plus one lap on the 400 m oval), with no entry until the whole distance is skated in the session; other Fixed items keep the newest departure. Bootstrap seeds 500, 1000, 1500, 3000 and 5000 m as `LongTrackSkating` items with their own Hall of Fame categories.
6. **Later, only when needed:** `pace_unit` for a pace sport, and new transponder hardware (separate plan). Neither is needed for the skating oval.

Deploy note: run the topology job before restarting services in phase 3, as with earlier message changes.

## Decisions

All questions were answered by the owner on 2026-11-29.

1. **Second sport.** Indoor speed skating on a 400 m indoor oval (`LongTrackSkating`), timed with a MYLAPS P3 decoder. P3 reads ProChip, so no new transponder type or agent is needed.
2. **Multi-use venues.** Not supported. One sport per facility at a time is a deliberate limitation.
3. **Lanes.** Inner-lane distance is good enough for alpha; no `Lane` field.
4. **Item scope.** Statistics items stay global with an optional sport filter.
5. **Pace preference.** A separate `pace_unit` preference, used when the facility's metric is pace.
6. **Session gap.** Set per sport, from the sport type's defaults. The facility override stays optional.
7. **Timezone.** Done: facilities have an IANA time zone since #226 (closes #206).
8. **Norwegian wording.** rytter, skøyteløper, løper, and utøver for generic pages.
9. **Disposable tags.** Event timing with bib tags and mass starts is out of scope; maybe later.

## Decisions (2026-12-06)

Answered by the owner on 2026-12-06; numbering continues from the first round.

10. **Session name.** Keep `RidingSession` and its table; add `SportType` and change only user-facing text.
11. **Phase 1 first.** Yes: layout-derived lap and Hall of Fame categories before any sport model. The lap comes from the active layout, not a per-sport flag (owner, 2026-12-06).
12. **Skating Hall of Fame categories.** Lap, 500m, 1000m, 1500m, 3000m, 5000m and laps, as proposed; revisit with real data.
13. **Skating headline metric.** Lap time first, speed beside it.
14. **Derny at skating facilities.** Not a thing for skating: hidden and ignored there.
15. **Branding.** Keep the VeloTime name everywhere; the colour scheme follows the host's sport (an ice-skating palette on skati.me).
16. **Sport switcher.** A small switcher on public pages, remembered per device.
