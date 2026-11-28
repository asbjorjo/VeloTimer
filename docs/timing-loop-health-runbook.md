# Timing loop health runbook

This runbook covers the loop health signals from [loop-health-plan.md](loop-health-plan.md) (Phase 3): what each one means, what usually causes it, and where to look next.

## Where the data comes from

```
Decoder ─▶ agent ─LoopStatusEvent (every few seconds per loop)─▶ Timing.Processor ─▶ timing.loop_status + timing.loop_status_rollup
                 ─PassingObservedV1 (flags, strength, hits)────▶ Timing.Processor ─▶ timing.passing
```

- Each status sample is stored once per loop and decoder time, so replays and redelivery are harmless. Raw samples are kept indefinitely; charts read the 5-minute rollup.
- "Low strength", "low hits" and "low battery" are the decoder's own flags on each passing. Timing applies no thresholds of its own.
- Every status field except noise is optional. Which fields an agent sends, how often, and whether its noise and strength share a scale depend on the agent. A missing gauge for a loop usually means the agent does not report that value.

## Signals

`LoopHealthMonitor` in Timing.Processor samples the database every 30 s (`Timing:Operations:SampleInterval`), so every replica reports the same values. Aggregate with `max`, not `sum`. Gauges report nothing until the first sample after start-up. All are on meter `VeloTime.Module.Timing` and tagged `installation` (agent ID) and `loop` (the decoder's loop ID).

A loop is included when it sent a status sample in the last 7 days or had a passing in the last 15 minutes.

| Instrument | Meaning | Suggested alert |
|---|---|---|
| `velotime.module.timing.loop.status_age` (s) | Time since the loop's latest status sample. | Warn above 2 min while the installation is in use (passings above 0). |
| `velotime.module.timing.loop.noise` | Mean noise over the last 5 min, in the decoder's units. Absent when no sample arrived in that window. | Above a per-installation threshold for 10 min. Set the threshold from a quiet period on the graphs; scales differ between decoders. |
| `velotime.module.timing.loop.passings` `{passing}` | Passings at the loop in the last 15 min. | None; use it to gate the ratio alerts. |
| `velotime.module.timing.loop.low_signal_ratio` `{kind=strength\|hits\|battery}` | Share of the loop's passings in the last 15 min the decoder flagged low. | `strength` or `hits` above 0.2 with at least 20 passings. |
| `velotime.module.timing.loop.unsynchronised` | 1 when the latest sample reports no decoder time sync, 0 when synchronised. Absent when the agent does not report sync. | Any 1 for 5 min. |

With an OTLP-to-Prometheus pipeline, dots become underscores and the unit is appended. Example rules:

```yaml
- alert: TimingLoopStatusStale
  expr: max by (installation, loop) (velotime_module_timing_loop_status_age_seconds) > 120
    and on (installation, loop) max by (installation, loop) (velotime_module_timing_loop_passings) > 0
  for: 5m
- alert: TimingLoopWeakReads
  expr: max by (installation, loop) (velotime_module_timing_loop_low_signal_ratio{kind=~"strength|hits"}) > 0.2
    and on (installation, loop) max by (installation, loop) (velotime_module_timing_loop_passings) >= 20
  for: 10m
- alert: TimingDecoderUnsynchronised
  expr: max by (installation, loop) (velotime_module_timing_loop_unsynchronised) == 1
  for: 5m
```

## What each signal usually means

**Status stale while passings arrive.** The agent forwards passings but not status. Check the agent version and its status polling. If passings stopped too, see the agent outbox and dead-letter signals in the [Statistics operations runbook](statistics-operations-runbook.md#signals) (`velotime-agent/infrastructure` and `velotime-agent/timing`).

**Noise high.** Interference near the loop: lighting ballasts, PA or LED screens, electric motors, other timing systems, or a nearby power cable. Also check loop cabling and connectors, and whether the decoder's loop settings changed. Noise that rises with decoder temperature points at the decoder or its enclosure.

**Many weak reads on one loop, normal on the others.** A loop or decoder problem: damaged loop wire, poor connection, wrong loop width or height setting, or the loop is too deep under the surface. Compare noise on the same graph; rising noise with weak reads lowers the margin.

**One transponder weak on every loop.** A transponder problem, not a loop problem: chip mounted on the wrong side or too high, shielded by carbon or metal, or a low battery. Look it up on the transponder status page (`/transponder-status/{id}`), which lists its flagged passings.

**Weak reads on every loop at once.** Usually the decoder (power, settings) or a group of riders with badly mounted chips at a training session. Check input voltage and the distinct transponders count before blaming the loops.

**No time sync.** The decoder lost GPS or its time source. Its clock drifts, which silently shifts passing times and corrupts lap times. Restore the antenna or time source before the next session; consider recomputing statistics for the affected period afterwards.

## Where to look in the UI

The admin loop health pages (Phase 5 of the plan) show these series over time per installation and loop. Until they ship, query `timing.loop_status_rollup` for history (average noise is `noise_sum / samples`; each optional value has its own sample count) and `timing.passing` for flagged passings.
