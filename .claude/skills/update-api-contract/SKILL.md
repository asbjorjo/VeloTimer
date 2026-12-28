---
name: update-api-contract
description: Change a VeloTimer HTTP API contract (endpoint, route, request/response DTO, status codes, or OpenAPI metadata) starting from its OpenAPI specification in api/specs, and propagate it through the NSwag clients, the host, consumers, and contract docs. Use whenever a Module.*.Api endpoint or a DTO it exposes changes.
---

# Update an API contract

The specification `api/specs/{domain}.yaml` is the contract and is written by hand. A change flows: **`api/specs/*.yaml` → generated client → host → consumers**, and all of it belongs in one commit.

- `Module.{Domain}.Client` generates its NSwag client from the specification (`OpenApiReference`).
- The host is hand-written. Building it writes the document it describes itself with to `artefacts/openapi/` (ignored by git), and `ApiContractTests` compares that with the specification: routes, operation IDs, parameters, bodies, statuses, schemas, and which operations need a token. Prose, tags, and ordering are not compared.
- `UseModuleConventions` (`src/Module.Common/ModuleOpenApi.cs`) makes the host describe numbers, enums, and authorization the way the specifications do.

## Consumers of each generated client

| Client | Consumers |
| --- | --- |
| `Module.Timing.Client` | `WebUI.Mud`, `Module.Statistics.Processor` |
| `Module.Facilities.Client` | `WebUI.Mud`, `Module.Statistics`, `Module.Statistics.Processor`, `Module.Displays`, `Module.Facilities.Api.Test` |
| `Module.Statistics.Client` | `WebUI.Mud`, `Module.Displays`, `Module.Export.Api`, `Module.Challenges.Api` |
| `Module.Profiles.Client` | `WebUI.Mud`, `Module.Profiles.Api.Test` |
| `Module.Notifications.Client` | `WebUI.Mud` |
| `Module.Displays.Client` | none yet (WebUI.Mud from info screens phase 3) |
| `Module.Challenges.Client` | `WebUI.Mud`, `Module.Displays`, `Module.Challenges.Api.Test` |
| `Module.Access.Client` | `WebUI.Mud` (Module.Common calls the snapshot route with a plain `HttpClient` over `Module.Access.Interface` DTOs) |

Recheck with `grep -l "Module.<Domain>.Client" src/*/*.csproj` if in doubt.

## Steps

1. Read the related contract record, if one exists (`api/*-contract.md`, `docs/*-plan.md`). If another specialist consumes the contract, settle the shape first (contract-first gate).
2. Edit `api/specs/{domain}.yaml`. Give every operation an `operationId` (it names the client method), and a `security` entry: `- Bearer: []`, or `[]` for an anonymous operation. Reuse `components/responses` for shared errors. Keep times in UTC and quantities in base SI units. An integer enum lists its values under `x-enum-values`; do not add `enum` to it, because NSwag generates an empty class for a nullable one. Lint it:

   ```bash
   REDOCLY_TELEMETRY=off npx --yes @redocly/cli@2.99.0 lint
   ```
3. Change the endpoint to match, following the existing route group, static handler, and `TypedResults` patterns, with `.WithName("<operationId>")`. Declare every result type in the handler signature so the host's document records all status codes; the conventions add 401 and 403 for protected endpoints. Then compare:

   ```bash
   OIDC_AUDIENCE=https://build.invalid dotnet test src/VeloTime.Platform.Test --filter ApiContractTests
   ```

   Each line of a failure names the place and what each side says. Decide which side is wrong: do not copy the host's document over the specification.
4. Build every consumer of the client (table above) and fix the compile errors, for example `dotnet build src/WebUI.Mud`. Operation IDs become generated method names, so renaming one is a breaking change for our own clients.
5. Update the contract tests that read the OpenAPI document or exercise the endpoint: `FacilitiesOpenApiContractTests`, `NotificationsApiContractTests`, and `TimingEndpointTests`, or the relevant `*.Api.Test`.
6. Update `api/*-contract.md` when the change affects a documented contract.
7. Commit the specification, endpoint, consumer fixes, tests, and docs together.

## Compatibility rules

- Additive changes (a new optional field, a new endpoint) are fine. Removing or renaming fields, routes, or operation IDs, or changing a status code, needs explicit approval and a plan for deployed consumers. The `release-compat` check runs oasdiff on `api/specs` and fails on a change that breaks callers until the pull request ticks a Release compatibility box.
- `WebUI.Mud` BFF endpoints re-expose some APIs to the browser. Update them when an underlying shape changes.
- A new API needs a specification in `api/specs`, an entry in `redocly.yaml`, and one in `docs/reference/api/index.html`. `api/keycloak*.yaml` are external specs that change only when Keycloak is upgraded.
