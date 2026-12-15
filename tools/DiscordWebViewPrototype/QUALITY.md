# Capture quality contract

The local native/C#/JavaScript transport supports twelve presets: 480p, 720p,
1080p and 1440p, each at 15, 30 or 60 FPS. `720p30` remains the default. These are
target rates and nominal vertical resolution ceilings, not promises about the
encoded rate Discord or the receiving network will sustain.

| Preset family | Adaptive output envelope | Target FPS |
| --- | --- | --- |
| 480p | 1706 × 480 | 15, 30 or 60 |
| 720p | 2560 × 720 | 15, 30 or 60 |
| 1080p | 3840 × 1080 | 15, 30 or 60 |
| 1440p | 5120 × 1440 | 15, 30 or 60 |

The chooser does not automatically expose all twelve. The original SDK preparation
overload retains exactly `480p15`, `480p30`, `720p15` and `720p30`. The constrained
overload accepts a copied, bounded provider-approved list; its preferred setting
must belong to that list. The host intersects it with local transport support,
and the SDK/broker reject a returned setting outside the admitted list. Discord's
widget supplies up to nine account-eligible modes through 1080p60 and fixes clarity. No 4K or source-resolution option is offered.

The envelope preserves source aspect ratio, including ultrawide windows. A smaller
source is not upscaled. A portrait source may be narrower; a very wide source may
reach the width limit before the nominal height. Resize remains adaptive. Idle
content keeps the existing approximately four-frame-per-second repeat policy;
active content uses the selected pacer interval.

The C# `LiveCaptureQuality` selection is passed as a bounded ID to
`WidgetRailNativeMedia.start(epoch, withAudio, presetId)` and as matching dimensions
and FPS in the capture-worker configuration. The in-process validation path uses
`WrailLiveCaptureRunV2`; its original native export remains available with the
previous 2560 × 720 / 30 FPS behavior. Frontend builds must be packaged with the
matching rebuilt native capture payload.

Generated track settings report the actual first-frame dimensions and selected
target FPS. Every frame is checked against the selected buffer envelope before
publication. Lower-resolution captures allocate a smaller managed/shared video
buffer. Confirmed stop releases it; unconfirmed worker retirement retains exact
ownership until cleanup succeeds. The largest video mapping is 5120 × 1440 BGRA,
or 29,491,200 bytes. This is a mapping bound, not a process or GPU memory ceiling.

## Shipping widget limits

The probe's twelve presets cover the transport. The Discord widget filters
these choices using its own resolution and frame-rate policy and current
account and channel eligibility. See [the widget guide](../../samples/DiscordWebViewWidget/README.md).
Treat the requested source size, encoded size, advertised quality label and
receiver measurements as separate observations.

## Checks

`Build-Native.ps1 -Validation` builds `CaptureQualityProbe.exe`. It checks all twelve presets,
adaptive geometry, portrait/ultrawide sources, no upscaling, rejection of invalid
options, and the production pacing helper at 15, 30 and 60 FPS. The run recorded in
`artifacts/discord-webview/quality-native-policy.log` measured 14.930, 29.757 and
58.867 FPS respectively. This is a pacing test, not Discord or end-to-end capture
evidence. An earlier four-preset run measured 14.941/29.749 FPS; those historical
15/30-FPS results do not cover the expanded contract.

`CaptureWorkerProbe.exe --high-quality` passed generated mapped-picture, credit
and stop checks at 3840 × 1080/60 and 5120 × 1440/60. The recorded rates were
58.888 and 55.606 FPS, with private bytes of 18,145,280 and 31,068,160 and peak
working sets of 41,365,504 and 66,396,160 bytes. Evidence is
`artifacts/discord-webview/quality-native-high-probe.log`. These are synthetic
shared-mapping results, not real WGC→WebView→Discord delivery measurements.

The repository's native verification lane automatically builds and runs the
quality and audio-queue policy probes before frontend publication. Its
`web-capture-quality-policy` step uses `--policy-only`: deterministic preset,
geometry and no-upscaling checks without a load-sensitive pacing benchmark.
`web-capture-audio-policy` checks bounded queue/timestamp behavior without opening
an audio device. Selecting either step includes their shared policy-only build.
The no-argument quality probe retains the separate local pacing measurement.

The JavaScript adapter/transport and managed tests cover unchanged legacy defaults,
provider-constrained choices, preference projection, rejected or unconfirmed
provider updates, target metadata, bounded frames, and replacement-session
isolation. Passing these checks does not establish the current live Discord module
shape, account entitlement or receiving-side behavior.

For a focused check through the production worker, a validation-enabled frontend
and matching native payload can run generated BrowserSurface content:

```powershell
./tools/DiscordWebViewPrototype/Test-CaptureWorker.ps1 `
  -CandidateDirectory <candidate-directory> -NativeDirectory <native-directory> `
  -SourceKind Browser -Quality 1080p60 -SourceWidth 1920 -SourceHeight 1080 `
  -OutputDirectory <fresh-short-evidence-directory>
```

Use `1440p60` with a 2560 × 1440 generated source for the corresponding higher
quality check. The runner opens only its generated source, creates fresh local
WebRTC profiles, measures submitted/decoded FPS and dimensions, and requires
confirmed worker exit. It never opens Discord, accesses a signed-in profile or
shares user content.

`Test-CaptureQuality.ps1` remains an in-process comparison runner. It accepts all
twelve preset IDs through `-Presets`, but defaults to the original four. Its
historical evidence must not be presented as a production-worker quality result.
