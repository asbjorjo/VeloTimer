# Facility sport contract

Dated sport assignments per facility, phase 2 of [docs/multi-sport-plan.md](../docs/multi-sport-plan.md). Facilities owns
the record; Statistics starts consuming it in phase 3.

## Model

- `SportType` (string enum): `TrackCycling`, `RoadCircuitCycling`, `Bmx`, `MountainBike`, `LongTrackSkating`,
  `ShortTrackSkating`, `InlineSkating`, `Running`, `Other`.
- A facility runs one sport at any instant. Assignments are half-open UTC intervals `[validFromUtc, validToUtc)`, null
  bounds unbounded, and never overlap per facility (exclusion constraint `ex_facility_sport_assignment_interval`).
- Time no assignment covers counts as `TrackCycling` (`SportProfiles.DefaultSport`). The migration gave every existing
  facility `TrackCycling` for all time, and new facilities get the same.
- Optional overrides per assignment: `sessionGap` (1 minute to 24 hours) and `primaryMetric` (`Speed`, `LapTime`,
  `Pace`). Unset values fall back to the sport's code defaults (`SportProfiles.For`): one hour, and `LapTime` for
  skating, `Speed` otherwise.

## Routes (Facilities API)

| Route | Authorization | Response |
| --- | --- | --- |
| `GET /api/facilities/facility/{id}/sports` | `Facilities.Admin` plus `facility.manage` on the facility | `FacilitySportAssignmentDTO[]` in start order; 404 for an unknown facility |
| `PUT /api/facilities/facility/{id}/sports` | `Facilities.Admin` plus `facility.manage` on the facility | body `SetFacilitySportRequest(sport, validFromUtc, validToUtc, sessionGap?, primaryMetric?)`; 200 `SetFacilitySportResponse(changeId?, assignments)` |

`PUT` sets the sport over the interval and replaces whatever the facility had there: assignments around it are
trimmed or split, and equal neighbours are merged. There is no delete; to end a sport, set the next one from that
date. An edit that changes nothing answers with no `changeId` and publishes nothing. Errors: 400 for an empty or
reversed interval, an unknown sport or metric, or a session gap out of range; 404 for an unknown facility; 409 when a
concurrent edit won.

Reads that carry the sport:

- `FacilityDTO.currentSport` on `GET /facility`, `GET /facility/{id}`, `GET /coursepoint/{id}/facility` and the
  create and update responses: the sport at the time of the request.
- `FacilityCourseHistoryDTO.sports` on `GET /facility/{id}/course-history`: the whole sport history, for consumers that
  resolve it at event time.

## Event

`FacilitySportChangedV1(eventId, changeId, occurredAtUtc, facilityId, affectedFromUtc, affectedToUtc)` is enqueued
through the Facilities outbox in the edit's transaction, on topic `velotime-facilities` with the facility as session
id (the same session as `CourseConfigChangedV1`). The affected interval is the edited interval.

No subscription takes it yet: Statistics adds its `velotime-facilities` rule and consumer with phase 3, so until then
Service Bus drops it. The outbox keeps every dispatched payload, and phase 3 reads the sport from the course history,
so nothing is lost.
