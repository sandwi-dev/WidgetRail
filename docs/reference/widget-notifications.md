# Widget notifications

For delivery preferences and the notification panel, start with the
[user guide](../users/notifications.md).

`HostServices.Notifications` is an intrinsic host service for ordinary sandboxed
workers and full-trust application widgets. No manifest permission is required.
User notification preferences remain authoritative. A resident widget may publish
in Background, Visible or Interactive state; the service does not keep a widget
running by itself. Destroyed workers cannot publish.

```csharp
var notice = new WidgetNotification("now-playing", song.Title)
{
    CategoryId = "song-changes", // declared in the manifest below
    Body = song.Artist,
    Metadata = "3:45",
    ArtworkUrl = song.ThumbnailUrl, // optional HTTPS artwork
    ShowWidgetIcon = false,
    Retention = WidgetNotificationRetention.BannerOnly,
    Interaction = WidgetNotificationInteraction.Informational,
    Visibility = WidgetNotificationVisibility.Always,
    DurationMilliseconds = 4000,
    BackgroundOpacityPercent = 80,
};
var receipt = await HostServices.Notifications.ShowAsync(notice, cancellationToken);
await HostServices.Notifications.UpdateAsync(notice with { Metadata = "3:46" }, cancellationToken);
await HostServices.Notifications.DismissAsync(notice.Key, cancellationToken);
```

Use `WidgetOperationLifetime.Widget` for intentional background notification work.
Keep optional notification failures separate from the feature doing useful work.
`Accepted` means the request was admitted and sent to the host; it is not proof of
banner display. Preferences, rate limits, queue limits and occupied screen
space can suppress presentation. Calls are bounded to one in flight and at most
five new/update publications per second per worker. Dismiss remains available.

## Independent options

| Option | Default | Behavior |
|---|---|---|
| Retention | Pending | The bell retains the newest 128 pending entries across widgets, evicting the oldest first. Opening, dismissing or withdrawing an entry removes it. BannerOnly entries are transient. |
| Interaction | OpenWidget | A opens the owning widget normally. Informational has no open action and does not steal focus. |
| Visibility | OverlayHidden | Always allows banners with the overlay open. SourceHidden admits a new notice only while neither the main widget nor a visible pin shows its owner. |
| ShowWidgetIcon | true | May be hidden when thumbnail artwork is the meaningful visual. |
| DurationMilliseconds | 4000 | Requested duration, from 2000 to 10000 ms. Timing starts when the card appears. |
| BackgroundOpacityPercent | 100 | Background only, from 40 to 100. Text and artwork retain full opacity; high contrast uses an opaque system surface. |

Keys are scoped to the authenticated widget. `ShowAsync` replaces a previous
notification with the same key. `UpdateAsync` only changes an existing current
entry, preserving its ID, selection and receipt time; it cannot recreate an
expired banner or change retention or category. Updating a visible banner does not extend
its deadline. The host can show three distinct cards and queue eight more for
up to 15 seconds each. Two consecutive events from the same widget can appear
together. Further bursts can share a count, leaving room for other sources.
At queue capacity an event that cannot be grouped skips the banner. Pending
items still enter the bell. The next eligible banner can appear immediately after expiry.
Pending means retained for the current WidgetRail session, not stored across restarts.

Titles are bounded to 256 characters, body to 2048, metadata to 256 and artwork
URLs to 2048. Artwork must use HTTPS without embedded credentials. Host artwork
acquisition and decoding use the shared byte/pixel limits, a bounded target size
and cancellation; failed artwork leaves readable text and a placeholder. Provider
content is not written to diagnostic logs.

## Source attribution for shortcuts

When a hidden shortcut needs a widget permission, a screenshot or clip
confirmation, or the replay application chooser, the host publishes the prompt
under the initiating widget's ID. The banner uses that widget's name, icon
and notification preferences. It does not open a permission or window
picker in the background. Generic shell notices have no initiating widget.

## Presentation and user control

Both sources use the same host cards, passive banner window, notification panel,
focus/layering infrastructure and placement policy. Placement prefers free space
outside the widget, visible pins, rail, Guide and popups. If the widget fills the
available space, the banner can appear over its content. If other surfaces also
fill the work area, the banner can overlap them. Eligible banners use a passive
window so they can remain visible through overlay close with the same expiry.
Controller and pointer input stay with the underlying application.

All banner content shares one themed surface: a subtle vertical shade, rounded
edge lighting and an outer-only native shadow. A transparent gutter is included
in the window dimensions and placement checks so shadows are not clipped or laid
over another surface. Background opacity does not fade text or artwork, and the
shadow is masked out of the card interior. High contrast uses an opaque surface,
solid contrasting outline and no shadow. Native depth resources are reused across
banner updates and resized in place; the existing quiet timing and fade behavior
are unchanged. These are host styles, not new widget layout/API options.

The tray menu offers **Notification preferences** directly when it is the only
preference, or under **Preferences** alongside Website settings. Choices are
All notifications is the master control; General covers uncategorized and website
notifications. Pending/mixed categories offer Banner + list, List only, or Off;
banner-only categories offer On/Off. Banner-only requests are suppressed by the
master List only and Off choices; the host never
converts temporary status into pending entries. Category preferences share this host-owned UI. A category cannot override a host mute.

WebView notifications keep their existing default card, originating-page callbacks,
pending retention and Always visibility (overlay open or hidden). General delivery/opacity
preferences apply to them without replacing website activation callbacks. Browser lifecycle invalidation
and stale-widget fallback behavior are unchanged.

The ordinary SDK `WidgetNotification` default remains OverlayHidden for compatibility.
Spotify, YouTube Music, SDK Gallery examples and app updates explicitly use Always;
Game Help uses SourceHidden to avoid announcing an answer already on screen.
Song changes start enabled for new installations, without overriding saved choices.

## Open a specific destination

Pending, interactive notifications can carry an optional `OpenIntent`:

```csharp
new WidgetNotification("download-ready", "Download complete")
{
    Body = "Open to view the completed item.",
    OpenIntent = WidgetIntentRequest.Create(myDetailsContract, payload,
        WidgetIntentPresentation.OpenWidget),
};
```

Declare the requested contract in the sender's manifest `intents.requests` as
for a normal intent action. The Bridge validates the declaration and payload when
publishing, stores a bounded opaque grant, and revalidates it on Open. Publication
never launches a destination. Open uses the existing handler resolution, dynamic
availability, presentation and delivery machinery. No platform permission is
implicitly granted. Other websites' notification click callbacks are unchanged.

Replacing or withdrawing the notification invalidates its earlier destination;
dismissal releases the grant. A stale source cannot deliver a stored intent into
a new worker generation. Existing host behavior can open the originating widget
when a notification is stale. `BannerOnly` and `Informational` notifications
cannot carry `OpenIntent`. Omitting the property retains Open widget behavior.
Older hosts reject the new field rather than silently executing different
navigation; authors should target a host release supporting notification intents.

## Widget icon badges

Pending entries also contribute to the owning widget's rail and radial badge.
Banner-only entries do not. See [widget activity and icon badges](widget-activity.md)
for display priority, automatic audio detection and ordinary-widget reporting.

## Categories and shared configuration

Declare up to eight named categories. IDs are stable ASCII keys (1–64 characters);
`general` is reserved for callers that omit `CategoryId`, including websites.
Names are at most 64 characters and descriptions at most 256, without control or
formatting characters.

```json
"notificationCategories": [
  {
    "id": "song-changes",
    "name": "Song changes",
    "description": "Brief song banners; never added to the notification list.",
    "enabledByDefault": true,
    "retention": "bannerOnly",
    "defaultOpacityPercent": 100
  }
]
```

Defaults are recorded at first use and never replace saved choices. Preferences
are host-owned and survive widget updates; they do not depend on the package hash.
The existing per-widget setting is the master: Off suppresses all categories,
and List only suppresses their banners. An explicit category opacity overrides
`BackgroundOpacityPercent`; the unconfigured General category preserves the
notification's requested opacity. High contrast still wins.

A setup/settings action opens exactly the same controls as the tray:

```csharp
await HostServices.Notifications.ConfigureAsync("song-changes", cancellationToken);
```

This requests UI; it cannot silently change settings. It requires an interactive
worker and a current, visible input-owning surface. `Accepted` means delivered,
not that the user saved a preference. Handle capability failure without breaking
the underlying feature. Do not keep a duplicate widget-local enable/opacity value.
Configuration has a separate bounded admission interval, so a song change cannot
consume the user's preferences request.

`SourceHidden` is useful for a result that already has an in-widget review path.
It does not create a new pending entry when its owner is visible. Existing pending
entries remain until explicitly opened/dismissed/withdrawn; showing the owner does
not silently clear them. A new `ShowAsync` still replaces its key, including when
SourceHidden suppresses that replacement because the result is already visible. Quiet updates cannot resurrect a suppressed notice.
Game Help uses this policy with a bounded result ID and its declared result intent.
Capture Library needs no completion notice: its existing review flow remains the
destination.

These additions require a host release containing notification categories; older
hosts reject unknown manifest/command fields. Existing notifications without
categories retain their defaults. The rendered-view protocol is unchanged. No new
keep-alive, background polling, Windows notification UI, inline replies or
restart-persistent pending notifications are introduced.

### Category delivery contract and preference navigation

A category may declare `retention: "bannerOnly"` or `retention: "pending"`.
When omitted, both retention kinds remain supported for compatibility. This is
validated against each publication at the broker/frontend boundary; it does not
convert a notification from one kind to another. The shared General category
continues to accept both kinds.

Banner-only categories offer **On/Off** plus **Banner opacity**, never “List only”
or “Banner + list.” Pending categories offer **Banner + list / List only / Off**.
The per-widget master still takes priority. A previously saved List only choice
for a now-banner-only category remains suppressed and appears as Off; existing
On/Off and opacity choices are not reset by the declaration update.

Settings/action lists use the shared first-option focus policy. Preference value
pickers focus and reveal the current value; returning restores the originating
row. Preference pages use Back/Done because changes save immediately. Permission
and destructive confirmations retain safe Cancel focus. B remains available.

## Coalesce optional event delivery

Create one `WidgetNotificationPublisher` with
`CreateNotificationPublisher(operationKey, notificationKey, categoryId)` and call
`Publish(notification)` for a new event. Use `Publish(notification, updateOnly: true)`
for later metadata. It debounces by 250 ms by default, reuses the runtime's bounded
latest-operation lane, and tracks accepted event receipts separately from metadata
updates. A pending unacknowledged event can still require Show; metadata after an
accepted event uses Update and does not create another banner.

Keys/categories must match the publisher. Eligibility, track/account policy and
content remain widget-owned; delivery preferences remain host-owned. Failed or
rejected delivery retries only after a later explicit publication. The default
lifetime is Widget so background events can be delivered; choose Active for
visible-only UI. This does not create background polling or bypass permissions.

Call `publisher.Dismiss()` when its event is no longer current. Withdrawal skips
the debounce delay and uses the same operation lane: an already-running Show
finishes before the Dismiss is sent, even if that Show ignores cancellation.
Late update-only metadata cannot undo withdrawal. A subsequent explicit
`Publish(notification)` represents a new event and may show the key again.
The returned handle tracks the delivery attempt; host acceptance/preferences
remain authoritative, and failed attempts do not create an automatic retry loop.
Use this operation rather than independently cancelling the publisher and
calling `HostServices.Notifications.DismissAsync`, which would bypass its ordering.
