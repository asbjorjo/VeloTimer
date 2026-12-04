# Displays API and core tests

- `DisplayRulesTests`: shared validation and normalisation (slug, ranges, layouts and slots, per-kind panel
  settings, periods) without a database.
- `AssetInspectorTests`: type detection from content and size reading for PNG, JPEG, WebP and SVG; size cap.
- `SvgSanitizerTests`: hostile SVG samples (script, foreignObject, event attributes, script and external URLs,
  animations targeting href, CSS `@import`/`url()`/escapes, processing instructions, DTDs and entities).
- `DisplaysApiTests`: the real API host with locally signed JWTs against PostgreSQL (permissions, CRUD, whole-display
  PUT, 409 on a stale or concurrent version, validation paths, preview, public read by slug, facility dependencies,
  uploads, asset headers and ETag, assets in use).
- `DisplayPeriodResolverTests`: period bounds in Europe/Oslo and other zones, DST days, ISO weeks, season rollover
  and year-end seasons, a custom zone with a gap and an ambiguous midnight.
- `DisplayContentComposerTests`: composition of every panel kind against `FakeDependencies` (fake Statistics and
  Facilities behind the generated clients) and a recording in-memory FusionCache: query formatting, cache keys and
  lifetimes, per-panel failure, notConfigured reasons, activity clamping, preview placeholders, ETag.
- `DisplayContentApiTests`: the content endpoint (ETag, 304, 404, partial dependency failure), preview composition
  and last seen, against PostgreSQL.

PostgreSQL cases skip unless `DISPLAYS_API_TEST_ADMIN_CONNECTION` targets `Database=postgres` on a disposable
server; the fixture creates and drops its own database. A skipped test is not a pass.

```sh
OIDC_AUDIENCE=https://build.invalid \
DISPLAYS_API_TEST_ADMIN_CONNECTION='Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=outbox-tests' \
dotnet test src/Module.Displays.Api.Test
```
