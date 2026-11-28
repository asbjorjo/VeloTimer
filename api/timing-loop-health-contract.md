# Timing loop health API contract

Admin-only reads for the loop health pages ([docs/loop-health-plan.md](../docs/loop-health-plan.md) §4). Every route
requires the Timing admin role (`AdministrationAuthorization.TimingPolicy`) and responds with `Cache-Control: no-store`.
Times are UTC. Noise and strength are in the decoder's own units; temperature is in kelvin and voltage in volt.
"Low" counts are the decoder's own flags; Timing applies no thresholds.

| Timing.Api | WebUI BFF | Operation |
|---|---|---|
| `GET /api/timing/admin/loop-health` | `GET /api/admin/timing/loop-health` | `GetLoopHealthOverview` |
| `GET /api/timing/admin/installations/{id}/loop-health` | `GET /api/admin/timing/installations/{id}/loop-health` | `GetLoopHealthSeries` |
| `GET /api/timing/admin/installations/{id}/loop-health/transponders` | `GET /api/admin/timing/installations/{id}/loop-health/transponders` | `GetLoopHealthTransponders` |

## Overview

`LoopHealthOverview` lists every installation and each of its timing points, including loops that never sent status.
Per loop: latest status time, noise and time-sync state, the last hour's passings and decoder-flagged low counts, and
`noiseTrend`, the mean noise of the last twelve 5-minute buckets (oldest first, null for empty buckets).

## Series

Query: `fromUtc`, `toUtc` (default: the last 24 hours), `bucket` = `auto` (default), `5m`, `1h` or `1d`, and repeated
`timingPointId` to select loops (default: all loops of the installation).

- `auto` picks 5 minutes up to 2 days, 1 hour up to 60 days, then 1 day. Buckets are aligned to the Unix epoch.
- A range longer than 400 days, `fromUtc >= toUtc`, an unknown bucket, or more than 2000 buckets returns 400.
- An unknown installation returns 404.
- Each loop lists only buckets with status samples or passings. Status values come from the 5-minute rollup and are
  null when no sample in the bucket reported them. Passing values (counts, distinct transponders, mean and 10th
  percentile strength, mean hits) are computed from `timing.passing` at query time.
- `signalToNoise` is mean strength divided by mean noise, given only when every status sample in the bucket came from an
  agent that set `NoiseSharesStrengthScale`.

## Weak transponders

Query: `fromUtc`, `toUtc` (default: the last 24 hours). Lists up to 200 transponders with at least one low-strength or
low-hits passing at the installation in the range, by `lowRatio` (share of passings with either flag), then passings.
`loops` counts the loops the transponder was read at and `weakLoops` those where it was flagged. A transponder weak
on most loops points at the chip; many transponders weak on one loop point at the loop.
