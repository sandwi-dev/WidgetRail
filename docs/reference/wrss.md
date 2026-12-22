# WRSS styling contract

See the [declarative UI reference](declarative-ui.md) for node kinds, stable
IDs, classes, and interaction state. See [troubleshooting](../users/troubleshooting.md)
for common validation and renderer-integration problems. The separate
[settings and global themes](settings-and-themes.md) guide distinguishes this
implemented widget-local language from the global cascade and data-only theme
package workflow.

Parser acceptance does not guarantee a WinUI mapping. Follow the
[WinUI authoring contract](winui-authoring.md) for supported layout and control
properties; `wrail validate` reports known unsupported layout declarations.

WRSS is the safe, renderer-neutral styling language for the overlay and host-rendered widgets. The production parser/model lives in `src/WidgetStyling`; the `wrail validate` command consumes the same library.

```css
:root {
  --accent: #8b5cf6;
  --surface: rgba(18, 18, 24, 0.90);
  --motion-fast: 140ms;
}

button.primary:focused {
  background: var(--surface);
  outline-color: var(--accent);
  scale: 1.04;
  transition-duration: var(--motion-fast);
}
```

## Rich preview frame

Global themes and widget styles can style the host-owned `preview` and
`preview-footer` parts. These use the normal platform, user-theme, then widget
cascade for both read-only and interactive focus previews, including deferred
content. Each part receives the owning `FocusPresentationSurface` ID and style
classes. Only selectors explicitly naming that part role apply: a generic owner
class continues to style ordinary content without changing its popup chrome.

For example, a surface with the `capture-gallery-preview` class can use:

```css
preview.capture-gallery-preview { padding: 0px; }
preview-footer.capture-gallery-preview { padding: 8px 12px 12px; }
```

This leaves unrelated previews, such as filters, at their theme defaults.
Indexed previews use the enclosing surface's identity and classes, not row
positions or visible labels. Part styles remain attached to the current
presentation or indexed lease and refresh through the existing style pipeline.
The host consumes base part styles; live `:focused`/`:pressed` chrome states and
custom footer glyph/text typography are not exposed by these parts.

`padding` accepts the existing one-to-four-value spacing shorthand. There are no
`padding-left`/`padding-top` longhands. The frame defaults to 12px; the footer box
defaults to 8px top padding and zero on the other edges. The frame supports the
paint, border, depth and spacing properties below. The footer supports padding,
margin, background, border, corner radius and opacity through the ordinary
native style adapter; its hint content keeps host accessibility and input rules.
Absent part payloads retain the global-theme fallback.

```css
preview {
  padding: 12px;
  background-material: acrylic;
  background-tint-opacity: .35;
  background-luminosity-opacity: .25;
  background: var(--surface-raised);
  opacity: 0.92;
  surface-shading: .035;
  corner-radius: 10px;
  border-width: 1px;
  border-color: var(--depth-lowlight);
  border-top-color: var(--depth-highlight);
  border-bottom-color: var(--depth-lowlight);
  shadow-color: var(--depth-shadow);
  shadow-blur: 12px;
  shadow-offset-x: 0px;
  shadow-offset-y: 4px;
}
```

For the `standard` material, `opacity` affects only the background fill, multiplied by its colour alpha;
text and controls remain opaque. It defaults to 0.92: a slight transparency that
reveals underlying content.
`background-material` accepts `standard` (a shaded solid/alpha fill)
or `acrylic` (WinUI's native in-app frosted material). Built-in themes use
acrylic with the following preset; Mineral Light increases tint to .55 and
luminosity to .5 to support dark text over darker content. Custom themes can
override these settings:

```css
preview {
  background-material: acrylic;
  background: var(--surface-raised);
  background-tint-opacity: .35;
  background-luminosity-opacity: .25;
}
```

For acrylic, `background` supplies the tint colour and `background-tint-opacity`
controls tint strength from 0 to 1 (built-in default .35).
`background-luminosity-opacity` controls the additional luminosity tint from 0
to 1 (built-in default .25); `auto` delegates it to WinUI. The preset above reveals
more of the frosted backdrop; dense tint/automatic luminosity can look nearly
solid over similarly coloured content. Acrylic ignores `opacity`,
background colour alpha and `surface-shading`; its native material controls the
backdrop/luminosity/noise combination. The brush and content stay fully opaque as
composited layers, so an unavailable effect can fall back to a solid tint colour.
The separate tint setting is intentional: tint density is not subtree opacity.
`background-blur` does not configure acrylic's blur radius.

High contrast replaces either material with the Windows surface/text pair and
a two-DIP outline. Reduced transparency detaches acrylic and makes the fill
opaque. Windows also controls acrylic's native fallback when advanced effects
are unavailable. These frame properties apply to the scoped `preview` part as well as its global role. Panel containers also
support the opt-in material properties described below.

In-app acrylic samples compatible content in the same compositor. It is not a
desktop/game backdrop or a screen-capture effect; separate HWND/WebView surfaces
are not guaranteed backdrop inputs. The host reuses one brush per open preview,
detaches it when switching material or closing, and has no managed blur loop.
Gameplay GPU impact has not been measured. Themes can select `standard` for
a shaded fill without native blur.

Frame lengths use logical pixels: radius is bounded to 0–24, border width to 0–4,
shadow blur to 0–24 and each shadow offset to −12–12. Shading is bounded to
−.25–.25. Placement reserves the shadow footprint inside the widget viewport;
a large shadow can reduce the available content size on small surfaces. Theme
changes update the existing frame without changing focus or recreating controls.

The frame provides 12 DIP of content padding. Avoid adding another outer padded
card around preview content. Internal sections, spacing and typography remain
widget-owned. The existing preview width, height, content-fitting and input
options are unchanged.

## Dialog size

For a centered dialog containing a short prompt or status, use `height: auto`
with an optional `max-height`. The native panel measures its current content
and respects the widget viewport. Long indexed pickers can retain an explicit
height to reserve space for their list.

## Panel materials

Stack, Row, Grid, Scroll and focus-presentation containers, including modal
panels (`.wrail-modal`), also support the three `background-material` /
`background-tint-opacity` / `background-luminosity-opacity` properties. Their
`opacity` remains ordinary container opacity, so leave it unset to keep text
sharp. Containers retain solid/alpha backgrounds unless they explicitly choose
`acrylic`. Keep inner rows, buttons and artwork on ordinary fills. The theme tokens
`--acrylic-tint-opacity` and `--acrylic-luminosity-opacity` provide consistent defaults
with stronger tinting in Mineral Light.

For a widget modal using acrylic, WinUI draws its shadow outside the panel and
reduces the painted backdrop veil to 40% of its authored strength. This lets
the material sample color from the underlying widget. The veil still blocks
input across the full modal layer. A standard or accessibility fallback fill
uses the full authored veil.


## Scrollbars

Scrollbars use the `scroll` container's computed style. Their appearance is
independent of its background and text color:

```css
scroll {
  scrollbar-width: 4px;
  scrollbar-track-color: var(--scrollbar-track);
  scrollbar-thumb-color: var(--scrollbar-thumb);
}
```

All built-in themes define these two tokens. The default width is 4 logical
pixels; `scrollbar-width` resolves to 2–8 logical pixels. A separate gutter on
the right reserves the bar's width plus a 6-pixel gap from content and a 2-pixel
outer inset. It stays reserved
while `ShowScrollbar` is enabled, even when content fits. The thumb follows the existing
scroll range, including estimated virtual-list extent, without fetching pages.
Its size can change as the list's known extent changes.

Visibility belongs to the widget's C# `ScrollElement.ShowScrollbar` option,
which defaults to `true`. A bar appears only for overflowing vertical content.
It cannot be focused, clicked or dragged. Host accessibility policy still
applies to its colors and transparency.

## Indexed row menus

An indexed action surface can show a **More options** button beside its
content. Apply the property to the row root in its base style.

```css
.song-row { context-menu-button: visible; }
```

The default is `hidden`. A visible button requires existing context actions.
It uses 36 logical pixels plus a 6-pixel gap, so check the available text
width before enabling it on narrow items. The host supplies the accessible
name, tooltip and native menu. Right-click, Shift+F10 and the declared
controller shortcut still use the same commands. Selection mode hides
the extra button. Reading groups and independent buttons keep their own
interaction model. No new action ID or focus stop is required.

## Selectors and cascade

Within a virtualized collection row, a nonfocusable decoration can use
`interaction-state-source: indexed-item` to apply its `:focused` and
`:pressed` rules with the native item container. The default is `self`.
For example, a controller hint can reserve its width with `opacity: 0` and
use `opacity: 1` on focus. Moving focus then keeps the game title in place.
The widget still declares the activation separately.

A selector is a single semantic compound: optional role, `#stable-id`, zero or more `.style-classes`, and the pseudo-states `:focused`, `:pressed`, `:selected`, `:disabled`, or `:busy`. Comma-separated selector lists are supported. Descendant/sibling combinators and attribute selectors are not. Disabled and Busy remain controller-focusable; these selectors style unavailable or pending activation without changing navigation membership.

Published nodes may carry at most 32 unique style classes. Each class is at
most 64 ASCII characters, begins with a letter or underscore, and then uses
only letters, digits, underscores, or hyphens. The SDK checks the same grammar
eagerly, and the protocol revalidates untrusted/raw snapshots.

Specificity is deterministic within one style layer: ID, then
classes/pseudo-states, then semantic role. Equal specificity is resolved by
document, rule, and declaration order. Imported documents appear before their
importer. Across the complete product cascade, built-in platform styles supply
the base, the selected global theme supplies defaults, and explicit
widget-package styles win. Resolved property maps enumerate keys in ordinal
order.

Variables are declared in `:root`. `var(--token)` and `var(--token, fallback)`
support forward references; missing variables and cycles prevent theme
publication. Host semantic tokens such as `--accent`, `--surface`, `--text`,
`--text-muted`, and `--focus` have safe defaults. A selected global theme
overrides those defaults, and an explicit widget-package definition overrides
the global value. When a widget omits a token, its declarations inherit the
selected theme or host default.

### Categorical data colors

Use `--data-red`, `--data-blue`, `--data-green`, `--data-gold`,
`--data-purple`, and `--data-orange` for categories, chart series, and domain
data. All built-in themes supply coordinated shades for their surfaces. These
tokens are independent of `--accent`/`--focus` and status meanings such as
`--danger` or `--warning`. Keep labels, patterns, or shapes alongside color.

For example, a resource value can use `color: var(--data-red, var(--text));`.
Do not define a fixed local palette when the user's theme should control it.
Custom themes can override these tokens; existing themes remain loadable and
inherit platform defaults. A standalone WRSS compilation without a platform
theme falls back to `--text`. Theme authors should verify data colors on their
normal, focused, and selected surfaces, including transparency and shading.
High-contrast presentation may replace the colors to preserve legibility.

### Color transparency

Every color property accepts `alpha(color, multiplier)`. It multiplies the
color's existing alpha; RGB channels are preserved. The multiplier must be a
finite number from `0` to `1`, or a percentage from `0%` to `100%`. Out-of-range
color components and multipliers are errors, not clamped values.

```css
.panel {
  background: alpha(var(--surface), .84);
  border-color: alpha(var(--border, var(--surface-muted)), 84%);
}
```

For example, `alpha(rgba(23, 26, 34, .98), .84)` computes to
`rgba(23, 26, 34, 0.8232)`. `alpha(transparent, .84)` remains transparent.
The color can be any supported hex, `rgb()`, `rgba()`, or nested `alpha()`
expression. Both arguments can use `var()` and its ordinary fallback rules;
tokens resolve through the theme cascade before the color is evaluated.
Up to 32 nested `alpha()` calls are allowed after token expansion. Existing
source-value and expanded-value size limits continue to apply.

Use color alpha for translucent panel fills and borders with fully readable
children. `opacity` is a separate presentation property: native WinUI applies it
to the entire element subtree, including text, controls, and artwork. An
`alpha()` expression is computed once by the trusted style compiler into an
ordinary RGBA color; widgets do not run code and frontends need no new color
function interpreter.

## Property allowlist

The canonical runtime list is `WrssPropertyCatalog.AllowedProperties`. It currently includes:

- Layout: `width`, `height`, min/max dimensions, `gap`, `padding`, `margin`,
  `align`, `justify`, `direction`, `overflow`, `flex-grow`, `flex-shrink`,
  `flex-basis`, and row-only `flex-wrap` (`nowrap` or `wrap`).
- Typography: `font-family`, `font-size`, `font-weight`, `letter-spacing`,
  `line-height`, `max-lines` (1–128; default 1), text alignment/overflow/transform, and `color`.
  Use a larger `max-lines` for natural wrapping of bounded long paragraphs inside
  scroll containers. The line count is a ceiling, not a reserved height; existing
  declarations keep their current limits.
- Surfaces: `background`, uniform `border-color`/`border-width`, independent
  `border-top|right|bottom|left-color` and
  `border-top|right|bottom|left-width`, outline color/width,
  `corner-radius`, `shape`, and opacity.
- Media: `aspect-ratio`, `object-fit`, `object-position`, `image-tint`, and
  `scrim-color`.
  A `Spacer` with `aspect-ratio` can reserve artwork-shaped space before content
  loads, using the same width/minimum/maximum and margin classes as a poster.
  It stays noninteractive; spacers without a ratio retain ordinary sizing.
  An explicit-track `Grid` also supports `aspect-ratio`: when its width is bounded
  and height is automatic, it measures a width-derived viewport, capped by the
  available height. Use a star row and column for media that must fit that viewport;
  an auto track still measures its content intrinsically. An explicit height takes
  precedence. Grids without a ratio retain ordinary native track sizing.
  `image-fallback: label` paints an image's accessibility label inside its slot
  when its source is unavailable and it has no retained pixels. It defaults to
  `none`. A successful replacement removes the label. Loading and cancellation
  do not indicate a missing image.
- Scroll indicators: `scrollbar-width`, `scrollbar-track-color`, and
  `scrollbar-thumb-color`.
- Effects: `scale`, `surface-shading`, `background-blur`, shadow color/blur/offset,
  `transition-duration`, and `transition-easing`.

Values are typed before reaching a renderer. Dimensions, spacing, scale, opacity, blur, border widths, and transition durations are bounded. Out-of-range finite values are clamped with a source-located warning; malformed values are errors.

Per-edge borders are additive overrides, not a second box model. An omitted
edge inherits the computed uniform border color/width; an authored edge replaces
only that side. Widths are bounded to 0–16 logical DIPs and colors use the same
safe color grammar as the uniform border. The WinUI style adapter applies supported edge colors and widths, including
transparent/zero-width sides,
without changing focus geometry or rounded clipping. Themes can therefore use
one-sided dividers without nesting extra surfaces.

`font-family` is a bounded family-name field, not browser font loading. The WinUI
adapter removes quote delimiters and passes the resolved value to XAML
`FontFamily`; font resolution belongs to WinUI. WinUI supports comma-separated
fallback families, for example `Segoe UI Variable Text, Segoe UI` or
`Bahnschrift, Segoe UI`. WidgetRail preserves this list; it does not need its own
CSS font resolver. Package paths, URLs and arbitrary font bytes are not permitted.
See the native [FontFamily contract](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.media.fontfamily).
Use a known installed family such as `Consolas` for `.wrail-code-text`.
`UI.CodeText(...)` adds that class to bounded nonfocusable diagnostics/command text.

`UI.Text` and `UI.RichText` resolve as the `text` role, not `body`. The platform
baseline supplies `color: var(--text)` for plain text. Do not assume a color on
a parent Stack or Row becomes a child's computed style. When a widget uses a
custom fill, pair its child text with an explicit appropriate foreground;
semantic label/status classes can override the plain-text default. Validate the
actual nodes and states, not only a palette's `body` swatch.

`transition-duration` and `transition-easing` are parsed and resolved by WRSS.
The WinUI adapter uses them for supported control-scale motion. This is not a
general CSS transition engine: do not assume that changing opacity, colors,
layout, borders, shadows or blur starts a WRSS animation. Focus decorations,
section changes, modal motion and surface resizing have separate host owners.
Reduced motion settles supported transitions immediately.

### Element animation

Apply a named recipe to the base style of a Grid, Stack, Row, Image, Spacer
[Drawing](drawings.md) or periodic LineGraph.
Keep the element in the layout and animate its paint. For example, use three
bottom-aligned spacers in adjacent grid columns and vary their delay.

```css
@motion meter {
    duration: 900ms;
    easing: ease-in-out;
    0% { scale-y: 0.18; }
    50% { scale-y: 1; }
    100% { scale-y: 0.18; }
}
.bar {
    width: 3px;
    height: 16px;
    background: var(--accent);
    transform-origin: bottom;
    animation: meter infinite;
}
.later { animation-delay: 140ms; }
```

Use `animation: meter` for a single pass, `animation: meter infinite` to loop
or `animation: none` for static paint. Delay is bounded to 0–2000 ms.
Keyframes support `scale-x` and `scale-y` multipliers from 0.05 to 2 alongside
uniform scale, rotation, opacity and offsets. Use percentage pairs or
`left`, `right`, `top`, `bottom` or `center` for the pivot. Element playback
uses the incoming channel. Reserve clipping and navigation-specific tracks
for navigation. Unavailable recipes and reduced motion leave the element static.
Visible presentation owns playback. Hidden, unloaded and cached views stop it.

A hosted package can drive the same timeline from a normalized value with
`animation-input: playback 0`. Here `playback` is the widget's own packaged
session key and 0 selects the first of four channels. The host sends a WebView
message containing `widgetRailMotion` with a lease token on first visible demand
and null when the final subscriber leaves. Stop producing values on null.
Send `{widgetRailMotion: token, values: [a, b, c, d]}` with the token first and
four finite values from 0 to 1. A value of 0.5 samples the midpoint. Send
`values: null` once when measurements stop so the host can resume the
authored loop. The host accepts this reset even immediately after a sample.
Keep the lease until the host withdraws it. A new song can resume sending
values under the same lease without the user reopening the panel.

Keep frames under 256 characters and at or below 30 per second. They are
disposable visual updates, independent of the reliable worker message queue.
Do not send audio samples or private metadata.

### Smooth and repeating line graphs

The existing `UI.LineGraph` control accepts three `graph-curve` values.

- `linear` is the default. Straight segments join samples in a history.
- `smooth` draws bounded cubic segments. The curve passes through each
  sample with a horizontal tangent. Null values still separate segments.
- `periodic` repeats a smooth curve inside a clipped plot. It hides the
  axis labels, guides and latest marker. Place equal values at the two
  horizontal bounds for a seamless loop. `graph-glow-opacity` adds a wider
  translucent stroke to a periodic curve. It ranges from 0 (default) to 1.

```css
@motion flow {
    duration: 1800ms;
    easing: linear;
    0% { shift-x: 0%; }
    100% { shift-x: -100%; }
}
.trace {
    graph-curve: periodic;
    graph-glow-opacity: .16;
    color: var(--accent);
    animation: flow infinite;
}
```

A full horizontal shift travels one period. The viewport stays fixed.
To vary height independently, animate the enclosing grid with `scale-y`
and a centered transform origin. This is the pattern used by the music
widgets. The paths are independent of the audio stream.

### Focus lighting

Poster tiles and composed action surfaces support two focus lighting effects
in their focused style. `focus-sheen: reflection` carries a broad, cool light
from the upper-left to the lower-right, with enough spread to illuminate most
of the face at once. `focus-sheen: sweep` draws a narrow, warm highlight.
Use `none` to disable either. Leaving focus cancels the delay and the animation.
The host respects reduced motion and high contrast. Settings → Focus animation
controls the focus border independently.

| Focused WRSS property | Range | Reflection default | Sweep default |
| --- | --- | --- | --- |
| `focus-sheen-duration` | 0–5 seconds | 1.9 s | 570 ms |
| `focus-sheen-delay` | 0–1.5 seconds | 180 ms | 0 ms |
| `focus-sheen-opacity` | 0–1 peak opacity | 0.30 | 0.173 |
| `focus-sheen-repeat-delay` | 0 disables repeating. Positive values use a 1–60 second rest. | 0 | 0 |

Durations and delays follow the user's animation speed. A zero duration or
opacity suppresses the effect.

The repeat delay measures real time from the end of one pass to the start of
the next. The entry delay applies to the first pass. During the rest the host
releases the highlight and owns a single cancellable timer on the focused
face. Playnite uses a six-second rest, 0.30 peak opacity on poster art and
0.24 on cards with text.

#### Settled focus outlines

Apply the following properties to a focused control with an authored
`outline-color` and a positive `outline-width`. The host completes the
focus transition chosen in Settings before animating a second stroke along
the same rounded outline. The original stroke stays visible throughout.

| Property | Values | Default |
| --- | --- | --- |
| `focus-outline-effect` | `none`, `edge-glint`, `breathe` | `none` |
| `focus-outline-highlight` | Color of the moving crest or breathing stroke | Theme token `--focus-highlight` |
| `focus-outline-duration` | 0–5 seconds per pass, scaled by animation speed | 2.2 s |
| `focus-outline-intensity` | 0–1 peak highlight opacity | 0.5 |
| `focus-outline-repeat-delay` | 0 plays once, positive values up to 60 s set the rest between passes | 0 |

Edge glint moves a broader crest with a shaded edge across the stroke. Its
shading derives from the authored outline color. Breathe raises and lowers
the stroke highlight evenly. Both pick up the theme's `:root` token
`--focus-highlight` automatically. An explicit control style overrides the token.
An omitted token or a token value of `auto` uses white, or dark gray for near-white
outlines. Highlight opacity multiplies the chosen color's alpha. Reduced motion, high contrast and
zero duration or intensity suppress the effect. The compositor runs the pass
and rest. Focus loss, unloading and hiding the presentation retire the
highlight without a frame callback or focus polling.

An author can set `foreground-chrome: auto-hide` on a navigation row inside a
foreground-revealing background surface. It fades with the surface while
reserving its normal layout slot. Pointer hover or focus on the row or a
descendant reveals it. The default is `always`. In-app acrylic panels within
that surface use their translucent tint while the external window is exposed
and resume sampling artwork when it returns. High contrast and reduced
transparency continue to use the ordinary accessibility policy.

Background surfaces can customize the blend between decoded images and a
separate one-shot zoom. Both run on the artwork layers, underneath the tint
and the widget content. Playnite Home uses the following settings.

```css
.home-wallpaper {
  artwork-transition: directional-fade;
  artwork-transition-duration: 300ms;
  artwork-transition-travel-x: 0.5%;
  artwork-transition-travel-y: 0.25%;
  artwork-motion: pan-zoom;
  artwork-motion-scale-from: 1.03;
  artwork-motion-scale-to: 1.01;
  artwork-motion-duration: 9s;
  artwork-motion-origin: 75% 50%;
}
```

| Property | Values and behavior |
| --- | --- |
| `artwork-transition` | `none`, `fade` (default), or `directional-fade`. Direction comes from the navigation that focused the source. Plain focus changes blend in place. |
| `artwork-transition-duration` | 0–1000 ms. Default 400 ms. |
| `artwork-transition-travel-x`, `artwork-transition-travel-y` | 0–5% of the corresponding surface dimension. Defaults are 0.5% and 0.25%. |
| `artwork-motion` | `none` (default) or `pan-zoom`. Each new artwork begins a single zoom. An off-center origin also produces lateral drift. |
| `artwork-motion-scale-from`, `artwork-motion-scale-to` | 1–1.25. Defaults are 1.03 and 1.01. Reverse the values for a push-in. |
| `artwork-motion-duration` | 0–30 s. Default 9 s. |
| `artwork-motion-origin` | Horizontal and vertical percentages, each 0–100%. Default 75% 50%. |

Motion speed applies to both effects. Reduced motion, high contrast and
reduced transparency settle directly on the image. Existing background
surfaces inherit the plain fade with stationary artwork.

For buttons and action surfaces, `scale` with linear, ease-out, ease-in-out or spring
easing uses one compositor transform for the whole control, including text and
artwork. It keeps layout and hit targets fixed and follows the global widget
animation speed setting. There is no additional SDK scale setting. Put the
duration on the base rule so both focus entry and exit animate:

```wrss
.poster-card { scale: 1; transition-duration: 140ms; transition-easing: ease-in-out; }
.poster-card:focused { scale: 1.04; }
.poster-card:pressed { scale: 0.98; }
```

Leave space for the enlargement inside the parent's clip. Pressed scale replaces
focused scale; the values do not multiply. Reduced motion snaps to the final
scale. The bounded spring curve is submitted as compositor keyframes; it does
not use the retired renderer or a per-frame managed evaluator.
Focus-state `width` and `height` do not resize the native layout; use `scale`
for visual enlargement.

Separately, the host animates the focus outline through its Settle/Fade policy.
Resolved background, border, shading and shadow styles update through the native
style adapter; do not assume they share the outline's animation. Persistent
`:selected` styling is independent. Unsupported decoration combinations use a
stationary fallback. See
[focus movement](../developers/navigation.md#focus-movement).

Untrusted input is bounded before publication: source bytes/characters,
statements, imports and import depth, selectors per rule, declarations per
rule, raw values, and expanded variable values all have hard limits exposed
through `WrssLimits`. File-backed sources are strict UTF-8 (an optional UTF-8
BOM is accepted) and the byte ceiling is enforced on bytes consumed from one
restrictively shared handle. Installed widget entries/imports must also match
the exact relative-path/SHA-256 inventory computed with their sealed package
tree; a modified or newly inserted source is treated as missing and the theme
does not publish.

### Surface depth

`surface-shading` is a unitless number from -0.25 to 0.25 (default 0).
Positive values gently lighten the top and darken the bottom of the resolved
background; negative values reverse that lighting for a recessed surface.
The background alpha is preserved. This is paint-only: it does not change
layout, hit targets, scrolling, or focus geometry.

`shadow-color`, `shadow-blur`, `shadow-offset-x` and `shadow-offset-y` render a
soft rounded shadow. Shadows can extend beyond the element but remain clipped
by ancestor containers. They do not reserve layout space. Leave padding around
raised panels if their shadows need room. Native rendering uses bounded, cached
alpha masks, reused across colors and large panel sizes; a theme change does not
require a separate mask per color.

Shared cards, navigation surfaces, controls and dialogs use theme depth tokens.
Custom panels can add the `wrail-surface-raised`, `wrail-surface-inset` or
`wrail-surface-flat` class through the usual C# `Classes`/`AddClasses` methods.
These classes control appearance; they do not introduce a new control type.
A raised custom panel should also define its background and corner geometry.
For direct styling:

```wrss
.game-panel {
  background: var(--surface-raised);
  surface-shading: var(--panel-shading, .03);
  shadow-color: var(--depth-shadow, rgba(0, 0, 0, .28));
  shadow-blur: 8px;
  shadow-offset-y: 2px;
  corner-radius: 12px;
}
```

Theme authors can tune `--panel-shading`, `--control-shading`,
`--focus-shading`, `--inset-shading`, `--depth-shadow`, `--depth-highlight`
and `--depth-lowlight`. Focus uses `--focus` (the theme accent by default),
`--focus-width` and `--focus-offset`. High-contrast mode removes shading and
shadows and retains its stronger contrasting focus outline. Reduced motion
snaps state transitions; reduced transparency makes surface fills opaque.

## Imports and safety

`@import "tokens.wrss";` is allowed only before rules. Paths use normalized forward-slash package-relative `.wrss` names. Absolute paths, URI schemes, backslashes, empty/`.`/`..` segments, cycles, missing files, excessive depth, and filesystem reparse points are rejected.

WRSS never evaluates browser content. It rejects URLs and URI schemes, `expression`, `calc`, script/eval functions, JavaScript/VBScript, declaration-level imports, shader/native code, and unknown functions/properties. Images and fonts cannot be loaded by path or URL in this version; future assets must use a verified host asset broker.

Diagnostics provide source, one-based line/column, severity, stable code, and a
readable message. The compiler publishes a `WrssTheme` only for a valid result.
`IWrssSourceProvider.Read` returns a closed `WrssSourceReadResult`, not a
boolean or raw exception. The loader maps missing, unsafe, oversized, changing,
invalid UTF-8, digest-mismatched, and unavailable sources to the stable
`missing_import`, `unsafe_import`, `source_too_large`, `source_changed`,
`invalid_encoding`, `digest_mismatch`, and `source_unavailable` codes. Messages
never include provider exception text or an absolute provider path.
The managed `PlatformSettings` foundation adds explicit platform, widget, and
user layers; higher layer priority wins before specificity. Its explicit reload
manager atomically publishes only a complete valid snapshot and retains the
last valid revision on failure. The bridge now watches settings/theme files
without polling, debounces changes, globally layers widget snapshots, and
publishes bounded shell appearance revisions. The native host consumes those
revisions and applies supported shell styles, interface scale, backdrop, and
motion while retaining its last good value on failure. It also multiplies shell
WinUI text sizes by platform text scale. The host applies supported
accessibility policy after shell/widget style resolution: bounded text scale
adjusts font size/letter spacing and layout without compounding inherited `em`
values; reduced motion removes transitions; reduced transparency removes blur
and makes node surfaces opaque; bold text enforces a minimum weight; and
System/forced high contrast corrects text/focus against the inherited surface
with a geometric focus cue. Themes cannot override that policy. The full
physical 150% text and combined-accessibility visual matrix remains incomplete.

Global themes use the same parser and typed property contract. Use `wrail theme
new|validate|preview|pack|inspect|install|list` and read [theme packaging and
distribution](../developers/theme-packaging.md); do not hand-author installed directories or
substitute browser CSS tooling.

The current bridge response publishes complete computed `base`, `focused`, and
`pressed` maps for every node. Snapshot `selected`, `disabled`, and `busy`
state participates while computing them. The native host activates `:pressed`
only for the exact physically held controller action, cancels it on focus or
surface changes, and reconciles it when a new snapshot arrives. The other
semantic states remain available to styling, accessibility, and controller
routing.

Slider adjustment activity is host interaction state, not a new WRSS
pseudo-state and not a synthetic `:pressed` state. The renderer reuses the
resolved focused `outline-color` for the active track/thumb treatment and adds
a thicker geometric thumb halo, so selected adjustment remains visible in high
contrast and without relying on color alone. Existing `slider:focused` rules
continue to own the theme color.

## Controller glyph styling

Controller glyphs use `.wrail-controller-glyph`; labeled hints additionally use
`.wrail-controller-hint__key`. `font-size` sets their intrinsic height, and
`--controller-glyph-size` customizes the shared default (24px). The host reserves
slightly wider boxes for bumper/trigger symbols and keeps Xbox/PlayStation box
sizes stable when controllers change. `color` and `opacity` affect glyph ink;
`--controller-glyph-color` controls the built-in themes' subdued accent separately
from label text. Flex stretching does not enlarge the ink beyond `font-size`.
Ordinary box properties can decorate the surrounding space. Font family, weight,
letter spacing, and line height never substitute or distort the private symbol
font. Style the separate `.wrail-controller-hint__label` for action text.

Host-owned packaged web-session pages also receive `--widgetrail-surface`,
`--widgetrail-text`, `--widgetrail-muted`, `--widgetrail-focus`,
`--widgetrail-data-*`, and `--widgetrail-text-scale` CSS properties.
`data-widgetrail-contrast` identifies `high` or `standard` contrast, and
`widgetrailthemechange` signals a refreshed projection. Remote websites are
not modified. Packaged pages should use labels or shapes alongside categorical
colors and honor text scale in their own CSS.
