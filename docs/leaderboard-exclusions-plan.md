# Periods left off leaderboards

Owner request (2026-12-27): a derny's transponder is hard to read, so let facility admins exclude periods, with date,
time and a reason, from leaderboards. The same periods mark races, whose mass-start times should not count towards
records either. Contract:
[api/statistics-leaderboard-exclusions-contract.md](../api/statistics-leaderboard-exclusions-contract.md).

## Decisions

- **A period is kind, reason, start and end at one facility.** Kinds are Race, Derny and Other. The reason is required
  and shown to riders. Periods can be added afterwards or in advance, and changed or removed later.
- **Overlap excludes a time**, as with derny-paced times: any part of the result inside the period is enough.
- **Off every ranking:** Hall of Fame times, leaderboards (website and info screens), best results on Today and the
  best-of-day mark. There is no option to show them there.
- **Still the rider's own.** The result stays valid, laps count in lap totals, and it can be a personal best, marked
  with a badge (owner, 2026-12-27: "Just mark them"). The website's results list also shows the badge; latest results
  on an info screen mark only derny-paced times, with the derny symbol.
- **A set keeps its best counting time.** Where only a set's best is stored, an excluded or derny-paced best is stored
  together with the best one that counts, so a race that starts mid-set does not take the rider's ranked time away.
- **A Derny period also makes track cycling times derny-paced**, as if the loops had read the derny, so the info screen
  option, steady efforts and drag estimates treat them alike.
- **Precedence** when periods overlap: Race, then Derny, then Other. One badge says why; the session page lists every
  period.
- **Stored flag, not a read-time join.** `statistics_entry.leaderboard_exclusion` is part of the partial indexes the
  ranking reads probe, so a race day full of fast excluded laps does not slow a leaderboard down.
- **Admins type the facility's clock**, whatever time zone their own account shows.

## Replay safety

The recompute sets the flag from the stored periods ([replay-safe-statistics-plan.md](replay-safe-statistics-plan.md)),
so replays and late passings end with the same marks. Adding, changing or removing a period stores the change and
queues a facility-scoped recompute over the old and new range, 15 minutes wider on each side, in one transaction.
Changing only the reason queues nothing, nor does a period that has not started: its passings are marked as they
arrive.

## Limits

A period is at most 31 days, so one change never recomputes more than that, and a facility has at most 1000 periods.
A result is marked by time alone: a rider warming up on the track during a race is excluded too.

## Deploy

Four Statistics migrations: the table and column (default 0, no table rewrite), then one per rebuilt index, each built
concurrently beside the old one, swapped in by renaming both in one transaction, and the old one dropped last. They are
separate so that each fits the migration job's deadline; a run stopped anywhere leaves a valid index under the name, and
a retry cleans up. No backfill is needed: nothing changes until an admin adds a period.
