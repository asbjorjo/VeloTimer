# Notifications core

`NotificationsDbContext` owns the `notifications` schema in `velotimedb`. See
[docs/notifications-plan.md](../../docs/notifications-plan.md) for the design.

- `notice`: admin-authored notice in English and Norwegian Bokmål, severity, audience (everyone, signed-in, role,
  user), `starts_at_utc` and an optional exclusive `ends_at_utc`. An end at or before the start is a cancelled
  notice. `version` is an optimistic concurrency token.
- `notice_hide`: one row per signed-in reader (`issuer`, `subject`) and notice. `hidden_until_utc` null means
  hidden until the notice ends. Rows cascade with their notice.

`NotificationService` is the only entry point: the reader list, hide and show again, and admin CRUD. Validation
rules are shared with the UI through `NotificationRules` in the Interface project. There is no outbox, processor or
scheduled work: clients compute start and end times from the dates in the active list and poll.
