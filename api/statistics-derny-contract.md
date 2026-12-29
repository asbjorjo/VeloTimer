# Derny-paced times contract

Velodromes run derny-paced sessions, where riders follow a pacing motorbike. Facility admins mark the derny's
transponder; every time at the facility that overlaps a period the derny is on track is **derny-paced**. Design and
recompute details: [docs/derny-paced-plan.md](../docs/derny-paced-plan.md).

## Definition

- A derny transponder is on track at a facility from one of its passings there to its last passing before a gap
  longer than `Statistics:Recompute:DernyGap` (default 2 minutes; never across riding sessions). One passing alone is
  a period of one instant.
- An entry (Simple or Multi) is derny-paced when `[TimeStart, TimeEnd]` overlaps such a period at the entry's
  facility, ends included. The derny's own entries are paced too.
- Marking is undated: adding or removing a derny transponder re-marks its whole history at the facility.
- Derny-paced entries stay valid. They are left out of Hall of Fame times and can be hidden on info screens; lap
  totals (Hall of Fame `laps`, info screen lap totals, rider lap counts) still count them.
- When the loops cannot read the derny, an admin can enter the session as a `Derny` period instead, which marks its
  track cycling entries the same way ([statistics-leaderboard-exclusions-contract.md](statistics-leaderboard-exclusions-contract.md)).

## Admin API (Statistics)

Route group `/api/statistics/admin/facilities/{facilityId}/derny-transponders`, entry gate `Facilities.Admin`
(`facility.manage` anywhere); each call checks `facility.manage` on the facility (403 otherwise). Responses are
`no-store` and return `DernyTranspondersDTO(FacilityId, Transponders)`, each `DernyTransponderDTO(TransponderId,
CreatedAtUtc)`, oldest first.

| Operation | Route | Notes |
| --- | --- | --- |
| `ListDernyTransponders` | `GET` | |
| `AddDernyTransponder` | `PUT /{transponderId}` | Idempotent. At most 20 per facility (400). Queues a recompute of the transponder's whole history (`Configuration`). |
| `RemoveDernyTransponder` | `DELETE /{transponderId}` | 404 when it was not a derny there. Queues the same recompute. |

The transponder ID is Timing's transponder ID; Statistics does not check that it exists. The WebUI BFF proxies the
same routes under `/api/admin/facilities/{facilityId}/derny-transponders` and answers the list of IDs; the page is
"Transponders seen here".

## Where the mark shows

`DernyPaced` (default `false`) is on `RiderSessionEntryDTO`, `RiderPersonalResultDTO`, `PublicStatisticsResultDTO`,
`PublicLatestEntryDTO`, `PublicLeaderboardRowDTO` and `AdminStatisticsEntryDTO`, and `BestDernyPaced` on `RiderSessionItemBestDTO`. The WebUI shows a "Derny" badge,
and info screens show the derny symbol on latest results and leaderboards.
Public latest and leaderboard take `excludeDernyPaced` ([statistics-public-contract.md](statistics-public-contract.md));
info screen panels set it with `excludeDernyPaced` ([displays-contract.md](displays-contract.md)).
