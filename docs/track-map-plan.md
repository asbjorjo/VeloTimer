# Track layouts on a map

Owner request (2026-12-13): a facility's track layouts can carry a geographic outline, so the facility and its layouts
show on a map, and session exports (FIT/TCX downloads and Strava upload, [session-export-plan.md](session-export-plan.md))
use the same coordinates to give the activity a GPS track along the layout.

Status: plan approved 2026-12-13 (see Decisions); phase 1 (model and API) and phase 2 (admin map editor: oval, drawing, GPX/GeoJSON
import, facility pin) and phase 4 (export positions) implemented, contract in
[api/facility-layout-outline-contract.md](../api/facility-layout-outline-contract.md). Nothing here changes statistics: the outline is
presentation and export data, and the layout's segment lengths stay the only source of distances.

## Summary

- **A layout gets an outline**: one line of coordinates along the measurement line, in riding direction, starting at
  the lap line (the start of the layout's first segment). It is stored on the layout, not on a dated revision, and
  editing it never triggers a recompute.
- **Course points are placed on the outline from the segment lengths**: the outline's drawn length is scaled to the
  layout's lap length, so a point 125 m into a 250 m layout sits halfway along the line. No separate pinning of points.
- **The facility gets a location** (latitude, longitude) for its map pin, filled from the first outline's centre and
  editable.
- **Admins enter the outline on a map** in the layout editor: an oval generator for velodromes and skating ovals
  (place, turn, size from the layout length), free drawing for other circuits, and GPX/GeoJSON import.
- **Map**: MapLibre GL JS (open source) with non-commercial basemaps: Kartverket's open topographic tiles in Norway and
  OpenFreeMap (OSM) elsewhere, both without API keys; swappable for VersaTiles or a self-hosted extract by configuration.
- **Export**: each passing is placed on the outline, and records are written every second between passings at the
  sample's constant speed. FIT and TCX get positions; Strava uploads with positions drop `trainer=1`, because that flag
  hides the map. Sessions whose layout has no outline export exactly as today.

## What exists today

- `CourseLayout` (identity) has dated `CourseLayoutRevision`s with ordered `CourseSegment`s (start and end
  `CoursePoint`, `Length` in metres) and dated `FacilityLayoutAssignment`s. `Facility` has name, time zone, opening date
  and sports. Nothing has coordinates.
- The admin layout editor (`/admin/facilities/{id}/layouts/{layoutId}`) shows a schematic `TrackDiagram` (an SVG oval
  with one arc per segment). There is no map library in WebUI.
- Statistics `Sample` rows carry `CoursePointStartId`, `CoursePointEndId`, `CourseLayoutId`, `Distance` and
  `ClosedLoopDistanceMetres`; the samples DTO used by export (`RiderSessionSampleDTO`) exposes only times, distance,
  speed and the lap length.
- Export builds one `ExportActivity` (records per passing with cumulative distance and speed, laps, pauses) and writes
  FIT, TCX and the Strava upload from it. The Strava upload always sends `trainer=1`.

## Data model (Facilities)

| Change | Notes |
| --- | --- |
| `course_layout.outline` (`geography(LineString, 4326)`, nullable) | PostGIS line, WGS84, 3 to 2000 vertices, in riding direction, first vertex at the lap line. A closed layout (last segment ends where the first starts) is closed implicitly: the last vertex joins the first. An open layout (point to point) is drawn start to finish. |
| `course_layout.outline_source` (jsonb, nullable) | `Oval` with its parameters (centre, heading, straight length, bend radius) so the oval editor can reopen it, or `Drawn` / `Imported`. |
| `facility.location` (`geography(Point, 4326)`, nullable) | Map pin. Set from the first saved outline's centroid when empty; the admin can move it. |

PostGIS, decided by the owner 2026-12-13 (we are unlikely to leave PostgreSQL). The Facilities migration creates the `postgis`
extension, as Statistics already does for `pg_trgm`. `geography` measures in metres on the ellipsoid, so the database
can check the drawn length (`ST_Length`) and validity (`ST_IsValid`) itself, and later serve location queries such as
nearest facility (`ST_DWithin` with a GiST index on `facility.location`) for the apps. .NET maps the columns with
NetTopologySuite (`Npgsql.EntityFrameworkCore.PostgreSQL.NetTopologySuite`); the API keeps exchanging plain
`[lon, lat]` arrays (GeoJSON order), so clients need no geometry library.

What it takes:

- UpCloud managed PostgreSQL lists `postgis` (and `postgis_topology`, `postgis_raster`) among its
  [supported extensions](https://upcloud.com/docs/products/managed-postgresql/features/supported-extensions/). Phase 1
  confirms on dev that the migration user may create it, as it could `pg_trgm`.
- CI and the local test script switch `postgres:18-alpine` to `postgis/postgis:18-3.7-alpine`, and the AppHost uses
  the same image.
- Cloud sessions: Ubuntu's `postgresql-16-postgis-3` (PostGIS 3.4) installs next to the PG16 binaries; the npm
  embedded PG18 has no PostGIS, so spatial tests there run on PG16.
- The SQLite test hosts cannot store geography; the model maps the spatial columns only on Npgsql (as the
  `btree_gist` constraints are today) and ignores them on SQLite. Spatial behaviour is tested on PostgreSQL.

Validation: the API checks coordinates, point count and the drawn length (within 25% of the lap length of the revision
in effect now; the editor warns above 5%, because the line is scaled anyway) with `LayoutGeometry`, so SQLite test hosts
behave the same; the database check constraint `ck_course_layout_outline` enforces the point count and `ST_IsValid`.

The outline is not dated. A layout's revisions change segment lengths and points, not where the track is; scaling to
the revision's lap length keeps old and new revisions on the same line. A layout that physically moves is a new
layout.

## Placing points on the outline

For a layout revision with lap length `L` (sum of segment lengths) and an outline of drawn length `D`:

- A course point's position along the line is its cumulative distance from the lap line times `D / L`.
- A distance `d` from course point `p` maps to the line at `(pos(p) + d) mod L`, scaled. Positions between vertices
  are linear interpolation along the polyline (NetTopologySuite on a local planar projection around the facility; at track scale it matches PostGIS
  `ST_LineInterpolatePoint` on geography to millimetres).
- When a course point appears more than once in the layout, the first appearance wins, as in `TrackDiagram`.

This lives in one shared helper in `Module.Facilities.Interface` (`LayoutGeometry`), used by the WebUI editor preview,
the map views and export, so all of them agree.

## API (Facilities)

- `CourseLayoutDTO` and the course history (`FacilityCourseHistoryDTO` layouts) gain `outline` (nullable list of
  `[lon, lat]`).
- `PUT /api/facilities/facility/{facilityId}/layouts/{id}/outline` (body: outline, source; `facility.manage`): sets
  or clears the outline. No revision, no event, no recompute. Statistics and Export read outlines through the course
  history they already cache.
- `FacilityDTO` gains `latitude` and `longitude` (from `facility.location`), set or cleared with
  `PUT /api/facilities/facility/{facilityId}/location` (a separate route, so the facility form cannot wipe a pin it
  does not show).
- Updated contract: `api/facility-layout-outline-contract.md`, regenerated `api/VeloTime.Module.Facilities.Api.json`.

## Editing on a map (WebUI admin)

The layout editor gets a **Map** section next to the segment table and schematic diagram:

1. **Oval (default for track cycling and skating)**: click the map to place the centre, drag a handle to turn it so
   the straights follow the building, and set the bend radius; the straights follow from the lap length. Defaults per
   sport (250 m velodrome: bends of about 25 m radius; 400 m skating oval: about 26 m; 111.12 m short track: 8 m) are
   starting values to adjust, not standards we claim. A second handle drags the lap line around the oval.
2. **Draw**: click vertices along the circuit, drag to adjust, for road circuits, BMX and anything not oval.
3. **Import**: a GPX track or GeoJSON LineString, for example a GPS recording of an outdoor circuit; trimmed to one lap
   by picking the lap line.

The map shows the outline coloured per segment (same palette as `TrackDiagram`), course points as markers (filled when
timed), the lap line and riding direction arrows, and the drawn-length vs lap-length check. Indoor tracks are under a
roof, so the basemap shows the building rather than the track; the oval generator is the main tool there.

### Map services and library

Owner (2026-12-13): API keys are fine, but avoid commercial map services. Evaluated 2026-12-13:

**Tile sources**

| Source | Run by | Key / terms | Fit |
| --- | --- | --- | --- |
| **Kartverket topographic WMTS** (`cache.kartverket.no/v1/wmts`, layers colour and grey) | Norwegian Mapping Authority (public agency) | No key; open data, CC BY 4.0 (credit "© Kartverket"); EPSG:3857 tiles | Best detail in Norway (building footprints at street zoom), so the velodrome hall is easy to place. Norway only; raster, so no restyled dark theme (grey layer works in dark mode) |
| **OpenFreeMap** | Community project, donation funded, MIT software | No key, no usage cap; OSM attribution | Worldwide vector tiles with light and dark styles. Single maintainer; no uptime guarantee |
| **VersaTiles** (`tiles.versatiles.org`) | Open-source project (NLnet funded), donations | No key; per-IP rate limit; asks heavy users to self-host | Worldwide vector tiles; same OSM data. Its own docs say "self-host for stability" |
| **Self-hosted extract** (VersaTiles or Protomaps PMTiles file for Norway/Europe in object storage) | Us | None; ODbL attribution | Fully independent, no third party at run time. Costs storage and a yearly-ish refresh job; worth it only if the hosted options fail us |
| openstreetmap.org tiles | OSMF | Usage policy forbids relying on it for apps; may block | Not suitable |
| Norge i bilder orthophoto | Kartverket / Geovekst | Restricted (Norge digitalt licence, public bodies) | Not available to us |
| Esri, MapTiler, Mapbox, Google, Stadia | Commercial | Keys, paid tiers | Ruled out by the owner |

Kartverket caveats: its general terms say Geovekst data in the WMS and cache services at zoom 12 to 20 may not be
"copied or used otherwise" without permission, while the topographic cache itself is listed as open data under CC BY 4.0
with no conditions. Showing tiles in a web map is what the cache is for, but we should confirm with Kartverket
(post@kartverket.no) before production. Its catalogue entry also warns of performance problems during a platform
migration, which the OpenFreeMap fallback covers.

No free, non-commercial aerial imagery is detailed enough to see a track (Sentinel-2 mosaics are 10 m per pixel). For
indoor velodromes it would show a roof anyway, so the plan has no satellite layer.

**Libraries** (all open source, community governed)

| Library | For | Against |
| --- | --- | --- |
| **MapLibre GL JS** (BSD-3, MapLibre organisation) | Raster (Kartverket) and vector (OpenFreeMap, VersaTiles, self-hosted PMTiles) in one library; smooth rotate/zoom helps aligning the oval; dark vector styles | ~800 KB JS, needs WebGL |
| Leaflet 1.9 (BSD-2) | Small (~40 KB), simple, raster WMTS works out of the box | Vector tiles only through plugins; 1.9 is in maintenance while 2.0 (ESM rewrite) is still beta; no map rotation |
| OpenLayers (BSD-2) | Strongest WMTS and projection support (could use Kartverket's UTM tiles) | Largest and most verbose API; we only need Web Mercator |

**Recommendation**: MapLibre GL JS with two basemaps behind a layer switch: Kartverket topographic (default for
facilities in Norway, grey variant in dark theme) and OpenFreeMap (everywhere else, light and dark styles). Tile
sources are configuration (`Maps:Basemaps` in WebUI settings), so we can swap OpenFreeMap for VersaTiles or a
self-hosted PMTiles extract without code changes. Attribution shows on every map.

The library comes from npm (`WebUI.Mud.Client/package.json`, updated by Dependabot): the client build runs `npm ci`
when the lock file changes and copies the files it serves into `wwwroot/lib/maplibre-gl` (git-ignored), so building
WebUI needs Node.js. It is loaded only on pages with a map, through a small JS interop module (`trackmap.js`) with a `TrackMap` Razor component.

## Showing the map (WebUI)

- **Admin**: the layout editor (above), and a small map on the facility details page.
- **Public**: a facility card with a map (pin, active layout's outline) where facility info is shown, and a
  `/facilities` page with all visible facilities on one map (hidden facilities follow subscription gating).
  Implemented (phase 3) as one page: `/facilities` (Results menu) has one map with a labelled pin per visible facility
  and every active layout's outline, plus a card per facility (sport, lap length, Today and Hall of Fame links).
  "Show on map" on a card, or a click on its pin, zooms to the facility and adds its course points, direction arrows and
  lap line. One shared map rather than a map per card keeps the page to one WebGL context. The BFF read is
  `GET /api/facilities/map` (anonymous; the visible-facility rule of the pickers); the active layout is the one the
  facility runs now (course history assignments), else the one it ran last, else the next one.
- **Rider session page**: the outline with the session's laps is a natural later addition (for example coloured by
  speed); not in this plan unless the owner wants it.

## Live track map on an info screen

Built 2026-12-23 as an info screen panel (kind `trackMap`), the first consumer of the facility live stream
([live-rider-feed-plan.md](live-rider-feed-plan.md#facility-stream)).

- **Drawing**: the panel draws the outline as a flat SVG on the server (`TrackSketch`), turned so the track's long side
  is level, with the lap line and the timed points marked. There is no background map: a screen may run for weeks on a
  TV without WebGL2, the screen's content security policy stays closed, and nothing depends on a tile service. The
  outline must have been drawn in the layout editor; every layout in use that has one is shown.
- **Riders**: `display-track.js` follows `GET /bff/facilities/{facilityId}/live` and moves a dot with initials and a
  name per rider. Only riders the public stream shows appear (public profiles, live timing on).
- **Where a rider is between loops is an estimate.** Each sample says when the rider passed a loop and how fast they
  rode there; the dot moves on from that loop at that speed. When the next passing arrives the difference fades out over
  a moment, without the dot rolling backwards. A rider who is not seen at the next timed loop stops 4 s past it, fades,
  and is hidden 30 s after they were due. Times are the server's, so the TV's clock does not matter.
- **Names** keep beside their dot, outside the track if they fit, else inside. In a bunch only those that fit are
  shown, longest on track first.
- **Values under the names** (owner, 2026-12-24): the panel can show each rider's speed, latest time for one chosen item,
  and laps this session, in any combination and off by default. Speed is over the latest split. The time is the latest
  valid result on the stream, so it goes after two minutes. Laps come from the stream's `lapCount`. Several values show as
  bare numbers, so that they fit where a name does, and a key below the map, beside the number of riders, says what they are. Where a name
  fits but both lines do not, the name stands alone; the values come back once they have fitted for a moment.
- **Relay**: `FacilityLiveRelay` in WebUI holds one stream per facility and replica to the Statistics API, however many
  screens watch, and gives each new browser a snapshot. Since 2026-12-25 it is for signed-in users and for screens the
  viewer may open (`?screen={slug}`), and the Facilities map shows riders only when signed in. A stream ends when the last browser leaves. At most
  1000 streams per replica (429 above that), shared by info screens and visitors to the Facilities map, where one
  browser can hold several. A cluster whose gateway sees client addresses also limits the streams per address
  with the chart value `webui.live.maxStreamsPerAddress` (100, as a whole arena can share one address). By default there
  is no such limit, and one client could take all 1000. The gateway has no request timeout on `/bff/facilities`.
- **When there is nothing to show** the panel says why: connecting, connection lost, live timing off or unavailable at
  the facility (asked again each minute), or nobody on track. The basic (no JavaScript) screen shows the empty track.

Later, not built: this panel on a page in WebUI, a background map, choosing one layout per panel.

## Live riders on the Facilities map

Asked for by the owner 2026-12-23: the public map on `/facilities` shows who is on track now, as dots without names.

- **When**: a track shows its riders once its longer side covers 150 pixels on the map, at about zoom 15 to 16 for a
  250 m velodrome. "Show on map" zooms in further than that. The rule is the drawn size and not a fixed zoom level,
  because a long road course is easy to see from much further out.
- **What**: one plain dot per rider, all the same, with no name, initials or label. The place is the estimate the info
  screen uses, faded and hidden the same way when a rider is overdue (`trackmap-live.js` over the helpers in
  `display-track.js`).
- **Who**: riders on the public stream only (public profiles, live timing on, Website in effect). The stream the browser
  reads carries their names, as they are public; the map does not show them.
- **Streams**: one relay stream per facility in view and drawn large enough. It closes when the map moves away or zooms
  out, and while the browser tab is hidden, so visitors looking at the whole country open none.

## Export with positions (Module.Export)

- `RiderSessionSampleDTO` gains `coursePointStartId`, `coursePointEndId` and `courseLayoutId` (Statistics already stores
  them). Export reads the facility's course history (Facilities client, cached) for outlines and revision lengths.
- `ExportRecord` gains optional `Latitude`/`Longitude`. The builder writes, per moving sample, records every second from
  the start point at the sample's constant speed, plus one at each passing (so laps and speeds stay exact). The
  cumulative distance field stays the sample distance, not the GPS length.
- Pauses (track exits) get no positions; the timer stop/start events stay as today.
- A session gets positions only when every moving sample resolves to an outline; otherwise none (no half-mapped
  tracks).
- FIT: `position_lat`/`position_long` in semicircles on record messages, start position on the lap and session
  messages. TCX: `Position` on each `Trackpoint`. Size: a three-hour session is about 11,000 records, well under
  Strava's limits.
- Strava: with positions, upload without `trainer=1` (it hides the map, per Strava's indoor activity docs and API
  community reports); without, keep `trainer=1`. FIT sub-sport stays track cycling (not indoor or virtual). Strava may
  recompute distance from GPS for rides; the line is scaled to the layout length so both agree within metres, which we
  check on dev before release.
- Privacy: the position is the facility's, which the activity name already gives. Strava privacy zones still apply.

## Phases

1. **Model and API**: PostGIS extension, outline and facility location columns, migration, PostGIS test image in CI,
   the test script and AppHost, `LayoutGeometry` helper with tests, outline PUT, DTOs, contract. No UI.
2. **Admin map editor**: MapLibre from npm, `TrackMap` component, oval generator, drawing, import, facility pin.
   Screenshots for review.
3. **Public map**: facility card map and `/facilities` map page.
4. **Export positions**: samples DTO fields, builder interpolation, FIT/TCX positions, Strava `trainer` switch,
   verification upload on dev.

Phase 4 depends on 1 only, so it can run beside 2 and 3 once outlines can be set through the API.

## Decisions

The owner accepted every recommendation on 2026-12-13, and chose PostGIS the same day:

1. **Editor**: the oval generator is the main tool, with free drawing and GPX/GeoJSON import for other shapes.
2. **Map**: MapLibre GL JS with Kartverket topographic tiles in Norway and OpenFreeMap elsewhere; no satellite layer;
   self-host an extract only if the hosted tiles let us down.
3. **Outline**: undated, on the layout identity.
4. **Facility pin**: stored explicitly (`facility.location`), filled from the first outline, editable.
5. **Public map**: facility card and a `/facilities` map page.
6. **Export**: positions on for everyone when the layout has an outline; no rider setting.
7. **Strava**: uploads with positions drop `trainer=1` so the map shows.
8. **Storage**: PostGIS geography columns.
