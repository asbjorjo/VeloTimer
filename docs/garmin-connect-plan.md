# Garmin Connect: merged Strava upload

## Status

Plan, 2026-12-20; owner decisions 2026-12-21 under [Decisions](#decisions). Phase 1 (device file upload) merged in #523; phase 2 (merged export) in progress. VeloTime is approved for the
Garmin Connect Developer Program (Starter tier). This builds on
[session-export-plan.md](session-export-plan.md) (Strava export, auto-export) and the calibration method in
[sensor-speed-calibration-plan.md](sensor-speed-calibration-plan.md) (PR #488, closed unmerged), and takes the place of
that plan's option C for Garmin.

## Ask

When a rider has connected Garmin Connect and finishes a track session, Garmin pushes the activity to VeloTime.
VeloTime merges the device data (power, heart rate, cadence, wheel speed, temperature) with its own timing (passings,
laps, exact distances) and uploads one activity to Strava. With Garmin connected, the Garmin push triggers the
auto-export, not the "session closed plus ten minutes" schedule.

## What Garmin gives us

Public facts only. Garmin's partner documentation (Activity API, OAuth 2.0 PKCE) is confidential, so endpoint details,
limits and lifetimes are kept in the project's private notes, not in this repository.

- **Tier.** VeloTime has Starter: free, push only, no historical data, a limited number of connected users (about
  1,000 reported). Enterprise (paid) adds ping/pull and backfill. No backfill matches Export's "no silent backfill" rule.
- **Auth.** OAuth 2.0 with PKCE and a client secret (server side only). Access tokens are short-lived and refresh tokens
  expire if unused for a few months, so Export refreshes Garmin connections in the background, not only on use as for
  Strava. The rider grants the activity export permission; a disconnect in VeloTime must also remove the registration
  at Garmin.
- **Push notifications** per summary type, each a batch for one or more users:
  - `activities`: summary (type such as `TRACK_CYCLING`, start, duration, distance, averages, device name).
  - `activityDetails`: summary plus samples at up to 1 Hz (speed, distance, heart rate, power, cadence, temperature).
  - `activityFiles`: a short-lived, single-use link to the original FIT file. Export stores the file right after the
    one download and falls back to the pushed `activityDetails` samples if it fails.
  - `manuallyUpdatedActivities`, `deregistrations` and `userPermissionsChange`.
  - Pushes are retried for days if not acknowledged; the endpoint stores the raw body and answers 200 before any
    processing. Pushes are not signed: the webhook accepts only Garmin's published address ranges and a secret path.
- **When.** Garmin pushes when the device syncs: right away from an Edge or watch on the phone's Bluetooth, hours
  later if the rider syncs at home. VeloTime can't ask for an activity on Starter (no pull), so a missed push is lost.

### Terms that shape the design (Garmin Connect Developer Program Agreement)

- **Sending Garmin data to Strava.** The agreement bars making the API or its data available to third parties without
  Garmin's written approval (5.2(o)), and the application asks for every third party that processes Garmin data.
  Uploading a merged activity to Strava at the rider's request is a transfer of Garmin data to a third party. **Get
  Garmin's written OK for "rider-initiated upload of merged activities to Strava (and later intervals.icu)" before
  phase 3.** Garmin itself syncs to Strava, so this is likely fine, but it has to be on record.
- **Attribution.** Any display or distribution of Garmin device data to others carries Garmin attribution under the
  Garmin API Brand Guidelines (6.4), including derived data. The Strava description and the session page say, for
  example, "Heart rate and power: Garmin Edge 840", in the guidelines' exact form.
- **No distortion** of the data's meaning (5.1(b), 5.2(a)). Calibrated speed is our derived value next to the
  rider's own power and heart rate, which are passed through unchanged.
- **AI.** No training on Garmin data; any AI processing needs an AI transparency statement and explicit consent.
  Keep Garmin data out of any assistant feature, as with Strava data.
- **Retention.** Keep personal data no longer than the purpose needs, delete on the rider's request. Activities that
  match no track session are deleted (see below).
- Garmin can change fees or end the program on 30 days' notice, so Garmin stays an optional source: everything keeps
  working from timing data alone.

## Flow

```text
Edge/watch ─sync─▶ Garmin Connect ─push─▶ Export API /webhooks/garmin/{secret}/{type}
                                              │ store raw notification, 200 at once
                                              ▼
                                       Garmin intake worker
                     1. cycling activity? overlaps a riding session of this rider (±10 min)?
                        no session yet → keep up to 24 h for late passings, then delete
                     2. fetch FIT via callbackURL (token, within the day)
                     3. POST FIT to Statistics → device recording (calibrated, pinned to passings)
                                              ▼
                       auto-export on? → merged upload now (Garmin trigger), not at ClosesAt
                                              ▼
                     Strava upload (existing queue, rate limits, out-of-date rules)
```

### Matching

- Only cycling types (track cycling, indoor cycling, cycling, virtual excluded) and only activities that overlap one
  of the rider's riding sessions at a VeloTime facility. Statistics answers with a service read of the rider's
  sessions in the activity's time range (as `velotime.export.api`).
- No session yet (agent outage, replays): the notification waits up to 24 hours and is matched when
  `RidingSessionChangedV1` reports a session in that range. After that it is deleted with its FIT. Road rides and
  everything else never get stored.
- **The export unit becomes the Garmin activity.** A session with two Garmin activities (rider stopped and started a
  new recording within the hour gap) gives two uploads, each with the passings inside its activity window. A Garmin
  activity spanning two sessions (more than an hour off the track in one recording) gives one upload covering both.
  This is what the rider sees as "a ride" on their device and on Strava.

### Merging (calibration from PR #488)

Statistics owns the device recording, so the FIT upload of #488 option 1, the Garmin import and the coach view share
one model (`statistics.device_recording`, `statistics.device_recording_data`, 1 Hz). Same steps as #488: match, find the clock
offset, scale wheel distance to the measured line, pin it to every passing, carry heart rate, cadence and power over
on the session timeline. Without a speed sensor (watch only, indoors) there is no wheel distance: timing gives
distance and speed, the device gives heart rate, power and cadence after aligning clocks on the activity start and
the first and last passings. A recording that fails the checks (scale outside 0.9 to 1.1, high residual) still
carries heart rate, power and cadence; only its speed is dropped, and the session page says why.

The merged FIT has VeloTime's laps, distance and speed (the timing system stays the source of truth) and the device's
heart rate, power, cadence and temperature at 1 Hz. The Strava description gets the Garmin attribution line.

### Timing precision

The merge never resamples the timing data onto a 1 Hz grid. Device samples are added between the passings, and every
passing keeps its exact (millisecond) time:

- VeloTime's own pages and the stored recording keep passings exact; the 1 Hz device samples are a separate series
  drawn against them.
- TCX writes every trackpoint with milliseconds, so passings stay exact and device seconds sit between them.
- FIT record timestamps are whole seconds by format. Lap messages keep millisecond elapsed and timer times (as today),
  so lap times stay exact; a passing's record goes on its whole second with the distance pinned at that second, so
  speed between records stays consistent. Strava shows lap times to the second anyway.

### Trigger (replaces the schedule when Garmin is connected)

- Rider has auto-export on and Garmin connected: the session watch no longer fires at `ClosesAt` + 10 minutes. It
  fires when a matched Garmin activity's recording is stored and two minutes have passed after the activity's end
  (settle time for the last passings from the agent). Usually that is within a minute or two of the rider saving the
  ride.
- **Fallback** when no Garmin activity arrives: at `ClosesAt` + a wait (6 hours) the
  session is sent as today, timing only. A Garmin activity that arrives later can't replace it (Strava has no
  replace), so it is stored for the session page and the rider can delete on Strava and **Send again**.
- Passings outside every Garmin activity of a session that got a merged upload (rider started the device late) go
  into the upload anyway when they are within 5 minutes of the activity; the rest stay unsent, and the session page
  says so.
- Recompute after sending: the existing out-of-date flag and title/description update apply unchanged.
- Manual **Send** on the session page uses the merged activity whenever a recording exists.

### Duplicates on Strava

Most Garmin users already have Garmin Connect send every activity to Strava. Then the rider gets Garmin's upload and
VeloTime's merged one. Strava's duplicate check is expected to key on the file's device and start time (to test with a merged file);
VeloTime's FIT is its own file, so both are kept. Garmin's Strava sync is all or nothing, and the Strava API can't
delete or replace an activity. Decided: when connecting Garmin, VeloTime recommends turning off Garmin's Strava sync (they lose automatic upload of
road rides); riders who keep it get two activities, which is accepted.

### Disconnect and permissions

- Disconnect in VeloTime, a `deregistrations` push or a permission change that removes activity export: tokens are
  deleted, pending notifications dropped, and Garmin-sourced recordings deleted. Activities
  already on Strava stay there (they are the rider's).
- Account deletion cascades as for Strava. The privacy page names Garmin Connect, what is stored, for how long and
  how to revoke.

## Ownership

| Piece | Owner | Why |
| --- | --- | --- |
| Garmin OAuth connection, tokens, webhook, intake, FIT fetch | Module.Export | Already holds Strava's connection, encrypted key ring, webhooks and rate limits |
| Device recording, calibration, session page data, coach read | Module.Statistics | Lives beside the riding session; re-pinned on recompute; shared with the #488 FIT upload |
| Merged FIT and Strava upload, the Garmin trigger | Module.Export | Extends the builder, writer and upload queue |
| Connect/disconnect UI, session page chart, privacy text | WebUI | Account › Security next to Strava |

New routes: Statistics `POST /api/statistics/export/riders/{riderId}/device-recordings` (service only, FIT body,
returns the calibration result) and the session export read gains the recording. No new message bus topic: Export
already consumes `RidingSessionChangedV1`, and it calls Statistics over HTTP for the recording. Infra: Garmin client ID
and secret in the vault, the webhook route through the gateway like Strava's, the webhook secret.

## Phases

Most of the work doesn't depend on Garmin: the device recording, calibration, session chart, coach view and merged
export work the same for a FIT file the rider uploads by hand (#488 option 1), and a rider's own upload is not covered
by Garmin's agreement. So the generic parts come first, and Garmin Connect plugs in as a second source once Garmin
approves the Strava upload.

0. **Check and prototype.** Read the portal docs (done 2026-12-21; details in private notes). Ask Garmin for written approval of the Strava upload. Run the calibration offline on
   FIT files from Sola sessions (#488 phase 0) and test Strava's duplicate check with a merged file.
1. **Device file upload and recording (generic).** FIT upload on the session page (and My sessions, matching several),
   Statistics `device_recording`/`device_recording_data` and calibration, session chart (speed with passing marks, heart rate
   and power), coach view with `rider.view`, delete by the rider. Source recorded per recording (`upload`, later
   `garmin`).
   Deferred, not in PR #523: upload from My sessions matching several sessions, and passing/lap marks on the charts.
   PR #523 ships the upload on the session page only (a FIT file, or the ZIP from an original export), with the charts
   on the session's time axis.
2. **Merged export (generic).** Merged FIT/TCX downloads and merged Strava upload whenever a recording exists.
   Auto-export keeps its schedule for uploaded files: a file uploaded before the session is sent goes into the
   automatic upload; one uploaded after it is merged into downloads and offers **Send again**.
3. **Garmin Connect (after Garmin's approval).** Connection on Account › Security, webhook, raw notification store,
   matching, FIT fetch, deregistration and permission handling, deletion of unmatched activities; the push trigger and
   6-hour fallback for connected riders; one upload per Garmin activity; duplicate guidance; Garmin attribution.
4. **Later.** intervals.icu.

## Phase 0 findings (2026-12-21)

Offline prototype on two of the owner's Sola sessions (fēnix 8, Garmin speed sensor gen 3, power meter, Polar strap):

| Session | Clock offset | Scale k | Lap error median / p95 | Device coverage |
| --- | --- | --- | --- | --- |
| Steady ride, 1,580 passings | -0.25 s | 1.003 | 0.5 % / 7 % | 87 % of the session, 36 gaps over 2 s |
| 200 m sprint session, 672 passings | -1.72 s | 0.976 | 2.2 % / 7 % | 32 %, long rests unrecorded |

- k changes per session with the riding line (sprints high on the banking read about 2.4 % long), so calibration is per
  recording; a per-rider circumference suggestion is dropped.
- Acceptance is per lap (runs of at least 250 m), not per loop segment: segment errors are dominated by whole wheel
  turns (about 2 m) and bend/straight line changes. In the sprint session k is 0.985 when rolling and 0.972 to 0.975 in
  efforts, so a single k leaves 2.2 % per lap; each lap is checked against a local k over its neighbouring ±2 laps.
  Accept when 0.9 ≤ k ≤ 1.1 and the median lap error against the local k is under 2 % (limit to be confirmed on re-run).
- Laps with more than 5 % error (the tail, mostly around auto-pause and stops) fall back to constant speed between
  their passings; heart rate, power and cadence are kept.
- Riders see no scale, residual or acceptance figures (owner, 2026-12-21): a failed check silently falls back to even
  pace between passings. The one rider-facing figure is **distance over the measuring line**: the local scale of
  each effort compared with the session's rolling laps, so the tyre-size error cancels (sprint session: efforts about
  1.3 % further than rolling). Shown on the session page in phase 1.
- Heart rate, power, cadence and wheel distance were present for 98 to 100 % of recorded seconds. Device
  temperature is stored and used in FIT exports only when the track has no measured temperature (owner, 2026-12-31:
  track first, device as fallback). A watch reads warm from the wrist.

## Decisions

Owner, 2026-12-21:

1. Tier: Starter (push only, no backfill).
2. Fallback: when Garmin is connected but nothing arrives, send timing only 6 hours after the session closes.
3. Strava duplicates: when connecting Garmin, recommend (politely) turning off Garmin's own Strava sync; riders who
   keep it get two activities, and that is accepted.
4. Disconnect deletes Garmin-sourced recordings.
5. One upload per Garmin activity.
6. Coaches with `rider.view` see Garmin heart rate and power (with Garmin attribution).
7. Ask Garmin in writing for approval of the Strava upload in phase 0.

## Sources

- Garmin Connect Developer Program: <https://developerportal.garmin.com/developer-programs/connect-developer-api>
- Garmin Connect Developer Program Agreement:
  <https://www8.garmin.com/en-US/GARMINCONNECTDEVELOPERPROGRAMAGREEMENT/GARMINCONNECTDEVELOPERPROGRAMAGREEMENT_EN.pdf>
- Reopened program, tiers and fees (secondary): <https://sahha.ai/blog/garmin-connect-api-reopened-fees/>,
  <https://openwearables.io/blog/garmin-connect-developer-program-reopened>
- Push types and FIT callback in practice (secondary): <https://github.com/fiddur/aurboda/issues/1785>,
  <https://github.com/antsal06/wearable-api-field-guide/blob/main/providers/garmin.md>
- Related plans: [session-export-plan.md](session-export-plan.md), PR #488 (sensor speed calibration)
