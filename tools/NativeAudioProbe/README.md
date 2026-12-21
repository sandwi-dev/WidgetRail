# Native player audio probe

## Production effect checks

The separate [NativeAudioSignals tests](../../tests/NativeAudioSignals.Tests/Program.cs) exercise the shipping effect. Build the tests with the path to the matching x64 native DLL and run the resulting test executable.

```powershell
dotnet build tests/NativeAudioSignals.Tests -c Release "-p:WindowPreviewNativePath=$nativeDll"
```

- `--stream` compares muted baseline, visible and hidden analysis on a generated, seekable FLAC stream. `--sustained` runs just the active case for 185 seconds. Check the five-loop memory observations as well as tone detection, playback progress and errors.
- `--output` is an explicit **audible** check. It plays a quiet 400 Hz tone with a silent interval twice for about 2.2 seconds each. The source peaks below −54 dBFS. Leave system volume and mute unchanged. It reads peak values only for an active render session created by the test PID, including a [cross-process media session](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid). It does not record audio. An unavailable session or missing signal fails the measurement.
- First render measures time from Play to the first nonzero [session peak](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation). The continuity check compares the middle of tone and silence intervals to the known source. These sampled levels cannot establish speaker latency, exclude sub-sample interruptions or replace listening.

## Original isolated experiment

Run in an x64 Visual Studio developer PowerShell with the Windows SDK and C++/WinRT installed. Each run needs a new output folder. It creates synthetic audio and trace files. You can inspect older traces without replaying them.

```powershell
./tools/NativeAudioProbe/Measure.ps1 -Format wav -Pairs 3 -OutputDirectory ./artifacts/audio-meter/wav
./tools/NativeAudioProbe/Measure.ps1 -Format flac -Pairs 1 -OutputDirectory ./artifacts/audio-meter/flac
./tools/NativeAudioProbe/Verify.ps1 -Directory ./artifacts/audio-meter/wav
```

The other formats are `mp3` and `m4a`. Compressed runs use the Windows encoder before opening the players. Memory for these runs can include encoder allocations. Allow approximately 11 seconds per pair plus build and encoding time. Results are specific to the machine, decoder and output device.

## Production effect checks

The experiment below is separate from the shipped implementation. Test the latter with the frontend activation manifest and the actual native adapter on x64 Windows. Use a fresh output directory.

```powershell
$output = Join-Path $env:TEMP ("widgetrail-audio-" + [guid]::NewGuid().ToString('N'))
./scripts/Build-WinUiWindowPreview.ps1 -Configuration Release -OutputDirectory $output
$project = "tests/NativeAudioSignals.Tests"
dotnet build $project -c Release "-p:WindowPreviewNativePath=$output/WinUiWindowPreviewNative.dll"
dotnet run --no-build --project $project -c Release
dotnet run --no-build --project $project -c Release -- --devices
dotnet run --no-build --project $project -c Release -- --stream
```

The first run exercises two muted native players. The device test changes only the muted player's selected endpoint, then restores it, changes playback rate and seeks. The stream test supplies generated FLAC through a Windows random-access stream and compares baseline, active and hidden playback. The test records clock progress and level classifications. These measurements cannot determine speaker latency. Run `--missing-effect` from a separate clean build without WindowPreviewNativePath to verify the optional fallback.

## What runs

- A separate desktop executable generates stereo 400 Hz and 2,400 Hz fixtures with two silent intervals. It opens two muted Windows MediaPlayers without publishing transport controls. It pauses and seeks only the first player and leaves the second running. It never accepts a media path or opens a microphone or system audio endpoint.
- The executable manifest makes a test-only WinRT class available locally. No system registration, installer or application dependency is involved. The optional path attaches one [audio effect](https://learn.microsoft.com/en-us/uwp/api/windows.media.playback.mediaplayer.addaudioeffect) per player. The [effect](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/custom-audio-effects) reads float samples from the first channel of each dual-mono fixture, passes the input frame through unchanged, and measures RMS plus energy at the two known frequencies. It publishes bounded readings in windows of up to 25 ms. The baseline opens the same media without attaching the effect.
- Each player has a separate trace. The finite arrays are sized for this short experiment. The clock reader uses presentation timestamps and a 35 ms attack and 70 ms release. Pause clears the displayed value and seeking excludes pre-seek readings. No graphics or continuous IPC is involved.

## Interpreting the output

`Windows` counts analysis windows. `MedianUs` and `P95Us` measure time inside analysis, with per-callback setup charged to the first window. `CostMs` totals those measurements for both players. `CpuMs` is coarse Windows process CPU time. `PrivateKiB` is peak sampled private commit. The baseline process also imports the probe DLL. Treat small differences between individual runs with caution.

`MedianLeadMs` is the timestamp of the newest available window minus the playback clock. `LatestErrors` and `ClockErrors` count incorrect tone/silence classifications using the newest window and the clock-based reader, respectively. The accuracy comparison excludes the first 150 ms after signal changes. `MaxResponseMs` separately measures the longest time to cross the level threshold for the tracked transitions. `PlayingInSilence` counts silent observations where a playing-state-only decorative animation would still run. It does not measure the rendering cost of the decorative animation.

The verifier also checks tone separation, independent pause, playback progress, and failure reports. Muted clock progress cannot prove audible continuity. The experiment covers generated local files. It does not establish readiness for protected or streamed audio, output-device changes, continuous sessions, suspend/resume, or shipping the effect in WidgetRail. Keep the seek waveform and the decorative fallback separate from these live measurements.
