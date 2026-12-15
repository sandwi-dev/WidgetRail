# Discord capture and web session tools

The [shipping widget](../../samples/DiscordWebViewWidget/README.md) uses the
shared native capture transport. This directory also contains a standalone
test host and synthetic local transport fixtures. Use a matching native host
payload. See [worker ownership](CAPTURE-WORKER.md) and [quality checks](QUALITY.md).

## Build and launch

```powershell
./tools/DiscordWebViewPrototype/Build-Prototype.ps1 -NativeHostDirectory '<absolute host payload directory>'
./tools/DiscordWebViewPrototype/Start-Prototype.ps1
```

Build outputs are fresh directories. The launcher reads `latest-candidate.txt`.
A separate WebView2 profile is stored under ignored
`artifacts/discord-webview/assets/discord-profile`. Sign in yourself. Enable the
microphone explicitly before joining; the grant is limited to this test session.
The source chooser does not preselect an application. Select the window and
application-audio option yourself before Start sharing.

Close the native prototype to stop its media. The prototype does not install,
patch or launch a desktop Discord client. Provider code and receiver assets live in
`samples/DiscordWebViewWidget`; the retired Vesktop experiment is available in Git history.

## Local transport fixture

The unattended runners launch their own generated source and bind capture to its
exact process ID and creation time. They never search for an existing window by
title. For a short production-worker check with a quiet generated tone:

```powershell
./tools/DiscordWebViewPrototype/Test-CaptureWorker.ps1 -CandidateDirectory <candidate-directory> -NativeDirectory <native-directory> -ApplicationAudio
```

The default source is the native GDI fixture. Add `-SourceKind Browser` to use a
separate WinUI/WebView2 source rendering an animated canvas and optional WebAudio
tone. Its fresh profile blocks network and device permission requests; only the
generated source's autoplay is allowed. This tests a
Chromium-rendered source, not an existing Chrome window, account, or Discord call.
The runner records exact source identity and local WebRTC video/audio counts.
No microphone permission is needed.

For a longer browser-source run:

```powershell
./tools/DiscordWebViewPrototype/Measure-WebCapture.ps1 -CandidateDirectory <candidate-directory> -NativeDirectory <native-directory> -SourceKind Browser -ApplicationAudio -Seconds 100
```

`source/source-status.json` records actual canvas draws, page visibility and audio
clock progress, helping distinguish source rendering pauses from capture failures.
`Start-Prototype.ps1 -Mode Capture` remains available for manual source selection;
its old title-based `-SelfTest` route now directs callers to the owned-source runners.

```powershell
node --test tools/DiscordWebViewPrototype/*.test.mjs samples/DiscordWebViewWidget/web/provider/adapter.test.mjs
```

## Background-session contract fixture

Build a validation-enabled candidate with `Build-Prototype.ps1`, then run:

```powershell
./tools/DiscordWebViewPrototype/Test-BackendSession.ps1 -CandidateDirectory <candidate-directory>
```

This uses the real host browser and offscreen session backing with synthetic
documents. Each run gets a fresh profile and an atomic `result.json` under
`artifacts/discord-webview/backend-runs/`. It checks startup and cancellation,
main-world versus isolated-world behavior, origin boundaries, navigation and
teardown. It does not open Discord or touch the signed-in prototype profile.
