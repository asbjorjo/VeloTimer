# Device recording API contract

A rider's own device recording (a FIT file from a head unit or watch) lined up with VeloTime's passings
(plan: [docs/garmin-connect-plan.md](../docs/garmin-connect-plan.md), phase 1; method:
[docs/sensor-speed-calibration-plan.md](../docs/sensor-speed-calibration-plan.md)). Owner: Module.Statistics.
Times are UTC with offsets, distances metres, speeds metres per second, power watts, heart rate beats per minute,
cadence revolutions per minute, temperature kelvin. Responses are `no-store`.

## Model

A recording belongs to the rider (`stats_profile_user_id`), not to a riding session: session IDs change when a
recompute merges or splits sessions, so a recording is found by its stored records inside the session being read (a
recording spanning a session it has no records in, such as a file covering the sessions before and after it and
stopped during it, is not on that session). Only the
part of the file that overlaps the rider's riding sessions (plus 10 minutes either side) is stored; the rest of the
file, and the file itself, are discarded after parsing.

- `statistics.device_recording`: `id`, `user_id`, `source` (`upload`; later `garmin`), `device_name` (e.g. "Garmin
  fenix 8", from the FIT `file_id`/`device_info`), `time_start`, `time_end` (UTC, the stored part), `uploaded_at`,
  `content_hash` (SHA-256 of the FIT file; the same file twice for the same rider updates the existing recording).
- `statistics.device_recording_data`: the recorded seconds of one recording as one row (`recording_id`, primary key and
  FK with cascade delete), read and written whole. An array per quantity with one element per record in time order:
  `time_start` (UTC, whole seconds) and `time_deltas` (seconds since the previous record, 0 for the first),
  `distance_deltas` (the device's cumulative wheel distance as the change in centimetres since the previous record that
  has one), `speed` (millimetres per second), `heart_rate`, `power`, `cadence`,
  `temperature` (hundredths of a kelvin; null for recordings stored before it was kept). An element is null where the record has
  no value, and the whole array where no record has one. The integers hold FIT's own resolution; they are an encoding
  inside the table, and everything read from it is in SI units. `revision` goes up with every write, so two uploads
  adding to the same recording never overwrite each other. PostgreSQL compresses the arrays to about 7 bytes a record
  (about 50 KB for two hours), against about 150 for the row per second (`device_sample`) of the first version.
  Records inside a session are picked out in memory: `time_start`/`time_end` of the recording narrow the query, no SQL
  looks inside the arrays.

`statistics.device_sample` is gone. 2.15.0 copied it to `device_recording_data` and left it in place for the release
before, which still used it during that rollout. 2.16.0 (migration `DropDeviceSample`) runs the same copy
(`DeviceRecordingDataCopyV1`) once more, for what the old pods stored after the first one, and drops the table:

- The second copy replaces a recording when `device_sample` has more records of it. Where old and new pods both added
  different records to the same recording, the smaller addition needs the file uploaded again.
- It then sets `computed_at` of every `session_power` row to 1970, so the sweep works the [power bests](#power-bests) out
  again with the records the copy brought. Until then the earlier bests are shown.

- `statistics.session_power`: the [power bests](#power-bests) of one riding session: `session_id` (primary key, no FK),
  `user_id`, `time_start`, `time_end` (the session's window they were worked out for), `computed_at`, and the arrays
  `durations` (seconds), `watts` and `starts`, empty when no power falls inside the session.

Calibration and pinning are not stored: they run on read against the session's current samples, so a recompute never
leaves a recording stale. Only the power bests per session are stored, and kept up to date as described there.

## Calibration (on read)

Per recording and session, as in the phase 0 prototype:

1. Moving intervals: consecutive session samples shorter than the sport's moving pause (2 minutes).
2. Clock offset δ: search ±60 s in 0.1 s steps, then 0.01 s around the best step, minimising the relative residual of
   track distance ≈ k × device distance gained over each interval (device distance interpolated linearly between its
   seconds; device gaps over 5 s give no value).
3. Laps: runs of consecutive intervals of at least one lap length (98 %). Each lap's error is measured against a local
   k fitted over the lap and its two neighbours on each side.
4. **Speed accepted** when 0.9 ≤ k ≤ 1.1, the median lap error is under 2 % (a constant, `DeviceCalibration.MaxMedianLapError`)
   and at least half of the intervals have device distance. Otherwise speed falls back to constant speed between
   passings for the whole recording; heart rate, power and cadence are still shown, on the device's own clock (offset
   0: the best fit of a rejected relation is no better a guess than the device clock).
5. Pinning: inside each moving interval the device distance (shifted by δ) is stretched so it hits both passings
   exactly. A lap whose local error is over 5 % falls back to constant speed between its passings. Pauses carry no
   speed. Speed is the derivative of the pinned distance (central difference over the neighbouring seconds).
6. Passing times are never rounded: the pinned series is evaluated at the device's whole seconds, and passings keep
   their exact times in the session samples.
7. **Distance over the measuring line** per set (riding between track exits, as `/sets`): the reference is the median
   local k of the session's slowest third of laps (rolling); per set, `extraDistanceRatio = kReference / kSet - 1`
   (positive = rode further than the line). Null when speed was not accepted or the set has fewer than 2 laps.

8. **Development** (the gear) per set: the median of wheel distance over crank revolutions in 10 s stretches of unbroken
   pedalling (cadence of at least 40 rpm, no device gap over 5 s). The device's own wheel distance is used, not the pinned distance: a
   rider high on the banking covers more ground than the line on the same gear. It is multiplied by the rolling
   reference k only when that is more than 3 % from 1, a wrong wheel size on the device: smaller differences come from the line
   ridden and would make the same gear read differently between sessions. Null when speed was not accepted, with fewer
   than 10 stretches, or when the middle half of them spreads over more than 8 % (freewheeling or changing gears).

No raw k, residual or acceptance figure is returned to riders (owner, 2026-12-21).

## Routes

### Upload

`POST /api/statistics/me/sessions/{id}/device-recordings` (`UploadOwnDeviceRecording`), `multipart/form-data` with
one `file` part, at most 10 MB: a FIT file, or a ZIP holding exactly one `.fit` entry (an "original" export from a
device platform downloads as a ZIP). A ZIP is recognised by its magic bytes, not its name; other entries are ignored.

- The session must be the caller's (else 404). The file must parse as a FIT activity with record messages, at most
  200,000 of them (else 400 problem `device-recording.unreadable`; a request without the `file` part, a malformed
  multipart body, a body that ends inside a part, and a ZIP with no `.fit` entry or several get the same; the BFF
  answers malformed and truncated bodies the same way). At least one record must fall inside the
  session (else 422 problem `device-recording.no-overlap`; records only before and after it do not count). A file over
  10 MB, a `.fit` entry decompressing past 10 MB (counted while reading, not the declared size) and a request body over
  the route's limits get 413 problem `device-recording.too-large`. Problem codes are in the problem's `code` extension
  (`DeviceRecordingProblems`).
- Stores the records near any of the rider's sessions (±10 minutes, not only this one) and returns 201 with
  `DeviceRecordingDTO` (`SpeedAvailable` against the session in the path).
- `content_hash` is the SHA-256 of the FIT file (of the `.fit` entry for a ZIP), so the same recording zipped or not is
  the same file. The same file again is read and checked against the session like a new one, then the records now near
  one of the rider's sessions that are not stored yet (a session added since by late passings or a recompute) are added
  and the recording's `time_start`/`time_end` widened; it returns 200 with the recording, also when nothing was added.
  A concurrent upload of the same file storing its records first is answered the same way, with what is still missing
  added; any other storage failure is an error, not a 200. Stored records without a temperature also take the file's, so
  uploading a file from before temperatures were kept once more adds them; that alone announces no session change.
- At most 10 recordings per session: an upload that would make an 11th recording with stored records inside any of
  the rider's sessions gets 422 problem `device-recording.too-many` (delete one first); a recording only spanning a
  session does not count on it. Reads calibrate the latest 10 with records inside the session.
- At most two files are parsed at once per Statistics API process; further uploads wait for a turn.

### Read for a session

`GET /api/statistics/me/sessions/{id}/device-data` (`GetOwnSessionDeviceData`)
`GET /api/statistics/riders/{riderId}/riding-sessions/{id}/device-data` (`GetRiderSessionDeviceData`), the rider or a
coach with `rider.view`. Not open to personal access tokens (`mcp:read`): device data is kept out of the MCP server.

`SessionDeviceDataDTO`:

- `Recordings`: `DeviceRecordingDTO[]` with stored records inside the session window, the latest 10 at most (`Id`,
  `Source`, `DeviceName`, `TimeStart`, `TimeEnd`, `UploadedAt`, `SpeedAvailable` (calibration accepted)).
- `Samples`: `DeviceSampleDTO[]` inside the session window, time order: `Time` (the device's whole second shifted by
  the clock offset, so on the session's clock and not a whole UTC second), `DistanceMetres` (pinned, session
  distance from its start; null in pauses or without accepted speed), `Speed` (pinned; null likewise), `HeartRate`,
  `Power`, `Cadence`. When recordings overlap each other, the latest upload wins for its seconds (whole seconds of the
  session's clock).
- `Sets`: `DeviceSetDTO[]` (`Start`, `End`, `ExtraDistanceRatio` nullable, `DevelopmentMetres` nullable: metres
  forward per crank revolution).
- `PowerBests`: `DevicePowerBestDTO[]`, the session's [power bests](#power-bests); null from a release before them.

An empty `Recordings` list returns 200 with empty arrays.

### Power bests

A session that changed hands (`riding_session.owned_until`) keeps its stored start and end here: device samples and power
bests are the rider's own recording, so they also cover the time after the handover. Calibration uses the rider's splits only.

`GET /api/statistics/me/power-bests` (`GetOwnPowerBests`)
`GET /api/statistics/riders/{riderId}/power-bests` (`GetRiderPowerBests`), the rider or a coach with `rider.view`. Not open
to personal access tokens. Optional `from` and `to` (400 unless `from` is before `to`) keep sessions overlapping
[`from`, `to`).

`RiderPowerBestsDTO`:

- `Bests`: `RiderPowerBestDTO[]`, one per duration, shortest first: `Duration` (1, 5, 15 and 30 seconds, 1, 5 and 20
  minutes), `Power` (average watts), `Start`, `SessionId`, `FacilityId`. A duration no session is long enough for is left out.
- `Sessions`: `RiderSessionPowerDTO[]`, newest first: `SessionId`, `FacilityId`, `TimeStart` and `Bests`
  (`DevicePowerBestDTO[]`: `Duration`, `Power`, `Start`), for the trend per duration.
- `Truncated`: only the latest 200 sessions with power are read, and there are older ones.

Read from `statistics.session_power`, one row per session, without the device records. Each row is worked out from the
stored records inside the session's window, one value per second, on the device's own clock (so `Start` can be a second or
two from the session's clock). An upload, a re-upload adding records and a delete work the overlapping sessions out again in
the same transaction; a recompute that adds, removes, moves or reassigns sessions does so right after it commits. The live
Statistics processor looks for missing or outdated rows shortly after start and every hour, which also fills the table
for recordings uploaded before it existed: until then those sessions are missing here. Deleting rows is safe, for
example after a change to the method; the next sweep works them out again. The session page still works its own bests out
from the records it reads anyway, by the same method. Coasting counts. Gaps of up to 5 s
are interpolated and longer ones count as 0 W, so missing data never raises a best. Where recordings overlap, the latest upload
with power wins for its seconds. Sessions at facilities hidden from the caller are left out. No figure per kilogram: the
rider's weight is only used for the [drag area](#steady-efforts).

### Steady efforts

`GET /api/statistics/me/sessions/{id}/steady-efforts` (`GetOwnSessionSteadyEfforts`)
`GET /api/statistics/riders/{riderId}/riding-sessions/{id}/steady-efforts` (`GetRiderSessionSteadyEfforts`), the rider or a
coach with `rider.view`. Not open to personal access tokens. Method and rules:
[docs/power-analysis-plan.md](../docs/power-analysis-plan.md), `SteadyEfforts`. Worked out on every read; nothing is stored.

`SessionSteadyEffortsDTO`:

- `Efforts`: `SteadyEffortDTO[]` in time order, runs of whole laps at steady speed and power: `Start`, `End`, `Laps`,
  `DistanceMetres`, `Speed`, `Power` (as measured), `Drafting`, `OtherRiders` (other transponders timed during it),
  `AirDensity` (kg/m³, between the hours either side; nullable) with `AirDensityEstimated`, and `DragArea` (CdA, m²),
  `DragAreaLapMin` and `DragAreaLapMax` (the lowest and highest single lap), rounded to 0.001 and null when
  `DragAreaMissing` is set or the effort's own `AirDensity` is null.
- An effort never starts or ends with a lap that was mostly the other kind (clear or behind somebody).
- `NoneReason`: `no-laps`, `uneven`, `traffic`, `high-line` or `derny` when the session has power and no effort. No
  efforts and no reason: no power, no recording, or a sport other than track cycling.
- `DragAreaMissing`: `total-mass`, `air-density` (for none of the efforts) or `outdoor`; the efforts then show speed and power only. Which laps make
  an effort depends on neither the weight nor the density.
- `TotalMass`: the rider's weight in use (kg), null when unset and **always null on the coach route**.
- `RollingResistance`, `DrivetrainEfficiency`: the constants assumed.

`Drafting` is true when another transponder passed the same timing loop at most 4 s before the rider at 90 % of the
passings or more, false when at 10 % or fewer; anything between gives no effort. The rider's own other transponders do not
count. No identity of another rider or transponder is returned.

A coach knows everything else that goes into the drag area, so the exact weight could be worked back from a few efforts. On
the coach route the drag areas are therefore worked out with the weight rounded to the nearest 10 kg: a coach can learn no
more than that step, and sees a CdA up to about 1 % off the rider's own.

`PUT /api/statistics/me/sessions/{id}/total-mass` (`SaveOwnSessionTotalMass`), body `SaveTotalMassRequest` (`TotalMass`: 30 to
250 kg with bike and kit, else 400): 204, or 404 when the session is not the caller's. It counts from that session until the
next session with one (`statistics.rider_total_mass`: `user_id`, `valid_from`, `kilograms`); sessions before the first use
the first. Null removes every weight the rider entered. Deleting the statistics profile deletes them too. The weight is in
no other response, export or event.

### Sharing with a riding team

A rider can turn on sharing of power for a [riding team](access-contract.md#riding-teams). Everyone in it then sees averages of the rider's
watts over the efforts they ride together, and nothing else from the recordings: [team efforts](team-efforts-contract.md#power).

### Delete

`DELETE /api/statistics/me/device-recordings/{recordingId}` (`DeleteOwnDeviceRecording`): the caller's recording
(else 404); 204. Coaches can't upload or delete. Deleting the rider's statistics profile (`DeleteStatsProfile`) deletes
all their device recordings, samples and stored power bests in the same transaction.

## Facility gate

The session reads go through the same facility gate as the other session routes (402 for a hidden facility).

## WebUI

The BFF mirrors the routes for the session page (`RiderSessionEndpoints`, `IDeviceRecordingService`):
`POST /api/me/sessions/{id}/device-recordings` (multipart `file`, 10 MB, also checked at the BFF; antiforgery header),
`GET /api/me/sessions/{id}/device-data`, `GET /api/riders/{riderId}/sessions/{id}/device-data` (coach) and
`DELETE /api/me/device-recordings/{recordingId}`. The BFF does not check the file name or type, so a ZIP passes through
to Statistics, and the picker offers `.fit` and `.zip`. Refusals keep the problem `code`. The generated client answers 200 and
201 alike, so the BFF answers 200 ("already uploaded") when the returned recording was stored more than 30 s before the
upload started, else 201. The session page shows the recordings, device speed (or the timing speed when none lined
up), heart rate, power and cadence as stacked charts on the session's time axis, and the distance over the measuring
line per set. The result, part and passings tables of a set show the average power of each row (the samples' power
interpolated over the row's exact times, 0 W included; no value when more than a fifth of it, or one second of a short
row, has no power, or less than half of it is covered) and leave the column out when no row has any; coaches see it read-only and nothing when there is no recording.

The session page also shows the session's power bests with the charts, the gear of each set in metres and gear inches
(development / π / 0.0254), and in a result's sprint breakdown the power of each part, the peak from the start of the
lead-in lap to the finish (from the entry, or the result itself, when the breakdown has no lead-in lap) with its cadence, the highest cadence and the power fade (1 - final part / first part). The
peak is left out when too much of that stretch has no power. The BFF serves the power bests on `GET /api/me/power-bests` and
`GET /api/riders/{riderId}/power-bests`; the personal bests page shows them, each with its trend over the sessions, and
nothing for a rider without power.

Under the device data the session page shows the steady efforts (`GET /api/me/sessions/{id}/steady-efforts` and the coach's
`GET /api/riders/{riderId}/sessions/{id}/steady-efforts`) with the figures that went into each and no verdict, and the rider's
weight field (`PUT /api/me/sessions/{id}/total-mass`). It is left out without power.

## Export (Garmin plan phase 2)

### Service read

`GET /api/statistics/export/riders/{riderId}/riding-sessions/{id}/device-data` (`GetRidingSessionDeviceDataForExport`)
on the existing export group (`AccessPolicies.SessionsExport`, service accounts with `statistics.sessions.export`
only; facility gate as for the other export reads). Returns the same `SessionDeviceDataDTO` as the rider's own read;
404 when the session is not the rider's. `no-store`.

### Change events

An upload that stores samples in a session, a re-upload that adds samples to one, and a delete enqueue
`RidingSessionChangedV1` with `Change = Updated` through the Statistics outbox, in the same transaction, for every
affected session of the rider whose `ClosesAt` has passed (an open session is read again when it closes anyway).
No new enum value or topic, so the release before reads these events unchanged. Consumers re-read the session and its
device data. A Statistics API without a message bus connection skips these events (warning at startup); uploads and
deletes answer the same.
