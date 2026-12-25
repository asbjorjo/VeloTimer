# VeloTime.Ui.Tokens

The VeloTime "Track lines" design as plain web assets, with no UI framework, for every host that shows VeloTime:
WebUI today, and later a separate display host or a Tizen screen app.

| File (`wwwroot/`) | What it is |
| --- | --- |
| `velotime-tokens.css` | `@font-face` rules and the `--vt-*` custom properties: brand colours, light and dark schemes, status tones, font stacks, radii. |
| `fonts/` | Self-hosted Inter and Barlow Semi Condensed (SIL OFL, licences beside the files). |
| `theme.js` | Light/dark/system switcher (`window.velotimeTheme`); keeps the `velotime-theme` and `velotime-dark` cookies and sets `data-vt-theme` on `<html>`. |
| `velotime-display.css` | Info-screen styles (`.vt-display-*`): container-unit layout with viewport fallbacks, display light and dark themes. |
| `display.js` | Info-screen poll, rotation and reload loop for `/d/{slug}`. |
| `display-track.js` | Live riders on the track map panel of `/d/{slug}`; loaded only by screens that have one. The Facilities map uses its helpers for its rider dots. |

`VeloTimePalette` (C#) holds the same scheme colours for hosts that theme a component library (WebUI builds its
MudBlazor theme from it). A test in `VeloTime.Platform.Test` fails when the C# values and `velotime-tokens.css` differ.

## Colour scheme

Light is the default. Put `data-vt-theme="dark"` (or `"light"`) on `<html>` to choose; with no attribute the browser's
`prefers-color-scheme` decides. The classes `vt-theme-light` and `vt-theme-dark` force a scheme for one subtree.

## Using it

- **.NET host:** reference the project (or the `VeloTime.Ui.Tokens` package from the GitHub Packages feed) and link
  `_content/VeloTime.Ui.Tokens/velotime-tokens.css`.
- **Plain web app (for example Tizen):** copy `wwwroot/` from the package (`staticwebassets/`) into the app and link
  `velotime-tokens.css`; the font URLs are relative to it.

Style with the tokens (`var(--vt-surface)`, `var(--vt-line)`, `var(--vt-text-muted)` ...), never with a component
library's own variables, so the design stays portable.
