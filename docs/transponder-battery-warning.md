# Transponder battery warnings

Status: built 2026-12-04. Riders get a notice when most passings in one of their riding sessions were read poorly,
because a weak transponder battery is the usual cause.

## Rule

- A passing is a **poor read** when the decoder flagged it with low strength, low hits or low battery
  (`PassingObservedV1.LowStrength`, `LowHits`, `LowBattery`, carried on `PassingRecordedV1` and stored on
  `statistics.passing_fact`). Each decoder system applies its own thresholds when it sets these flags, so the rule
  needs no per-decoder numbers. Raw strength and hits stay in Timing (loop health) and are not used. An agent that
  sends no flags never makes a read poor, so its riders are never warned.
- A riding session (the same sessions riders see, `statistics.riding_session`) **warns** when it has at least
  `MinimumPassings` (10) passings and strictly more than `PoorShare` (50 %) of them are poor reads. Same-instant
  duplicates on one timing point count once, as in the session.
- Only sessions with an owner warn: the notice goes to the session's `StatsProfileUserId`, the transponder's owner at
  the session start. Unowned transponders are skipped.

## Duplicates, recomputes and replays

The recompute worker evaluates every session it rebuilds, in the same transaction, and adds at most one
`statistics.transponder_battery_warning` row: for the newest qualifying session, and only when

- the session's last passing is within `RecentWindow` (3 hours) of now, so recomputes and replays of old history stay
  quiet;
- the session has no warning yet (unique on `session_id`); and
- the transponder had no warning within `Cooldown` (7 days).

## Delivery

The live-lane Statistics processor's `BatteryWarningDeliveryWorker` sends pending rows every 30 seconds as a
`warning` notice to one user through the Notifications API, `PUT /api/system/notifications/{id}`, with the row id as
the notice id (a retry after a lost response is a no-op). The notice is active for `NoticeDuration` (7 days) and
auto-hides for a day once seen, like any warning. Failures back off from 30 seconds to an hour; a row older than
`DeliveryGiveUp` (1 day) is abandoned. Delivered and abandoned rows are deleted after `Retention` (90 days).

The notice text, in English and Norwegian Bokmål, gives the number and share of poor reads and how many had each
flag, and suggests charging or replacing the transponder or moving it closer to the track. It names no time, so no
time zone conversion is needed.

## Authorization

The Notifications route needs `Notifications.Send` (`notifications.send` on the platform). The `statistics-processor`
service realm role carries it (`AccessRealmRoles.ServicePermissions`), so existing realms need no change; platform
admins hold it too. The API takes the recipient's issuer from the caller's token, so the recipient is always a user of
the caller's own realm.

## Settings

`Statistics:BatteryWarning` on the Statistics processor: `Enabled`, `PoorShare`, `MinimumPassings`, `RecentWindow`,
`Cooldown`, `NoticeDuration`, `DeliveryGiveUp`, `DeliveryPollInterval`, `Retention` (see `BatteryWarningOptions`).
The processor needs `services__module-notifications-api__http__0`; the chart and AppHost set it.
