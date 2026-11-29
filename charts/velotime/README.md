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
used for composed screen snapshots). Administrators need the `displays-admin` or
`velotime-admin` Keycloak realm role.
