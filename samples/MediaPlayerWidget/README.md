# Media Player

Install **Media Player** from Catalogue on WidgetRail preview.50 or later. It
requires full Windows access. Select **Open media** to choose a file, enter
a direct link or try an included sample.

## Build for development

Build the unsigned Windows x64 package from the repository root
with `./samples/MediaPlayerWidget/Build.ps1` in PowerShell 7. The script needs
the repository's .NET and Native AOT toolchain. It validates and packs the
widget without installing it.

Local and picked audio use the same host-measured waveform in the main and Mini players. A simple progress line stays in place while the host analyzes the file or if the codec is unavailable. The bundled sample uses its packaged levels, and public streams use a conventional slider.

## Opening and changing media

- **Open file** opens the controller-friendly browser for one audio or video
  file. Use **Windows picker** for other shell locations. Cancel to keep the
  current source. Ctrl+F or controller Y searches the current folder. Sort
  by name, modification date or file size. Escape clears a focused search.
- **Open link** opens a text dialog for direct public HTTPS media files or
  MPD manifests. It also accepts a quoted or unquoted local drive path for
  compatibility. The file must be nonempty and have a supported audio or video
  extension. A rejected path keeps the current session. The sample excludes
  webpage links, credentials, query
  parameters, fragments and non-default HTTPS ports.
- **Try a sample** offers the *Morning light* melody and *Motion study* video.
  Both loop after you press Play. Other sources play once.
- During playback choose **Open**, or press Y, to change the source or stop.
  B dismisses the source menu. **Stop playback** retires the track, removes
  its mini-player layout and returns to the empty view.

Choose **Mini player** from WidgetRail's pin controls. The main and pinned
surfaces share a single persistent player, playback position and volume.
Video uses the native overlay and compact transport. Click the picture to play or pause in the main widget, fullscreen or an interactive pin. Buttons, drags and click-through pins remain separate. Audio has custom buttons,
a native timeline, elapsed and total time, mute and volume. Use the controller
activation button to adjust volume, then B to return to navigation.

For local video, the playback menu offers **Audio track** and **Subtitles**
when Windows detects compatible embedded tracks. **Off** hides subtitles.
In fullscreen, choose **Fill screen (crop)** when the picture and display
have different proportions. **Fit to screen** restores the full picture.
Leaving fullscreen restores the inline fit automatically.

## What the sample demonstrates

The [audio layout](PlayerWidget.Audio.cs) shows a drawing whose WRSS animation
runs only during playback. The package includes original cover artwork and a
173-bin envelope measured from the generated WAV at build time. The host clips
the two halves at the current slider thumb, including during scrubbing.
Other audio uses a standard seek bar. For audio picked through **Open file**,
the [shared tag reader](../Shared/AudioTags.cs) checks up to 64 KiB for metadata
and reads up to 3 MiB for embedded artwork on demand. Missing or unsupported
metadata falls back to the filename and themed artwork.

The picker grants a scoped reference. The widget sends its opaque ID to the
host for playback. Video bytes stay out of the widget worker. The separate local path
entry explains why this reference still uses full trust. The sample stores no
history. Windows receives the sample title or **Media Player** for other
sources. File paths, private filenames and URLs stay out of system metadata.

See [native playback](../../docs/reference/widget-media-player.md),
[drawings](../../docs/reference/drawings.md) and
[selected files](../../docs/reference/file-sharing.md) for the contracts.
Run `dotnet run --project tests/MediaPlayerWidget.Tests -c Release` for the
offline presentation, grant lifetime and input checks.
