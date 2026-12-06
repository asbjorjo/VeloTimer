# VeloTime.Module.Access.Api.Test

Tests for the Access module: the role catalogue, snapshots and policies (no database), and the Access API over
PostgreSQL (grants, invites, the last-facility-admin rule, owner-only coach invites and snapshot eviction).

The API tests skip unless `ACCESS_API_TEST_ADMIN_CONNECTION` points at a PostgreSQL server's `postgres` database,
for example `Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=outbox-tests`. Each run creates
and drops its own database.
