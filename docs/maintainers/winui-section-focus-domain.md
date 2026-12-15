# Preserve widget interaction during page replacement

A section change can remove the focused native control. If WinUI moves focus
to the tray during publication, the shell can withdraw widget interaction
before the incoming page restores its target.

The presenter now captures focus before transition/modal-exit preparation and
includes that preparation in its publication transaction. The shell cancels tray
focus during that transaction while the widget owns interaction, and does not
demote ownership if native focus recovery cannot be canceled. The incoming page's
existing scope/default/remembered-focus logic then completes normally. Explicit
Back, tray clicks and UI Automation focus retain their ordinary paths. There is no
timer-based focus lock, polling focus loop, new input scope or widget workaround.

## Validation

`Test-WinUiSectionFocus.ps1` uses actual isolated Playnite packages and the real
bridge. Launch the shell with both `--shell-no-controller` and
`--replay-shell-input`; only that combination enables F5–F9 to replay Menu, B,
LB, RB and A through the existing normalized input consumer without hardware.
The driver never launches, installs, uninstalls or changes a game's metadata.
