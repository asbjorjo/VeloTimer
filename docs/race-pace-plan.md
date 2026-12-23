# Race day pace

## Status

Plan, 2026-12-23. The owner chose **times first, watts later** the same day, and asked that riders can enter their own
conditions for tracks that are not in VeloTime. Phase 1 is built that way ([contract](../api/race-pace-contract.md)); no race
dates are known, so phase 0 waits for riders to mark their races. Builds on the hourly air density of
[atmospheric-conditions-plan.md](atmospheric-conditions-plan.md), the "Pacing target" idea and CdA of
[power-analysis-plan.md](power-analysis-plan.md), and riders' results.

## Ask

Owner, 2026-12-23: now that CdA is worked out, revisit race day pace prediction from atmospheric conditions, CdA and
previous performances. Riders and coaches want to know **what paces are realistic in given conditions**.

## Summary

- **Start from what the rider has done.** The prediction is their own recent hard efforts, moved to the air of race day.
  This works for every rider with a transponder, with or without a power meter.
- **The air is the easy part.** One hall's air density varied from 1.139 to 1.230 kg/m³ in a year. That is about 7 s on a
  4,000 m of just under 5 minutes. It follows from well-known physics and the weather forecast.
- **Choosing the right efforts is the hard part.** Most sessions are training, or ridden behind others. On one rider's
  history the best time of a typical session was about 9 to 11 % slower than their best of the 90 days before. Feeding in
  everything predicts training pace, not race pace.
- **CdA is not needed to move a known time to other air.** In the model a CdA that is 10 % wrong changes that prediction
  by 0.01 s. CdA earns its place in the next step: watts for a target, and "what if I hold a better position".
- **Always a range, never one number.** Top riders vary by about 1.0 to 1.3 % from race to race, which is 3 to 4 s on a
  5-minute effort and usually more than the day's air.

## What the rider gets

A **Race pace** page under My riding, and the same for coaches on each rider they coach:

1. **Choose the race**: distance (1,000 to 5,000 m), track, standing or flying start, and the air: now, an hour in the
   forecast, the track's average, or own values. For **another track** the rider enters the lap length and the air:
   altitude, temperature, pressure, humidity or the density itself, as in Results and conditions.
2. **The answer**: expected time, a realistic range, and how much of it is the air ("1.8 s faster than in average air").
3. **A lap schedule**: opening lap, second lap and the even laps after it, with the running time at each lap, for the
   expected time or a target the rider types in. A target outside the range is marked as such.
4. **What it is built on**: the efforts used, each with its date, time and air. The rider or coach can leave one out or
   add another, and the prediction follows.
5. **With power and CdA** (later): the average watts the target needs, and what a change of CdA or weight is worth.

## Method

### Step 1: reference efforts

The rider's best efforts for the distance in the last 90 days, one per session, the best three after correcting for air.
Left out:

- **Behind someone**: more than 10 % of the passings within 4 s of another transponder. This is the CdA work's clear-air
  check, and it needs only passings, so it works for riders without power. It is not verified on real busy sessions yet.
- **Derny-paced** results (already marked).
- Results without air density.
- For a standing start, flying efforts, and the other way round. A standing start costs about 9 to 10 s over a flying one
  with the same legs (simulated), so mixing them would ruin the prediction. An effort counts as standing when the rider
  was still just before it and its first lap is clearly slower than the rest. Rolling onto the track and winding up looks the
  same, so a standing effort must also be within 5 % of the rider's best flying one, less the start's cost.

A rider or coach can also mark a result as a **race effort**. Marked efforts come first and count for 12 months. Fewer
than two efforts gives a prediction marked "based on one effort"; none gives an explanation of what is missing, not a
number.

### Step 2: move them to race day's air

```text
t_race = t_effort · (ρ_race / ρ_effort)^k
```

`k` comes from the [simulation](research/race-pace/pace_simulation.py):

| Distance | Flying | Standing |
| --- | --- | --- |
| 1,000 m | 0.39 to 0.40 | 0.24 to 0.28 |
| 3,000 m | 0.35 | 0.30 to 0.31 |
| 4,000 m | 0.34 to 0.35 | 0.31 to 0.32 |

Results and conditions uses 1/3 for everything. Over 3,000 and 4,000 m the difference is under 0.2 % for a 4 % change in
density, so both pages can keep 1/3 there. The standing 1,000 m needs its own value, or the air is given too much credit.

The expected time is the mean of the corrected reference efforts.

### Step 3: the range

Expected time ± 1.28 standard deviations, meant to hold about 8 in 10 races. The standard deviation is the larger of the
rider's own spread between reference efforts and a floor of 1.2 %, about the race-to-race variation of top riders
([1.2 % in the kilo][variation], [1.0 % over the track events][flyger]). With few efforts the floor decides. Phase 0
checks whether 8 in 10 is true and adjusts the floor.

The forecast's own error matters little: 2 hPa wrong is 0.2 % density and under 0.1 % in time. A hall temperature 3 °C off
the typical value is 1 % density and about 0.3 % in time, so a race with full stands is worth a sensor or a typed value.

### Step 4: the lap schedule

The opening laps keep the rider's own shape: their usual share of time in laps 1 and 2 of standing efforts, otherwise the
model's. The remaining laps are even. [A modelling study of the pursuit][pacing] found a hard start of 10 to 16 s
followed by even or slightly varied power fastest, and that is what this gives.

### Step 5: watts and what-ifs (with power)

The physics in `SteadyEfforts` turned round gives the power for a schedule in the forecast air, from the rider's CdA and
weight. [The same kind of model][fitton] predicted lap times within 0.36 % on average and two 3 km pursuits within 0.20 %
when it was given the measured power. In a leave-one-out check on the four steady blocks of our own test ride it gave the
speed within 1.0 % on average and 1.9 % at worst.

What-ifs always start from the rider's known time, so errors in CdA, power meter and weight mostly cancel:

| Change | 4,000 m, flying | On a 5-minute effort |
| --- | --- | --- |
| CdA 5 % lower | −1.7 % | about 5 s |
| 2 % more power | −0.75 % | about 2 s |
| Air density 1 % lower | −0.35 % | about 1 s |
| 5 kg lighter in total | −0.2 % | under 1 s |

CdA comes from clear steady efforts only, never from drafting ones. Those are often ridden slower and in another position
than a race, so the page says which effort the CdA is from.

Predicting a distance the rider has never raced, from a critical power curve, comes last if at all: it needs
[several truly all-out efforts between 2 and 15 minutes][leo], which few riders have recorded.

## What a first check showed

One rider's 35 sessions with a 1,000 m and a 3,000 m result (relative figures only, no rider data here):

- **Raw session bests don't show the air at all.** Fitted on the 27 sessions of one season, the exponent came out as 1.1
  and 1.2 with a standard error of 0.8, which neither confirms nor contradicts 0.35. Effort and drafting swamp it. The air
  correction therefore rests on physics, not on fitting each rider's history.
- **The best earlier effort is the useful one.** Against the best of the 90 days before, a typical session was 9 to 11 %
  slower, and only 3 of 26 (3,000 m) and 6 of 26 (1,000 m) sessions beat it after correcting for air.
- **It says nothing about accuracy in races**, because we don't know which of these were raced. Phase 0 settles that.

## Design

- **Owner: Module.Statistics**, which has the results, passings, derny periods, recordings and the hourly air density.
  The prediction is a pure class next to `SteadyEfforts`; both use the same physics, moved to one shared place.
- **Read, not stored.** Efforts are checked on request, best first, until three pass. Samples are read for ten sessions at
  a time, and clear air is checked once per session. Only race effort
  marks are stored: a small table keyed by rider, transponder, item and time, so marks survive a recompute.
- **Contract** (`api/race-pace-contract.md`, first step of phase 1): `GET /me/items/{id}/race-pace` and
  `GET /riders/{riderId}/items/{id}/race-pace` with the conditions reference parameters of the conditions analysis plus
  start type and target. The response carries the efforts used and left out, with the reason.
- **Forecast**: Conditions already serves 48 hours ahead. [MET's forecast reaches 10 days][met], so phase 2 stores more.
  Beyond the forecast the page uses the track's average and widens the range by the usual swing of the air.
- **Access**: the rider, and coaches with `rider.view`. Never public and never another rider's name. For coaches the watts
  use the weight rounded to 10 kg, as CdA does.
- **MCP**: the time prediction may be offered to assistants, as it rests on results and conditions. Watts and CdA may not,
  because device data stays out of AI features.
- **Outdoor tracks** get no prediction at first: wind matters more than density.
- **200 m** stays out: gear, entry speed and line decide it, and the sprint breakdown covers it.

## Phases

0. **Backtest on production, read-only.** For known races, predict from only what was known the day before, and compare.
   Reports totals only: average error, share inside the range, with and without the clear-air and air corrections. The
   owner has no list of race dates (2026-12-23), so it uses the races riders mark once phase 1 is out.
1. **Race pace from times**: contract, reference efforts, air correction, range, lap schedule and race effort marks; page
   for riders and coaches, using the 48-hour forecast that exists. Works for all riders.
2. **Race day further ahead**: forecast up to 10 days, track average beyond it, and a saved race whose prediction
   refreshes as the forecast firms up.
3. **Watts and what-ifs** from CdA and weight. Needs stored steady efforts, phase 2 of the power analysis plan.
4. **On the day**: the coach's squad side by side, and the live page's callouts against the schedule ("three tenths up").

### Known limits of phase 1

- Standing-start detection and the clear-air check are not verified on real sessions with several riders.
- An item that keeps only the best window of each set may miss a standing effort that is followed by quick laps: the kept
  window is then a flying one that starts later.
- **Altitude**: only the air is moved. At altitude the body also has less power, so the real gain is smaller. The page
  warns when race day's air is more than 8 % thinner than the efforts' air, which is more than one hall varies in a year.
- Without a usable flying effort to compare with, a slow start to ordinary riding still counts as a standing start. Check
  this against marked races.
- "Mark races" lists the best result of each session, so a race that was slower than another effort that day, such as a
  final after a faster qualifying ride, cannot be marked there.
- The forecast reaches 48 hours. The page passes the chosen hour's density on as an own value.

### Acceptance (phase 1)

- An effort's own air as race air gives back its own time. Thinner air is never slower.
- Drafted, derny-paced and wrong-start efforts are never used unless the rider adds them, and the page says why each was
  left out.
- The lap schedule adds up to the time shown.
- With no usable effort, unknown air or an outdoor track there is a reason and no number.
- Once enough races are marked, the backtest's share inside the range is near 80 %, or the range is widened. Until then
  the page calls the time an estimate.

## Owner questions

1. **Times first, watts later?** Decided 2026-12-23: yes. CdA adds almost nothing to moving a known time to other air, and only
   riders with a power meter have it.
2. **Which days were real races at Sola?** Answered 2026-12-23: not known.
3. **May coaches mark race efforts for their riders,** or only the riders themselves? Decided 2026-12-23: both.

## Sources

Read 2026-12-23, through extracts rather than in full:

- [Fitton and Symons 2018][fitton], a mathematical model for simulating cycling on tracks
- [Optimal pacing for the individual pursuit][pacing], Sports Engineering 2014
- [Variation in performance of elite cyclists from race to race][variation], 2006
- [Flyger 2009][flyger], variability in competitive performance of elite track cyclists (2005/06 season)
- [MET Locationforecast data model][met]
- [Leo et al. 2021][leo], power profiling and the power-duration relationship

[fitton]: https://link.springer.com/article/10.1007/s12283-018-0283-0
[pacing]: https://link.springer.com/article/10.1007/s12283-014-0153-3
[variation]: https://sponet.de/sponet/Record/4010789?lng=en
[flyger]: https://ojs.ub.uni-konstanz.de/cpa/article/view/3441
[met]: https://developer.yr.no/doc/locationforecast/datamodel
[leo]: https://pmc.ncbi.nlm.nih.gov/articles/PMC8783871
