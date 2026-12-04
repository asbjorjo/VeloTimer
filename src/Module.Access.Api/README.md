# Access API

App-owned authorization for people (docs/access-control-plan.md, contract in
[api/access-contract.md](../../api/access-contract.md)). Stores grants of the fixed role catalogue
(`Module.Access.Interface/AccessCatalog.cs`) on the platform, a facility or a rider, and single-use invites.

Every route needs a signed-in caller. `GET /api/access/me/snapshot` returns the caller's grant-based permissions;
other services call it with the caller's own bearer token through `Module.Common` (`HttpAccessSnapshotSource`) and
cache the answer for 30 seconds in the shared module cache, which Access evicts whenever a user's grants change.
The break-glass `velotime-admin` realm role and service-client realm roles are merged by each service from the token.

Needs `ConnectionStrings__velotimedb`, `ConnectionStrings__cache` and the Keycloak settings every module API uses.

Tests: `src/Module.Access.Api.Test`, PostgreSQL via `ACCESS_API_TEST_ADMIN_CONNECTION`.
