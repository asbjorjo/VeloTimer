# Race pace API contract

What a rider can realistically expect to ride over a distance in given air, from their own recent efforts
(plan: [docs/race-pace-plan.md](../docs/race-pace-plan.md), phase 1). Owner: Module.Statistics. Times are UTC, quantities
SI, durations `TimeSpan`. Responses are `no-store` and worked out on every read; only race effort marks are stored.

## Access

`/me` reads the token's rider. `/riders/{riderId}` serves the rider themself or a coach with `rider.view` on them, and
answers 403 otherwise. A coach may also mark race efforts, which changes only what this prediction starts from. Personal
access tokens are not accepted.

## Prediction

`GET /api/statistics/me/items/{statisticsItemId}/race-pace` (`GetOwnRacePace`)
`GET /api/statistics/riders/{riderId}/items/{statisticsItemId}/race-pace` (`GetRiderRacePace`)

The item must be a fixed distance of 1,000 to 5,000 m in track cycling, else 400. An unknown item is 404.

| Parameter | Meaning |
| --- | --- |
| `start` | `Standing` or `Flying`. Left out: `Standing` when the rider has such efforts, else `Flying`. |
| `trackId` | The facility raced at, for its lap length and whether it is outdoors. Left out: `referenceFacilityId`, else, without custom air, the facility of the rider's latest effort. |
| `lapMetres` | Lap length, 100 to 1,000. Overrides the facility's, and is how a track VeloTime does not have is described. Left out: the facility's lap now, else that of the efforts ridden there (or, with no facility, of the efforts), else 250. |
| `reference*` | The race's air, exactly as in [the conditions analysis](rider-sessions-contract.md#conditions): a facility's average (here over the last 365 days) or current air, or custom values. A forecast hour is passed as `referenceAirDensity`. |
| `target` | A time in seconds (20 to 3,600) to make the schedule for instead of the expected time. |
| `include`, `exclude` | Entry IDs to use whatever the rules say, on top of the three the rules pick, and to leave out together with the results that overlap them. Repeatable, at most 20 each. |

`RacePaceDTO`:

- `NoneReason` is null when there is a prediction. Otherwise the times are null, `Splits` is empty, and it is one of
  `NoEfforts`, `AirDensity` (the race's air is unknown) or `Outdoor` (the track is outdoors, where wind decides).
  `OtherStartEfforts` then says how many of the listed efforts had the other start type. `Start` says nothing about the
  rider when `start` was left out and `Efforts` is empty: keep sending it empty.
- `Expected`, `RangeFrom`, `RangeTo`: the mean of the used efforts moved to the race's air, ± 1.28 standard deviations,
  where the deviation is the efforts' own spread but at least 1.2 % of the time.
- `AirEffectSeconds`: the expected time less the efforts' mean raw time. Negative: the race's air is faster.
- `Splits`: every lap line and the finish, for `target` or the expected time. They add up to that time exactly. When the
  distance is not a whole number of laps the last split is the part lap.
- `TargetOutsideRange`: the target is faster than `RangeFrom` or slower than `RangeTo`.
- `Efforts`: the efforts used and those passed over on the way to them. `Reason` says why one was not used: `Drafting`
  (more than 10 % of its passings within 4 s behind another transponder), `Derny`, `OtherStart`,
  `Slow` (starts like a standing effort, but less the start's cost it is more than 5 % slower than the rider's best flying
  effort, as a warm-up is), `AirDensity`,
  `Outdoor`, `Incomplete` (passings missing) or `Excluded`. Nothing says who was ahead. Of those passed over, a session
  gives only its fastest and at most 20 are listed; left-out, included and raced ones always are.

Efforts are the rider's valid results for the item in the last 90 days, one per session, the best three once moved to the
race's air. All of them are considered, however many faster ones are passed over. Marked race efforts come first and count
for 12 months; the drafting and slowness rules do not apply to them.

## Race efforts

`GET /api/statistics/me/items/{statisticsItemId}/race-efforts` (`ListOwnRaceEfforts`)
`GET /api/statistics/riders/{riderId}/items/{statisticsItemId}/race-efforts` (`ListRiderRaceEfforts`)

`RaceEffortsDTO`: the best result of each session of the last 12 months, newest first and at most 400, to find races in. A
session with a marked result lists that one instead, with `Race` true. 404 for an unknown item.

`PUT` and `DELETE /api/statistics/me/items/{statisticsItemId}/race-efforts/{entryId}` (`MarkOwnRaceEffort`,
`UnmarkOwnRaceEffort`), and the same under `/riders/{riderId}` (`MarkRiderRaceEffort`, `UnmarkRiderRaceEffort`).

204, also when nothing changed; 404 when the entry is not a valid result of the rider for the item. A mark is stored by
transponder and time, not by entry ID, so it survives a recompute. Marks go when the statistics profile is deleted.
