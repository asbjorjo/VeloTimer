# Notifications deployment notes

The Notifications API is included in the chart by default with its own image
(`ghcr.io/asbjorjo/velotime-module-notifications-api`, chart `global.image.tag`).
The Notifications migration hook runs before the API. There is no Notifications
processor; see [docs/notifications-plan.md](../../docs/notifications-plan.md).

The API is internal only. WebUI calls it through Kubernetes service discovery, and
browser requests to `/api/notifications/*` must reach the WebUI BFF on the WebUI
hostname. The API Service stays `ClusterIP` and the chart creates no API HTTPRoute;
`module-notifications-api.httpRoute.*` overrides are unsupported.

If `module-notifications-api.existingSecret` is set, it must include
`ConnectionStrings__velotimedb`. The API no longer needs Redis or a Data Protection
key ring.

Notifications use no Service Bus topic and no SignalR backplane, and WebUI needs no
`MessageBus` connection. See [docs/notifications-platform.md](../../docs/notifications-platform.md)
for upgrading from the old platform (the unused `velotime-notifications` topic is not
deleted by the topology job).

# Displays deployment notes

The Displays API (info screens, see [docs/info-screens-plan.md](../../docs/info-screens-plan.md))
is included in the chart by default with its own image
(`ghcr.io/asbjorjo/velotime-module-displays-api`, chart `global.image.tag`). The
`displays` migration hook (`velotime-module-displays-migration`) runs before the API,
controlled by `module-displays-api.migration.enabled` and `migrationJobs.domains.displays`.
There is no Displays processor and no Service Bus topic.

The API is internal only: the Service stays `ClusterIP` and the chart creates no API
HTTPRoute. WebUI discovers it through `services__module-displays-api__http__0`. The
Displays API calls the Facilities API to check facility references on save, and the
Facilities API calls the Displays API before deleting a facility; both ConfigMaps carry
the matching `http://module-*-api/` discovery entries.

If `module-displays-api.existingSecret` is set, it must include
`ConnectionStrings__velotimedb` and `ConnectionStrings__cache` (the shared Valkey cache,
used for composed screen snapshots). Administrators need a Displays grant on the Access
page or the `velotime-admin` Keycloak realm role.

# MCP server deployment notes

The MCP server for AI assistants ([docs/mcp-server-plan.md](../../docs/mcp-server-plan.md), image
`ghcr.io/asbjorjo/velotime-mcp`) is off by default. `mcp.enabled: true` deploys it with an HTTPRoute on
the gateway; give it a host in `mcp.httpRoute.hostnames` (for example `mcp.development.veloti.me`), since the
MCP endpoint is the host's root. It has no database, cache or Service Bus: it calls the Statistics,
Facilities, Conditions and Access APIs through `services__module-*-api__http__0`. Personal access tokens
(scope `mcp:read`) are checked with Access. Sign-in through Keycloak (phase 2) is on when
`mcp.oauth.resource` names the server's URL (needs `global.oidcAuthority`): the realm needs the
`velotime-mcp` public client and client scope and the `velotime.mcp.server` token exchange client (velotime-infra
keycloak-app-clients job). With `mcp.keycloakIdentity.enabled` the exchange client signs in with the pod's
service account token; otherwise put `Mcp__OAuth__ClientSecret` in `mcp.existingSecret`.

# Conditions deployment notes

The Conditions API (atmospheric conditions and air density, see
[docs/atmospheric-conditions-plan.md](../../docs/atmospheric-conditions-plan.md)) is included in the
chart by default with its own image (`ghcr.io/asbjorjo/velotime-module-conditions-api`). The
`conditions` migration hook (`velotime-module-conditions-migration`) runs before the API, controlled
by `module-conditions-api.migration.enabled` and `migrationJobs.domains.conditions`. There is no
processor and no Service Bus topic: the API fetches MET Norway's Locationforecast itself, hourly per
facility with a map pin (one replica claims each fetch).

MET's terms of service need a contact (an e-mail address or URL) in the User-Agent. Set
`module-conditions-api.met.contact` in the deployment's values, or, where the values are public, put
`Conditions__Met__Contact` in the `existingSecret` (the pod reads the Secret as environment; infra
uses the vault secret `velotime-met-contact`). While it is empty the fetcher stays off and logs a warning. `module-conditions-api.met.enabled: false` turns fetching off altogether.
Pods need egress to `https://api.met.no`.

The API is internal only (`ClusterIP`, no HTTPRoute). WebUI discovers it through
`services__module-conditions-api__http__0`, and it reads facilities through
`services__module-facilities-api__http__0`. If `module-conditions-api.existingSecret` is set, it must
include `ConnectionStrings__velotimedb` and `ConnectionStrings__cache`.

# Access deployment notes

The Access API (app-owned authorization, see
[docs/access-control-plan.md](../../docs/access-control-plan.md)) is included in the chart by
default with its own image (`ghcr.io/asbjorjo/velotime-module-access-api`, chart
`global.image.tag`). The `access` migration hook (`velotime-module-access-migration`) runs
last, controlled by `module-access-api.migration.enabled` and `migrationJobs.domains.access`.
There is no Access processor, no Service Bus connection and no Keycloak client secret.

The API is internal only: the Service stays `ClusterIP` and the chart creates no API
HTTPRoute. Every module API and WebUI load the caller's permission snapshot from it, so
each of their ConfigMaps carries `services__module-access-api__http__0:
http://module-access-api/`. The Access API itself calls no other module API.

If `module-access-api.existingSecret` is set, it must include
`ConnectionStrings__velotimedb` and `ConnectionStrings__cache` (the shared Valkey cache, which
holds the permission snapshots other services read and Access evicts on grant changes).

The per-module human realm roles (`facilities-admin`, `timing-admin`, `statistics-admin`,
`displays-admin`) are gone; grant platform roles on the Access page instead. A realm
import does not change an existing realm, so delete those four roles by hand there.
