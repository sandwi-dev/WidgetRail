# Spatial sound selection

Audio Mixer places Spatial sound between Output device and Microphone. It shows
Off and supported known formats (Sonic, Dolby and DTS variants available to the
installed Windows SDK/OS). Unknown selected formats remain Other spatial format
and cannot be selected as an invented format. Windows-selected default and active
format are separate; an active override is displayed as secondary information.

The public contracts are additive. Spatial settings have separate optional read
and control capabilities. Existing device/output/session payload shapes do not
change, preserving installed application-worker compatibility. Settings exposes
Read spatial sound settings and Change spatial sound. No grants are auto-added.

WindowsAudioProvider now targets net10.0-windows10.0.19041.0 to consume documented
WinRT spatial APIs; its two consumers are the Windows bridge and provider tests.
The provider-owned WindowsSpatialAudioAdapter tracks only the current endpoint,
observes ConfigurationChanged, and releases the old subscription when the output
changes or the adapter is disposed. Callback work is coalesced onto the existing
Core Audio owner thread and rebinds audio sessions/endpoint controls as needed.

Set requests carry the captured opaque output ID and a bounded format token.
The provider refreshes and checks current output identity, native direction and
available format before dispatch. The mutation is bounded to three seconds and
never retried. Success requires both a successful Windows status and format
readback on the same endpoint. After a timeout an asynchronous Windows operation
might still finish; subsequent notifications reflect actual state without replay.

Failure isolation is deliberate at each layer:

- Native spatial getters/setters and notification teardown catch ordinary COM,
  WinRT, missing-API, timeout and unexpected managed failures locally.
- Provider spatial read errors publish unavailable only for the spatial section.
  Setter exceptions do not call the global audio-degraded transition.
- Broker validates DTO bounds and returns typed errors for malformed data.
- Widget optional subscription/read failures stay in an independently retryable
  section. Incoming data is validated before it can reach Select rendering.
- Widget control failures always clear busy state, retain/re-query confirmed
  selection once, and show sanitized license/access/device/error guidance.
  Optional failures do not enter the required-provider Error state.
- Widget/runtime lifetime generations reject completions after deactivation or
  replacement; starting a fresh audio run clears old spatial state.

A supported format is not necessarily licensed. Atmos licensing failure leaves
other controls available and explains the required audio app/license. Spatial
errors never expose exception text, native IDs or raw HRESULTs to users.

## Feedback and recovery

Audio Mixer shows spatial selection failures in a temporary, non-focusable
error toast. It preserves the output and session controls and reads the
confirmed selection again. Check the selected output before changing formats.
A format may be listed even when its license is unavailable.

When testing, switch endpoints during a change and verify that stale results
cannot modify the new selection. Check both access denial and missing license
behavior. Verify that Back still returns to the tray while the toast is visible.
