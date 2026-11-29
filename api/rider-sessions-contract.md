# Rider sessions API contract

The signed-in rider's own riding sessions (plan: [docs/rider-sessions-plan.md](../docs/rider-sessions-plan.md)).
Every route requires an authenticated user and reads the subject (`sub`, else the name identifier) from the token;
a missing or non-GUID subject returns 403. No route takes a user ID. Responses are `no-store`. Times have UTC
offsets; distances are metres, speeds metres per second, durations `TimeSpan`.

A session belongs to the transponder's owner at the session's start (`riding_session.stats_profile_user_id`, set by
the recompute). Inside a session the rider sees only entries they own, so an ownership change mid-session never
shows another rider's results. Another rider's session, or an unknown one, returns 404.

## List

`GET /api/statistics/me/sessions?facilityId&from&to&offset=0&pageSize=20` (`ListOwnRidingSessions`)

Sessions with at least one valid entry (warm-ups with samples only are left out), newest `TimeStart` first.
`from` keeps sessions ending at or after it, `to` keeps sessions starting before it. `pageSize` is 1-100;
`NextOffset` is null on the last page. Invalid paging, an empty facility ID or `from >= to` returns 400.

## Detail

`GET /api/statistics/me/sessions/{id}` (`GetOwnRidingSession`)

The summary plus one `RiderSessionItemBestDTO` per statistics item the rider has an entry for in the session:
the best valid entry (shortest duration, then earliest end, then ID), and valid and total counts. Best fields are
null when every attempt was invalid. Items sort by item distance, then name.

`IsPersonalBest` is true when the session best is also the rider's all-time best valid result for the item (same
ordering, so the first time a time was reached keeps the PB). `PreviousSessionId`, `PreviousSessionStart` and
`PreviousBestDuration` describe the rider's latest earlier owned session with a valid result for the item; they are
null when there is none.

## Entries

`GET /api/statistics/me/sessions/{id}/entries?statisticsItemId` (`ListOwnRidingSessionEntries`)

The rider's entries in the session, valid or not, ordered by end time, optionally for one item.

## Samples

`GET /api/statistics/me/sessions/{id}/samples` (`ListOwnRidingSessionSamples`)

The session's samples in start-time order, at most 5000; `Truncated` is true when there were more.

## Trend

`GET /api/statistics/me/items/{statisticsItemId}/session-bests?limit=30` (`GetOwnItemSessionTrend`)

The rider's best valid result for the item in each of their latest `limit` owned sessions (1-100), oldest first,
as `RiderItemTrendDTO`. An item the rider never rode returns an empty list; an empty item ID or a bad limit
returns 400.

## Selected items

`GET /api/statistics/me/session-items` (`GetOwnSessionItems`) returns the rider's saved selection as
`RiderSessionItemsDTO` (item IDs in display order; empty when nothing is saved, and the UI then shows every item).
`PUT /api/statistics/me/session-items` (`SaveOwnSessionItems`) replaces it. At most 50 distinct, non-empty IDs of
existing statistics items, otherwise 400. Deleting a statistics item removes it from every selection.

## Summary fields

| Field | Meaning |
| --- | --- |
| `TimeOnTrack` | First to last passing |
| `MovingTime` | Sum of sample durations, leaving out samples of 2 minutes or more |
| `DistanceMetres` | Sum of sample distances |
| `AverageSpeed` | Distance over moving time; null when moving time is zero |
| `MaxSpeed` | Fastest sample; null when the session has no samples |
| `ValidEntryCount` | Valid Simple and Multi entries in the session (all owners) |
| `Items` | Items the rider has entries for, by item distance then name |

Contracts are in `VeloTime.Module.Statistics.Interface.Data/RiderSessionDTO.cs`.
