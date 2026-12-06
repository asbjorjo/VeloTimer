# Notifications platform and deployment

How the Notifications service is wired and deployed. The design and its decisions are in
[notifications-plan.md](notifications-plan.md); the API contract is in
[api/VeloTime.Module.Notifications.Api.json](../api/VeloTime.Module.Notifications.Api.json).

## Components

| Component | Role | Dependencies |
| --- | --- | --- |
| `module-notifications-api` | Notices, server-stored hides for signed-in readers, admin CRUD. Internal only. | `velotimedb` (schema `notifications`), Keycloak bearer tokens |
| `module-notifications-migration` | Applies the `notifications` schema migrations, then exits. | `velotimedb` |
| `frontend` (WebUI BFF) | Browser routes `/api/notifications/*` and `/api/admin/notifications/*`; anonymous and session hides in cookies; prerenders the banner and bell. | Notifications API through service discovery |
| `module-statistics-processor` (live lane) | Sends transponder battery warnings to one rider with `PUT /api/system/notifications/{id}` ([transponder-battery-warning.md](transponder-battery-warning.md)). | Notifications API through service discovery, `notifications.send` |

There is no Notifications processor, no Service Bus topic or subscription, no SignalR hub and no Data Protection key
ring for notices. Readers poll the BFF every 2 minutes with an ETag, and refresh at the next start, end or hide
expiry and when the tab becomes visible.

The API needs only the `velotimedb` connection and the usual OIDC settings. It does not use Redis. WebUI still uses
the shared cache for its own Data Protection keys (sign-in cookies), not for notifications.

## AppHost

`module-notifications-api` references `velotimedb` and Keycloak and waits for `module-notifications-migration`.
`frontend` and `module-statistics-processor` reference the API. Neither has a Service Bus or topology job dependency for notifications.

## Kubernetes / Helm

- The umbrella chart deploys the API and runs the Notifications migration as an ordered pre-install/pre-upgrade
  Job. `migrationJobs.domains.notifications` supports the same database and secret overrides as other modules.
- If `module-notifications-api.existingSecret` is set, it must provide `ConnectionStrings__velotimedb`. No cache or
  message bus connection is needed.
- WebUI's Secret carries only the cache connection; it has no `ConnectionStrings__MessageBus`.
- The API Service stays `ClusterIP` and the chart has no API HTTPRoute. Legacy `module-notifications-api.httpRoute.*`
  values are ignored. Browser requests to `/api/notifications/*` must reach the WebUI BFF on the WebUI hostname.
- Admin routes require the `velotime.admin` permission in both the BFF and the API.

## Upgrading from the old notifications platform

- The topology job does not delete topics it no longer declares. The old `velotime-notifications` topic (with its
  `webui-notifications` subscription) is unused and harmless; delete it from the Service Bus namespace once, for
  example with `az servicebus topic delete --name velotime-notifications ...`.
- Remove any `module-notifications-processor` deployment, External Secret or values left by an older release.
- The old Redis key `velotime:notifications-api:dataprotection-keys` is no longer read and can be deleted.
- The first migration of the rewrite drops and recreates the `notifications` schema; old notices and dismissals are
  not kept.
