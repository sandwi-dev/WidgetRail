# Pinned layout handles

A pinned layout is a widget-authored view that can remain visible outside the
main overlay. The host owns the window, placement controls, and rendering.

While the main overlay is visible, passive pins stay behind it. Interacting with
a pin or adjusting its position, size or opacity raises it above the main layer.
Adjustment input belongs to the host; it does not activate the pinned widget's
controls. Saving or cancelling restores the normal passive ordering.

The user can turn off **Click-through** in [Adjust pin](../users/pinning.md#use-a-pin-with-the-overlay-closed)
for an interactive layout. The host then accepts direct mouse and keyboard
input while the overlay is closed. Use ordinary pinned actions and stable
layout IDs. A passive layout always remains display-only. Controller interaction
and pin management still require the overlay.

## Declare support

The manifest's `pinningSupported` enables supported authored/compact layouts.
The separate `fullWidgetPinningSupported` option offers the ordinary full widget;
it defaults to false. Do not enable it if the full interface is unusable at a pinned size.

## Give the dock a different layout

By default, a [dock flyout](../developers/tray-quick-actions.md#desktop-dock-controls)
shows the same body as the pin. If a transparent gameplay overlay needs a
different arrangement on acrylic, declare its existing layout ID in
`presentation.dockPanels` and use this overload instead of `Present`.

```csharp
var people = peoplePin.PresentWithDock(
    () => GameplayOverlay(data),
    () => ParticipantList(data),
    new DockPresentation(PreferredWidth: 300, HideHeading: true))
    with { IndependentSelection = true, RestoreWhenAvailable = true };
```

This requires presentation protocol 153. Both factories return a WidgetElement.
Only the requested factory runs per render. Keep them side-effect free and
reuse the same state, commands and selection token. The host owns the acrylic
surface, border, insets, reveal and scroll viewport. Supply a naturally sized
body without a fixed height. Widths describe content in logical pixels.
Choose a minimum of at least 240 and a preferred width between that minimum
and 1600. If the screen cannot fit the minimum, the body scrolls horizontally.
Set `HideHeading` when the body includes its own heading. The accessible
flyout name still comes from the manifest.

The SDK sets `Dock.Active` on the selected variant. Leave it to the SDK.
Both views share one selection slot and interaction mode. A passive layout
stays passive. Keep the configured initial focus ID available in both bodies.
An open dock view does not change saved pin placement or material.

## Remember an opted-in layout

Use `RestoreWhenAvailable` only with `IndependentSelection` and a stable
layout ID. This requires presentation protocol 109 or later. For example,
Discord declares its voice controls and participants independently.

```csharp
var pin = voiceControls.Present(content) with
{
    IndependentSelection = true,
    RestoreWhenAvailable = true
};
```

Publish the layout only while the matching feature is available. The host
can reopen an explicitly chosen pin when the same installed widget offers
it again. The user can unpin to clear the choice. Restoration does not start
a call, resume a video or displace another pin to make room. Keep placement
preferences separate from the selection. See [pin behavior](../users/pinning.md).

## Register a handle

Call `CreatePinnedLayoutHandle` once for each stable layout identity. It records
the ID, visible name, `WidgetSurfaceHints`, and optional initial focus and scope.
Keep the handle in widget state instead of registering it on every render.

In `Render()`, call the handle's `Present(root)` and include the result in
`WidgetView.PinnedLayouts`. A second overload lets that presentation choose its
initial focus without changing the layout's stable identity and metadata.

The lower-level `WidgetView.PinnedLayout` factory is also available. A handle
adds selection-lifetime management; it is not a separate window API.

## Work only while selected

`PinnedLayoutHandle.IsSelected` reports effective selection.
`SelectionCancellationToken` is cancelled when selection is revoked, replaced,
or the widget is destroyed. A later selection gets a new token.

Use that token for data needed only by the selected layout. Registering a compact
queue view should not eagerly fetch the entire queue while that layout is unused.

Selection demand is not a general permission to issue Windows operations or
override the widget's other capability/lifecycle rules.

## Open a pin from a widget action

With protocol 103 or later, a widget can request one of its own currently published
layouts through the intrinsic pinning service. No widget permission is required:

```csharp
// Inside the admitted OnActionAsync handler, after publishing this layout.
WidgetPinReceipt receipt = await HostServices.Pinning.RequestOpenAsync(
    streamLayout, cancellationToken);
```

`RequestOpenAsync` accepts either a `PinnedLayoutHandle` or its authored string ID
and returns `ValueTask<WidgetPinReceipt>`. IDs may contain ASCII letters, digits,
dots, underscores and hyphens, with a maximum length of 128. The `host.` prefix is
reserved: this API cannot request full-widget pinning, another widget's pin or a
window/focus target. The widget must declare `pinningSupported` and publish the
layout in its current view.

Await the request within the original action handler. Moving it to a background
task or firing it from polling loses user-action authority. The host checks the
originating widget, scope and current declaration before opening the passive pin;
it owns replacement dialogs, geometry, focus and saved dimensions per layout.

`receipt.Accepted` reports admission, not proof that a pin is visible. A stale
layout can be rejected later and the user can cancel replacement. Use
`IsSelected` and `SelectionCancellationToken` to acquire resources or start a
receiver; do not start playback simply because the receipt was accepted. Normal
capability errors and cancellation still apply.

## Controls and artwork in a pinned root

Use the same declarative controls and action handlers as the main widget:
buttons, sliders, Select options, context actions and text entries. Give the
pinned root its own stable input scope. `OnActionAsync` receives that scope and
the original source/action IDs; a context action keeps its Menu/X/Y opener,
while text commits carry `CommittedText`. Keep action IDs meaningful across
updates and respect the existing disabled/busy and maximum-text-length rules.

Use `UI.Artwork` and the normal `OnResolveArtworkAsync` provider for images
that appear only in this root, including focus artwork. Publish a new handle
when the pixels change. The host associates each request with the selected
layout and discards replies after that selection or declaration retires.

No custom pinned transport API is needed in widget code. Rebuild packaged
application workers with the current runtime to enable pinned context/text
commits; older workers cannot handle that new input route. A legacy layout
with sizing hints but no root does not provide independent ordinary input.
Host window/media support remains a separate frontend responsibility.

## Learn from a template

The `media` template contains compact and detailed layouts. The `embedded-media`
template demonstrates a player session with host-owned presentation.
See [Media and pinning](../developers/media-and-pinning.md) for the broader design.

Source: [`PinnedLayoutHandle.cs`](../../src/WidgetSdk/PinnedLayoutHandle.cs) and
[`Widget.cs`](../../src/WidgetSdk/Widget.cs). Direct requests use
[`Pinning.cs`](../../src/WidgetSdk/Pinning.cs) and
[`WidgetPinRequest.cs`](../../src/WidgetProtocol/WidgetPinRequest.cs).
