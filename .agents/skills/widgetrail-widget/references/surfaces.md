# Pins, flyouts and media

**Public.** Run the [Library example](../examples/Library.cs.txt) first. It creates a PinnedLayoutHandle once and returns a passive summary through Present on every snapshot. Keep each layout ID and name stable. A passive summary needs no navigation. For interactive controls give the layout its own initial focus and scope, and keep the dock variant within the available height. A pin should still be meaningful with the overlay closed.

When specifying a preferred size, supply both dimensions even if the height mode is Content. For example, use `new WidgetSurfaceHints { WidthMode = WidgetSurfaceAxisMode.Preferred, PreferredWidth = 330, HeightMode = WidgetSurfaceAxisMode.Content, PreferredHeight = 316 }`. For different bodies on the same layout use `PresentWithDock` and declare the matching dock panel in the manifest. Test the selected factory through the public test host before checking the actual screen.

Use SelectionCancellationToken for work needed by that selection. Dismiss and reopen the same layout while the old request is pending. Reject the previous result. Do not shut down a shared player or remove another surface’s subscription. If two surfaces need the same data under the same account, own the shared read until the final consumer leaves. Cap small previews. Use an indexed list for large results. Check stale clicks after reorder and pin replacement, independent scroll, first D-pad motion and Back.

| Goal | Start with | What to interrupt |
| --- | --- | --- |
| Queue and transport presentation | Generated media profile | Change selection while the previous item is loading |
| Play local or remote audio/video natively | [Native player](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/widget-media-player.md) | Reuse one session across main and pin. Switch surfaces mid-play, check position, sound and decoder count |
| Show a hosted website | webapp profile and [browser](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/widget-web-browser.md) | Close and reopen. Verify host-managed document lifetime and permission decisions |
| Integrate an explicitly opened provider session | web-session profile | Cancel opening and release any late handle owned by this request. Never close another owner’s replacement |
| Embedded player | embedded-media profile and [embedded media](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/developers/embedded-media-widget.md) | Reconcile an old acknowledgment after a new song has started |

The host owns decoding, layout, document isolation and exact native focus. Do not run a worker timer to animate a timeline or pretend decorative graphics are audio analysis. Keep providers, queue policy and account boundaries in widget code. [Pinned layouts](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/pinned-layouts.md)
