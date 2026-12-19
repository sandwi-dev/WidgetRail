# Preview 50 · Desktop Windows transport publication experiment

**Initial decision for the synthetic publisher on 2026-12-18.** Windows exposed two sessions when two windows published the same synthetic playback item. A hidden test window could also become the current Windows player. The experiment establishes targeted delivery for a known synthetic session. Duplicate prevention for existing WebView2 playback and physical media-key routing remain unproven.

## Native decoder follow-up

The standalone synthetic publisher remains excluded. Persistent native players
can now [opt in explicitly](../reference/widget-media-player.md#custom-transports-and-windows-integration).
The [track owner](../../src/OverlayFrontend.WinUI/Media/NativePlaybackOwner.cs)
uses the existing decoder's Windows transport, disables automatic commands,
and sets the authored title, playback status, rate and timeline. See
[Microsoft's manual SMTC guidance](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/system-media-transport-controls).
No viewport, pin, extra window, background queue or WebView owns a second publisher.
Commands are marshalled to the dispatcher, checked against the current worker
and track, and applied in the requested direction. Publication is optional and
failure leaves playback usable.

The [WebView2 API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2)
exposes document audio and mute state. Neither observation identifies the
corresponding Windows media session. No supported mapping was found that
lets the host prove ownership of an existing browser session. Keep browser
publication unchanged. A title, process or audio badge cannot prove identity.
Remote Spotify playback and voice calls have no native decoder opt-in.

## Scope and reproduction

[DesktopSmtcProbe](../../tools/DesktopSmtcProbe/DesktopSmtcProbe.csproj) is an independent Windows desktop executable. It links the existing [WidgetPlayer DTO](../../src/WidgetProtocol/WidgetPlayer.cs). No shipping component references it. It creates hidden top-level forms, runs no audio engine, opens no WebView environment, and has no input for arbitrary sessions, URLs, files or widget actions.

The explicit flag **temporarily publishes synthetic sessions to Windows**. They may take over the global media-key target while the probe runs. Use an isolated desktop for physical-key testing. This executable never sends global keys.

```powershell
dotnet run --project tools/DesktopSmtcProbe/DesktopSmtcProbe.csproj --configuration Release -- --synthetic
```

Windows 10.0.26300.0, .NET SDK 10.0.302. Exit 0 with the flag. A subsequent Release run using `--no-build` without the flag returned 2 before touching Windows transport controls, as designed.

[SyntheticPlayer](../../tools/DesktopSmtcProbe/SyntheticPlayer.cs) uses [GetForWindow](https://learn.microsoft.com/en-us/windows/win32/api/systemmediatransportcontrolsinterop/nf-systemmediatransportcontrolsinterop-isystemmediatransportcontrolsinterop-getforwindow) and [manual SMTC](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/system-media-transport-controls) to publish local test state and supported buttons. The callback captures the current occurrence and dispatches to the owning UI thread. The DTO rechecks key, state and capability. Shutdown retires the key, detaches the handler, reports stop, disables and closes publication, clears metadata and disposes the image stream and window.

The [observer](../../tools/DesktopSmtcProbe/Program.cs#L178) first compares [SourceAppUserModelId](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssession.sourceappusermodelid) with a fresh, random process AppUserModelID. It reads metadata only from probe sessions. The synthetic album field carries a random occurrence nonce. Never put real worker keys there. Only a unique verified target may receive a directed request. No unrelated titles, artists, artwork, controls or identifiers were logged. The shipping media reader was left untouched.

## Results

| Phase | Windows sessions | Probe sessions | Observation |
| --- | ---: | ---: | --- |
| Before | 3 | 0 | No preexisting probe session |
| First hidden window | 4 | 1 | Probe became current |
| Two players with the same title and artist, distinct keys | 5 | 2 | Targeted handoff succeeded |
| Second player retired | 4 | 1 | First remained controllable |
| Two windows, identical DTO including occurrence key | 5 | 2 | Both returned the same synthetic metadata. The observer rejected the ambiguous target and sent no command. |
| Both closed | 3 | 0 | No synthetic current session |
| After each of 30 open/close cycles | 3 | 0 | No residual probe session |

- **Actual Windows requests** used [GSMTC session methods](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssession) directly. Pause, Play, Next and Previous on A, then Pause A, Play B, Pause B and Play A produced eight matching button callbacks and eight model actions. A received six and B received two. The peer received no unexpected callback. The observer verified title, artist, nonce, playback state, enabled controls and 90-second duration. It read a nonempty synthetic thumbnail and verified its removal on the next track. A managed stream wrapper initially failed thumbnail readback. An in-memory WinRT stream passed.
- **Simulated keys** called the same dispatch method directly. Pause and a handoff to Play succeeded. Unsupported Previous, redundant Pause, an old occurrence and a retired player were rejected. Three unrelated sessions were present. No physical or global key was sent, so hardware dispatch count and focus transitions remain unverified. A callback first delivered after a track replacement does not identify the original occurrence.
- **Current-session identity failed in both STA and MTA.** Two adjacent list reads returned the same managed and native object for the sole synthetic session. The current-session wrapper differed from the list entry despite the same random application ID. [QueryInterface for IID_IUnknown](https://learn.microsoft.com/en-us/windows/win32/com/rules-for-implementing-queryinterface) on the actual WinRT references in [SameComObject](../../tools/DesktopSmtcProbe/Program.cs#L119) also returned distinct identities. In the final run, seven of eight post-command current nonces matched the target, including all four single-window requests. Both managed equality and COM identity failed on all eight comparisons. The first Pause during handoff had the other synthetic item current. The preceding run saw eight nonce matches and the same eight equality failures.
- [WindowsMediaNativeAdapter](../../src/WindowsMediaProvider/WindowsMediaNativeAdapter.cs#L65) uses wrapper equality when prioritizing and marking the current entry. This experiment reproduced a false negative for that comparison. COM identity cannot repair it on this build. Keep selection and transport bound to the existing list tokens. A Windows provider fix requires a reliable per-session link. App identity, metadata, ordering or timing alone are ambiguous.

## Resource evidence

[Measurements](../../tools/DesktopSmtcProbe/Measurements.cs) used one warmed probe process, matching hidden forms and the same model changes with publication off and on. Each player changed item and alternated status 24 times at approximately 60 ms intervals, followed by about 1.5 seconds without updates. During the separate cleanup run, each player published art, changed to an item without art and closed. Forced collections occurred before change intervals and at five-cycle checkpoints. Cleanup intervals include observer reads, logging and collections. Counters cover the probe process only. Process count is the number of probe executables, excluding OS brokers. CPU is total process milliseconds, with coarse Windows accounting. Allocations are managed bytes during each interval. Other byte counters are end samples.

```csv
sample,wallMs,cpuMs,allocatedBytes,privateBytes,workingSetBytes,managedBytes,handles,probeProcesses
1-off-changes,1627.2,78.12,16184,20156416,74166272,542384,506,1
1-off-idle,1515.9,0.00,968,19976192,74338304,558832,506,1
1-on-changes,1603.2,125.00,22688,20062208,74657792,530088,508,1
1-on-idle,1515.1,0.00,968,18296832,72912896,562912,508,1
2-off-changes,1671.5,15.62,22384,22614016,77406208,539576,506,1
2-off-idle,1499.7,0.00,968,22614016,77414400,547800,506,1
2-on-changes,1598.8,203.12,46464,24854528,78823424,568760,542,1
2-on-idle,1502.1,0.00,968,23732224,78594048,626248,542,1
start,0.0,0.00,0,19779584,74665984,507616,538,1
closed-5,1486.7,203.12,426600,20717568,75984896,502848,542,1
closed-10,1417.4,156.25,434104,21483520,77242368,516672,542,1
closed-15,1451.4,265.62,434912,21639168,77492224,516696,543,1
closed-20,1497.7,78.12,435192,22159360,78159872,516944,543,1
closed-25,1504.7,218.75,435992,21598208,78311424,518168,549,1
closed-30,1451.6,93.75,472544,22020096,78979072,518328,549,1
closed-idle,1056.0,31.25,16072,22343680,78979072,502912,549,1
```

All 30 weakly referenced players were collectible. The closed-idle sample still showed 11 more handles, about 2.45 MiB more private memory and 4.11 MiB more working set than the cleanup baseline. A prior 30-cycle run ended two handles above its own baseline. This short sample cannot establish a leak or a long-term bound. Idle CPU below the measurement resolution does not prove zero cost.

## Shipping implications

| Consumer | Assessment |
| --- | --- |
| [YouTube Music](../../samples/YtMusicWidget/web/player.html#L127) | Already sets browser metadata and media actions. Adding another publisher risks duplicate rows and commands. |
| [Spotify](../../samples/SpotifyWidget/web/player.html#L123), YouTube Video and browser surfaces | Spotify disables its SDK media session option. That setting does not prove automatic WebView publication is absent. Shared WebView playback lacks a verified Windows-to-document link. Keep remote playback and private sessions out. |
| [Native media](../../src/OverlayFrontend.WinUI/Media/MediaPlayerView.cs#L96) and [preview policy](../../src/OverlayFrontend.WinUI/Web/HostedWebViewEnvironment.cs#L35) | Native players already control automatic integration. Gallery behavior is scoped separately. Avoid a process-wide change to the shared runtime. |
| Discord, unrelated widgets, templates and SDK examples | No host SMTC publisher to migrate. Calls remain excluded. No private or remote content was exercised. |
| Now Playing and Audio Mixer | Keep internal player information and existing Windows controls independent. The process-level [audio identity result](preview-50-audio-identity-progress.md) cannot identify a Windows transport item. |

The identical-window test demonstrates that Windows can expose duplicates. Actual WebView2 overlap was not measured. Before reconsidering host publication, establish exclusive ownership and host self-exclusion, exercise real shared-runtime overlap on an isolated desktop, count physical key deliveries across focus changes and crashes, and measure longer-lived memory and handle behavior. Never suppress an unrelated Windows session.
