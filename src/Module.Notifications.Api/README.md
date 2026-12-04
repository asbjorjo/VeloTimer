# Notifications API

Internal API behind the WebUI BFF; see [docs/notifications-plan.md](../../docs/notifications-plan.md).

| Route | Auth | Result |
|---|---|---|
| `GET /api/notifications/active` | anonymous or bearer | `ActiveNotificationsDTO`: notices active now or starting within 24 h, with the caller's hide |
| `PUT /api/notifications/{id}/hide` | bearer | 204. Body `{ "for": "good" \| "day" }`; allowed options follow severity. Unknown or ended notice: 204 |
| `DELETE /api/notifications/{id}/hide` | bearer | 204, idempotent |
| `GET /api/admin/notifications` | `Notifications.Admin` | all notices, newest start first |
| `GET/PUT /api/admin/notifications/{id}` | `Notifications.Admin` | one notice; PUT replaces it (409 on stale `expectedVersion`) |
| `POST /api/admin/notifications` | `Notifications.Admin` | 201 with the notice |
| `POST /api/admin/notifications/{id}/end` | `Notifications.Admin` | ends it now (cancels it if not started) |

Validation failures return a `ValidationProblem` keyed by camelCase field path (for example
`content.english.title`) with codes from `NotificationRules`. Other failures return ProblemDetails with a `code`
extension (`NotificationErrorCodes`). An invalid or expired bearer on the active list is treated as anonymous.

Tests: `src/Module.Notifications.Api.Test`, PostgreSQL via `NOTIFICATIONS_API_TEST_ADMIN_CONNECTION`.
