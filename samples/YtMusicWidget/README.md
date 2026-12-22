# YouTube Music

Browse music and listen directly through WidgetRail. The standalone widget includes
Home recommendations in square artwork grids under YouTube Music’s section headings,
Search, your Library, a local Queue, and a compact pinned player.
**Mixed for you** appears first when available.
Collections scroll continuously as you browse.
After a restart, press **Play** or **X** to resume your last song. The player
restores your position, queue, shuffle, repeat and volume. It waits for you
to press Play before loading audio. A sudden interruption can lose roughly
the last 30 seconds of progress. If the stream cannot seek, playback starts
at the beginning of the song.

From the tray menu, choose **Assign quick action**, pick a direction, then expand
**YouTube Music**. Play or pause controls the current song. Previous song and
Next song follow the playback queue. You can assign these shortcuts before
opening YouTube Music. An assignment becomes available when it has a playback target.

Switching tabs or Library filters remembers your highlighted item while the widget
is running. Use **Refresh** to reload a collection from the beginning.
**YTMDesktop is not required.**

<!-- Screenshot: add screenshots/library-player.png showing the library and player. -->

## Get started

1. Install YouTube Music from **Catalogue**, or install its `.wrwidget` through **Settings → Widgets → Install local widget**.
2. Review the **full-access** prompt. A fresh reviewed installation starts enabled; updating an existing installation preserves its enabled state.
3. Press **Y** for Settings and choose **Sign in with Google**. Complete sign-in in the separate Chrome window (Edge is the fallback).
4. Return to the overlay and open **Library**. In **Search**, you can enter a song name or paste a YouTube or YouTube Music playlist link.

Library Songs, Albums and Artists use **Recently added** order. Playlists retain
YouTube Music’s default order because its playlist API does not expose sorting.

Public search and supported public playback can also work without signing in.
Your personal library requires an account. This is an unofficial YouTube Music
integration; available content, account restrictions and service changes can affect playback.

## Song-change banners

Setup introduces **Manage song notifications**. Open it there or through
**Y → Settings** to manage the host-owned Song changes category. It starts enabled
for new installations and preserves existing saved choices. A new track shows its thumbnail, title, artist
and total duration in a quiet, non-interactive banner, including while the overlay
is open. It disappears after four seconds and never adds to the notification list
or bell count. Rapid changes update the current banner without extending it;
pause, resume, seeking and playback ticks do not create new banners.

**Banner opacity** in the same host preferences adjusts the background while keeping
text and artwork readable. The host saves this category choice across updates.
The per-widget master preference and quiet/placement rules still apply, so a muted widget
or a screen with no free corner will not display a banner.

The package includes its own Python and JavaScript helper runtimes. You do not need
to install Python, YTMDesktop, or a Google developer app. Use a current WidgetRail
installation, which hosts playback through its shared WebView2 runtime. The widget
keeps its provider process, but no longer starts a separate playback browser helper.
The standalone package currently supports Windows x64.

## Playback and radio

- Select a song to play it and queue the songs in that collection.
- Focus a song, press **Menu**, and choose **Play next** to insert it after the current song. The rest of the queue stays in place; an empty queue starts playback immediately.
- **Play next** also works on playlists and albums. Songs are inserted together in their original order, including when shuffle is already enabled. The current song keeps playing.
- Choose **Start radio** to replace the queue with recommendations based on it.
- Use **Queue** to select a different queued song. The current song stays highlighted while you browse.
- Entering **Queue** focuses the playing song and scrolls it into view once. Playback changes and queue edits do not repeatedly move your view.
- In Queue, open a song's **Menu** and choose **Remove from queue**. Only that occurrence is removed, even if the song appears more than once. Removing the next song prepares its replacement when possible. A tray shortcut that still points to the removed occurrence is rejected. Removing the playing song advances to the next; paused playback stays paused. Removing the last song stops, unless Repeat All can wrap to a remaining song.
- Use the player on the left for playback, seeking, volume, shuffle and repeat while browsing on the right.
- Pin **Compact now playing** to keep controls beside your game.
- The bright part of the seek bar shows playback progress. The two moving bands react to bass and overall audio level when available. Otherwise the curves follow a repeating animation. Their peaks do not predict where a loud passage occurs later in the song.
- Open the widget's **Settings** with **Y** and turn off **Waveform in pins and flyouts** to use a standard seek bar on those surfaces. The waveform is on by default and stays visible in the main player regardless of this setting.
- When connected, use the heart beside the seek slider or **Like song** in a song's Menu. An outlined heart means not liked; a filled heart confirms the saved rating. Choose it again to remove your like. This is YouTube Music's thumbs-up rating, separate from Add to library. The heart keeps focus while the request is pending.

**LT / RT** changes the four browsing tabs, **X** plays or pauses, and **LB / RB**
selects the previous or next song. **Y** opens Settings; **B** returns from Settings
or a playlist, album or artist page.
While signing in, **Cancel sign-in** closes the temporary browser session without
stopping playback. Music continues when the overlay closes. Windows media controls and
WidgetRail's Now Playing widget can control the local player.

Search offers YouTube Music suggestions after a short typing pause. Selecting one
fills the whole search field; Done runs the search. Requests are spaced and cached
in memory. Recent searches and already-loaded music remain the fallback when the
service is unavailable or has no suggestions.

<!-- Screenshot: add screenshots/song-radio.png showing Start radio and its resulting queue. -->
<!-- Screenshot: add screenshots/pinned-player.png showing the compact player beside a game. -->

## Verify and disconnect

After signing in, open **Library** to verify personal access, then play one song.
Public search working by itself does not verify your saved account session.
Use **Y → Settings** to sign in again or **Disconnect** to remove the saved session
along with the saved queue and stream-URL cache. Your Google account is unchanged.

Disabling keeps settings and credentials. Uninstalling removes host-owned widget
state/browser data, but the full-access widget owns separate encrypted files under
`%LOCALAPPDATA%\WidgetRail\applications\widgetrail.samples.ytmusic`.
Disconnect before uninstalling to clear the account session. After quitting
WidgetRail, that specific directory can be removed for complete widget-owned
local cleanup. It contains no downloaded music library.

## Common questions

**I used the old YT Music widget.** This version replaces its companion connection
with an independent player. Sign in again and approve the new full-trust permission.
It does not reuse or delete YTMDesktop's pairing token or application data.

**What happens when the queue is full?** Play next trims existing entries from
the end, then the oldest played entries if necessary, keeping the current song.
For large playlists or albums, it adds up to the first 499 playable songs when a current song
exists, or 500 when the queue is empty. The header status reports the number added and
the queue limit. Remaining songs are not loaded automatically.

**Where is the stream cache?** It is encrypted for your Windows account in
`%LOCALAPPDATA%\WidgetRail\applications\widgetrail.samples.ytmusic\stream-urls.dpapi`.
It holds at most 512 URLs and 4 MB, with no audio downloads. Disconnecting clears it.
You can also delete just this file after quitting WidgetRail; it rebuilds as needed.

The desktop dock’s **Now playing** panel lets you scroll and select up to ten upcoming songs without leaving your current page.

**Is the whole queue preloaded?** Only its metadata is loaded. The player buffers
the current song and can prepare the next stream URL and a small opening audio range in memory; it does not
download audio for the whole queue.

**Why does a song take time to start?** A new song needs a playable stream resolved
from YouTube before audio can begin. Valid stream URLs are cached across restarts,
and the next queued song is prepared in advance. Uncached selections can still take
several seconds. URLs expire—often after about six hours—or can be rejected earlier;
the player then resolves a fresh URL.

**A song does not start.** Playback refreshes its stream once, then skips an
unavailable song with a header status notice. Three consecutive unavailable songs
stop playback instead of draining the queue; Play or another selection retries.
If your library also fails to load, reconnect in Settings. YouTube changes can
require a widget update.

**Sign-in does not open.** Install Edge or Chrome. The widget uses a separate temporary
profile and does not inspect your existing browser profile.

**Where is the saved session?** In
`%LOCALAPPDATA%\WidgetRail\applications\widgetrail.samples.ytmusic\session.dpapi`,
encrypted for your Windows account. **Settings → Disconnect** removes it. To remove it
manually, quit WidgetRail and delete only that application's directory.

**Why is my very large library incomplete?** This version loads up to 500 entries
per collection. The native list/grid creates rows as needed while scrolling. Search can reach
music outside that loaded collection.
Radio queues are finite; when they finish, playback stops unless repeat is enabled.

**What audio quality does it use?** The player requests the best available M4A/AAC
stream, falling back to other available audio formats. There is no bitrate selector;
the actual quality depends on formats YouTube makes available for that track and account.

## Development

See [development notes](DEVELOPMENT.md) for architecture, tests and packaging, and
[third-party notices](NOTICE.md) for dependencies and credit to LoZazaMastro's Now Playing.
The former companion integration remains only as a [regression fixture](../../tests/YtMusicCompanionFixture/README.md)
for the SDK's [local companion service](../../docs/reference/community-companion-services.md).
