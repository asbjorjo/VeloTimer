# Rider sessions plan

Riders review their own riding sessions: distance, time on track and moving time, speeds, their best result for each
statistics item, and charts over the session. Sessions are the persisted `statistics.riding_session` rows
(see [replay-safe-statistics-plan.md](replay-safe-statistics-plan.md) §3.2). The full working plan with the page
wireframe lives in the project's "Rider sessions UI plan" document; this file records what the code follows.

## Decisions (owner, 2026-11-28)

- No lap count. Pages show distance and per-item results instead.
- No warm-up sessions: riders only see sessions with at least one valid entry.
- Show both time on track (first to last passing) and moving time (pauses of 2 minutes or more left out).
  Average speed is distance over moving time.
- The rider's selected statistics items are saved per rider, not per browser.
- A session belongs to the transponder's owner at its start; inside it a rider sees only their own entries.
  Splits and totals after a mid-session handover are left out too (2026-12-23, `riding_session.owned_until`).

## Phases

1. **API and owner.** `riding_session` gains `stats_profile_user_id`, `moving_time`, `max_speed` and
   `valid_entry_count`, all set by the recompute. Rider-scoped endpoints under `/api/statistics/me/sessions`
   ([contract](../api/rider-sessions-contract.md)).
2. **List and detail pages.** `/sessions` and `/sessions/{id}` in the WebUI with BFF routes, header tiles, the
   best-per-item table, entries of the selected item, and the selected items saved per rider. The selection is
   stored in the Statistics module (`statistics.rider_session_item_preference`) rather than the Profiles display
   preferences, so it is removed with its statistics item and needs no cross-service lookup.
3. **Charts.** Speed over the session and time per item over the session (`MudChart` time series). The speed
   chart plots each sample's speed at its end in the rider's speed unit and leaves out pauses (samples of 2 minutes
   or more, the moving-time rule) and samples of invalid efforts: a sample is left out when the shortest results
   wholly covering it are all invalid (a too-fast double-read lap goes even inside a valid kilometre; valid laps
   inside an invalid longer result stay). Tables still list invalid results. The time chart plots the seconds of each valid attempt at the item chosen for the
   results table. The detail page loads the session's entries once and filters them per item.
4. **Extras.** Personal best badges, lap-time consistency, fastest flying 1 km and 500 m, a trend across sessions,
   the gap to the previous session, and CSV export.
   - The Statistics API marks each item best that is the rider's all-time best and adds the best of the previous
     session with that item; a trend endpoint lists the best per session for one item.
   - The page derives consistency (median and sample standard deviation of valid attempts) from the entries, and
     the fastest flying 500 m and 1 km from the samples: the fastest run of consecutive moving samples covering the
     distance, without crossing a pause, timed at the run's average speed. It is an estimate between timing points.
   - The list page shows the trend for one item, defaulting to the rider's first selected item.
   - The BFF serves `GET /api/me/sessions/{id}/entries.csv`: one row per result with UTC ISO 8601 times and SI
     units named in the header, so the file reads the same in every locale. Names starting with a formula
     character are prefixed with `'`.
5. **Sets.** The detail page splits a session into sets at every track exit: no passing for 2 minutes or more
   (a sample of that length, or a gap between samples), the same rule as moving time. Sets never cross sessions.
   Each set shows start, duration, the break before it, distance, average and top speed, and the best valid
   result per shown item ridden wholly inside it. The speed chart draws one series per set (up to 10 sets).
   Sets are derived on the page from the samples and are not stored; storing them would come with cross-session
   set queries.
