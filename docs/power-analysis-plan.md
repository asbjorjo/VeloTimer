# Power data analysis and CdA

## Status

Plan, 2026-12-22. Owner decisions the same day under [Decisions](#decisions); some
[questions](#owner-questions) are open. Power bests, sprint detail and gear (phase 3) are built first, on the owner's go
the same day. CdA (phase 1) no longer waits for a test with two known positions: VeloTime supplies the math and riders
judge what it means for them, for now (owner, 2026-12-22). Phase 1 is built on the owner's go the same day. Builds on the device
recordings of [garmin-connect-plan.md](garmin-connect-plan.md) (phases 1 and 2, contract
[api/device-recording-contract.md](../api/device-recording-contract.md)) and the air density of
[atmospheric-conditions-plan.md](atmospheric-conditions-plan.md).

## Ask

Owner, 2026-12-22: plan how power data can be used for further analysis, at least **CdA** (drag area, m²). CdA needs a
period of reasonably stable speed and power. Periods with large variability are out, because they can mean the rider
moved between the front and a wheel, or changed position.

## Summary

- **We have nearly everything.** Exact lap speed comes from the passings, power from the device recording (1 Hz), and
  air density from the hourly conditions. Missing: the rider's total weight, and a few constants with good defaults.
- **Stable speed and power is needed but not enough.** A rider who sits on a wheel for a whole block is perfectly
  steady and gets a CdA that is far too low. In simulation the stability rules accepted such blocks every time, at 0.140
  instead of 0.230. They also accepted the sheltered laps of a paceline.
- **VeloTime can check that from timing.** It knows when every other transponder passed the same loops, so it can
  tell whether someone was just ahead. Laps in clear air and laps behind someone are never mixed, and the latter are
  marked **drafting**. A head unit alone cannot do this.
- **Comparisons are the product, not the absolute number.** The absolute value can be 5 % or more off because of the
  power meter and the assumptions.
- **A first check on two real rides works** (see [Phase 0 findings](#phase-0-findings-2026-12-22)): steady blocks of a
  ride alone came out about 3 % apart (standard deviation), and a ride in company shows why clear air matters. How small
  a change of position the method can tell apart is not known, and the page says nothing it can't back up.

## CdA method

### Energy balance over whole laps

A lap starts and ends at the same place, so height changes and the banking cancel. Over a block of whole laps:

```text
CdA = (η · E − m · (Crr · B + K)) / A

E = ∫ P dt                     energy from the power meter (J)
A = ∫ ½ · ρ · v_cm³ dt         drag energy per m² of CdA
B = ∫ g · load · v dt          rolling energy per kg and unit of Crr
K = ½ · (v_end² − v_start²)    kinetic energy change per kg
```

- `v` is the wheel speed along the measuring line, from the passings. `v_cm` is the speed of the centre of mass. The
  rider leans in the bends, so the centre of mass takes a shorter path than the wheels. `load` is the extra tyre load
  in the bends, `1 / cos(lean)`. Lean follows from speed and bend radius ([bicycle power on velodromes][arxiv],
  [Fitton and Symons 2018][fitton]).
- The bend radius is 23 m for a 250 m track, scaled with the lap for others. Leaving
  the bends out altogether makes CdA 2 to 4 % too low, and more so at higher speed, so faster runs would look better
  than they are. (That is from our simulation; a [TU Delft study][delft] measured no difference with and without the track
  geometry, so phase 0 compares both.)
- Whole laps only. Power and speed differ between bends and straights, and the TU Delft study found different
  CdA values for the two that it could not explain, so there is no CdA per straight or bend.
- `K` corrects for a block that ends faster or slower than it began.

### Inputs

| Input | Source | Effect of an error on CdA at 45 km/h (simulated) |
| --- | --- | --- |
| Speed | Passings, exact | Negligible |
| Power, 1 Hz | Device recording, on the session clock | Meter 1 % high: +1.1 % |
| Air density | `facility_conditions_hour`, interpolated to the block | 1 % high: −1.0 %. 3 °C wrong hall temperature is about 1 % |
| Total weight (rider, bike, kit) | **New**, entered by the rider | 5 kg high: −0.7 % |
| Rolling resistance `Crr` | Default 0.0025 (an assumption; [the velodrome model paper][arxiv] uses 0.002) | 0.0005 high: −2.3 % |
| Drivetrain efficiency `η` | 0.98 ([Fitton and Symons][fitton]); 1 for a hub meter | 0.97 instead: −1.1 % |
| Riding line | Measuring line assumed; see below | 1 % further than the line: +3.1 % |

**Riding line.** A rider above the black line covers more distance than the passings say, and drag power goes with the
cube of speed, so this matters. The recording's `ExtraDistanceRatio` already measures distance over the line per set,
relative to the rider's rolling laps. That reference turned out too loose here: on the steady ride it put three of the four
blocks over 1 %, because some rolling laps cut inside the line. A block is instead left out when its laps are over 1 %
longer than the session's median lap. A whole session ridden high goes unnoticed, and the page says a high line shifts CdA.
Correcting for it instead is a phase 0 question.

`Crr` and CdA cannot be told apart at one speed. With blocks at clearly different speeds (say 35, 42 and 50 km/h) in
one session and position, both can be fitted. That is an option for a guided test (phase 2), not the default.

## Finding usable laps

Every lap of a set gets a mean speed, mean power and its own CdA from the balance above. A block is a run of
consecutive laps that passes all of these. The numbers are starting values, to be set in phase 0.

| Rule | Start value | Rules out |
| --- | --- | --- |
| Length | At least 6 laps and 1,500 m | Too little to tell stable from lucky |
| Speed | At least 30 km/h; lap speeds vary under 1.5 % (standard deviation over mean) | Accelerations, sprints, standing starts |
| Power | Lap means vary under 5 %; power present in 95 % of seconds, no gap over 5 s | Surges, rotating at the front, dropouts |
| Lap CdA | Varies under 5 % | Speed and power that are steady but don't belong together |
| Halves | First and second half agree within 4 % | A position change or tiring halfway |
| Same air | All clear or all sheltered, see below | Moving between the front and a wheel |
| Line | At most 1 % longer than the session's median lap | Riding high on the banking |
| Not derny-paced | Existing derny periods | Paced riding |

A block grows lap by lap until a rule breaks, then a new one starts. A position change halfway therefore gives two
blocks with their own CdA rather than one average.

### Clear air from passings

Per loop passing of the rider, find the time since the previous passing of the same loop by any other transponder at
the facility. The rider's own other transponders are left out.

- **Clear**: nobody within 4 s ahead. That is 50 m at 45 km/h. Drafting still cut drag by 23 % at 10 m and 7 % at
  50 m [behind a motorcycle][moto]; a cyclist's wake should be weaker, so 4 s is on the careful side.
- **Sheltered**: somebody closer than that. In a [team pursuit in a wind tunnel][barry], riders 2 to 4 had 45 to 57 %
  less drag than alone.
- A block is clear when at most 10 % of its passings are sheltered, so overtaking a slow rider does not end it, and
  drafting when at least 90 % are. Anything in between is mixed and gets no CdA.
- **Clear blocks are found first**, before anything else. Drafting blocks are then looked for in the laps left over, by
  the same rules, so they can never take a lap from a clear block or split one. The extra work is a second pass over
  numbers already computed: no further queries.
- **Drafting blocks are shown, marked "Drafting"**, below the clear ones. Their CdA is what the rider felt behind
  someone, not the rider's own, so it stays out of the trend, averages, comparisons and everything built on CdA. If
  they turn out to cost more than this or to clutter the page, they are dropped.
- Somebody close behind (within 0.5 s) also helps the leader a little, about 5 % in the same study. Not marked yet.

Limits: a rider without a transponder is invisible, so the page says "nobody timed ahead of you", not "alone". On a
busy track 4 s may leave few blocks, which phase 0 measures. Other riders also set the air in the hall moving:
[measurements in a velodrome][air] found up to 0.7 m/s of tailwind, and 5 % tailwind was worth about 3.5 % speed.
CdA from a busy hall therefore reads low, and the page shows how many riders were on the track.

Privacy: only the rider's own clear or sheltered flag and a rider count leave the API, never who was ahead.

## How good can it be

- **Simulation** ([script](research/power-analysis/cda_simulation.py), synthetic rides, known CdA of 0.230). Steady
  blocks came back as 0.228 to 0.231. The spread from passing and power noise was 0.4 % over 6 laps. The simulated
  rider and the estimate use the same physics, so this shows that the arithmetic and the rules work, not how well real
  rides behave.

| Simulated ride, 24 laps (40 rides each) | Blocks per ride | CdA found | True CdA |
| --- | --- | --- | --- |
| Steady, alone | 1 | 0.230 | 0.230 |
| Speed drifting from 45 to 48 km/h | 1 | 0.230 | 0.230 |
| New position every 3 laps | 0 | – | 0.230 / 0.260 |
| New position halfway | 2 | 0.231 to 0.261 | 0.230, then 0.260 |
| 2 % above the measuring line | 1 | 0.244 | 0.230 |
| Paceline, 2 laps in front and 6 behind | 3 | **0.140** (the laps behind) | 0.230 in front, 0.140 behind |
| On a wheel all the way | 1 | **0.140** | 0.140 while sheltered |

The last two rows ran without the clear-air rule, and are why it exists. The rule itself is not simulated yet.

- **Published**: dedicated force sensors on ten riders repeated within 1.7 % over 8-lap runs [on a 250 m track][kent].
  We should not expect to beat that with a power meter.
- **Power meters** are the largest risk: in a study of 54 meters, [six were more than 5 % off][meters]. A constant error
  cancels when a rider compares blocks on the same meter.

So the page shows the math and leaves the meaning to the rider: CdA per block, how much its laps vary, and the weight,
air density and constants used. It gives no verdict such as "better" or "about the same", states no precision we have
not measured, and never ranks riders by CdA.

## Phase 0 findings (2026-12-22)

Offline, on two of the sessions used for the Garmin prototype, with an assumed total weight and the default constants.
Figures are relative; no rider data is kept here.

| Session | Timed public riders on track | Laps with power | Steady blocks (start values) |
| --- | --- | --- | --- |
| Steady ride | 1 | 97 | 4 blocks, 31 laps |
| Sprint session, warm-up in company | 15 | 56 | None |

- **Repeatability**: the four blocks differ by 3.1 % (standard deviation), 7 % from lowest to highest. Whether the
  rider changed position between them is unknown, so this is an upper limit on the noise of the method, not a
  measurement of it. Until a test with known positions says otherwise, two single blocks need to differ by about 8 %
  before the difference is convincing.
- **Drafting shows up as expected.** With looser rules (speed 2 %, power 10 %, lap CdA 10 %, halves 8 %) the warm-up
  gives one block of 7 laps with a CdA 46 % lower than the steady ride's mean. At the same speed the power was about a
  third lower. The size fits riding on a wheel, but it is not confirmed: the check against other riders' passings has
  not been run, and the sessions are from different days.
- **Keep the strict start values.** The looser rules find 41 laps instead of 31 in the steady ride, but in simulation
  they also accept a rider who changes position every 3 laps.
- **Weight hardly matters**: 5 kg moves CdA by about 1 % at these speeds (34 to 37 km/h), and the spread between
  blocks stays the same. `Crr` moves it by 3 % per 0.0005. Leaving out the bends moves it by 2 to 3 %.
- **Laps next to a stop are unusable** (accelerating or rolling out), and the rules leave them out.
- **Gear works**: speed over cadence gives a steady development per lap, and the gear changes between sprint efforts
  are clear.

## Other uses of power

In the order suggested; each is small once the first two phases exist.

| Analysis | What the rider learns | Needs |
| --- | --- | --- |
| Power per result, lap and passing | Watts behind each time | Built (session page) |
| **Power bests** | Built: best 1 s (peak), 5 s, 15 s, 30 s, 1, 5, 20 min, per session and over time | Recording only |
| **Sprint detail** | Built: peak power, cadence at peak, power into the 200 m and its fade, next to the existing sprint breakdown | Recording and passings |
| **Gear** | Built: development in metres and gear inches per set, from speed and cadence on a fixed gear. Later: best gear per item | Cadence |
| Same power, more speed? | Speed at a given power over time, corrected for air density | Recording, conditions |
| Personal conditions adjustment | Adjusted times from the rider's own CdA and power instead of the general cube-root rule | CdA |
| Pacing target | Power needed for a 4,000 m time with this CdA and today's air. Planned in [race-pace-plan.md](race-pace-plan.md) | CdA, conditions |
| What drafting saves | Power in front against power on a wheel at the same speed | Clear-air flags |
| Critical power, heart rate drift | Endurance markers | Several hard efforts |

## Design

- **Owner: Module.Statistics.** Samples, passings, recordings and the conditions copy are all there. The estimator is a
  pure class next to `DeviceCalibration`, fed with laps, power samples, density, layout and gaps ahead.
- **Same rider's read rules as power today**: the rider, and coaches with `rider.view`. No public pages, no Hall of
  Fame, and not in the MCP server (device data stays out of AI features). Once Garmin Connect is a source, its
  attribution shows here too.
- **Weight** is private: stored in kilograms, set by the rider, never shown to coaches or in exports. Coaches
  get CdA worked out with the weight rounded to 10 kg, as the exact one could be worked back from the figures. It is entered on a
  session page and counts from that session until the next one with a weight.
- **Read, not stored, on the session page** (phase 1), as the calibration is today:
  `GET /api/statistics/me/sessions/{id}/steady-efforts` and the coach route
  ([contract](../api/device-recording-contract.md#steady-efforts)).
- **Stored for the trend** (phase 2): one row per block with the four integrals `E`, `A`, `B`, `K`, not only the CdA. A
  corrected weight or `Crr` then only redoes the division. Rows are rebuilt when the session, the recording or its
  hours of density change, and carry the method version.
- **Gaps ahead** come from the passing facts of the session's time range (indexed on time), limited to the facility.
- **Outdoor facilities** get no CdA at first: wind changes too much around a lap.

### Session page

A "Steady efforts" card under the power chart: one row per block with time, laps, speed, power and CdA, with the
lowest and highest lap. When there is none, the card gives the main reason, for example "Someone was just ahead of you in
most of your steady laps". No card without power data.

## Phases

0. **Check on real rides (offline).** Done on two rides, see the findings above. A session with two known positions,
   alternating, 8 to 10 laps each at the same speed and mostly alone, would show how small a change the method can tell
   apart. It is welcome whenever someone rides one, and nothing waits for it.
1. **Steady efforts and CdA on the session page.** Built:
   1. The estimator and the block rules as a pure class, tested on the synthetic rides.
   2. The clear-air check from the session's passing facts, built in from the start. It has not run on real rides yet:
      the 4 s limit is still to be checked on real sessions with several riders.
   3. Weight on the session page, private to the rider. Without it the blocks show speed and power, and ask for the
      weight instead of showing a CdA.
   4. The route, the card on the session page and the coach view.
2. **Trend and comparison**: stored blocks, CdA over time, comparing blocks side by side with a note (position,
   helmet, wheels), and a guided test that can also fit `Crr`.
3. **Power bests, sprint detail and gear.** Built first (2026-12-22); how they are worked out is in the
   [device recording contract](../api/device-recording-contract.md).
4. **Personal conditions adjustment, pacing target, what drafting saves.**

### Tests (phase 1)

- The estimator recovers a known CdA within 1 % on synthetic rides at 35, 45 and 55 km/h.
- Every simulated ride in the table above, with the clear-air rule on: a rider on a wheel all the way gives one block
  marked drafting. The paceline gives drafting blocks only, and none that mixes front and wheel laps.
- The clear blocks are the same with and without the drafting pass.
- Missing density, missing weight, an outdoor facility and a derny each give a reason, not a number or an error. A power
  dropout ends a block, and a clock offset changes nothing.
- The response never carries another rider's or transponder's identity.

## Decisions

Owner, 2026-12-22:

1. **Weight** is hidden from coaches. They see CdA like power, with `rider.view` (our reading of the answer).
2. **Laps behind someone** are shown and marked as drafting, as long as they are cheap to compute and do not get in the
   way of the more valuable results.
3. **No test session first.** VeloTime supplies the math and people work out what it means for them, at least for now.
   The steady-riding rules stay: they decide which laps the math is valid for, not what the result means (our reading).

## Owner questions

1. **Assumed constants** (`Crr`, drivetrain): fixed defaults, not a rider setting, until the guided test? *Recommended:
   yes. Fewer knobs, and they cancel in comparisons.*
2. **After CdA**: power bests, sprint detail and gear next? Answered 2026-12-22: yes, and before CdA.
3. **Phase 0 data**: two sessions received 2026-12-22. The two-position test is no longer required (decision 3).

## Sources

Read 2026-12-22, the longer papers through extracts rather than in full:

- [On modelling bicycle power for velodromes][arxiv] (arXiv 2005.04691)
- [Fitton and Symons 2018][fitton], a mathematical model for simulating cycling on tracks: lap times within 0.36 % on average
- [Effect of velodrome geometry on CdA][delft] (TU Delft): bends need no correction there; the smallest reliable
  difference was 7.6 W at 50 km/h
- [On-bike drag sensor on a velodrome][kent] (Hopker et al. 2025)
- [Air movement in a velodrome][air] (Scientific Reports, 2022)
- [Drag in a team pursuit][barry] (Barry et al. 2015)
- [Drafting behind a motorcycle][moto] (Blocken et al. 2020)
- [Power meter accuracy][meters] (Cycling Weekly's report of the study)

[arxiv]: https://arxiv.org/pdf/2005.04691
[fitton]: https://link.springer.com/article/10.1007/s12283-018-0283-0
[delft]: https://repository.tudelft.nl/record/uuid:c3043de7-6fc7-40d0-aa58-a73bb7fc2c90
[kent]: https://pmc.ncbi.nlm.nih.gov/articles/PMC12661900/
[air]: https://pmc.ncbi.nlm.nih.gov/articles/PMC9256602
[barry]: https://flair.monash.edu/publications/pdfs/BaBuThShBr_SpEn_2015.pdf
[moto]: https://link.springer.com/10.1007/s12283-020-00332-z
[meters]: https://cyclingweekly.com/news/latest-news/huge-scientific-study-shows-inaccuracies-popular-power-meters-330322
