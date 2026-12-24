# Gendered and age-grouped rankings

Status: implemented (Hall of Fame). Requested 2026-12-08: "Extend users' stats profile with age and gender to allow
for gendered and age grouped rankings."

## Decisions

1. **Where the data lives.** `statistics.stats_profile` gets two nullable columns, `birth_year` (integer) and
   `gender` (`Female` or `Male`, up to 16 characters). Statistics owns the rankings, so the filters stay inside one
   service and one database; no event or cross-service read is needed. Both start unset (additive migration, no
   backfill, no recompute).
2. **Date of birth (changed 2026-12-10, owner: "Fix birth year to birthday").** The profile stores the full date of
   birth in `birth_date` (`date`) instead of the year, so a later feature can mark a rider's birthday (issue #406).
   Age groups still use only its year (decision 5). Accepted from 1 January 1900 to today (UTC, with a day's grace
   for riders east of UTC). The migration sets an existing birth year to 1 January of that year; `birth_year` stays,
   unread and unwritten, for the previous release during the rollout and is dropped in the following release.
3. **Gender categories.** `Female` and `Male`, shown as Women and Men, matching competition categories. Unset riders
   appear in the open rankings only.
4. **Age groups (owner pick, 2026-12-08: "UCI style, 10-year masters").** By race age: under 17 (`u17`, 0-16),
   junior (`junior`, 17-18), under 23 (`u23`, 19-22), senior (`senior`, 23-29), then masters `30-39`, `40-49`,
   `50-59`, `60-69` and `70+`. The list lives in `RankingGroups.AgeGroups` (Statistics.Interface).
5. **Race age at the time of the ride.** UCI race age: the UTC year the result ended minus the year of birth,
   whatever the day of birth. A rider's
   2019 time at race age 39 stays in 30-39 after they turn 40; an all-time board for 40-49 shows only results ridden
   at 40-49. Lap totals in an age group count only laps ridden at that age.
6. **Privacy.** Only the rider reads or writes the values (`GET`/`PUT /api/statistics/me/ranking-profile`, BFF
   `api/me/ranking-profile`). No other route returns them, coaches and admins included. Public boards reveal only
   that a public rider is in the selected group; private profiles stay out of every board as before. The privacy
   page lists the data, and the Account → Privacy section explains its use. No consent or cookie change: nothing new
   is stored in the browser. The rider sets public or private themselves on Account → Privacy ("Public statistics",
   `GET`/`PUT /api/statistics/me/profile-visibility`, BFF `api/me/profile-visibility`); going private before the
   first lap creates the profile private. The same section edits the rider's statistics display name (added
   2026-12-11; `GET`/`PUT /api/statistics/me/profile-name`, BFF `api/me/profile-name`, rules in
   `ProfileNames`: trimmed, whitespace collapsed, 2 to 40 characters, no control or format characters, never a
   `Rider {uuid}` placeholder). `isDefault` marks the processor's placeholder; the page then suggests the account
   name, unsaved. Naming before the first lap creates the profile public with that name.
   Since 2026-12-24 WebUI does that with the account name at the first sign-in without a profile
   (`NewRiderProfile`), so the placeholder remains only for riders the processor meets first.
   Birthday flag (issue #406, added 2026-12-11): on a public rider's birthday info screens show a cake next to the
   name, never the date or the age. `ShowBirthday` on the ranking profile (Account → Privacy switch) is on by default
   (owner decision: riders opt in by entering a date of birth); see
   [statistics-public-contract.md](../api/statistics-public-contract.md#facility-info-screen-reads).
7. **Scope.** The Hall of Fame gets Gender and Age group filters (`gender`, `ageGroup` query parameters on the API,
   BFF and page URL). Info screen leaderboards and the Results page keep open rankings for now; adding the same
   filter there reuses `RankingFilter` and `RiderBest.PerRiderAsync(..., ranking:)`.

## Implementation notes

- `RankingFilter` (Statistics.Api) narrows profiles (public, gender, date of birth present). For an age group,
  `RankingFilter.RidersInGroup` turns each rider's year of birth into the UTC time they spend in the group, and the
  LIMIT 1 probes (`RiderBest`, the Hall of Fame speed probe) compare `time_end` with that window. The probe keeps its
  index order: the window comes from the outer row, never from a join inside the probe.
- The window must stay a range on `time_end` (changed 2026-12-23). The first version compared the entry's year with the
  birth year, which PostgreSQL cannot check in the speed index: it fetched the row of every lap it walked past, and the
  whole history of every rider who was never in the group. That took over 10 seconds in production. Riders who were
  never in the group since the item's first result (`statistics_entry_hour`) are now left out before the probes. On
  6 million synthetic results the lap board went from about 3 seconds to 2-4 ms.
- `RankingFilter.ProbeAsync` runs the age-group probes with sorting (2.15.1) and hash joins (2.15.2) off for their transaction. PostgreSQL does
  not know the window when it plans, and PostgreSQL 18 prices the ordered index as one descent per distinct duration.
  With timing data's coarse durations it chose to read and sort each rider's history, over 10 seconds in production.
  The same price counts again for every best entry looked up by id, so with several hundred riders in a group it also
  preferred a hash join over every entry (2 to 12 seconds on 6 million synthetic results, 4 to 20 ms without).
  Test data with random durations hides this: to reproduce it, set `n_distinct` of `duration` and `speed` to about
  20,000 with `pg_restore_attribute_stats`.
- Age-grouped lap totals sum `statistics_entry_hour` rows (one per rider-hour) whose UTC year puts the rider in the
  group, instead of every lap. Gender-only lap totals keep the all-time `statistics_entry_total` rows.
- Cached boards carry the filter in their key; saving ranking details evicts public leaderboards like a profile
  change does.
- Saving ranking details for a user without a statistics profile creates one the way the Statistics processor does
  for a new owner (public, placeholder name), so the details apply when results arrive.

## Follow-ups (not planned yet)

- Same filters on info screen leaderboard panels and the public Results page.
