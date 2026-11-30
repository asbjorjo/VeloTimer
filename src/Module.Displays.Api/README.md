# Displays API

Internal API behind the WebUI BFF; see [api/displays-contract.md](../../api/displays-contract.md) and
[docs/info-screens-plan.md](../../docs/info-screens-plan.md).

Admin routes need the `Displays.Admin` policy (`displays.manage` on any facility or the platform, from an Access
grant or the `velotime-admin` realm role; see [api/access-contract.md](../../api/access-contract.md)). Handlers then
check `displays.manage` on the display's facility and filter the list to granted facilities; shared images can be
listed and uploaded by any holder, renamed or deleted only when every display using them is managed (see
[api/displays-contract.md](../../api/displays-contract.md#routes)). The public display by slug and asset bytes are anonymous. The facility dependency route uses
`Administration.References`. Creating a display, or moving it to another facility, looks the facility up through the
Facilities references API with the caller's bearer, so the API needs `services__module-facilities-api__http__0`.
Composed content (`GET /api/displays/slug/{slug}/content` and the preview) reads Statistics and the facility name
anonymously, so it also needs `services__module-statistics-api__http__0`, and the shared cache (`ConnectionStrings__cache`).

Tests: `src/Module.Displays.Api.Test`, PostgreSQL via `DISPLAYS_API_TEST_ADMIN_CONNECTION`.
