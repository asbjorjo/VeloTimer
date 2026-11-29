# Displays core

`DisplaysDbContext` owns the `displays` schema in `velotimedb`. See
[docs/info-screens-plan.md](../../docs/info-screens-plan.md) for the design and
[api/displays-contract.md](../../api/displays-contract.md) for the API.

- `display`: an info screen bound to one facility, with a unique `slug`, theme, language, IANA `time_zone`, season
  months and `refresh_seconds`. `header` and `footer` are owned jsonb columns. `version` is an optimistic
  concurrency token incremented on every save.
- `display_page`: ordered pages (`order` is the position), each with a layout and a duration. Cascades with its display.
- `display_panel`: one panel per page slot, `kind` plus the normalised kind-specific `settings` (jsonb, camelCase,
  string enum codes). Cascades with its page.
- `display_asset`: uploaded PNG, JPEG, WebP or sanitized SVG bytes (at most 1 MB) with size and SHA-256.
- `display_asset_use`: the assets each display references, rewritten on every save. Its restricting foreign key
  keeps an asset in use from being deleted, also under a concurrent save.

`DisplayService` and `DisplayAssetService` are the only entry points. A save replaces the display and all its pages
and panels in one transaction; the versioned row update runs first, so a concurrent writer gets a 409. Validation
rules live in `DisplayRules` in the Interface project so the editor can share them. `Assets/AssetInspector` detects
the type from the content and `Assets/SvgSanitizer` sanitizes SVG. There is no outbox or processor.

`Content/` composes what screens render: `DisplayPeriodResolver` turns panel periods into UTC bounds in the display's
time zone, `DisplayContentComposer` reads the anonymous Statistics info-screen endpoints and the facility name through
the generated Statistics and Facilities clients and caches each panel in the shared HybridCache, `DisplayContentETag`
computes the public ETag, and `DisplayLastSeen` keeps "last seen" per display in the cache only. See
[Composed content](../../api/displays-contract.md#composed-content).
