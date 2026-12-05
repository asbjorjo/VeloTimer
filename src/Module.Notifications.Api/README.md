# Notifications API

Internal API behind the WebUI BFF; see [docs/notifications-plan.md](../../docs/notifications-plan.md).

| Route | Auth | Result |
|---|---|---|
| `GET /api/notifications/active?facilityId=` | anonymous or bearer | `ActiveNotificationsDTO`: global notices plus those about each `facilityId` (repeatable, at most 10), active now or starting within 24 h, with the caller's hide |
| `PUT /api/notifications/{id}/hide` | bearer | 204. Body `{ "for": "good" \| "day" }`; allowed options follow severity. Unknown or ended notice: 204 |
| `DELETE /api/notifications/{id}/hide` | bearer | 204, idempotent |
| `GET /api/admin/notifications` | `Notifications.Admin` | the notices the caller manages (all on the platform, else their facilities'), newest start first |
| `GET/PUT /api/admin/notifications/{id}` | `Notifications.Admin` | one notice; PUT replaces it (409 on stale `expectedVersion`) |
| `POST /api/admin/notifications` | `Notifications.Admin` | 201 with the notice |
| `POST /api/admin/notifications/{id}/end` | `Notifications.Admin` | ends it now (cancels it if not started) |
| `GET /api/notifications/references/facilities/{id}/dependencies` | `Administration.References` | `DependencySummary` of the facility's notices that have not ended (Facilities deletion check) |

`Notifications.Admin` opens for `notifications.manage` anywhere. Each notice is then checked against its
`facilityId` (`NotificationAccess`): facility admins manage their facilities' notices; global notices (no
`facilityId`) and notices to one user need the permission on the platform (403 otherwise). A notice's facility must
exist in Facilities (`facilityId: not_found`, 503 when Facilities cannot answer).

Validation failures return a `ValidationProblem` keyed by camelCase field path (for example
`content.english.title`) with codes from `NotificationRules`. Other failures return ProblemDetails with a `code`
extension (`NotificationErrorCodes`). An invalid or expired bearer on the active list is treated as anonymous.

Tests: `src/Module.Notifications.Api.Test`, PostgreSQL via `NOTIFICATIONS_API_TEST_ADMIN_CONNECTION`.
