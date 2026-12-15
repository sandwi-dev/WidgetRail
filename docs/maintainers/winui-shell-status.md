# Passive shell status

`ShellStatusView` restores the shared time/date, Internet and Bluetooth display
beside the rail. It is a passive native control with one text automation peer;
its decorative children cannot take focus or invoke widget actions. The rail owns
its width allocation. Symbols disappear in compact allocations before the date;
a native down-only Viewbox fits the complete clock rather than truncating it.

The existing bridge shell palette adds `tray-clock`, `tray-date` and
`tray-status-icon` roles. Their WRSS classes are `wrail-tray-clock`,
`wrail-tray-date` and `wrail-tray-status-icon`. The default theme supplies sizes
and colors; the shared style adapter applies text scaling and High Contrast.
Clock/date formatting uses the current user culture. State marks and the accessible
summary distinguish offline, limited, unknown, radio off and absent radio states.

System reads use the same read-only Windows radio/connectivity APIs as the original
shell, off the UI thread. There is no playback, network connection or radio change.
Only a visible active surface starts the five-second timer. Hiding or unloading
cancels the observation; late results cannot publish into a new visibility epoch.
The observation deadline is four seconds, and stale results become unknown after
30 seconds. A provider that ignores cancellation cannot accumulate overlapping
reads or hold shell shutdown indefinitely. Its eventual exception is observed.

The `--validate-shell-status` fixture uses deterministic provider replies.
Check automation names, theme sizes, text scaling, compact width, late results
and bounded shutdown. Validate radio availability separately on hardware.

The shell mounts status in `RailStatusHost`. Hidden overlays,
fullscreen playback and a collapsed narrow-layout status slot suspend observation.
Shutdown retires status before awaiting bridge startup or disposal. Geometry-only
fixtures use a deterministic unknown reader rather than accessing system radios.
The wrapper stays transparent; only clock/date/icon roles receive theme styles.
