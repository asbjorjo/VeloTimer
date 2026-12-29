# Periods left off leaderboards contract

Facility admins list periods whose times do not count on leaderboards or in records, such as races with mass starts and
derny sessions the timing loops missed. Design:
[docs/leaderboard-exclusions-plan.md](../docs/leaderboard-exclusions-plan.md).

## Definition

- A period is `[StartsAtUtc, EndsAtUtc)` at one facility, with a kind (`Race` 1, `Derny` 2, `Other` 3) and a reason.
- An entry (Simple or Multi) is excluded when any part of `[TimeStart, TimeEnd]` is inside a period at its facility.
  Where periods overlap, the entry carries the first of Race, Derny, Other.
- Excluded entries stay valid. They are left out of Hall of Fame times, public leaderboards, best results and
  `IsBestOfDay`; latest results, results lists, personal bests and lap totals keep them.
- A `Derny` period also sets `DernyPaced` on track cycling entries
  ([statistics-derny-contract.md](statistics-derny-contract.md)).

## Admin API (Statistics)

Route group `/api/statistics/admin/facilities/{facilityId}/leaderboard-exclusions`, entry gate `Facilities.Admin`
(`facility.manage` anywhere); each call checks `facility.manage` on the facility (403 otherwise). Responses are
`no-store`.

| Operation | Route | Notes |
| --- | --- | --- |
| `ListLeaderboardExclusions` | `GET` | `LeaderboardExclusionsDTO(FacilityId, Exclusions)`, latest start first. |
| `AddLeaderboardExclusion` | `POST` | Takes `SaveLeaderboardExclusionDTO(Kind, Reason, StartsAtUtc, EndsAtUtc)`, answers the stored `LeaderboardExclusionDTO`. At most 1000 per facility (400). |
| `ReplaceLeaderboardExclusion` | `PUT /{exclusionId}` | Same body and answer. 404 when the facility has no such period. |
| `RemoveLeaderboardExclusion` | `DELETE /{exclusionId}` | 204, or 404. |

The reason is required, trimmed and at most 200 characters; the start is in the years 2000 to 2100; the
end is after the start and at most 31 days later (`LeaderboardExclusionRules`). Errors are a 400 validation problem with codes per field. A change that affects ridden time
queues a facility recompute with the trigger `LeaderboardExclusion` (10); marks follow when it has run.

The WebUI BFF proxies the same operations under `/api/admin/facilities/{facilityId}/leaderboard-exclusions`; its list is
the bare array. The page is `/admin/leaderboard-exclusions`.

## Where the mark shows

`LeaderboardExclusion` (the kind, or null when the entry counts) is on `RiderSessionEntryDTO`, `RiderPersonalResultDTO`,
`PublicStatisticsResultDTO` and `AdminStatisticsEntryDTO`, and `BestLeaderboardExclusion` on `RiderSessionItemBestDTO`. The
WebUI shows a badge. The latest results of info screens (`PublicLatestEntryDTO`) do not carry the kind: they carry
`DernyPaced`, which a Derny period also sets, and mark those times with the derny symbol; race and other periods are not marked.
`RiderSessionDetailDTO.LeaderboardExclusions` lists the periods that overlap the session, earliest first, with kind, reason, start and end, so the rider reads why. The public results carry only the kind, not the reason.
