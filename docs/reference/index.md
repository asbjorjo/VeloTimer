---
title: Code reference
---

# VeloTime code reference

Classes, messages and settings in the VeloTime source code, generated from its doc comments. It covers
the public types and HTTP endpoints of the latest stable release.

| Section | What is in it |
| --- | --- |
| [Agents and contracts](contracts/VeloTime.Agent.yml) | The `VeloTime.Agent` library for building timing agents, and the DTOs, events and commands the services share |
| [Services](services/VeloTime.Module.Common.yml) | The domain services (Timing, Statistics, Facilities and the others), their APIs and processors, and the shared infrastructure |
| [Web and MCP](web/VeloTime.WebUI.Mud.Client.Services.yml) | The Blazor web app, its backend-for-frontend, the design tokens and the MCP server |
| [HTTP API](api/index.html) | The endpoints and models of every service, from their OpenAPI specifications |

## Guides

These live in the repository:

- [Building apps on VeloTime live lap times](https://github.com/asbjorjo/VeloTimer/blob/master/docs/app-developer-guide.md)
- [Agent onboarding](https://github.com/asbjorjo/VeloTimer/blob/master/docs/agent-onboarding.md)
- [HTTP API contracts](https://github.com/asbjorjo/VeloTimer/tree/master/api)
- [All guides and runbooks](https://github.com/asbjorjo/VeloTimer/blob/master/docs/README.md)
