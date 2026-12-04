# Notifications API and core tests

- `NotificationRulesTests`: shared validation and hide-option rules (no database).
- `NotificationServiceTests`: `NotificationService` against PostgreSQL (audience, lookahead, ordering, hides,
  optimistic version, validation, migration result).
- `NotificationsApiTests`: the real API host with locally signed JWTs (anonymous and invalid bearer fall back to
  the public list, admin permission, hide over HTTP, ProblemDetails codes).

PostgreSQL cases skip unless `NOTIFICATIONS_API_TEST_ADMIN_CONNECTION` targets `Database=postgres` on a disposable
server; the fixture creates and drops its own database.

```sh
OIDC_AUDIENCE=https://build.invalid \
NOTIFICATIONS_API_TEST_ADMIN_CONNECTION='Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=outbox-tests' \
dotnet test src/Module.Notifications.Api.Test
```
