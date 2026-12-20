# Facility layout outline contract

Map outlines for course layouts and map pins for facilities, phase 1 of
[docs/track-map-plan.md](../docs/track-map-plan.md). Facilities owns both. Neither changes distances: segment lengths
stay the only source of distances, so setting an outline or a pin creates no revision, publishes no event and triggers
no recompute.

## Model

- **Outline**: `[longitude, latitude]` pairs (WGS84, GeoJSON order) along the measurement line in riding direction,
  starting at the lap line (the start of the layout's first segment). 3 to 2000 points; consecutive points differ. For a
  closed layout (the last segment ends where the first starts) the last point joins the first, so do not repeat the
  first point. Stored as PostGIS `geography(LineString, 4326)` in `facility.course_layout.outline`, with check
  constraint `ck_course_layout_outline` (point count and `ST_IsValid`).
- **Outline source**: how the outline was made, so the editor can reopen it: `kind` `Oval`, `Drawn` or `Imported`, and
  for `Oval` the generator's `oval` parameters (`centreLongitude`, `centreLatitude`, `headingDegrees`,
  `bendRadiusMetres`, `lapLineOffsetMetres`). The oval is a stadium (two straights joined by half-circle bends) ridden
  anticlockwise; `headingDegrees` is the compass bearing of the straights, the home straight lies to the right of it, and
  `lapLineOffsetMetres` is the distance in riding direction from the middle of the home straight to the lap line.
  Stored as jsonb in `facility.course_layout.outline_source`.
- **Facility location**: the map pin, `latitude` and `longitude` in WGS84 degrees. Stored as PostGIS
  `geography(Point, 4326)` in `facility.facility.location`.
- The outline is not dated. Place course points and distances on it with `LayoutGeometry` in
  `VeloTime.Module.Facilities.Interface.Course`: a point sits at its distance from the lap line times
  drawn length / lap length, so every revision of the layout lands on the same line.

## Routes (Facilities API)

| Route | Authorization | Response |
| --- | --- | --- |
| `PUT /api/facilities/facility/{facilityId}/layouts/{id}/outline` | `Facilities.Admin` plus `facility.manage` on the facility | body `SetCourseLayoutOutlineRequest(outline?, source?)`; 200 `CourseLayoutDTO`; 404 for an unknown layout or one of another facility |
| `PUT /api/facilities/facility/{facilityId}/location` | `Facilities.Admin` plus `facility.manage` on the facility | body `SetFacilityLocationRequest(latitude?, longitude?, elevation?)` (elevation in metres, see [conditions-contract.md](conditions-contract.md)); 200 `FacilityDTO`; 404 for an unknown facility |

Outline rules:

- `outline: null` clears the outline and its source.
- 400 for a malformed outline (point count, a pair that is not `[longitude, latitude]`, out-of-range or non-finite
  coordinates, repeated consecutive points), an unknown source kind, an `Oval` source without its parameters, or oval parameters with an out-of-range centre, a bend radius that is not positive, or a non-finite heading or lap line offset.
- 400 when the drawn length (great-circle, including the closing edge of a closed layout) differs from the layout's lap
  length by more than 25%. The lap length is the sum of segment lengths of the revision in effect now, or the latest
  revision when none is. Editors should warn above 5%.
- The first outline of a facility without a pin also sets the pin to the mean of the outline's points.

Location rules: both values set the pin, both null clear it; anything else (one value, latitude outside -90..90,
longitude outside -180..180) is 400.

## Reads that carry them

- `CourseLayoutDTO.outline` and `outlineSource` on every layout read (`GET /facility/{id}/layouts`,
  `GET /layouts/{id}`, the layout create response and the outline PUT response).
- `CourseLayoutHistoryDTO.outline` in `GET /facility/{id}/course-history` and the admin layout history.
- `FacilityDTO.latitude` and `longitude` on `GET /facility`, `GET /facility/{id}`, `GET /coursepoint/{id}/facility`,
  the create and update responses and the location PUT response.

Writes invalidate the Facilities relationship caches like other layout edits. Consumers that cache the course history
(Statistics) pick up outline changes when their cache entry expires; nothing they compute depends on it.

## Operations

- The Facilities migration `AddLayoutOutlineAndFacilityLocation` creates the `postgis` extension
  (`CREATE EXTENSION IF NOT EXISTS postgis`). UpCloud managed PostgreSQL lists it as supported; the migration user must
  be allowed to create it.
- Local development and CI use `postgis/postgis:18-3.7-alpine` (AppHost, `ci.yml` integration job,
  `.claude/skills/run-tests-locally/scripts/test-with-postgres.sh`).
- SQLite test hosts keep outlines and pins as WKT text; spatial behaviour is tested on PostgreSQL.
