# VeloTime

[![Stable release build](https://img.shields.io/github/actions/workflow/status/asbjorjo/VeloTimer/production-release.yml?style=flat-square&branch=master&label=stable)](https://github.com/asbjorjo/VeloTimer/actions/workflows/production-release.yml)
[![Development release build](https://img.shields.io/github/actions/workflow/status/asbjorjo/VeloTimer/development-release.yml?style=flat-square&branch=develop&label=development)](https://github.com/asbjorjo/VeloTimer/actions/workflows/development-release.yml)
[![Contributors](https://img.shields.io/github/contributors/asbjorjo/VeloTimer?style=flat-square&color=%23512BD4)](https://github.com/asbjorjo/VeloTimer/graphs/contributors)
[![Forks](https://img.shields.io/github/forks/asbjorjo/VeloTimer?style=flat-square&color=%23512BD4)](https://github.com/asbjorjo/VeloTimer/network/members)
[![Stars](https://img.shields.io/github/stars/asbjorjo/VeloTimer?style=flat-square&color=%23512BD4)](https://github.com/asbjorjo/VeloTimer/stargazers)
[![Issues](https://img.shields.io/github/issues/asbjorjo/VeloTimer?style=flat-square&color=%232EA043)](https://github.com/asbjorjo/VeloTimer/issues)
[![License](https://img.shields.io/github/license/asbjorjo/VeloTimer?style=flat-square&color=%230b0)](#license)
[![LinkedIn](https://img.shields.io/badge/LinkedIn-asbjorjo-blue?style=flat-square)](https://linkedin.com/in/asbjorjo)

VeloTime turns the passings recorded by a track's timing system into lap times and statistics for riders, coaches and
the people who run the track. It is made for velodromes first, and also supports speed skating tracks.

- **Riders** follow their sessions, personal bests and progress, and can export sessions to Strava or as files.
- **Coaches** see the sessions and live lap times of riders who invited them.
- **Tracks** get results, a Hall of Fame, info screens for the hall, and an overview of activity and equipment.
- **Developers** can build on the [live lap times API](docs/app-developer-guide.md) or connect a new timing system with
  the [agent library](agent/README.md).

The production site is [veloti.me](https://veloti.me). VeloTime is in active development, so APIs and features can still
change.

## How it fits together

An agent at the track sends each transponder passing to the platform, which computes laps and statistics and shows them
on the web, on info screens and through APIs. The platform is a set of .NET services orchestrated with
[Aspire](https://aspire.dev), with a Blazor web app, PostgreSQL, Azure Service Bus and Keycloak, and it is deployed to
Kubernetes with Helm. [AGENTS.md](AGENTS.md#architecture) describes the architecture and conventions.

| Folder | Contents |
| --- | --- |
| [src/](src) | Services, web app and their tests |
| [agent/](agent/README.md) | Library and simulator for timing agents |
| [api/](api) | OpenAPI documents and API contracts |
| [charts/](charts/velotime/README.md) | Helm charts |
| [docs/](docs/README.md) | Guides, runbooks and design records |

## Getting started

The quickest way in is the [dev container](.devcontainer/devcontainer.json), which has every tool installed. Otherwise
you need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), [Node.js](https://nodejs.org) 22 or later
and [Docker](https://docs.docker.com/get-started/get-docker/).

```shell
git clone https://github.com/asbjorjo/VeloTimer.git
cd VeloTimer
export OIDC_AUDIENCE=https://build.invalid   # needed by builds and tests
dotnet build VeloTimer.sln
dotnet test VeloTimer.sln
```

Database tests are skipped unless PostgreSQL is configured. To run the whole system locally you also need an Azure
Service Bus namespace. The [development guide](docs/guides/development.md) covers both.

## Contributing

Bug reports and ideas are welcome as [issues](https://github.com/asbjorjo/VeloTimer/issues); please open one before you
start on a larger change.

1. Branch from `develop`, and open your pull request against it. `master` holds the stable releases.
2. Write commit messages and pull request titles as [Conventional Commits](https://www.conventionalcommits.org) with a
   scope, for example `fix(timing): validate passing timestamps`. The changelog is built from them.
3. Update the tests and documentation your change affects. [AGENTS.md](AGENTS.md) has the full conventions, for people
   and coding agents alike.

## Documentation

- [Documentation index](docs/README.md): guides, runbooks and plans
- [Code and HTTP API reference](https://asbjorjo.github.io/VeloTimer/)
- [Changelog](CHANGELOG.md)

## License

No license has been chosen yet, so all rights are reserved.

## Contact

Asbjørn L. Johansen, [@asbjorjo](https://github.com/asbjorjo), asbjorjo@gmail.com
