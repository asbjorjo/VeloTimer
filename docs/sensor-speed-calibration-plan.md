# Sensor speed calibration (rider device data aligned to passings)

## Status

Research and options, 2026-12-19. No code yet. The owner's questions are under
[Open questions](#open-questions-for-the-owner); the plan follows whatever they decide.

## Ask

Some riders ride with a speed sensor (wheel or hub sensor, a power meter that reports wheel speed, or a cadence
sensor on a fixed gear) and a head unit, and the activity often ends up on Strava. Read that data and calibrate it
against the timing system's passings for the same riding session, for example to get speed detail inside a lap,
and line up heart rate, cadence and power with the timed laps.

## What the two sources give

| | Timing system (VeloTime) | Rider device |
| --- | --- | --- |
| Time | Passing time per loop, millisecond precision, decoder clock | Head unit clock (GPS or phone synced), recorded once a second at best (Garmin "smart recording" can be sparser) |
| Distance | Exact segment lengths between course points (at Sola: Finish, 200m, Green, 100m, Red, 250 m lap) on the measurement line | Wheel revolutions × the circumference the rider set (or the last GPS auto-calibration); cumulative `distance` record |
| Speed | Average per segment (3 to 5 per lap, roughly 3 s at 60 km/h) | Per second, derived from wheel revolutions; Strava's `velocity_smooth` is additionally smoothed |
| Other | Nothing | Heart rate, cadence, power, temperature; no usable GPS indoors |

Device recordings are once a second, so "sub-lap detail" means one point per second (about 17 m at 60 km/h) instead
of one per loop segment. The bigger gains are a continuous speed curve through standing starts and bends where loops
are sparse, and heart rate, cadence and power on the same timeline as the timed laps.

## Why calibration is needed

- **Circumference.** Riders type a nominal value (2096 mm for 700×23) or rely on an outdoor GPS auto-calibration;
  track tubulars and pressures differ. Errors of 1 to 3 % are common.
- **Riding line.** Timing distances are on the measurement line. A rider higher on the banking covers more ground:
  riding about 2.5 m up the slope through both bends adds roughly 10 m per 250 m lap (about 4 %, a rough estimate
  from the bend radius offset). Fitting the wheel distance to passings folds this into the scale factor, which is
  what we want: results stay on the measurement line like every other VeloTime number.
- **Clock offset.** The device clock and the decoder clock can differ by a second or more, and device timestamps are
  whole seconds.
- **Sensor quirks indoors.** Hub sensors with accelerometers (no magnet) can drop out or miscount at very high
  revolutions; magnet sensors miss counts if the magnet gap is large; head units stop recording when they think the
  rider has stopped (auto-pause); devices sometimes switch to GPS speed when the sensor drops. A fixed gear has no
  freewheel, so cadence × gear ratio × rollout gives speed, and passings can calibrate the rollout.

## Calibration method (same for every source)

1. **Match** the device activity to the riding session: the activity overlaps the session's start and end within a
   few minutes, the sport is cycling, and it is the rider's own account.
2. **Align time.** Find the clock offset δ (search ±60 s in 0.1 s steps) that best fits the device distance gained
   over each passing interval to the segment length, interpolating the device distance linearly between seconds.
3. **Scale.** Least-squares factor k over all matched intervals: track distance ≈ k × device distance. Report k and
   the residual. Reject the recording (and say why) when the residual is high, k is outside about 0.9 to 1.1, or
   too few intervals match (dropouts, auto-pause, the wrong bike).
4. **Pin to passings.** Stretch the scaled device distance piecewise so it hits the exact course distance at every
   passing. Between passings the shape comes from the wheel, the totals from the timing system. Speed is the
   derivative of the pinned distance, not the device's own speed field.
5. **Carry the rest.** Heart rate, cadence and power shift by δ onto the session timeline.

The timing system stays the source of truth: calibrated data is display and export detail. It never changes
samples, entries, Hall of Fame or info screens. A per-rider circumference suggestion (median k over recent sessions
× their set circumference) is a cheap by-product.

## Sources

### A. Strava read (`activity:read_all`)

Find the activity with `GET /athlete/activities?after=&before=` and read
`GET /activities/{id}/streams?keys=time,distance,velocity_smooth,heartrate,cadence,watts&key_by_type=true` (full
resolution by default). Strava's webhook (already subscribed for Export) announces new activities.

- **Consent.** Export's Strava connection asks for `read,activity:write` today. Reading needs `activity:read` (or
  `activity:read_all` to include "Only you" activities, which indoor sessions often are), so riders would reconnect.
- **Rate limits.** Reads are 100 per 15 minutes and 1,000 a day per app by default (200 / 2,000 overall), shared
  with upload polling. About two reads per session. Fine for today, tight with many active riders.
- **Terms (Strava API Agreement and API Policy, effective 2026-06-01).** These decide the design:
  - Strava data "may be displayed or disclosed in your Developer Application only to that user" (policy 2.3). So no
    coach view, no info screens, no squad pages, nothing shared. Strava's 2024 note still allows "coaching platforms
    focused on providing feedback to users", but feedback to the rider is not showing the rider's data to a coach.
  - No storage beyond a transient cache of at most seven days (6.2), and no storing of Strava data "or any data
    derived from Strava Data" in a persistent index (5.5). The calibrated curve and arguably k are derived data, so
    they must be computed on request from a cache that expires within seven days, and the rider's older sessions
    re-read Strava each time.
  - No AI use of Strava data or anything derived from it, including prompts, embeddings and retrieval (5.3). Keep
    it away from any future assistant feature.
  - Deletions on Strava must show within 48 hours (6.3); revoked consent means deleting the rider's Strava data
    within 30 days (7.4).
  - Data can't go back out to a third party (6.2), so a merged FIT sent back to Strava or intervals.icu is doubtful.
- Since June 2026 the app also sits in Strava's new tiers (1 athlete, 10 after self-upgrade, review beyond that).
  Export already lives with this.

Result: possible, but only as a rider-only overlay on the session page, computed live, never stored or shared.

### B. Rider uploads the device FIT file (recommended first)

The rider uploads the `.fit` from their head unit or from Garmin Connect / Wahoo / Hammerhead (all offer
"export original") on the session page, or on My sessions to match several at once. The data is the rider's own,
not Strava data, so none of the Strava limits apply.

- Stored and calibrated once; coaches with `rider.view` can see it like the rest of the session.
- Export can send a **merged activity**: VeloTime's passings and laps plus the device's heart rate, cadence and power.
  Today a rider who records on a device and also sends from VeloTime gets two Strava activities for one session; the
  merged one can replace the device upload.
- Storage is small: one row per second (about 3,600 an hour) per recording.
- Cost: a manual step for the rider. The FIT SDK is already a dependency (Garmin FIT C# SDK in Module.Export).

### C. Pull from device clouds (later, convenience)

- **Garmin Connect.** The business Activity API (FIT files) has paused new applications since spring 2026. Garmin's
  new personal API key (October 2026) is for an athlete's own account; whether a rider may hand it to a service is
  unclear.
- **Wahoo, Hammerhead, Coros** have partner APIs that need approval.
- **intervals.icu** (already the next Export target) has an API with OAuth and personal keys, and returns original
  FIT files for activities synced from Garmin/Wahoo, but not for activities it got from Strava (Strava's terms).

## Options

| Option | What riders get | Who sees it | Cost |
| --- | --- | --- | --- |
| 1. FIT upload (B) | Calibrated speed curve, HR/cadence/power on the session page, circumference suggestion, merged export | Rider, coaches | Rider uploads a file. New storage, matching, calibration, chart. |
| 2. Strava overlay (A) | Same chart, nothing stored, no merged export | Rider only | Reconnect for read scope; read budget; seven-day cache and deletion handling; terms review each Strava change |
| 3. Both | 1 first, 2 later for riders who only use Strava | Per source | Two code paths with different rules |

Recommendation: **option 1**, with C (intervals.icu, then Garmin if it reopens) as the convenient import later.
Leave the Strava read path out unless Strava clarifies that derived calibration may be kept; the terms make it the
most work for the least.

## Sketch for option 1

- **Owner.** Statistics owns the recording next to the riding session (`statistics.device_recording`: session id,
  rider id, source, device, clock offset, scale factor, residual, status; `statistics.device_sample`: session id,
  second offset, pinned distance, speed, heart rate, cadence, power). Deleted with the session; re-pinned when a
  recompute changes the session's samples. The raw FIT is not kept after parsing.
- **Routes.** `POST /api/statistics/me/riding-sessions/{id}/device-recording` (FIT upload, size cap), `DELETE` of the
  same, the session detail DTO gains an optional `DeviceRecording`; coach reads through the existing
  `/riders/{riderId}/...` routes.
- **WebUI.** Session page: upload button, a "Calibrated from your device" chart (speed over time with passing marks,
  HR/power on a second axis), the scale factor and a circumference suggestion in the rider's units.
- **Export.** When a recording exists, FIT/TCX and Strava exports include HR, cadence and power at 1 Hz on the
  pinned distance. The Strava upload is still new data from VeloTime, so the out-of-date rules stay.
- **Phases.** 0: offline prototype with a real FIT and passings from the owner, to measure k, δ and residuals on
  real sensors before building anything. 1: upload, calibrate, rider chart. 2: coach view and merged export. 3:
  intervals.icu import.

## Open questions for the owner

1. Which matters most: the speed curve inside a lap, HR/power lined up with laps, or calibrating the wheel so riders
   get good numbers when riding without timing?
2. Start with FIT upload (recommended), or is Strava read worth it despite rider-only, no-storage rules?
3. May coaches see device data (heart rate in particular) with the existing `rider.view` grant, or should it need its
   own grant?
4. Should a session with a device recording send the merged activity to Strava, and should we suggest the rider
   deletes the device's own duplicate there?
5. Can the owner share one or two FIT files from Sola sessions (with the session ids) for the phase 0 prototype? It
   tells us which sensors riders use and how big k and the residuals really are.
6. Statistics as owner of the recording, or a separate module?

## Sources

- Strava API Policy and API Agreement, effective 2026-06-01: <https://www.strava.com/legal/api_policy>,
  <https://www.strava.com/legal/api>
- Strava rate limits: <https://developers.strava.com/docs/rate-limits/>
- Strava streams reference: <https://strava.github.io/api/v3/streams>
- Strava's November 2024 note on data in third-party apps:
  <https://communityhub.strava.com/developers-api-7/api-agreement-update-how-data-appears-on-3rd-party-apps-7636>
- Summary of Strava's 2026 changes (secondary): <https://tryterra.co/blog/strava-api-changes-2026>
- Garmin developer program pause (secondary): <https://tryterra.co/blog/garmin-connect-developer-program-pause>;
  Garmin personal API (secondary): <https://the5krunner.com/2026/10/22/garmin-personal-api/>
- intervals.icu on Strava-sourced data in its API:
  <https://forum.intervals.icu/t/solved-data-misssing-through-api-strava-restrictions/108827>
- Related plans: [session-export-plan.md](session-export-plan.md), [sprint-breakdown-plan.md](sprint-breakdown-plan.md)
