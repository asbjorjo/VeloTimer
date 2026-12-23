# Timing loop health API contract

Reads for the loop health pages ([docs/loop-health-plan.md](../docs/loop-health-plan.md) §4) and "Transponders seen
here". Every route responds with `Cache-Control: no-store`; access is facility-scoped (see [Access](#access) and
[api/access-contract.md](access-contract.md#facility-scope-phase-2)).
Times are UTC. Noise and strength are in the decoder's own units; temperature is in kelvin and voltage in volt.
"Low" counts are the decoder's own flags; Timing applies no thresholds.

| Timing.Api | WebUI BFF | Operation |
|---|---|---|
| `GET /api/timing/admin/loop-health` | `GET /api/admin/timing/loop-health` | `GetLoopHealthOverview` |
| `GET /api/timing/admin/installations/{id}/loop-health` | `GET /api/admin/timing/installations/{id}/loop-health` | `GetLoopHealthSeries` |
| `GET /api/timing/admin/installations/{id}/loop-health/transponders` | `GET /api/admin/timing/installations/{id}/loop-health/transponders` | `GetLoopHealthTransponders` |
| `GET /api/timing/facilities/{facilityId}/transponders-seen` | not yet routed | `ListTranspondersSeenAtFacility` |
| `GET /api/timing/admin/installations` | not yet routed | `ListManagedInstallations` |

## Access

- Loop health routes need `Timing.View` (`timing.view` or `timing.manage` on any facility). The series and weak
  transponder routes then check the installation's **current** facility and answer 403 elsewhere; unassigned and unknown
  installations need the permission on the platform (so a platform caller still gets 404 for an unknown id). The
  overview lists only installations currently at permitted facilities.
- `ListManagedInstallations` lists installations at facilities where the caller holds `timing.view` or
  `timing.manage` (every installation, including unassigned ones, for platform callers); optional `facilityId` narrows
  it. The public `GET /api/timing/installations` is unchanged.
- Installation administration (`/api/timing/admin/installations/...` and the legacy `POST`/`PUT`/`DELETE
  /api/timing/installations`) needs `Timing.Installations.Admin` and then `timing.manage` on the installation's current
  facility. Creating an installation needs the platform. A save needs `timing.manage` on the current and the new
  facility (unassigned is the platform); a save with `facilityValidFromUtc` also needs it on every facility whose
  assignment overlaps that date, since it rewrites their history. Timing points, capability refresh and passing replays
  follow the installation.
- Transponder register, ownerships, rejected passings and transponder status stay platform-only.

## Overview

`LoopHealthOverview` lists every installation and each of its timing points, including loops that never sent status.
Per loop: latest status time, noise and time-sync state, the last hour's passings and decoder-flagged low counts, and
`noiseTrend`, the mean noise of the last twelve 5-minute buckets (oldest first, null for empty buckets).

Query: `facilityId` narrows the list to installations currently at that facility. A facility the caller may not view
lists nothing (200 with no installations), the same as a facility without installations.

Per installation (for the facility admin overview, [docs/facility-admin-overview-plan.md](../docs/facility-admin-overview-plan.md)):
`facilityId`, `agentStatus` (`Pending`, `Active`, `Revoked`), `agentVersion` from the latest capability report,
`agentTokenFetchedAt` (the agent credential's last token fetch), `enrollmentCodeExpiresAt` (a live, unused enrollment
code), and the derived `health`:

| `health` | Rule |
| --- | --- |
| `Pending`, `Revoked` | the agent status |
| `Online` | `lastSeen` (moved by passings, loop status and valid atmospheric readings, in `Timing:LastSeenResolution` steps) within `Timing:AgentOnlineWindow` (default 5 min) |
| `Idle` | not online, but a token fetched within `Timing:AgentIdleWindow` (default 1 h; tokens last an hour): the agent runs, the decoder is quiet |
| `Offline` | otherwise. Agents in static mode (development) never fetch tokens, so they are offline when quiet |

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

## Transponders seen here

`GET /api/timing/facilities/{facilityId}/transponders-seen?days=7` needs `Transponders.Seen` (`transponders.view` on any
facility) and then `transponders.view` on `facilityId` (403 otherwise). `days` is 1 to 30 (default 7; anything else is
400); the window is the last `days` × 24 hours up to now.

It lists up to 500 transponders read at any timing point of an installation that was assigned to the facility **at the
passing's time**, newest `lastSeenUtc` first. `TransponderSeenDTO`:

| Field | Meaning |
|---|---|
| `transponderId`, `transponderType`, `systemId`, `displayCode`, `label` | the transponder; `displayCode` is the printed code |
| `lastSeenUtc` | the latest passing in the window |
| `passings`, `lowStrengthPassings`, `lowHitsPassings` | passings in the window and the decoder-flagged ones |
| `lastStrength`, `averageStrength` | strength of the latest passing and the window mean; null when not reported |
| `lastHits`, `averageHits` | hits of the latest passing and the window mean; null when not reported |
| `ownerUserId` | the owner at `lastSeenUtc`, or null |

`ownerUserId` is for the WebUI BFF only: it shows the owner's public profile name, or "Private rider", and never the id
or email to a timing viewer (docs/access-control-plan.md decision 4). The query is one grouped PostgreSQL statement
driven by the passing time index.
