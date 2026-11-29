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
