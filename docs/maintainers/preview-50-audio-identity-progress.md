# Preview 50 · Widget Media Sessions 2A

## Provider decision and evidence

[CoreAudioNativeAdapter.TrySnapshot](../../src/WindowsAudioProvider/CoreAudioNativeAdapter.cs#L559) used the process name when a Windows session had no suitable display name. That made unrelated apps using the same runtime look alike. The problem follows from source. A read-only check also found an idle WidgetRail WebView2 session on the default multimedia endpoint.

The Windows provider can resolve ownership before emitting an opaque session summary. [WebViewAudioIdentity](../../src/WindowsAudioProvider/WebViewAudioIdentity.cs) only substitutes **WidgetRail WebView** for a generic WebView2 label. System sounds and custom app labels retain their existing treatment. The label grants no authority. The provider never writes a Windows session name, changes grouping, inspects page content, or attributes audio to a specific widget or account.

- Require exact success from [IAudioSessionControl2.GetProcessId](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid). The positive multi-process result supplies a creator PID that cannot establish sole ownership.
- [OwnedBridgeProcess](../../src/WidgetPresentationSession/OwnedBridgeProcess.cs#L119) starts the bridge as a direct child in development and production. Require the actual parent of this WidgetBridge.exe to be a live OverlayFrontend.WinUI.exe. Walk at most four same-image WebView2 processes back to that exact parent. Check strictly ordered creation times at each link, including the bridge. Reject a leaf that started after or at session observation. Recheck the session state, PID and leaf lifetime before returning a label. Missing processes, a different frontend, unexpected launch layouts or failed queries retain the usual label.
- An early active-only check missed the already idle session. [Windows defines inactive sessions](https://learn.microsoft.com/en-us/windows/win32/api/audiosessiontypes/ne-audiosessiontypes-audiosessionstate) as still containing streams. Apply the same full validation on each active or idle snapshot. Discard evidence with the Core Audio registration on expiry or endpoint teardown. No cached positive decisions, background polling or new callbacks.
- [LiveAudioProcess](../../src/WindowsAudioProvider/LiveAudioProcess.cs) reads PID, parent, image and start time using short-lived process handles. [NtQueryInformationProcess](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntqueryinformationprocess) is version-sensitive. Missing entry points, failed status, unexpected size or mismatched PID disable recognition. Windows Runtime ProcessDiagnosticInfo returned only a filename in the probe. A local comparison of 100 bridge process lookups took about 459 ms with WinRT versus 3.5 ms with direct handles. These are exploratory measurements on one machine. End-to-end mixer performance is unmeasured.

## Applicability

| Consumer | Status |
| --- | --- |
| [Audio Mixer](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerWidget.cs#L826), including Mixer levels | Receives the label through the existing session API. Selection, edits and commands use opaque session IDs. [Stars](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerWidget.Stars.cs#L10) group equal names by design. A prior msedgewebview2 star stays with that name because it can also represent unrelated apps. Users may star WidgetRail WebView separately. |
| [Broker](../../src/PlatformBroker/AudioCapabilityDomain.cs#L129), [SDK](../../src/WidgetSdk/PlatformServices.cs#L109), examples, templates and fixtures | Existing display name and opaque ID suffice. No process details cross the boundary. The mixer scroll fixture supplies synthetic data. |
| [Browser](../../src/OverlayFrontend.WinUI/Browser/BrowserOwner.cs#L75), [embedded media](../../src/OverlayFrontend.WinUI/Media/EmbeddedMediaOwner.cs#L254) and samples | Shared runtime preserved. No controller, profile or environment changes. Other shipping widgets and samples have no Core Audio session reader. Windows media transport metadata remains separate. |

## Checks on 2026-12-18

The repository runs executable test harnesses. Both commands exited 0.

| Command | Passed | Failed | Reported skips |
| --- | ---: | ---: | ---: |
| `dotnet run --project tests/WindowsAudioProvider.Tests/WindowsAudioProvider.Tests.csproj --configuration Release` | 25 | 0 | 0 |
| `dotnet run --project tests/AudioMixerWidget.Tests/AudioMixerWidget.Tests.csproj --configuration Release` | 53 | 0 | 0 |

The provider harness counts its opt-in live control check as a pass when disabled. Live writes were disabled. Tests exercised process reuse and exit, multi-process status, two frontend trees, ambiguous and expired sessions, duplicate labels, stale controls after removal and reconnect, degraded service recovery, endpoint generations, and disposal. The mixer test changed the label while a volume write was pending and verified independent persisted stars, the selected ID and the slider target.

A separate read-only local probe linked the resolver and Core Audio interop against the existing bridge PID. Its simulated active lookup accepted all 12 WebView processes in the frontend tree and rejected six others. The real endpoint exposed one idle WebView session. Its single-process result and live ancestry qualified for the new label. No app was restarted. This verifies the resolver separately from the running frontend.

A synthetic native mixer fixture passed 30 checks across widths 320 and 520. Four distinct sliders represented a verified shared WebView, two widget players and an unrelated WebView. Only the verified row announced shared gain. Keyboard focus and downward navigation reached each slider within the viewport. Local screenshots are in `artifacts/p50/shared-mixer`. Real concurrent playback, endpoint changes and audio service restart still require a live check. The shared slider explanation belongs to mixer presentation. Avoid deriving any control decision from that explanation or the display name.
