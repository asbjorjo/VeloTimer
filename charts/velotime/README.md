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

Until the WebUI part of the rewrite lands, WebUI still consumes the
`webui-notifications` subscription (`MessageName = 'NotificationsRefreshRequestedV1'`)
and uses the shared Redis as its SignalR backplane. Nothing publishes to it anymore;
both are removed in the platform cleanup phase.
