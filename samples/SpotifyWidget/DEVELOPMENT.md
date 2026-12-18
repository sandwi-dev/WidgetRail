# Spotify development notes

[User guide and setup](README.md)

This controller-first reference is an autonomous full-trust Community
application. Its immutable package owns the Spotify Web API client, PKCE flow,
Windows credential-vault entry, response parsing, playlists, queue, devices,
playback policy, and the packaged Spotify Web Playback page. It uses only the
generic application bootstrap and overlay protocol; no Spotify-specific product
capability or product-owned Spotify assembly is required.

## Local playback runtime

Local playback uses `HostServices.WebSessions` and the shared WidgetRail WebView2
runtime. `web/player.html` and the SDK messaging runtime are sealed package assets.
The host owns the private profile, controller, memory policy and shutdown; the
widget owns Spotify SDK commands, token-request correlation and state validation.
There is no separate WinForms playback executable. Provider connections and OAuth
remain in the widget application. See [hosted web sessions](../../docs/developers/hosted-web-sessions.md).

## Trust and authorization

Full trust is explicit: the application runs with ordinary current-user file,
network, registry, database, and child-process authority outside AppContainer.
Review the package before accepting that trust. The application never requires
a client secret, and tokens never enter snapshots, logs, or widget action data.

Open **Setup** in the widget, open Spotify's developer dashboard, copy and
register the exact redirect URI `http://127.0.0.1:43827/callback/`, then enter
the public Client ID through the host-owned text-entry modal. No terminal or
Client Secret is required. Choose **Connect** afterward; authorization remains
explicit, and merely opening the widget never launches a browser.

Controller-first Client-ID onboarding remains available from Y/Settings while
Spotify is ready, so an existing Client ID can be replaced without disconnecting
or using a terminal. Its Client-ID field stays within the public host text-entry
limit while the backend independently revalidates the committed value. The
player remains visible beside four browse destinations:

- **Search** finds tracks, albums, artists, and playlists after explicit submission.
- The persistent player keeps artwork, concise metadata, projected progress,
  transport, shuffle, and repeat visible without increasing Spotify polling.
- **Queue** is fetched on demand for its page or the selected up-next pinned layout, and remains cached while the widget worker lives.
- **Playlists** lazily appends a bounded discovered history, opens a continuous detail list, and can start the playlist or an exact URI-keyed track context.
- **Devices** transfers to Spotify devices and exposes **This overlay** through
  the package-owned Web Playback SDK child. Its short-lived token handoff and
  local device ID stay inside the application process tree.

## Pinned layouts

When pinned, Spotify contributes **Compact now playing** and **Now playing +
up next** beside the host's always-available **Full widget** fallback. Both
projections reuse the ordinary playback snapshot, artwork, progress, transport,
and focus actions. The up-next projection admits the existing bounded queue
demand through its SDK-owned typed pinned-layout handle only while that layout is
selected. Selection revocation, removal, runtime replacement, unpin, and
destruction revoke that demand without adding another provider or poller;
ordinary overlay deactivation does not revoke a still-selected pinned surface.
Both layouts are published only for a loaded track, including paused playback.
The compact pin defaults to 344 by 404 logical pixels. The wider pin and dock
flyout share a 680-pixel grid with two equal columns and a 10-pixel gutter.
Up Next renders at most three ordinary rows inside a native scroll.
It is a finite preview, not a pageable collection, so it declares neither a
cursor anchor nor `CollectionItem` metadata. Its stable row IDs, persistence IDs
and action IDs still encode the exact queue occurrence, including repeated songs.
The first occurrence performs Next. Later rows start the bounded queue
suffix from that occurrence through the existing queue action path. Native scrolling
reveals each row. Left returns to the player, and Up and Down move between rows.
The full Queue page always uses its complete indexed source; the obsolete eager
cursor-rendering fallback is removed.

## State ownership

Each playback session uses a private host profile. Closing or replacing the worker
retires its controller and pending requests; removing a view does not stop the page.
Saved authorization and playlist caches remain in their existing widget-owned stores.
Tokens cross only the private packaged-page messaging channel and are never placed
in snapshots, logs, URLs or durable host state.

Internally, one non-partial widget owns lifecycle, provider calls, resources,
committed state, and invalidation. Closed value-only policies classify authored
route/actions and reconcile playback/device commands; a separate pure presenter
accepts only one immutable snapshot. These boundaries add no provider or OAuth
authority and preserve the package's authored IDs and controller graph.

## Navigation

Navigation uses the shared host transitions. The player remains stationary while
sections, playlist details, and setup change in the browse pane. Transition keys
come from routes, so playback ticks and cursor updates do not replay navigation.
Effect, speed, and reduced motion follow the user's Overlay settings.

The destination selector is one horizontal tab row at every responsive size;
the persistent player and selected browse page share the remaining pane. LT/RT
switch Devices, Search, Queue, and Playlists, including from playlist detail. A
fresh widget starts on Devices and loads that page after authorization succeeds.
Y opens
the nested Settings route and B restores the exact prior route focus. Playlist
detail is likewise nested: B returns to the exact playlist tile, while B at a
root destination remains available to the overlay shell. A transport shortcut
does not replace a still-valid browse focus merely because its separate player
control is temporarily busy. Search uses the host text-entry control; switching destinations retains the current search.

## Volume and tray commands

Use the active account partition and device ID to bind the volume action.
The native slider spans the transport row and uses 0–100 with step 5. Resolve
the row to its full available width before allocating the slider's flexible
space. A centered, intrinsically sized row can collapse the track to its thumb.
The local player receives the percentage divided by 100. Remote control
requires volume support on an unrestricted device.

`ChangeVolume` projects the last requested value immediately and coalesces
drag input for 140 ms. Admitted writes finish under the command gate. Check the
action again after waiting so an old drag cannot change a newly selected device.
A tray toggle reads current playback on demand and rechecks the account and
device before deciding whether to play or pause. Rejection refreshes the offer
without replaying a stale command. The desktop dock uses the same action.
After Spotify accepts Play or Pause, publish the acknowledged field and
reconcile it with subsequent observations. An immediate second read may still
describe the old state. Next and Previous need a playback read to identify the
new track. Remote activity and the live icon can update in the background
without starting a polling loop or sending unsolicited song notifications.
An acknowledged toggle can temporarily retain the previous state's
restrictions. Keep the generic tray toggle reachable through the SDK's
tray-only offer until the next observation. Its handler rechecks the
live account, device and provider restrictions before every write.
This does not grant the corresponding dashboard command.
Successful commands taking at least 500 ms record stage durations in the
bounded runtime diagnostics under `tray-control`. The stages cover admission,
the device read, the write and subsequent reconciliation. They exclude time
before the worker receives the action. See [tray completion](../../docs/developers/tray-quick-actions.md).

The local playback manager uses the same `PlaybackVolumePreference` helper
as YouTube Music, with its own file under
`%LOCALAPPDATA%\WidgetRail\applications\widgetrail.samples.spotify\volume.txt`.
It reads the normalized volume before connecting, writes only on an
acknowledged local change and drains the writer during disposal. Provider
observations and remote Connect commands never update the preference. The
setting belongs to the Windows user and widget, independent of the Spotify
account and package version.

When investigating a display flash during local startup, compare the
`local-playback-start` stages with the observed time. A protected media
session can involve the browser and display pipeline outside the widget.
Stage timing alone cannot establish why the display flashed.

## Local playback commands

Local playback requests only Spotify's implemented streaming and account
eligibility scopes. After the SDK reports Ready, the package performs one
bounded `activateElement()` command before transferring playback. WebView2
grants ephemeral autoplay permission only to the exact trusted document and
Spotify SDK origins. Local Play/Pause uses the correlated SDK command only while
the current device is confirmed local by a successful transfer or a fresh
Web API device observation; explicit remote
selection revokes that routing and continues through the Web API. Autoplay
denial remains a visible, recoverable state. Routine successful action, queue,
token-delivery, and player-state traffic is intentionally not written to the
bounded diagnostics file; concise typed failures remain available.

## Now Playing state

For **Play here**, `player_state_changed` supplies one complete timestamped
snapshot: track, artists, album, artwork URL, position, duration, playing state,
repeat, shuffle, and control restrictions. The widget publishes it immediately,
including on pinned layouts. It does not combine old cloud track metadata with
new local transport flags.

The existing active refresh loop queries `getCurrentState()` while the local
device owns playback: normally every 5 seconds playing or 15 seconds paused.
Healthy local refreshes make no Web API player-state request. A newer SDK event
wins over an older pending query response. Failed or unavailable local reads
fall back to the Web API; losing local ownership wakes the refresh loop.
Remote playback uses `GET /v1/me/player` with the existing 5/15/30-second
playing/paused/idle delays. A fresh cloud device observation can discover an
external transfer back to WidgetRail, without overriding a newer device choice
or local event.

The 250-ms progress tick only repaints the timestamp-based position estimate.
Deactivation stops widget refreshes and UI event observation; the resident
hosted session can continue playing and retain its latest bounded state for reopening.

Play/pause, next/previous and seek use the local SDK when eligible. Device
discovery/transfers, search, playlists, queue operations, starting a specific
track or context, and shuffle/repeat commands still require Spotify's Web API.
The local SDK's action restrictions also apply to shuffle/repeat controls.
Queue reads compare the cloud response's current track with the current local
track. A mismatch gets at most two retries, after 500 ms and another 1.5 seconds,
within the existing queue request lifetime. Normal reads make one request. If
the cloud queue still disagrees, the queue page retains its last loaded list
with a refresh warning; Refresh retries it. Track identity cannot detect a
stale queue whose current-track URI is unchanged, including repeated tracks.
No additional timer or unbounded event history is introduced.

Playing a Search track reads the current queue even if the Queue page has
never loaded. The command rechecks the search, account, device and playback
after the read. A confirmed next track can use Next. Otherwise a single
playback request includes the selection and the returned upcoming songs,
counting an existing first match once. This preserves repeated occurrences
within the returned list. The original playlist context and songs beyond
Spotify’s response cannot be reconstructed. If the list cannot be represented
safely, only the explicit **Play and replace queue** menu action bypasses
the queue check. Albums, artists and playlists still start their own context.

## Presentation and cancellation

Rendering captures one immutable presentation revision. Playlist detail is keyed
to both its playlist ID and selection generation, so Back, rapid reselection,
refresh, and lifecycle cancellation cannot pair a newer heading or route with
items from an older request. Cancellation-ignoring provider results are drained
without changing the current screen, and a retained detail selection reloads
on the next native demand when the widget becomes visible again; accepted history remains available.

## Refresh and failure handling

Playback refresh and Active polling share one typed failure policy. A transient
provider outage, invalid response, or unexpected request failure keeps the last
accepted Player, route, and focus visible, adds one bounded warning with a safe
diagnostic code, and backs automatic polling off through 5, 15, then at most 30
seconds. Explicit Refresh retries immediately through the same policy. A successful response
clears the warning without navigating; permission revocation, authorization
expiry, and incompatible configuration still select their explicit safe state
and clear provider-derived data. Provider exception messages and response bodies
are never rendered.

## Discovered collections and finite Queue

Playlist pages are cached after they are fetched, rather than downloading whole
playlists in advance. Reuse requires a fresh matching Spotify `snapshot_id`.
The hot cache holds up to 16 playlists, 64 pages, and 1,024 tracks in total.
The optional disk cache is bounded to 100 playlists and 50 MiB; disk failures
fall back to ordinary fetching. See [memory cache](SpotifyPlaylistCache.cs) and
[disk cache](SpotifyPlaylistDiskCache.cs) for the current policy.

Playlists, playlist details, Liked Songs and Search use `WidgetDiscoveredCollection`. Provider
paging policy lives in [SpotifyDiscoveredCollections.cs](SpotifyDiscoveredCollections.cs);
the non-partial widget owner retains navigation, lifecycle and command authority.
The parent snapshot contains an empty-child indexed declaration. WinUI realizes
only needed ranges and owns focus navigation, scroll memory and the continuation
footer. Authors do not create offscreen row elements or neighbor-ID links.

`Count` is the number of admitted logical items, never Spotify's remote total.
Provider offsets remain worker-private continuation tokens. Library/detail requests
use 24-item batches and Search uses 10. Those sources retain at most 1,024
logical items by default. Liked Songs uses 50-item pages up to 4,096 songs. History is not evicted from its leading edge, so reversing within
accepted results does not refetch them. At the cap, the footer reports the result
limit. Four consecutive pages that add no unique items pause automatic loading;
explicit Load more resumes it. Failed pages keep the accepted prefix and expose
explicit Retry. Repeated tail demands join one in-flight load.

Playlist identity is the playlist ID and duplicate library entries keep the first
occurrence. Detail/Search keys distinguish repeated media occurrences using query
or playlist context, provider-page offset and admitted slot. They do not pretend
that slots in a filtered provider response are raw remote indexes. Remote totals
only indicate whether a continuation may exist. Refresh creates a new logical
query; playlist detail also revalidates metadata/cache identity. Ordinary polling,
background/reopen and section changes retain the accepted query history. A transient
playback refresh warning does not discard it.

Indexed actions execute captured items and recheck current route/query authority
and availability after command admission. A legacy action string cannot resolve a
new item through a reused position. Playlist Back and nested Settings return retain
the admitted `FocusedCollectionItem`, then issue one keyed collection entry request.
Navigation revision supplies the request ID; data updates do not replay entry.
Playlist Play targets the collection boundary rather than an unrealized first row.

Queue deliberately remains different: the provider returns a complete bounded
observation, which [SpotifyIndexedQueue.cs](SpotifyIndexedQueue.cs) exposes as a
finite indexed collection without continuation. Queue occurrence keys, playback
suffix semantics and the finite preview preserve repeated-track identity.

Provider tests acquire actual SDK ranges and route leased actions. They cover
prefix growth, sparse/failed pages, metadata caps, duplicate occurrences,
cancellation, stale queries, cache reuse, exact nested return targets and deep
reverse access. Shared native fixtures cover viewport/focus behavior; live Spotify
playback and account eligibility still require manual verification.

The `wrail config` command remains available for developer diagnostics and
automation, but ordinary setup is complete inside the overlay.

The manifest declares no product capabilities. Network, browser, credential,
and child-process behavior belongs to the explicitly approved full-trust
application, while the product still owns package ingestion, authenticated
overlay IPC, bounded snapshots, presentation, lifecycle, restart, and removal.
The package seals the supplied black, green, and white RGB Spotify SVG originals
plus the supplied green CMYK full wordmark under `assets/icons`. The compact
green RGB mark brands the tray; the wide full wordmark keeps its natural aspect
in the widget header. Both use the public `WidgetIcon` contract, while playback
actions retain their semantic host glyphs.

## Build and package

The project imports the shared Community-package deterministic path map, so the
same commit produces a checkout-independent managed payload and sealed archive.

Build and validate the standalone community package without installing it:

```powershell
.\samples\SpotifyWidget\Build-CommunityPackage.ps1
```

Use `-Install` to install, select, and enable the package in the local catalog,
or pass `-Catalog PATH` to target another catalog. The script supplies the
required explicit full-trust acknowledgement to the generic CLI. The archive
contains the package executable, backend, widget, Web Playback child/protocol,
generic application runtime, public SDK/protocol, manifest, and theme. It does
not contain `PlatformBroker`, `WindowsSpotifyProvider`, `PlatformSettings`, a
Client ID, or OAuth credentials.

The package reads the existing publisher/package-scoped public Client ID and
the existing Windows Credential Manager target, so updating from the retired
provider path preserves user configuration and refresh credentials without a
migration or deletion step. Live authorization, Premium eligibility, Web
Playback EME, and account/device behavior remain manual verification.


## Saved songs and local suggestions

[Liked Songs](SpotifyWidget.LikedSongs.cs) reads `GET /v1/me/tracks` with
`user-library-read`. Its account-scoped query is separate from the playlist
cache. Track URIs identify rows and suppress overlaps. Offsets advance by
the provider page size even when a saved track is unavailable. Back, refresh,
account changes and confirmed library writes retire the old query. Playback
requests a fresh page from the selected offset and verifies the track URI
before starting a bounded list. If the song moved out of that page the user
can refresh and select it again.

The current unified `/v1/me/library` and `/v1/me/library/contains` endpoints
require `user-library-read` and `user-library-modify`. Existing connections
without those grants use the existing reconnect flow. Contains requests are
batched at 40 tracks, deduplicated, and cached in memory for the account session
(up to 512 entries). Reads and writes serialize independently of playback;
acknowledged writes update the cache. Account resets reject late results and
queued writes before sending. Repeated pending writes to the same track coalesce.
The player and upcoming queue menus show known saved state. Search and playlist
menus expose explicit Save and Remove commands so a stale menu never reverses an unknown state.

Search suggestions use at most 20 recent queries and 500 loaded names. Matching
uses the shared whole-entry text suggestion catalog, with no network calls on
keystrokes. Account reset clears these suggestions; stale source tokens and
inactive search routes return no suggestions.

Spotify's current track is not an upcoming queue occurrence. It remains visible
in the fixed player; entering Queue must not reveal or activate the first queued
track or another occurrence of the same URI. The 50-item upcoming list publishes
complete occurrence keys for native focus/viewport continuity. Refresh retains
its last-good rows and query until a new membership observation is committed.
