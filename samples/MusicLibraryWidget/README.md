# Music Library

Install **Music Library** from Catalogue on WidgetRail preview.50 or later. It requires full Windows access. Choose a local music folder or connect a source in Settings. You can also import playlists from Spotify or YouTube Music. For each playlist entry, the player needs a matching local file or a connected source that can provide the audio.

The development build below produces an unsigned Windows x64 package for an isolated development installation with protocol 164 or later.

## Build and test

From the repository root in PowerShell, run

```powershell
./samples/MusicLibraryWidget/Build.ps1
dotnet run --project tests/MusicLibrary.Tests -c Release -- --timeout
dotnet run --project tests/MusicLibrary.Tests -c Release -- --performance
dotnet run --project tests/MusicLibrary.Tests -c Release -- --metadata
dotnet run --project tests/MusicLibrary.Tests -c Release -- --cache-presets
dotnet run --project tests/MusicLibrary.Tests -c Release -- --cover-pressure
dotnet run --project tests/MusicLibrary.Tests -c Release -- --queue-walk --walk-delay
dotnet run --project tests/MusicLibrary.Tests -c Release -- --enrichment-scale
```

The script creates a new artifact directory, publishes a Release Native AOT worker, validates the stage and prints the package path. It never installs the widget. Use `-Managed` to build a framework-dependent application. The tests use temporary fixtures. The optional timeout test takes about 15 seconds.

The performance run uses generated local files and counting test providers. It measures 20,000 recordings, 100,000 playlist entries, a 20,000-song queue, search, navigation, scan and rescan. It checks that playback resolution happens on demand and that bursts of browsing or skips cannot generate one network request per gesture. It needs no account.

The metadata checks use counting fixtures with no external traffic. The scale test processes 20,000 recordings with normal provider pacing, then restarts offline and online with an empty memory cache. Allow several minutes for this run.

Search keeps your query, filters and results while you compare a song’s sources. If some add-ons fail, you can still use the results that arrived. **Retry** asks only the sources that failed. Use **My library**, **Local files** or **TorBox** to filter the existing collection without sending your search to add-ons. **Find an audio file** lets you search your TorBox downloads or Internet Archive explicitly.

Run MusicLibrary.Tests with `--search-recovery` for controlled search failures and source comparisons. Use `--ahead` to check one-track preparation, cache promotion, cancellation and playback recovery. Run it with `--parallel` for controlled source timing and cancellation checks. Use `--decoder-alternatives` to check fallback between files and add-ons when Windows rejects a source. The optional `--slow-source` case simulates a provider preparing a track over approximately 81 seconds. To check saved covers with cold process caches, run `--refresh-process seed 253 <id>`, then replace `seed` with `offline` and `online` in separate runs. Use a fresh 32-digit GUID without separators for each seed and reuse it only for its two restarts. The size can also be 20000. These tests use synthetic data and counting transports in an isolated validation profile.

## Connect a music source

1. Open **Settings** in the top right. On an empty library you can also open **Discover → Source settings**. Choose **Paste Eclipse install link**, paste the private HTTPS link from your provider and review its origin and capabilities. Connecting lets it see searches and details of music you browse or play. Playback may prepare or cache content on your account and use quota. Only connect sources you trust.
2. Open a source under **Source order** to choose quality, turn it off, change its playback priority or remove it. Reordering playback leaves the order under **Metadata & artwork** and your Home shelves intact. **Choose source** locks playback to the edition you choose. If you pick a live version for a studio recording, its recording code and cover stay separate from the studio track’s saved details. **Use automatic** resumes matching. The player checks saved audio for a linked recording first. It starts up to two eligible playback add-ons in priority order and uses the first add-on to return a supported link. For automatic selection within each search, it picks the highest-scoring compatible result. Equal scores follow the add-on’s result order. A different release can play if the title and artist agree. Both may start preparation or caching on their servers. WidgetRail downloads only the selected audio. Search-only and catalogue-only add-ons can supply music details without providing audio.
3. Use **Search** to find music. Choose **Source** to limit the query to your library, local files, indexed TorBox downloads or one add-on. Switch between All, Songs, Albums, Artists and Playlists without sending the query again. Choose a track to play it or open its menu to save it. **Discover** shows shelves declared by your providers. Use **Shelf → Show on Home** and **Shelf → Move first** to arrange them independently from playback order. A provider with no shelves can still support search, artists and albums.
4. **Home** shows music from your library. **Library** includes Songs, Albums, Artists, Playlists, Favorites and History. **Now playing** shows your queue. The left and right triggers change sections. Press the left stick for actions or the right stick for playback, then press the same stick again to return to your previous row. Y opens Search. X toggles a loaded player. The bumpers move between songs.

For add-ons that offer shelves, choose **See all** to browse the full row. Playing a song starts that list at the selected track. Unsaved songs stay in the queue across restarts. Favorite a song, save it or add it to a playlist to keep it when the queue changes.

**Discover → Explore artists** starts with artists in your collection. Open one to browse your saved songs. Choosing **Search** with a provider name sends that artist name to that provider. If multiple artists share the name, check their releases before choosing a recording. Opening a result for an artist or album does not add the collection or start playback.

**Look up on MusicBrainz** sends the selected artist name to MusicBrainz. Choose a matching artist to see dated albums and artist credits. A date applies to the first release of that album. Credits describe roles such as band member or supporting musician. Choose the search source shown above the list before selecting a release or musician. This searches that source for music and keeps the current queue playing. You can turn off MusicBrainz in metadata settings. No listening history is submitted.

Use `--credits` for isolated artist lookup tests. The separate `--public-artist-probe` test requests a fixed public artist name and, if available, its public ID. It requires network access and skips the user library.

Use **More** beside **Source** to add the current song to a playlist, browse its album or artist in your library, or stop playback. **Go to album** and **Go to artist** require the corresponding metadata. Select **Track information** to see which source is playing and whether the audio is streaming, saved offline or local. The file details include the format, sample rate, bit depth, channels, bitrate, size and duration when available. Local files also show their name. Use the player to pause or resume the current song. Opening a different song’s information lets you play that song or resume its saved position.

Under **Settings → Playback**, **Add-on time limit** gives all add-ons a shared 5, 15, 30, 60 or 120 seconds to return a link. The default is 15 seconds. A slower provider may need more time to prepare uncached music. Increasing the limit still lets a faster source win immediately. A song appearing in search confirms that the provider knows the recording. It may still need to find playable audio. The limit covers search and stream preparation. Downloading the selected audio for offline use and opening the player are separate steps.

If a source finds the song but its playback request returns an HTTP 5xx error, Music Library shows the provider name and status code. A match alone does not mean that audio is available. Automatic playback can still use another ready add-on. If a playback link expires, Music Library can renew it once and try remaining eligible sources, including a slower add-on whose lookup was canceled when the first link arrived. It keeps your position and paused state when the replacement supports seeking. A fixed source stays exclusive. Choose **Automatic** to allow fallback, including other copies of the same song if Windows cannot play a local file.

When a song ends or you press **Next** or **Previous**, Music Library tries eligible sources for the destination, then skips unavailable entries in the same direction. A brief warning identifies the failed song. With the overlay closed, the **Skipped songs** notification category controls these banners. The queue keeps the entry. Open its menu and select **Choose source** to fix it. Picking a song directly or choosing **Retry** stays on that song.

A step stops at the end of the queue, after one pass in repeat mode or after eight distinct recording failures, whichever comes first. For automatic changes, the host must receive a reply within 25 seconds. Music Library allows up to 21 seconds for the handoff, reserving four for a fallback after the first stalled attempt. If nothing can play, retry or select a different source. Stop ends this session. A queue restored at startup stays idle until you start listening. Opening a song from Track information or choosing a single add-on result preserves the queue.

The Windows account protects saved installation links in `sources.dat`. An add-on cannot run downloaded code. Playback requires a directly playable public HTTPS file supported by the host. Segmented, encrypted and separate audio/video renditions are unsupported. Removing a source leaves your library and playlists in place.

## Listen locally

1. Choose **Add music**. Pick audio files for this session, or enter an absolute local drive path for a folder or song to reopen later. Scanning includes subfolders. Repeat the path to rescan. The scanner reuses tags for unchanged paths, sizes and write times. It reads at most 64 KiB of metadata per new or changed file. An indexed file is checked again before use. The widget leaves original files in place.
2. Open an album on **Home**, browse **Library**, or search by title, artist or album. Choose a song in a library list to start at that position in its queue. Right-click a song or press Menu on your controller. **Play next** inserts the song immediately after the current one. On **Now playing** it moves the selected queue entry. With no current song it puts the song first and waits for Play. **Add to queue** appends a song instead. The controller Menu button opens song options for favorites, playlists, track information and source selection.
3. Open **Now playing** to move or remove upcoming songs and read local lyrics. Choose **Save queue** at the top to name a playlist. For lyrics, include a matching UTF-8 `.lrc` beside the recording in an imported folder. Timed lines follow playback in the widget and Lyrics pin. In the main player, choose **All lyrics** to read from the current line and scroll freely. **Follow song** returns to the playback clock without seeking. For a stream, **Open lyrics file** attaches your own UTF-8 LRC or plain-text file for this session.
4. Pin the compact player, Now playing, Up next or Lyrics. In the Lyrics pin, **All lyrics** opens the scrollable transcript. **Follow song** returns to the current line. **Previous line** and **Next line** seek between timestamps on seekable tracks. Choose **More → Stop playback** in the main player to release the session. Opening the widget after a restart leaves playback stopped until you choose **Continue listening** or a song. Saved positions are available under **Track information**.

## Playback panels

The **Playback** dock flyout and **Now playing** pin let you star the current recording, seek, shuffle, repeat and adjust playback volume. The **Up next** pin and flyout show up to ten entries. Choose a row to play it or open its menu to move it next or remove it. The remaining queue stays available under **Now playing** in the main widget.

Turn off **Settings → Playback → Waveform in pins and flyouts** to use a plain seek bar there. The main player's seek bar is independent.

## Prepare the next song

**Settings → Playback → Animate with the music** controls the live spectrum around the cover and the activity indicators in pins and the expanded dock. The seek bar still represents the whole recording when available.

**Settings → Playback → Prepare next song** starts on. During playback, Music Library prepares one upcoming queue entry when about 90 seconds remain. Short songs start preparation shortly after playback begins. This works with the overlay closed. The add-ons can cache music on your account and use provider quota. If offline saving is enabled, Music Library also tries to save the upcoming song. It never starts a second player.

Selecting Next can use the request already underway. Your add-on time limit bounds the wait after you skip. Pause, Stop, seeking back, changing sources or changing the next queue entry cancels obsolete work. A provider may still finish work it has already accepted. Turning preparation off still allows ordinary playback and offline saving of the current song.

## Offline music

In **Settings → Storage & cache**, set **Keep played songs offline** to 256 MiB, 1 GiB, 4 GiB, 10 GiB or 20 GiB. It starts off. Raising the limit reserves no space and starts no downloads. Reducing it below current use asks before removing the least recently played copies. Turning it off clears saved copies after confirmation when music is stored. Choose a limit only for audio you can keep. The native player opens an uncached stream first. Saving begins in the background once playback starts. If the server cannot supply a stream that Windows can open, Music Library can fall back to the complete eligible file. The player and offline writer read separately on a cold start, so network usage can be higher. A fully prepared offline song plays from disk. A complete cached song can play again after restart without renewing its link. Browsing and metadata refresh do not download songs.

Music Library checks eligible offline copies before requesting a stream. It verifies saved files locally, keeping up to 16 recent files open for reading to avoid hashing unchanged audio again. An already saved next song can be verified before you skip. Switching among offline songs skips provider searches for missing artwork. Use **Refresh artwork** to request missing covers explicitly.

For sources with separate quality settings, look for **(current)** beside the active connection. Changing the other connection’s quality leaves the current copy usable. Switching to a different quality can require a new stream. Switching back reuses a saved copy if it is still available. Older copies saved with different mobile and Wi-Fi settings may need one fresh download because the previous cache did not identify which setting was used.

The cache stores recognized audio files up to 96 MiB. It leaves a free-space reserve. It skips non-storable responses. A saved fingerprint connects the cached audio to its source without retaining private delivery links. Keep the provider connected and enabled. Changing accounts, source selection or quality can make a cached copy unavailable. The oldest entries are evicted as space runs out. Clearing offline music or choosing Off removes cached audio and preserves the library and original files. If Windows still has a song open, the current player can finish using it. Storage & cache shows the space still in use. Stop playback and clear again, or let Music Library retry when it closes or reopens.

## Metadata and covers

Open **Settings → Metadata & artwork**. Use **Fill missing details** to check gaps. Open settings from a playlist to limit the operation to that list. **Refresh all metadata** rechecks the selected recordings and preserves conflicting local details. **Refresh artwork** requests covers separately. A failed cover download can wait for a retry while **Fill missing details** still looks up missing song information. A cover or recording match does not guarantee playable audio. Direct Spotify transfers include the recording code (ISRC) when available. The YouTube Music transfer includes the service ID, title, artist, album and duration when available. For automatic playback without a saved link, a compatible source can look up a known ISRC before searching by artist and title. A repeated featured artist in another script can qualify for playback when the title, lead, featured credit, album and duration agree. This comparison does not write an ISRC into the library. **Review matches** appears when no compatible recording is found. Automatic playback accepts close results. Metadata and artwork matching still require at least 95 out of 100 and reject ambiguous alternatives. A playback choice alone never replaces your library tags. **Retry** attempts playback again after a request or delivery failure. **Choose source** lets you select a different recording.

Enable **Fill missing details after import** to check new or changed items automatically. This starts off. The enabled services receive relevant artist, album and song information. Move a service up or turn it off here to change the order for metadata independently of playback. You can pause a job, resume it later or cancel it and keep completed changes. Restarting continues an interrupted job from its last checkpoint.

**Settings → Storage & cache** offers these controls.

- **Browsing cache** defaults to 4 MiB for responses in memory and up to another 4 MiB for encrypted add-on shelf pages and artwork references on disk. The first page can be reused for up to six hours, subject to the provider’s cache settings. If refresh fails, a saved page can remain visible for up to seven days. **Clear temporary cache** removes these copies. Set the limit to zero to disable reuse. Offline audio and saved artwork have separate limits.
- **Reuse TorBox links** applies to temporary links for your indexed files. It has no effect on the provider's own storage.
- **Artwork storage** defaults to 128 MiB on disk. Retained covers are available offline. Reducing the limit evicts older images. When storage is nearly full, bulk metadata checks skip covers previously saved and evicted. To restore them, increase the limit and select **Fill missing details**. **Refresh artwork** explicitly rechecks artwork within your chosen limit. **Clear temporary cache** keeps saved covers. **Clear saved artwork** removes them without deleting tracks, playlists or metadata.

On the desktop dock, use Play or Pause on the live tile to control a loaded song. Open **Playback** to seek or **Up next** to check the queue. The widget, pin and dock share the same player.

## Import playlists

Choose **Spotify** or **YouTube Music** under **Add music**. Install and enable the corresponding widget and sign in there first. Select a collection, confirm **Review in Music Library**, check the matches and gaps, then save. You can import playlists you own and Liked Songs from Spotify. YouTube Music offers library songs, liked music, playlists and saved albums. When the provider returns fewer entries than advertised, you can retry or save a separate partial copy. If you receive the same partial list again, **Open saved copy** takes you to it. Changes to the saved name or track order are preserved. A complete refresh shows **Order changed** if the songs were only rearranged.

Select the same collection again in Spotify or YouTube Music to review a refresh. Saving changes only the local playlist. Choose **Unlink…** on its playlist page and confirm to keep a local copy without changing the account sign-in. This transfers track details only. Play uses your source order. If the edition is uncertain, use **Choose source** to review and save the right version.

For an offline export use **Choose account exports**. Select unzipped Spotify library or playlist JSON or Google Takeout song or playlist CSV. Include the music library CSV in the same selection to fill in playlist titles from video IDs. Select up to 16 files totaling 16 MiB and up to 20,000 entries per collection. The picker reads only selected files.

Enter the path of a local UTF-8 M3U, M3U8 or CSV export in **Add music**. Review entries before choosing **Save playlist**. The maximum is 1,000 entries and 512 KiB. A file that's only mentioned in a playlist is never opened. Import the music folder first for M3U path matching. Links and unknown paths turn into unavailable entries. Select an unavailable song to choose a file manually.

CSV expects a header and one record per line. Fields can contain quoted commas and escaped double quotes. Recognized columns include `Title`, `Artist`, `Album`, `DurationMs` and `ISRC`. The aliases `Track Name`, `Artist Name(s)`, `Album Name` and `Duration (ms)` are also supported. Only a title is required. Limited metadata can leave entries unmatched.

## Optional TorBox

With a configured `TORBOX_KEY`, choose **Refresh TorBox** to index existing audio. Links are requested on playback. Use **Find an audio file** for a fresh search of your account by download or file name. A missing preferred file stays missing until you choose another. Use **Choose source** to change the selection. After a restart with the same account, **Continue listening** verifies the saved file before requesting a fresh link. Refresh to discover changes.

For an authorized torrent you already know, enter its 40-character info hash under **Add music → Check a TorBox hash**. Checking is read-only. Confirming **Add cached torrent to my account** requests the entire cached torrent. An uncached result cannot be submitted. After an interruption, check the job in TorBox before trying again. The widget keeps a pending marker to avoid resubmission.

## Additional sources

Open **Settings** to refresh your existing TorBox downloads. The **Internet Archive** source is off by default. If enabled, the widget verifies the selected CC0 file again before playback. Use **Find an audio file** for a specific file or album. No automatic torrent submissions are made by Music Library.

**Track information** offers an optional MusicBrainz lookup for eligible songs missing details. It sends only the requested recording and leaves existing fields untouched. Covers come from local embedded artwork or matched add-on results. For streamed recordings the animated seek track is decorative. Local 16-bit PCM recordings can use sampled peaks.

## Data and limits

The catalog defaults to `%LOCALAPPDATA%\WidgetRail\applications\widgetrail.samples.music-library\library.json`. Set `WIDGETRAIL_MUSIC_LIBRARY_ROOT` to a dedicated absolute directory for an isolated run. The catalog contains local paths, display metadata, account-scoped provider IDs, listening history, favorites, source choices, queue, resume positions and playlists. It does not store credentials, playback URLs, stream references or file grants. Validated covers are stored separately under `covers`. A small `retry.json` stores service cooldowns by hashed host and pending stream delays by hashed request identity. A per-song preparation delay leaves unrelated searches available. Protect this folder like any personal library. Quitting the application before moving the catalog avoids racing a write.

A catalog holds up to 20,000 files and recordings, 100 playlists, 100,000 playlist positions in total, 20,000 positions per playlist and 20,000 queue entries. Audio compatibility depends on Windows and the host transport. The host measures the seek waveform on eligible local and saved audio, including WAV, FLAC, MP3 and AAC when Windows supports the file. While the recording is being analyzed, or if analysis is unavailable, the moving curves are decorative. Flat recordings use a standard slider. Saving a stream leaves the current playback session intact. The next local replay can use measured peaks. The main player, four pins and the Playback and Up next flyouts share the same native seek control design. Expanded dock tiles show animated curves during playback. A filename alone does not prove a recording's identity or encoding.
