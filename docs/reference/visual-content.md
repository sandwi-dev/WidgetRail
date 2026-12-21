# Artwork, backgrounds, and feedback

Use images to identify content and feedback to explain actions. They should
support navigation without becoming unexpected focus targets.

## Images and posters

An image is presentation content. A poster combines artwork, labels, and an
action in one focusable surface. Use `UI.PosterTile` when choosing that item
is the main action, or `UI.ActionSurface` for a custom card.

Provide a meaningful label when artwork is missing. Loading or unavailable
artwork should not remove the item's action or make its identity change.

The host owns image loading and caches. A widget supplies a supported image
reference, not a decoder or a desktop file-access bypass. See [Artwork caching](artwork-disk-cache.md).

## Icons

Semantic icons can follow the user's theme. A package can also declare supported
SVG icon assets and refer to them through `WidgetIcon`, with a semantic fallback.
The manifest controls those assets. Keep raw SVG bytes out of view snapshots.

WinUI reserves the icon slot while a package SVG loads. Ordinary controls
show the fallback after 150 ms if loading is slow. Rail and radial slots
wait for a failed load before showing a fallback. A confirmed failure
reveals the fallback immediately. A semantic glyph used by itself appears
immediately. Supply a meaningful fallback and accessible name for each action.

Preserve provider-brand colors when appropriate rather than treating every logo
as a monochrome symbol. See [Icon assets and provenance](widget-icon-provenance.md).

## Background surfaces

`UI.BackgroundSurface` places artwork behind a section. A background can follow
the focused item, such as the currently highlighted game. The host owns the
transition between artwork states.

Keep surface identities stable across ordinary updates. Unrelated text or loading
changes should not create a new surface or clear its current artwork. Moving
focus to the tray is not by itself a request to restore an initial background.

Backgrounds are decoration. Text and controls still need readable contrast when
the image is bright, unavailable, or changing.

## Toasts

Use `UI.Toast` for brief feedback. The WinUI host floats it inside the current
page, modal or pin without moving the surrounding controls or taking focus.
It ignores pointer input and moves away from a focused control at the bottom.
An open modal obscures feedback from its underlying page. A pin shows only
feedback included in its own layout.

Create one slot per independent surface. The slot invalidates on show and expiry,
replaces the current message and cancels its timer on deactivation by default.

```csharp
private readonly WidgetToastSlot feedback;

public ExampleWidget() => feedback = CreateToastSlot();

private void Saved() =>
    feedback.Show(UI.Toast("Saved", "Your preferences were updated.",
        ToastTone.Success, "preferences.saved"));

private WidgetElement Page()
{
    var content = new List<WidgetElement> { UI.Button("Save", "save", "save") };
    if (feedback.Current is { } notice) content.Add(notice);
    return UI.Stack("preferences", content.ToArray());
}
```

Place the notice in a stable stack, row or grid outside interactive cards and
virtualized items. Use `Clear()` when leaving the relevant page. Use
`WidgetOperationLifetime.Widget` only for feedback that should expire while the
widget runs in the background. Existing widgets can still own dismissal when
it depends on a specific route or save operation. `UI.Toast` alone declares
the visual and its duration. The slot or the widget removes it from the view.

Keep persistent errors and recovery actions inline with `UI.Alert` or a visible
retry control. Use the notification API for events outside the current view.

## Live content

`UI.WindowPreview` shows an application window as live, view-only content.
Embedded video uses a separate host-managed media session. Neither means arbitrary
web content can be placed into an ordinary image element.

## Focus-associated content and encoded artwork

`FocusPresentationSurfaceElement` displays the presentation associated with the
current focus, followed by ordinary content. The associated fragment is
non-interactive: only the content owns focus and actions. Use it for a detail
summary that changes with selection, without duplicating the list itself.

`WidgetEncodedArtwork` represents value-owned PNG, JPEG, or WebP bytes for the
supported trusted-artwork path. Declaring an encoded format is not permission
to read arbitrary files or a promise of animated WebP playback.

For downloaded or embedded artwork, call
`WidgetEncodedArtwork.IdentifyContentType(bytes.Span)` before constructing a
resource. A null result means the bytes fail the worker's format or size checks.
Keep a previous good cover in that case. A recognized format still needs native
decoding to confirm that its pixels can be displayed.

For diagnostic text, `UI.CodeText` provides a semantic text helper. It is not
a browser editor or an arbitrary syntax-highlighting runtime.

See [Window previews](window-previews.md), [Media and pinning](../developers/media-and-pinning.md),
and the exact APIs in [`TileComponents.cs`](../../src/WidgetSdk/TileComponents.cs),
[`BackgroundSurface.cs`](../../src/WidgetSdk/BackgroundSurface.cs),
[`WidgetToastSlot.cs`](../../src/WidgetSdk/WidgetToastSlot.cs), and
[`Toast.cs`](../../src/WidgetSdk/Toast.cs).
