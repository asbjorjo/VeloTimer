# Derny-paced times

Owner request (2026-12-05): facility admins specify the transponder on a derny; when it is seen on track, all times
are marked, excluded from the Hall of Fame, and can be filtered from record displays (an info screen option). Laps
still count toward lap totals; only timed results are affected. Contract: [api/statistics-derny-contract.md](../api/statistics-derny-contract.md).

## Decisions

- **"Seen on track"** is a period from a derny passing to its last passing before a gap longer than two minutes
  (`Statistics:Recompute:DernyGap`). A derny lap takes 15-25 s, so two minutes without a passing means it left the
  track; the 1 hour session gap would join separate derny blocks and the unpaced riding between them.
- **Overlap** marks an entry: any part of `[TimeStart, TimeEnd]` inside a period at the same facility, ends
  included. A rider who starts a lap as the derny arrives, or finishes one as it leaves, is paced.
- **Statistics owns the derny list** (`statistics.derny_transponder`, per facility, undated). Statistics derives the
  marks and needs the list in every recompute; keeping it there avoids a new message and topology rule. Facility
  admins (`facility.manage`) change it; it applies to all history.
- **Stored flag, not a read-time join.** `statistics_entry.derny_paced` keeps the Hall of Fame and leaderboard probes
  on their existing indexes (a residual `NOT derny_paced` filter), and lap totals (the trigger-kept rollups) are
  untouched.

## Replay safety

Marks are derived in the recompute (docs/replay-safe-statistics-plan.md) and stay order-independent:

1. The derny's own recompute derives its periods (`statistics.derny_presence`, identity transponder, facility and
   start) from its sessions at facilities where it is a derny, and diff-applies them in the same transaction.
2. Every period that appears, disappears or moves its end queues a facility-scoped range request over the changed
   span (only `[old end, new end]` when a derny rides on, so each derny passing re-marks only the riders seen since
   its previous one). The range request inherits the most urgent cause (live passing, else configuration, else
   replay).
3. A rider's recompute marks its entries against the stored periods of other dernies at its facilities plus its own
   freshly derived ones.

Whichever recompute commits first, the other side is queued after it, so the final marks do not depend on arrival
order. Adding or removing a derny queues the transponder's whole history, which re-derives its periods and queues
the facility over each changed one.

## Deploy

The Statistics migration adds `derny_paced` (default false, no table rewrite) and two small tables. No backfill:
nothing is paced until an admin marks a derny.
