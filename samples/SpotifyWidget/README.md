# Spotify

Find your next track and control your music from the overlay. Browse playlists,
manage playback on a Spotify device, or use **Play here** to listen through WidgetRail.

![Spotify search results beside the now playing controls](../../docs/images/widgets/spotify.png)

[Screenshot context and credits](../../docs/images/widgets/README.md).

## What you can do

- Search for tracks, albums, artists, and playlists.
- Browse playlists and choose a track to start from.
- View the queue and add individual tracks to it. The separate now-playing panel stays visible.
- Browse Liked Songs under Playlists, play from a song, or add it to your queue.
- Save the current track to Liked Songs or remove it from the track menu.
- Get whole-search suggestions from recent searches and already-loaded music names, without extra Spotify searches.
- Switch playback devices or play locally through **This overlay**.
- Pin **Compact now playing** or **Now playing + up next** beside your game. The queue pin and **Up next** dock flyout show up to ten upcoming songs. Scroll the list while the player controls stay in place.
- Open the widget's **Settings** with **Y** and turn off **Waveform in pins and flyouts** to use a standard seek bar on those surfaces. The waveform is on by default and stays visible in the main player regardless of this setting.

## Connect Spotify

You need a Spotify account and your own Spotify developer app. Spotify Premium is
required for Web Playback SDK streaming and Spotify's playback-control APIs.

1. Install Spotify from **Catalogue**, or install its `.wrwidget` from [WidgetRail releases](https://github.com/sandwi-dev/WidgetRail/releases) through **Settings → Widgets**. Review the full-access prompt. A fresh reviewed installation starts enabled; updating an existing installation preserves its enabled state.
2. Open **Setup** in the widget and create an app in the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard).
3. Register this exact redirect URI in that app:

   ```text
   http://127.0.0.1:43827/callback/
   ```

4. Enter the app's **Client ID** in the widget. You do not need a Client Secret.
5. Select **Connect** and finish authorization in your browser.

Spotify's developer-mode restrictions still apply to your app and account. You can
return to the widget's Settings to replace the Client ID later.

**Open developer dashboard** uses a Windows-browser intent so WidgetRail waits
for controller release and its close animation before opening the page.

## Use it with a controller

Once connected, a fresh Spotify widget opens on **Devices**, where you can choose where to listen.
Use **LT / RT** to switch between Devices, Search, Queue, and Playlists. **A** activates
the focused control, **Y** opens Settings, and **B** returns from nested pages.
The on-screen guide shows playback and track-menu actions where available.

For local playback, open **Devices**, find **This overlay**, and select **Play here**.
The current WidgetRail installer includes the runtime needed by the local player.
While playing here, Now Playing updates directly from the local player. Playback
on another device is refreshed periodically through Spotify.

![Spotify player pinned over Hollow Knight Silksong](../../docs/images/widgets/spotify-pinned.png)

## Liked Songs

Open **Playlists → Liked Songs** above the playlist grid. Scroll to load more
songs in batches of 50. The widget retains up to 4,096 songs per visit. Use
**Refresh** to pick up changes made in another Spotify app.

**Play** starts at the top. Selecting a song starts there instead. Each starts
a new playback list of up to 50 tracks. To keep the current queue, open the
track menu and choose **Add to queue**. **Remove from liked songs** updates
your Spotify library and reloads the list.

## Volume and shortcuts

The speaker icon and slider appear below the playback controls when the
active device supports volume changes. Drag the slider, or focus it and press
**A** to adjust with Left and Right in five-point steps. **This overlay**
changes the local Spotify player. On a supported Spotify Connect device the
slider changes that device's volume. It does not change Windows master volume.

**Play here** remembers the last local volume you set successfully, including
0%, across widget and WidgetRail restarts. The first local session starts at
80% if no valid preference exists. Changing volume on a remote device does
not change the next local session.

Tray **Play or pause** checks the current playback state on the same account
and device. If playback moved to another device, select the intended device
before trying again. Next and Previous can change the queue position, so wait
for the current command to finish before repeating it.

## Verify and disconnect

After connecting, open **Devices**, choose a playback device and try one track.
For WidgetRail playback, use **This overlay → Play here**. A saved Client ID or
successful installation alone does not verify streaming eligibility.

Use **Y → Settings** to reconnect or change the Client ID. **Disconnect account**
removes the saved authorization; authorize again to reconnect. You can also
revoke the developer app's access through your Spotify account.

Disabling keeps settings and the saved connection. Uninstalling removes
host-owned widget data, but the widget's Windows Credential Manager authorization
is separately stored. Disconnect before uninstalling if you want it removed.
Stopping WidgetRail's local player does not necessarily stop another Spotify device.

## Common questions

**Play here does not start.** Update WidgetRail as well as the Spotify widget.
The current player requires the hosted web-session service in the updated host.

**Where does local playback run?** WidgetRail hosts the player in its shared browser
runtime with an isolated private profile. No separate playback helper is started.
Your saved Spotify connection remains in the widget's existing credential store.

**Spotify rejects authorization.** Check the Client ID, the exact redirect URI,
and whether your Spotify app allows the account you're signing in with.

**Saving songs asks me to reconnect.** Reconnect in Settings to grant library read/write access. Existing playback grants do not include this permission.

**Does playing a track from Search keep my queue?** The widget reads the
upcoming songs from Spotify. If the track is already next on the playing
device, it can skip directly to it. Otherwise it starts the track followed by
the songs Spotify returned, in order, including repeats. This starts a new
playback list. Spotify may return only part of a longer playlist.

If the queue cannot be read, contains unsupported items such as episodes, or
would need more than 50 tracks including the selection, playback stays as it is. Use **Play and replace
queue** in the track menu to start fresh, or **Add to queue** to keep listening
to the current track.

**Can I remove a queued song?** Spotify does not expose a supported queue-removal API. The widget keeps the real Spotify queue rather than hiding entries locally.

**Why can't I add a whole playlist to the queue?** Add to queue is limited to
individual tracks. Adding an entire collection would require a separate request per track.

**Does switching pages repeatedly call Spotify?** Search results and loaded collections
are retained while the widget runs. Playlist pages also use a bounded disk cache and
Spotify's `snapshot_id` to check whether cached content is still current.

## Build or customize

From the repository root:

```powershell
pwsh -NoProfile -File .\samples\SpotifyWidget\Build-CommunityPackage.ps1 -Configuration Release
```

The package is written to `artifacts/community-addons/spotify/` without installing it.
See [development notes](DEVELOPMENT.md) for authorization, local playback, caching, and lifecycle details.

## Song banners and activity

Setup includes **Manage song notifications**, which opens the host's shared Song
changes category. It starts enabled for new installations; existing saved choices are preserved.
On/Off and opacity are saved by the host.
Banners show artwork, title, artist and duration, without adding pending entries.
Repeated position/pause updates do not replay them. Metadata updates are quiet.

Local-player events continue while this already-resident widget is hidden, without
adding a polling loop or changing residency. Cloud playback is observed through
the existing visible-widget refresh only: changing songs on another device while
WidgetRail hides Spotify does not trigger fresh cloud requests or reliable hidden
song notices. Opening the widget refreshes that state. Local sound and remote
playback use separate SDK activity sources; muted/paused local playback clears
local sound. Session teardown removes the event subscription and host activity.

The Song changes category declares banner-only retention. Its preferences offer
On/Off and banner opacity; there is no pending-list setting for song changes.
Value pickers focus the current setting, and B returns without changing it.
