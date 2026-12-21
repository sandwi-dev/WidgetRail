# Native drawings

Use `UI.Drawing` for a passive illustration inside a widget, pin, focus fragment
or rail tile. Put names, values, focus and actions on native controls. A drawing
has no input or automation target. For a labeled measurement with missing samples
and automatic axes, use [LineGraph](line-graphs.md).

## Package and layout

Set `hostApi.minimumProtocolVersion` to `158` in the package manifest when
using drawings, including conditional branches, rail variants and lazy rows.
Older hosts reject the unfamiliar manifest field during installation. The SDK
also declares the required version in each drawing snapshot.

```json
"hostApi": { "minimum": "1.0", "maximumMajor": 1, "minimumProtocolVersion": 158 }
```

Give the drawing a box with WRSS or an explicit Grid cell. For example, layer
this ring above a controller image that uses the same 600 by 360 view box.

```csharp
UI.Drawing(new DrawingDefinition(600, 360, [
    new DrawingLayer("button", DrawingShape.Ellipse,
        Stroke: DrawingPaint.Foreground, StrokeWidth: 4,
        X: 426, Y: 136, Width: 54, Height: 54)
]), "controller.overlay").Classes("controller-overlay")
```

```css
.controller-overlay { width: 440px; height: 264px; color: var(--accent); }
```

The origin is top left. Positive Y points down. Set `Stretch` on a
`DrawingDefinition` to choose how the view box maps to the layout.

| DrawingStretch | Result |
| --- | --- |
| Uniform (default) | Preserve proportions and fit the whole view box |
| Fill | Scale width and height independently |
| UniformToFill | Preserve proportions and crop overflow |
| None | Preserve declared device-independent size and clip overflow |

```csharp
var graph = new DrawingDefinition(152, 26, layers)
{
    Stretch = DrawingStretch.Fill,
    FixedStroke = true
};
```

`FixedStroke` keeps stroke width in device-independent pixels while the
geometry scales. Use it for lines and markers on responsive plots. It does
not keep marker radii or filled shapes at a fixed size. Set
`Horizontal` or `Vertical` to `GridCellAlignment.Start` or `End` to move
the spare space to one side. The native viewport caps each axis at 2048
physical pixels. A drawing contributes no intrinsic size.

## Drawn slider tracks

For an interactive waveform, put two copies of a drawing underneath the
native slider in the same grid cell. Give them the slider's width and origin.
The host clips both at the native thumb position, including while dragging.
Use distinct element IDs and style the remaining part with a muted color.
Use the same animation and transform origin for both halves.

```csharp
var seek = UI.Scrubber(position, duration, TimeSpan.FromSeconds(5),
    "seek", "song.position", "Playback position");
var played = UI.Drawing(graph, "played").AsSliderTrack(seek.SliderId);
var rest = UI.Drawing(graph, "rest").AsSliderTrack(seek.SliderId, remaining: true);
```

A scrubber includes time labels. Align the drawing layer to the slider row
only. See the [shared music example](../../samples/Shared/PlaybackScrubber.cs)
for the layout. Use the slider's existing command, accessible name, focus
behavior and step. Keep a visible static track when motion is reduced.
High contrast and unsupported slider templates use the native track and thumb.

The binding requires protocol 158 and a slider in the same presentation
and input scope. It cannot reference a focus preview, another pin or a
slider from a rail icon. Both drawings count toward the normal limits.

## Motion during playback

With protocol 159, bind a drawing to a persistent media player in the same
presentation and input scope. Include both elements in that view.

```csharp
var record = UI.Drawing(recordShape, "disc")
    .WhilePlaying(player)
    .Classes("vinyl");
```

Supply a named WRSS animation for `.vinyl`, as in the
[Media Player example](../../samples/MediaPlayerWidget/styles/default.wrss).
The host starts the animation during playback and pauses it with the track.
Hiding or retiring the surface releases its animation. Reduced motion uses
the static drawing. The binding grants no playback controls, does not
subscribe to browser audio and cannot target a player in another pin.
Give each pin its own viewport and use that viewport in `WhilePlaying`.

## Shapes and updates

Supply layers in back-to-front order. Each unique ID contains 1–48 ASCII
letters, digits, dots, underscores or hyphens. Reuse the ID when updating the
same layer. `X` and `Y` translate local coordinates. Ellipses and rectangles
start at the local origin and require positive dimensions. Rectangles accept
a corner radius up to half the shorter side.

```csharp
var wave = new DrawingLayer("trace", DrawingShape.Path,
    Stroke: DrawingPaint.Foreground, StrokeWidth: 2,
    Commands: [
        new(DrawingVerb.Move, 0, 10),
        new(DrawingVerb.Cubic, 50, 10, 12, 0, 38, 0),
        new(DrawingVerb.Line, 100, 18)
    ]);
```

Start each figure with `Move`, followed by at least one `Line` or `Cubic`.
A cubic takes the endpoint followed by two control points. `Close` takes no
coordinates and draws back to the start. Begin a new figure after closing.
A fill uses the even-odd rule and implicitly closes open figures for fill
only. A stroke stays open until an explicit close.

Supply a fill, stroke or both. The `drawing` WRSS role supports `color` for
`DrawingPaint.Foreground`. Other paints use the shell's text, muted text,
focus or surface color. Layer opacity ranges from 0 to 1 and defaults to 1.
Stroke width defaults to 1 and must be positive, at most 64 and no larger
than the shorter view-box axis.

The SDK copies the layer and command lists. Send state changes with the same
element ID. The presenter retains geometry across paint, translation and
opacity changes. Bursts of updates to a mounted drawing coalesce to the latest
state at about 30 Hz. Use [WRSS element animation](wrss.md#element-animation)
for host-driven translation, scale, rotation and opacity of the whole drawing.
Supply a meaningful static state for reduced motion. No worker timer, GPU
handle, path parser, image request or extra permission is involved.

## Limits

| Scope | Layers | Path commands including moves and closes |
| --- | ---: | ---: |
| One drawing | 64 | 2,048 |
| Main snapshot including pin projections and focus fragments | 512 | 16,384 |
| One rail drawing | 16 | 512 |
| All rail variants together | 32 | 1,024 |

A snapshot can contain at most 4,096 figures and path runs combined. Each
Move begins a figure. Consecutive lines count as one run, as do consecutive
cubics. Separate disconnected shapes and alternating line/curve segments
cost more to render. `DrawingDefinition.ValidationError()` describes a
per-drawing failure. Snapshot diagnostics report the exceeded aggregate.

Use one path with several figures for shapes of the same paint. Keep IDs
stable and reuse immutable definitions across rows. The host realizes
geometry near the viewport and retains each layer on its own WinUI path.
Drawings share these limits whether or not motion is enabled. WRSS motion
uses host transforms and pauses outside the viewport. For long collections
prefer indexed data so the entire set does not travel in the snapshot.

Protocol 156 still supports uniform drawings with scaled strokes within
the earlier budgets (16 layers and 512 commands per drawing, 128 and 4,096
per snapshot, 6 and 128 per rail drawing, 12 and 256 across rail variants).

The existing [rail](widget-activity.md) byte, node and depth caps also apply.
View-box dimensions range from 1 to 4096. Shape size and absolute coordinate
values, including cubic controls and translations, cannot exceed twice their
respective view-box dimension. All numbers must be finite. Invalid snapshots
and materialized updates are rejected before native rendering.

See the [SDK Gallery level indicator](../../samples/SdkGalleryWidget/SdkGalleryWidget.Modern.cs),
[display layout](../../samples/DisplayProfilesWidget/DisplayProfilesWidget.cs) and
[session event strip](../../samples/PlayniteLibraryWidget/PlayniteLibraryWidget.SessionPresentation.cs).
