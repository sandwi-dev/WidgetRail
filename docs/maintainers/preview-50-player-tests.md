# Preview 50 · Widget player publisher checks

## 2026-12-18

Tested the three shipping publishers with synthetic playback state and [WidgetTestHost.InvokePlayerCommandAsync](../../src/WidgetSdk/WidgetTesting.cs#L340). Each widget test observes actual SDK activity reports and uses the SDK's current-player admission path. Provider tests independently exercise the local authority checks. All media and accounts were fixtures. There were no live sign-ins, remote playback calls, physical media keys, WebView launches or changes to Windows audio.

| Publisher | Evidence | Scope |
| --- | --- | --- |
| Spotify | [Activity and callbacks](../../tests/SpotifyWidget.Tests/SpotifyNotificationTests.cs#L30) and [local provider](../../tests/WindowsSpotifyProvider.Tests/Program.cs#L1216) | Remote Connect reports no controllable player. Local background playback reports metadata, supported actions, pause, gain and mute. A blocked operation cannot reach the local callback. A foreign publisher/package identity, changed device, disconnection, remote transfer and retired item reject input. Same URI after another item gets a new key. Delayed gain acknowledgment cannot update a different item. The fake Web API recorded zero requests in the new local control test. |
| YouTube Music | [Widget and real service with fake processes](../../tests/YtMusicStandalone.Tests/PublishedPlayerTests.cs), [restored queue](../../tests/YtMusicStandalone.Tests/PlaybackRestoreTests.cs#L38), [offline playback page](../../tests/YtMusicStandalone.Tests/test_player.js) | Observed actual activity during background playback. Verified duplicate song occurrences, stale state and commands, restored queue before resume, gain while muted, account replacement, pending reply during disposal, and a direct edit superseding a mixer request. The shipped JS receives a generation check for gain and mute. |
| YouTube Video | [Activity and embedded command correlation](../../tests/YouTubeWidget.Tests/YouTubePublishedPlayerTests.cs) | Initial pause cannot offer resume. Confirmed playback reports position, duration and gain. Background Pause and Resume are directional. A pending command excludes a competing write. Confirmed mute and gain arrive independently. Reloading the same video retires its old key. Ended playback clears the player. |

## Corrections

- **Spotify backend** — reproduced an exception in [ControlLocalPlayerAsync](../../samples/SpotifyWidget/Backend/SpotifyLocalPlaybackManager.cs#L465) when a direct caller omitted the volume. The SDK rejects malformed requests before dispatch. The public backend now rejects invalid shapes before extracting the requested level, including an unexpected value on a transport command.
- **YouTube Music service** — reproduced an older mixer gain reply overwriting the widget's newer volume. [Mixer commands](../../samples/YtMusicWidget/Standalone/MusicService.Player.cs#L37) and the [direct slider](../../samples/YtMusicWidget/Standalone/MusicService.cs#L590) now share a volume revision. A second test reproduced a live player declaration after disposal. Closing the service retires publication. Late writes recheck closure, account epoch, generation and player reference. These checks protect the model and preference. They cannot undo audio already changed by an external player.
- **YouTube Music test** — repeated runs exposed an intermittent [controller return wait](../../tests/YtMusicStandalone.Tests/Program.cs#L658) that called Single before the queued Back action restored the scroll surface. The wait now tolerates temporary absence while requiring a unique populated collection. The final focus assertion remains intact. Three consecutive runs passed after this correction.

## Commands and results

All final commands exited 0. The provider's focused selector avoids unrelated credential-store and callback-listener tests. Its normal no-argument suite still includes the new case.

| Command | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| `dotnet run --project tests/WindowsSpotifyProvider.Tests/WindowsSpotifyProvider.Tests.csproj --configuration Release -- --local-player` | 5 | 0 | 0 |
| `dotnet run --project tests/SpotifyWidget.Tests/SpotifyWidget.Tests.csproj --configuration Release` | 101 | 0 | 0 |
| `dotnet run --project tests/YtMusicStandalone.Tests/YtMusicStandalone.Tests.csproj --configuration Release` | 49 | 0 | 0 |
| Same YouTube Music command with `--no-build`, twice | 49 each | 0 | 0 |
| `node tests/YtMusicStandalone.Tests/test_player.js` | 3 groups | 0 | 0 |
| `dotnet test --project tests/YouTubeWidget.Tests/YouTubeWidget.Tests.csproj --configuration Release --no-ansi --progress off --output Detailed --minimum-expected-tests 9` | 67 | 0 | 0 |

## Remaining limits

The [Spotify SDK payload](../../samples/SpotifyWidget/PlaybackProtocol/Contracts.cs#L138) has no occurrence identifier. The [local mapping](../../samples/SpotifyWidget/Backend/SpotifyLocalPlaybackManager.cs#L192) retains a key across continuous observations of one URI on one device. Consecutive repeats of that URI without an intervening item or authority change remain indistinguishable from progress or a seek. The provider should use a verified occurrence identifier if Spotify exposes one. Do not infer a new occurrence from position alone. Spotify package isolation and device transfer were tested with fakes. Live account switching, remote-to-local transfer, native controller interactions, worker-pipe authorization and OS session duplication need separate evidence.

## Preview 50 Native AOT build checks

These five marketplace apps import [NativeWidgetApplication.props](../../eng/NativeWidgetApplication.props). The local builds used SDK 10.0.302, the repository's pinned Native AOT 10.0.16 compiler, Release and self-contained win-x64. Discord used the [DiscordWebViewWidget entry point](../../scripts/Build-MarketplacePackage.ps1#L13), distinct from the web app. Builds ran one at a time with four logical processors available to each compiler. Each project used a separate graph under `artifacts/p50/apps`. No application, provider or service was launched. No package or version was changed, signed, installed or distributed.

The local `Build.ps1` and per-project text logs under that artifact root retain the exact invocations. Each command used this form with the paths from the table.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '4'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:WidgetRailNativeApplication=true -p:UseSharedCompilation=false -p:BuildInParallel=false -m:1 -nr:false -warnaserror --nologo --artifacts-path "$dir/graph" --output "$dir/native" "-bl:$dir/build-{}.binlog" @extra
```

Spotify also used `-p:ContinuousIntegrationBuild=true` and the [package builder's path mapping](../../samples/SpotifyWidget/Build-CommunityPackage.ps1#L41). Discord used `-p:CopyOutputSymbolsToPublishDirectory=false`. The other projects needed no extra arguments.

All five builds exited 0 without compiler, linker, trimming or Native AOT diagnostics. Spotify was rebuilt after a concurrent SDK drawing edit. The table records its second successful run. Each directory has a timestamped text log, a unique MSBuild binary log, the isolated graph and the local native output.

| Directory under `artifacts/p50/apps` | Project under `samples` | Native EXE bytes | Text log |
| --- | --- | ---: | --- |
| `spotify` | `SpotifyWidget/Application/SpotifyApplication.csproj` | 30,055,936 | `build-20261218-155051435.log` |
| `music` | `YtMusicWidget/Application/YtMusicApplication.csproj` | 22,284,800 | `build-20261218-154626057.log` |
| `video` | `YouTubeWidget/Application/YouTubeApplication.csproj` | 23,808,000 | `build-20261218-154732007.log` |
| `discord` | `DiscordWebViewWidget/DiscordWebViewWidget.csproj` | 27,024,896 | `build-20261218-154828248.log` |
| `help` | `GameHelpWidget/Application/GameHelpApplication.csproj` | 23,814,656 | `build-20261218-154925774.log` |

The local checker `& ./artifacts/p50/apps/Verify.ps1` exited 0. It verified that each manifest selected an AMD64 PE image without a CLR header and that the image retained player command, result and contract names. It checked each ILC response file for warnings as errors, disabled JSON reflection and the expected isolated worker assembly. With JSON reflection fallback disabled, it loaded each build's **managed compiler input** and exercised [WorkerJsonContext](../../src/WidgetApplicationRuntime/WorkerJsonContext.cs#L86) through [RuntimeJson](../../src/WidgetRuntime/RuntimeProtocol.cs#L158). All five graphs round-tripped Play, Pause, Next, Previous, SetVolume, SetMuted, a player activity report and a handled reply. Full hashes and results are in `artifacts/p50/apps/check/check-20261218-155150298.log`. The native images were inspected statically. Running a sealed, trimmed worker through an actual broker connection remains separate.

## Native broker isolation and restart checks

**Shipping app launch deferred.** [Spotify](../../samples/SpotifyWidget/Application/Program.cs#L24), [YouTube Music](../../samples/YtMusicWidget/Application/Program.cs#L4) and [YouTube Video](../../samples/YouTubeWidget/Application/Program.cs#L4) all bind the current Windows user's LocalApplicationData volume file. [PlaybackVolumePreference.Read](../../samples/Shared/PlaybackVolumePreference.cs#L14) opens that file during construction. A temporary broker and consent store cannot redirect those paths. The following checks found no existing fixture that could exercise those binaries with isolated synthetic state.

- [SpotifyUsesTheOrdinaryRuntime](../../tests/WidgetBridge.Tests/FullTrustCommunityScenarios.cs#L146) redirects the OAuth client configuration. Volume, playlist cache and [diagnostics](../../samples/SpotifyWidget/Application/SpotifyApplicationDiagnostics.cs#L18) remain bound to the user's profile.
- [YouTubeApplicationService](../../samples/YouTubeWidget/Application/YouTubeApplicationService.cs#L30) binds the Windows credential store. [MusicService](../../samples/YtMusicWidget/Standalone/MusicService.cs#L62) starts the Python service on initialization. The [YT Music community acceptance path](../../tests/FirstPartyWidgetConformance.Tests/Program.cs#L2790) uses the legacy companion fixture.
- [ApplicationBenchmark](../../tests/WidgetRuntime.Tests/ApplicationBenchmark.cs#L36) uses full trust without broker access. [PlayerExchangeScenarios](../../tests/WidgetBridge.Tests/PlayerExchangeScenarios.cs#L69) tests broker routing with synthetic publishers in the test executable. Neither supplies an isolated profile to these three applications. None of the three built executables was launched.

### Separate native Now Playing exercise

Used the existing [conformance driver](../../tests/FirstPartyWidgetConformance.Tests/Program.cs#L479) and its disposable `artifacts/p50/native1` installation. The run directory was `artifacts/p50/apps/worker50-20261218-155359`. Its packages directory contained only a copy of `widgetrail.firstparty.media-sessions-native.wrwidget` from that fixture. No signing operation or production key was needed.

```powershell
$fixture = (Resolve-Path artifacts/p50/native1).Path
$run = (Resolve-Path artifacts/p50/apps/worker50-20261218-155359).Path
$env:DOTNET_ROOT = "$fixture/dotnet"
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$fingerprint = ((Get-Content "$fixture/logs/signer.log" -Tail 1) -split ' ')[-1]
& "$fixture/runtime/Tests/FirstPartyWidgetConformance.Tests.exe" --measure-packages "$run/packages" $fingerprint 50
```

The driver exited 0 after 36.998 seconds. **50 of 50 trials passed.** Each iteration created a fresh AppContainer worker and broker companion, validated a first snapshot, observed a [simulated media toggle](../../tests/FirstPartyWidgetConformance.Tests/Program.cs#L2035), entered background, resumed the same worker and required one start and exit code 0. No physical controller or real media was used. This tests native reader lifecycle and the broker path. It does not cover the three publishers' native command callbacks.

| Metric | Median | 95th percentile | Maximum |
| --- | ---: | ---: | ---: |
| First snapshot, ms | 124.23 | 151.89 | 463.00 |
| Resume, ms | 1.43 | 1.76 | 2.49 |
| Active private working set, bytes | 9,641,984 | 9,719,808 | 9,777,152 |
| Background private working set, bytes | 10,493,952 | 10,559,488 | 10,596,352 |
| Active committed private bytes | 12,392,448 | 12,468,224 | 12,570,624 |
| Active handles | 138 | 140 | 141 |

Median active private working set moved from 9,650,176 bytes in the first ten processes to 9,652,224 bytes in the last ten. Median active handles were 138 in both groups. The managed driver's private bytes rose during warmup and fluctuated around 83–85 MB from rounds 20 to 49. Driver samples span different phases of each worker's lifetime. These observations cannot establish long-term leak freedom. Raw logs, worker measurements, driver samples and summary are in `trials.log`, `workers.csv`, `driver.csv` and `summary.csv` under the run directory.

### Native publisher callback verification

**Passed 3 consecutive runs, 6 native worker lifetimes and 36 background command callbacks.** The [existing Beta application fixture](../../tests/FullTrustBetaFixture/Program.cs) now has an opt-in [synthetic local player](../../tests/FullTrustBetaFixture/NativePlayerWidget.cs). Its ordinary mode is unchanged. Native test mode rejects dynamic code and JSON reflection fallback. The [bridge scenario](../../tests/WidgetBridge.Tests/NativePlayerExchange.cs) launches the locally built fixture using the full-trust community application policy, a temporary consent directory, the production broker companion and simulated Windows media and audio providers. No shipping application, frontend, personal configuration, account or audio device is involved.

The worker published a real `WidgetActivity.Player` through the capability pipe. The scenario checked that the public activity sink saw no private player record. It then sent SetVolume, SetMuted, Pause, Play, Next and Previous through the composite platform backend. [WidgetProcessClient](../../src/WidgetRuntime/WidgetProcessClient.cs#L616) delivered the requests to the trimmed [worker server](../../src/WidgetRuntime/WidgetWorkerServer.cs#L649) over the runtime pipe. Each worker reported six callbacks and seven accepted publications including startup. The test verified confirmed gain, mute, playback state, stable selection through song changes, new command IDs for repeated occurrences and rejection of unsupported and stale actions. Neither simulated Windows provider received a control call. Shutdown removed both projections and the worker exited 0. Reopening issued a fresh player identity.

The first test draft assumed a Windows job would report one process. This environment reported two. The check now validates containment, the exact worker image, the expected start count and absence of CoreCLR. The client permits one deliberate reopen after stopping. These are test corrections only. This covers Native AOT transport and dispatch with synthetic data. Signed package admission and provider-specific callbacks inside the actual Spotify and YouTube applications remain separate.

Run from the checkout on Windows x64 with only a trusted, locally built fixture.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '4'
$root = Join-Path (Get-Location) 'artifacts/p50/apps/native-exchange'
$null = New-Item -ItemType Directory -Force -Path $root
dotnet publish tests/FullTrustBetaFixture/FullTrustBetaFixture.csproj -c Release -r win-x64 --self-contained true -p:WidgetRailNativeApplication=true -p:UseSharedCompilation=false -p:BuildInParallel=false -m:1 -nr:false -warnaserror --nologo --artifacts-path "$root/fixture-graph" --output "$root/native" "-bl:$root/fixture-{}.binlog"
if ($LASTEXITCODE) { throw 'Native fixture build failed' }
dotnet build tests/WidgetBridge.Tests/WidgetBridge.Tests.csproj -c Release --artifacts-path "$root/host-graph" -o "$root/host" -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false -warnaserror "-bl:$root/host-{}.binlog"
if ($LASTEXITCODE) { throw 'Bridge test build failed' }
& "$root/host/WidgetBridge.Tests.exe" --native-player-exchange "$root/native/FullTrustBetaFixture.exe"
```

Both builds exited 0 with warnings treated as errors. The opt-in mode exited 0 on the final run and both repeats. Local evidence under `artifacts/p50/apps/native-exchange` includes `fixture-20261218-162657799.log`, `host-20261218-163039846.log`, `trial-20261218-163039846.log`, `repeat-20261218-163104330.log` and unique binary logs.
