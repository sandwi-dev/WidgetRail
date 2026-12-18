# Widget worker performance plan

The source tree targets .NET 10 across the product. Managed assemblies remain the development default. The release compiler selects the sandboxed native workers listed in [the build inventory](../../eng/native-workers.json). The native FPS helper is a separate executable and remains Native AOT. Worker trust and process limits are independent of compilation mode. GC policy remains unchanged.

## Reproduce the isolated worker run

Run from the repository root with Windows x64 PowerShell 7 and the repository SDK. Use a fresh output folder. Supply the extracted private distribution runtime directory containing `dotnet.exe` to test a specific servicing patch. Omit `-RuntimeRoot` for the installed runtime.

```powershell
./scripts/Measure-WidgetWorkers.ps1 -OutputDirectory ./artifacts/worker-run-01 `
    -RuntimeRoot $runtimeDirectory -Rounds 10 -Actions 150 -IdleMilliseconds 500 `
    -Variants net10,net10-repeat,net10-r2r,net10-conserve1
```

[The runner](../../scripts/Measure-WidgetWorkers.ps1) builds first, shuffles the trial order from a seed and copies the private runtime into a disposable layout. It records the build, hashes and runtime settings in `manifest.json`, individual sample traces in JSON, each process in `runs.csv` and medians in `medians.csv`. Use the per-binary hashes to identify builds from a dirty checkout. The Git diff hash excludes untracked files.

[The fixture](../../tests/WidgetRuntime.Tests/WorkerBenchmark.cs) exercises a real AppContainer, process job and PID-bound broker with a simulated audio read. It holds only this test grant stable during startup. It warms up ten actions and updates one value in a 32-row view, requiring a full checkpoint every fifth action. Every materialized response must equal the independently constructed view, including after background and resume. Lost revisions, restarts, unexpected patch counts and unsuccessful shutdown fail the trial. The process samples private working set and commit separately, and reports allocations and GC pauses across the burst through resume. Latency ends at host materialization before WinUI. No account, game, external action or default profile is involved.

Use `-WarmHost` to prime the calling host with an isolated worker before each trial. The first pass verifies ten actions plus background, resume and teardown. The second pass gets a new worker, pipe, broker and consent store. The two passes use the same package and AppContainer identity. Each still starts a new process. `coldFirstMs` covers first use in the new driver, `firstMs` covers the measured worker, `readyMs` ends at lifecycle acknowledgment and `snapshotMs` covers the remaining request and validation. Without this switch the cold and measured columns describe the same launch. A warm host is different from resuming an already running worker.

For actual bundled and installed widget entrypoints, run the following separately from builds and other performance tests.

```powershell
dotnet run --project ./tests/FirstPartyWidgetConformance.Tests -c Release -- --measure-worker-startup
```

The [conformance runner](../../tests/FirstPartyWidgetConformance.Tests/Program.cs) exercises Media Sessions, Games & Apps, Audio Mixer and Network Controls with simulated providers. Each `METRIC worker_startup` line gives the route, package, time to the Visible acknowledgment and time to validated provider content, including indexed reads where applicable. The timing mode omits unrelated community package builds. Run the regular suite without that flag to cover those workflows. Keep normal CI builds and ad hoc package builds sequential when they share intermediate or output directories.

## Results and decisions

### Startup attribution

The final comparison used the updated UTF-8 path in the calling host. Ten rounds in shuffled order started a fresh worker for each first and warm-host pass. Both runtime versions were available inside the same private test layout. The .NET 8 worker was the saved optimized build from before retargeting, and the .NET 10 workers included the latest SDK changes. This controls for host startup and runtime placement. It is not a comparison of identical worker binaries.

| Worker | First launch with new host | New worker with warm host | Warm host lifecycle acknowledgment | Snapshot after acknowledgment | Action p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| .NET 8.0.30 | 730 ms | 443 ms | 252 ms | 190 ms | 3.45 ms |
| .NET 10.0.16 | 785 ms | 490 ms | 254 ms | 231 ms | 3.12 ms |
| .NET 10.0.16 ReadyToRun | 682 ms | 387 ms | 227 ms | 156 ms | 3.09 ms |

The typical warm-host difference was 47 ms, concentrated in the snapshot phase. Each column is a separate median. The action timings in this short series cover only 30 measured actions per launch. ReadyToRun looked favorable for both timing and memory at 30 actions, but the longer trials below showed higher commit or little difference. Keep the default managed publication. No worker preloading, startup delay, GC tuning or ACL changes.

The initial comparison below includes starting a new driver for each launch, which charges host initialization to every worker. On Windows x64 an additional ten rounds compared the same runtime installed system-wide and extracted privately. Median first snapshot increased from 636 to 664 ms for .NET 8.0.30 and from 744 to 772 ms for .NET 10.0.11 when using the private layout. Production also grants the AppContainer read access to the private runtime. This comparison does not isolate the cost of that grant. Keep the existing permission checks.

With the same .NET 10 host driving all variants, a shared trial directory holding the two runtime versions, identical optimized widget fixtures and ten shuffled rounds of 30 actions, the initial warm-host trial measured 437 ms for .NET 8, 490 ms for .NET 10 and 380 ms for .NET 10 ReadyToRun. The first snapshot after lifecycle acknowledgment accounted for 190, 230 and 156 ms respectively. The mixed directory is a measurement control only. The product still distributes only .NET 10.

A five-round diagnostic precompiled one component family at a time. Protocol-only precompilation took 450 ms versus 515 ms for ordinary .NET 10 and 404 ms for full ReadyToRun. SDK-only and runtime-only took 503 and 505 ms. Disabling tiered PGO took 491 ms and raised background commit from 73 to 78 MiB. Leave tiered PGO enabled. An isolated assembly substitution cannot serve as a release build. Production validates identical shared assembly bytes across the bridge, Settings and generic worker.

A separate check ran all four conformance widgets in both packaging routes three times for each compilation mode. All 48 launches reached validated content. Builds and regression suites overlapped this check. Treat the timings as diagnostic only and repeat on a quiet machine before changing publication policy.

### UTF-8 transport

The SDK compares serialized field tokens directly, preserving spelling and escaping. The [worker client](../../src/WidgetRuntime/WidgetProcessClient.cs) reads snapshot and update bytes directly from the owned envelope. The [presentation session](../../src/WidgetPresentationSession/WidgetPresentationSession.cs) does the same for bridge checkpoints. The protocol validates UTF-8 before deserializing to reject invalid bytes even in deferred string values. Borrowed spans are consumed synchronously and never stored or retained across an await. The SDK tests cover Unicode, escapes, malformed input and materialization after envelope disposal.

In a local decoding probe with ten alternating batches of 100 reads per path, a 21,548-byte snapshot dropped from 189,082 to 124,386 allocated bytes per read. For an 85,540-byte snapshot the averages were 749,656 and 493,150 bytes. This isolates the avoided UTF-16 string and UTF-8 array. It predicts neither retained RAM nor end-to-end latency. Generic, Settings and dedicated applications use the same client protocol. No change to widget authors, templates, signing, limits or presentation authority. Intent validation, provider-specific JSON and offline WinUI fixture loaders are outside the live presentation path.

### Earlier matched comparison

Ten shuffled rounds per variant on Windows x64 with fresh processes, a warm filesystem, 100 measured actions and 500 ms in background. The .NET 8 baseline already includes service and payload reuse. The second row adds sparse comparisons. The last two rows use the rebuilt .NET 10 libraries and driver. Times end when the host has materialized the view. These builds predate the direct UTF-8 read optimization. The runs below isolate individual changes.

| Build | First snapshot | Action p95 | Action p99 | Active private RAM | Background commit | Allocated over burst and resume |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 8.0.30 baseline | 646 ms | 12.30 ms | 13.45 ms | 81.2 MiB | 84.9 MiB | 293.1 MiB |
| .NET 8.0.30 optimized | 646 ms | 3.63 ms | 6.29 ms | 72.8 MiB | 76.3 MiB | 64.9 MiB |
| .NET 10.0.16 optimized | 816 ms | 3.53 ms | 4.95 ms | 70.1 MiB | 73.5 MiB | 63.1 MiB |
| .NET 10.0.16 optimized with ReadyToRun | 705 ms | 3.03 ms | 4.52 ms | 59.4 MiB | 79.3 MiB | 63.1 MiB |

The SDK change accounts for most of the gain. The .NET 10-only move is a maintenance choice. First presentation took 170 ms longer in this test than on optimized .NET 8. This includes differences in host versions and runtime deployment. Use the controlled startup attribution above to estimate subsequent worker launches. Check first usable focus on real widgets before releasing. ReadyToRun recovered about 111 ms but cost 5.8 MiB of background commit per worker in this comparison. Do not multiply synthetic working set figures by the number of installed widgets to predict a user's total savings.

### Sparse presentation updates

Medians of ten interleaved process launches per row, 100 measured actions per launch and a 500 ms background sample. A launch starts at the client's lifecycle request. CPU covers the action burst. Allocations are cumulative bytes allocated and are **not** retained memory.

| Worker and comparison path | First snapshot | Action p95 | CPU | Allocated | Active private RAM | Background commit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 8.0.30 before | 633 ms | 9.14 ms | 734 ms | 293.1 MiB | 81.3 MiB | 84.5 MiB |
| .NET 8.0.30 optimized | 632 ms | 3.14 ms | 188 ms | 64.9 MiB | 72.8 MiB | 76.3 MiB |
| .NET 10.0.16 before | 761 ms | 9.90 ms | 742 ms | 291.3 MiB | 77.7 MiB | 81.3 MiB |
| .NET 10.0.16 optimized | 760 ms | 2.73 ms | 188 ms | 63.1 MiB | 69.3 MiB | 72.9 MiB |
| .NET 10.0.16 optimized with ReadyToRun | 660 ms | 2.52 ms | 156 ms | 63.1 MiB | 59.0 MiB | 79.2 MiB |

In this comparison the .NET 10 executable still consumed the prior shared library targets. Within each pair the difference is the [SDK field comparison](../../src/WidgetSdk/WidgetPresentationDiff.cs). Sparse trees repeatedly encoded nulls and identical strings to JSON on both sides. The SDK now skips equal nulls, identical references and equal strings. Distinct complex values and numbers retain the wire comparison. Keep this optimization and the encoding and service reuse below. A separate boolean shortcut saved about 4% of allocations but did not establish a latency win in a noisy run. It was removed.

### Runtime options

The earlier 70-launch control series included duplicate baselines. On .NET 10.0.11 first snapshot was 679 and 683 ms, compared with 1,208 ms without tiering. ConserveMemory 1 used 78.1 MiB background private RAM compared with 78.3 and 79.7 MiB on the two baselines. The earlier pilot showed no consistent benefit from level 5 or disabling diagnostics. Keep workstation defaults and tiered compilation. ReadyToRun speeds up first presentation, but increases the tested shared worker payload from 7.9 to 14.4 MiB and can raise background commit. Leave it opt-in for measurements. Do not infer savings for real long-lived workers from a short idle sample.

### Rebuilt .NET 10-only distribution

All 40 trials completed on the extracted 10.0.16 runtime, including 6,000 measured actions, 4,800 deltas, 1,200 checkpoints and 40 background, resume and shutdown cycles. The command above reproduces this series. Both driver and worker were retargeted. Compare variants within this series. It uses a different burst length from the earlier comparison.

| Variant | First snapshot | Action p95 | CPU | Active private RAM | Background private RAM | Background commit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Default | 806 ms | 3.74 ms | 398 ms | 77.6 MiB | 78.3 MiB | 81.1 MiB |
| Identical repeat | 807 ms | 3.69 ms | 414 ms | 77.5 MiB | 78.2 MiB | 81.1 MiB |
| ReadyToRun | 721 ms | 3.22 ms | 313 ms | 67.0 MiB | 82.6 MiB | 86.7 MiB |
| ConserveMemory 1 | 808 ms | 3.81 ms | 406 ms | 77.6 MiB | 78.2 MiB | 81.0 MiB |

The GC trial did not materially improve background memory. A short trial with a median of zero generation 2 collections cannot establish safety under sustained pressure. Keep the default GC. A constrained VM soak and live cross-widget session remain release checks.

For a separate **bounded allocation stress check**, add `-TransientMiB 4 -Actions 300 -Rounds 3 -Variants net10,net10-conserve1` in place of those arguments above. The fixture touches a new four MiB buffer on each checkpoint and holds only the latest one. This exercises large object churn without exhausting the machine or changing any process memory limit. Six runs completed with 31–32 generation 2 collections each and no invalid frames, worker restarts or failed stops. Background commit ranged from 49.7 to 53.5 MiB on defaults and 45.4 to 53.5 MiB with level 1. These ranges overlap. The stress check ran alongside bridge tests and is not a timing comparison. The separate runtime suite also exercised the existing 272 MiB job memory probe.

The first bridge run exposed a test ordering race. A deliberately crashing worker can exit before its admission reply reaches the client. The [full-trust restart test](../../tests/WidgetBridge.Tests/FullTrustCommunityScenarios.cs) now signals its fixture after admission, preserving the immediate-crash case in the presentation session tests. Five repeated restart checks and all 270 bridge tests passed with the coherent build. Build the bridge verification workspace serially with the same CI properties as the test suite. Concurrent builds of shared projects can otherwise invalidate the packaged byte comparison.

### Longer runs and optional native workers

Five shuffled processes per variant each handled 1,000 actions. With matching metadata and a statically linked factory the managed .NET 10.0.11 prototype used 70.3 MiB active private RAM and reached its first snapshot in 667 ms. Its native counterpart used 54.0 MiB and took 333 ms. Median per-run action p95 fell from 2.82 to 1.83 ms. The native runtime pack was 10.0.10. These were experimental builds with a simulated capability, not ordinary packages. The optimized generic .NET 10.0.16 worker used 78.1 MiB active private RAM against 79.1 MiB for .NET 8.0.30. Its background commit was **higher** at 86.6 versus 81.8 MiB.

A follow-up linked the actual Power widget directly with the experimental serializers. Both builds used 10.0.16, the real AppContainer job and an isolated simulated provider offering only `system.power.read.v1`. No power commands were sent. Five runs per build required an enabled sleep control from simulated availability, a second read after background and resume, and one clean process exit. Median private commit at first content was 22.2 MiB managed and 7.2 MiB native. The driver, protocol metadata and direct entry point were experimental. This test overlapped other workloads, and no elapsed-time claim is made. That first build still emitted 33 warnings. No executable package format has been enabled.

The initial isolated source-generated prototype passed the measured broker, lifecycle and action paths but emitted 14 IL2026, 18 IL3050 and one IL2075 warning. Runtime envelopes, broker payloads, diagnostics and unexercised serializers need review. The ordinary dynamic loader still needs managed assemblies. The subsequent implementation keeps the same signature and sandbox policies. Do not generalize Clock or the synthetic fixture to production widgets.

## Earlier pilot evidence

On one system after opening the installed widgets, 11 remaining workers used about 147 MiB private working set and 423 MiB private commit. Eight workers had already unloaded. Performance Monitor and Discord accounted for about 118 MiB of that resident memory. The bridge, frontend and WebView2 were measured separately. A worker optimization cannot claim their memory as savings.

A local pilot ran a real worker in a new process over an isolated named pipe. Each session checked the hello nonce, entered Interactive, requested an initial snapshot, warmed up with 12 renders, timed 100 more, went to Background and stopped. Every fifth timed request forced a checkpoint. The driver checked response type and sequence. The measurements below are medians of seven fresh Clock processes on one Windows x64 machine, with a warm filesystem. The RAM sample was taken just after the burst.

| Clock worker | Start to first snapshot | Private RAM | Median per-run p95 render round trip |
| --- | ---: | ---: | ---: |
| Generic .NET 8 | 309 ms | 42.6 MiB | 0.65 ms |
| Generic .NET 8 ReadyToRun | 242 ms | 28.8 MiB | 0.61 ms |
| Direct .NET 10 with prototype JSON metadata | 353 ms | 35.9 MiB | 0.64 ms |
| Same direct Clock code, Native AOT | 28 ms | 24.0 MiB | 0.34 ms |

These results establish feasibility for the measured path only. No AppContainer, broker-backed data, real services, GPU content or WinUI input was involved. The driver measured IPC responses, not time to usable focus. A sample 450 ms after switching to Background cannot establish retained memory. The unmodified AOT build failed before hello. The isolated source-generated serialization prototype completed the Clock path, but 28 trimming and dynamic-code warnings remain. Do not ship it.

A separate five-run exploratory screen included Clock, Performance Monitor, Audio Mixer and a 60-row synthetic widget. Performance Monitor and Audio Mixer ran without broker data. .NET 10 roll-forward showed some smaller working sets but slower starts. ConserveMemory 5 and turning diagnostics off showed no consistent benefit. Disabling tiering substantially slowed first render. Some screening runs overlapped unrelated builds. Repeat with a quiet machine before any rollout decision.

### Reading the local evidence

The three pilot series contain 222 successful worker sessions and 25,086 render replies. `baseline` is the exploratory screen, `clock-pilot` is the separate Clock comparison, and `comparison` is the managed cleanup check. In the CSV, `clock8` in the widget column means Clock. In the variant column it means the direct .NET 8 factory. `net8` is the generic host, `net10` is its major roll-forward, `direct` is the unmodified .NET 10 factory, and `managed10` and `native` use matching probe metadata. `services` reuses factory services and `reuse` adds the encoding changes. `gc5`, `tierOff`, `nodiag` and `r2r` change one setting each.

## 1. Establish one benchmark harness

The runner above covers the quick run. Use the additional checks below to qualify a release and keep profiling out of the shipping runtime. Reuse [worker process tests](../../tests/WidgetWorkerHost.Tests/Program.cs) for real AppContainer launch, broker identity and process teardown, [the process sampler](../../scripts/Measure-WinUiProcessResources.ps1) for process identity, CPU, private bytes and handles, and [Playnite performance validation](playnite-performance.md) for visible focus, frame gaps and real-library workloads. Extend the sampler with private working set and widget identity from worker lifecycle events. Attribute PID reuse by process start time. Track shared helper processes once.

- **Quick run.** Deterministic inputs, isolated writable directories, the actual worker IPC contract, fixed clocks where possible, and no real external actions. Compare each applied update with the expected full snapshot. Check full, incremental, oversized, invalid and recovery paths. Include cancellation, client disconnect during writes and respect for request and shutdown deadlines.
- **Integrated run.** Use the normal bridge, sandbox, signed test packages with disposable keys, test capability providers and a separate profile. Keep full-trust applications in their own test category. Verify declared permissions, denied operations, job containment and restart behavior. Do not weaken signature enforcement for a benchmark.
- **Session run.** Replay a recorded ordering of the installed widgets, including first open, hidden startup, rapid switching, sustained interaction, pins, live media, suspend, reactivation, idle unload and restart. Sample immediately and at 1, 7, 15 and 30 minutes. Exercise simultaneous workers and repeat with a freshly booted machine. Record which workers stayed active and why.
- **Representative workloads.** Clock and Power for startup, Performance Monitor with changing metrics and a visible pin, Audio Mixer with stable and changing sessions, Settings navigation, Playnite poster scrolling and large capture lists, Discord voice state and music queue changes. Test Controller Mapper, Network Controls, Now Playing, Browser, Games & Apps and Catalogue across activation and shutdown. Verify the current community template and a signed widget update using the matching runtime. Separate browser and media memory from worker memory.

Build all variants before timing. Record commit, dirty diff hash, package and binary hashes, actual runtime and SDK versions, architecture, GC/JIT flags, machine RAM, free commit, display settings, widget states and trace seed. Alternate baseline and candidate order with at least ten paired launches per workload and three independent long sessions. Keep cold and warm runs separate. Collect at least 1,000 action samples per interaction before relying on p99. Run profiling separately from timing. Save sanitized measurements, failed trials, sample counts and a Markdown comparison under an isolated artifacts directory. No credentials, content, session tokens or user paths in exported reports.

Record private working set, private commit, peak system commit, heap size after natural collections, allocation rate, GC counts and pause durations, CPU, threads, handles, binary size, start to hello, first snapshot, first usable focus, input to visible response, render and IPC duration, bytes per update, frame gaps and shutdown time. Report p50, p95, p99 and worst cases where sample sizes permit. Never add ordinary working sets to estimate private RAM. Check A/A noise and repeatability before accepting small changes.

## 2. Remove provably redundant work

Keep small changes that remove work by construction and preserve behavior even if the end-to-end result is within noise. Record no performance claim in that case.

| Consumer | Change and owner | Evidence or follow-up |
| --- | --- | --- |
| [Worker bootstrap](../../src/WidgetRuntime/WidgetWorkerBootstrap.cs) and [application bootstrap](../../src/WidgetApplicationRuntime/WidgetApplicationBootstrap.cs) | Reuse the factory's services in the server. Both paths previously constructed the wrappers twice. | Reproduced identity mismatch. Test both paths through hello, lifecycle creation and clean stop. |
| Generic packages, Settings, Clock and applications using the shared [worker server](../../src/WidgetRuntime/WidgetWorkerServer.cs) | The [SDK diff](../../src/WidgetSdk/WidgetPresentationDiff.cs) passes the validated winning bytes to the server. The JSON document remains alive through the awaited write. | Compare exact encoded update and checkpoint bytes. Preserve validation, one writer, fault handling, base sequence and recovery. No payload cache across publications. |
| SDK tests, templates and custom workers | Existing public constructors and package APIs remain valid. Dedicated applications pick up the shared runtime when rebuilt. | Check SDK compatibility and rebuilt packages. No widget author edits required for these changes. |

The pilot rechecked baseline, service reuse alone, and service plus wire reuse in five shuffled rounds across four workloads. All 60 sessions finished. No consistent short-run memory or latency gain was established. Retained memory after idle was not tested. Measure allocations separately. Defer making every wrapper lazy until profiling shows a useful gain after accounting for lazy objects, concurrency and shared state.

## 3. Move the managed worker to .NET 10

Treat this as a maintenance upgrade with performance checks. Microsoft lists [the .NET 8 end of support and the .NET 10 LTS window](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). The pilot used local runtimes, not the release runtime packs.

**Implemented as one preview change.** All SDK-style .NET 8 targets now use .NET 10. No forced major roll-forward or secondary .NET 8 distribution. The eight previous application configurations failed against the .NET 10-only runtime before widget code ran. They must be replaced in a coordinated release.

| Consumers | Owner and outcome |
| --- | --- |
| Bridge, Settings, generic workers, CLI and release tools | Host and packaging use .NET 10.0.16 Core and Desktop. The extracted private runtime was 171.4 MiB. None of the eight application runtime configurations requested Windows Desktop, which remains in the release contract for Windows Forms and WPF applications. The verification runner checked the private runtime and isolated worker startup. |
| Catalogue, Capture Library, Performance Monitor, Media Sessions, Games & Apps, Audio Mixer, Network Controls, Browser, Controller Mapper, Power | Rebuilt and checked as bundled packages with Settings. Generic AppContainer conformance covers host policy and simulated capabilities. |
| Display Controls, MapGenie, SDK examples, development fixtures, scaffold and scenario projects | Rebuilt for .NET 10. [SDK 0.5 migration](../developers/widget-sdk-compatibility.md#rebuild-for-sdk-05) covers template version 3 and generated package paths. |
| Discord, Game Help, Playnite Library, Spotify, YouTube, YouTube Music and both Path of Exile applications | All eight framework-dependent publishes resolved their entry points and direct assembly references using only the extracted .NET 10.0.16 runtime. This does not exercise live providers. |
| Trimmed WinUI and Native AOT FPS helper | Already .NET 10 for WinUI. Both Release publications use the 10.0.16 servicing patch. No performance change claimed for either. |
| Playnite in-process extension and framework fixtures | Retain .NET Framework 4.6.2 where required by Playnite. Dual-target projects also build for .NET 10. |
| Prior preview packages | Rebuild, version and sign before rollout. No support contract for a .NET 8-only application under a .NET 10-only install. |

**Release work still required.** Rehearse Production and Bare clean install, signed widget updates, downgrade rejection, preserved permissions, missing runtime and rollback. Keep the release isolated from the active profile. Rebuild older application payloads before installing a .NET 10-only host. The package signature and runtime target are separate checks.

## 4. Test compilation and GC options independently

1. **ReadyToRun first.** Publish the shared worker and its applicable dependencies with the same .NET 10 patch, architecture and tiering as baseline. Keep widget DLLs unchanged. Measure startup, charged memory and installed size. [ReadyToRun can increase code size and working set](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run). Repeat the 60-row workload because its pilot tail latency was worse.
2. **Tiering and diagnostics.** Keep defaults unless a workload justifies a new experiment. Test one switch at a time. Prove crash evidence, profiling support and field troubleshooting remain usable. Do not disable diagnostics across the application.
3. **GC last.** Record actual workstation/server mode and heap count. Compare the default with worker-only ConserveMemory 1, then 3, then 5 only if earlier results justify escalation. Reset to baseline between runs. [ConserveMemory](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#conserve-memory) can increase collection frequency and pause duration. It is not a hard heap limit. Do not add heap caps, forced collections or working-set trimming. Never apply experiment flags globally.
4. **Pressure test.** Use an isolated VM or disposable constrained test environment. Keep the same RAM, pagefile policy and system commit headroom between variants. Run mixed workloads for at least an hour at normal and reduced headroom, including large artwork, large messages, rapid list churn, pinned surfaces, delayed providers and interrupted shutdown. Stop the load generator before unsafe host pressure. Use fault injection for failure handling. Never exhaust the user's machine to prove a point.

## 5. Reduce remaining serialization work

Profile the managed baseline for allocations before changing framing. Audit [runtime envelopes](../../src/WidgetRuntime/RuntimeProtocol.cs), broker payloads, diagnostic records, capability DTOs, private state and widget-specific JSON. Migrate one family at a time. Preserve casing, optional defaults, enum formats, null handling, custom converters, unknown-field rejection, bounds and sanitized errors. Test old/new reader and writer pairs and malformed messages.

Only prototype a direct writer if parsing the winning bytes is still material. Keep the same length prefix, maximum encoded frame size, write serialization, cancellation and fault behavior. Require byte-equivalent payloads or documented protocol equivalence. Never allow an untrusted caller to supply raw JSON to a privileged writer.

## 6. Prove optional Native AOT separately

### Power follow-up with AOT warnings treated as errors

A disposable .NET 10.0.16 Power build reproduced 33 warnings at 19 source locations. The original breakdown was 10 in `RuntimeProtocol.cs`, 9 in `BrokerPipeWire.cs`, 7 in `PresentationUpdates.cs`, 5 in `BrokerWidgetCapabilityClient.cs`, and one each in `SnapshotJson.cs` and `WidgetWorkerServer.cs`. The first five files belong to shared runtime, broker and protocol serialization.

- Fourteen JSON calls each emitted IL2026 for trimming and IL3050 for dynamic code. In the experiment these calls take generated type metadata explicitly.
- Four non-generic enum converters emitted IL3050. The test registers concrete enum converters for the contracts it exercises. Other broker types still need coverage, including the integer rejection policy.
- The server used reflection to find controller overrides and emitted IL2075. Inspecting the bound virtual delegate instead passed the existing standard, overridden, inherited and hidden handler scenarios in both builds.

The revised prototype produced zero IL warnings without suppressions. The first build with zero warnings **failed** a real IPC controller refresh. Adding the controller message types fixed dispatch, but the action still failed to read power availability until the permission query and response contracts were registered. The final AppContainer run used only simulated read access. Both managed and native builds completed initial read, background, resume, controller Y refresh, a third provider read and clean shutdown.

### Implementation and rollout

The shared worker code now includes generated metadata for all SDK capability requests, responses and events and for worker and broker messages. Tests enumerate capability declarations and protocol messages to catch missing contracts. Add new message roots to [WorkerJsonContext](../../src/WidgetApplicationRuntime/WorkerJsonContext.cs) or [BrokerTransportJsonContext](../../src/WidgetBrokerTransport/BrokerTransportJsonContext.cs). Keep the concrete enum lists aligned with wire conventions. Retain tests for both managed and native serialization, including unknown fields, integer rejection, optional members and older local state. The broker subscription test caught missing subscribe and unsubscribe contracts. Games & Apps tests reproduced the loss of older saved entries when missing optional lists were assigned null. The persisted record now keeps the original empty defaults for absent fields.

The [CLI](../../tools/WrailCli/NativeWorkerBuilder.cs) generates a static factory and an x64 executable. The [bridge](../../src/WidgetBridge/BridgeCatalog.cs) selects it from the verified manifest. [Process startup](../../src/WidgetRuntime/WidgetProcessClient.cs) checks exact-file membership in the installed content lease and omits the generic recursive runtime grants for native workers. Bundled packages use their sealed installation roots. The same job, AppContainer, identity, broker, lifecycle and stale-action guards apply. An isolated bundled Catalogue check also verified sealing, privileged route admission, the AppContainer job, first snapshot and shutdown.

| Consumer | Decision and evidence |
| --- | --- |
| Audio Mixer, Games & Apps, Media Sessions, Network Controls | Native. The package runner checks simulated provider content and existing interaction scenarios, including indexed data and subscriptions. |
| Power, Performance Monitor, Capture Library, Controller Mapper, Browser, Display Controls, MapGenie, Catalogue | Native. Signed package first snapshot, lifecycle, job, loaded runtime and exit checks. Domain tests cover behavior separately. No real power, display or controller changes in the benchmark. |
| YouTube | The full-access application keeps its existing manifest and approval. Its release builder uses AOT with generated API response and web intent metadata. Pass `-Managed` for comparison. A separate five-run background-only smoke test read the first snapshot and stopped without activation. It did not exercise a live account or playback. |
| YouTube Music and Discord | Native. Explicit JSON browser requests, typed response batches, generated helper messages, activity summaries and action hashes. Keep the Python helper and Discord web backend in their own packages. |
| Spotify | Native. Explicit JSON browser commands and generated metadata for playback, credential, playlist and configuration documents. Separate naming and strictness settings preserve each format. |
| Game Help | Native. Typed prompt and notification payloads. Native diagnostics keep stage, error codes and exception types with an empty frames list when method metadata is unavailable. |
| Playnite | Managed. Common intent payloads use typed helpers. Windows activation and process discovery still require independent review. |
| Path of Exile 1 and 2 | Managed. Both use the shared companion. Converted recent-build IDs and plain text payloads. Engine commands, trade payloads and state schemas remain dynamic. |
| Settings | Managed host utility. Typed empty intent payloads do not resolve the remaining catalogue, consent, settings and recovery serializers. No change to their durability or trust policy. |
| Templates, SDK Gallery, Clock and other samples | Keep the managed development path. A generated external project was built, signed, installed and run natively with the local SDK. Webapp-only entries have no worker. |

Native packages must be serviced with their embedded runtime. The [release checklist](release-checklist.md) preserves the original signing inputs. Two native link passes from identical source produced different file hashes. Importing a disposable signature sealed the matching staged files and rejected a one-byte change. A signed managed-to-native upgrade preserved owner, permissions, private state and dock choices and allowed rollback. No release signing or publication is part of this benchmark.

### Full-access application follow-up

The [web session SDK](../../src/WidgetSdk/WebSessions.cs) owns request correlation, cancellation, byte limits, timeouts and batch assembly. The managed generic API and `RequestJsonAsync` use the same request path. Widgets own their JSON shapes. The shared conversion addresses three locations originally reported by native compilation in Spotify, Discord, YouTube Music and both Path of Building companions. The companions continue using generic serialization. The [browser message batcher](../../src/WidgetSdk/WebSessionMessageBatcher.cs) also remains managed. The [developer example](../developers/hosted-web-sessions.md) covers the explicit path. Other shipping workers, templates and examples have no matching browser request calls.

| Remaining worker | Decision |
| --- | --- |
| Playnite | [Shell activation](../../samples/PlayniteLibraryWidget/Application/PlayniteDesktopLauncher.cs) uses dynamic COM and [setup](../../samples/PlayniteLibraryWidget/Application/PlayniteSetupPlatform.cs) uses WMI. Verify process identification and that Playnite survives worker shutdown before enabling native builds. |
| Settings | Keep managed until persistence, consent, recovery and integrity checks have independent compatibility coverage. |
| Both Path of Building companions | Defer. The [separate LuaJIT engine](../../samples/PobCompanion/PobEngine.cs) can occupy hundreds of MiB and the [package](../../samples/PobCompanion/Build-CommunityPackage.ps1) requests unload after 120 idle seconds. Measure worker and engine separately before reconsidering. |

### Full-access application benchmark

Build two fresh Release archives with the widget's `Build-CommunityPackage.ps1` script using separate output directories. Pass `-Managed` for the comparison build. Extract the archives in separate directories and use only trusted local builds. The [test runner](../../tests/WidgetRuntime.Tests/ApplicationBenchmark.cs) launches these executables directly with normal user access. It does not install, sign, activate, attach a browser or grant broker capabilities. Supply the two executable paths from the manifests and a new output file.

```powershell
dotnet run --project tests/WidgetRuntime.Tests -c Release -- --measure-application $managedExe $nativeExe 12 $results
```

Windows x64, .NET 10.0.16 for both builds. Each row shows managed / native medians from 12 alternating pairs of fresh processes with a warm test host. Exclude pair zero. First view includes process launch, handshake and first background snapshot. Private working set and commit are sampled after ten more snapshots and 500 ms idle. Times exclude account initialization, WebView2, playback, Python and rendering. Archive sizes are compressed unsigned package sizes.

| Application | First view ms | Private RAM MiB | Commit MiB | Follow-up snapshot ms | Package MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Spotify | 389 / 32 | 20.0 / 6.6 | 23.5 / 9.8 | 0.49 / 0.33 | 1.89 / 9.50 |
| Discord | 422 / 30 | 21.4 / 7.5 | 24.9 / 10.5 | 0.75 / 0.47 | 1.94 / 8.55 |
| YouTube Music | 390 / 31 | 22.3 / 8.6 | 25.8 / 11.3 | 1.10 / 0.65 | 17.09 / 22.17 |
| Game Help | 390 / 32 | 21.0 / 7.0 | 24.5 / 9.8 | 0.66 / 0.44 | 1.68 / 7.41 |

All 96 measured launches returned valid snapshots, had a job, loaded the expected runtime and exited without restart. Separate offline tests exercised three interactive/background cycles per build with matching control IDs across formats. No live login, voice call, music playback or paid provider request was part of the run. A worker's first snapshot can be a loading or setup view. Avoid extrapolating these figures to a signed-in session or to the entire overlay.

### Reproduce the paired package comparison

```powershell
./scripts/Measure-NativeWorkers.ps1 -OutputDirectory ./artifacts/native-pairs `
    -RuntimeRoot $runtimeDirectory -Rounds 5
```

The script builds a development CLI, generates a disposable publisher, builds and signs both package formats and pins the disposable fingerprint in a separate test driver. It stages a private runtime copy alongside the driver. Run on Windows x64 with the C++ tools. Supply `-WidgetId` with a subset of package IDs for a quicker run. Output includes the signed archives, test-only signing material, build logs, `logs/trials.log` and `medians.csv`. Keep the directory private and separate from production signing inputs.

Each round reverses the order. Each process is new. The first-view clock starts before interactive lifecycle admission and ends when the driver receives its first validated snapshot. Provider content and foreground usability may come later. Private working set excludes shared pages and is sampled after the interactions and a 200 ms settle. Background is sampled after another 300 ms. The benchmark also checks resume, no unexpected restart, a clean exit and the presence or absence of CoreCLR. Samples cover worker processes only. Browser, media, native helper and host allocations are separate. Synthetic and provider-backed timings are separate series.

The launch-close regression test now waits for the second completion signal when the request has no action ID. In [the broker transport](../../src/PlatformBroker/BrokerPipeTransport.cs), this effect is deliberately published after sending the response. A test that checked the effect count immediately on receipt raced that publication. Action-bound assertions, request deadlines and production behavior are unchanged.

### Signed package results

Five launches per format per widget, 120 in total. All 24 packages installed with a disposable signing identity. Every worker produced a validated view, entered background, resumed in the same process and shut down normally. The native workers loaded no CoreCLR. Both variants used the same Windows x64 host with a private .NET 10.0.16 runtime. Each row shows the median of five, with managed first. The test alternated order and used simulated services.

| Widget | First view ms, managed / native | Private RAM MiB, managed / native | Private commit MiB, managed / native | Archive MiB, managed / native |
| --- | ---: | ---: | ---: | ---: |
| Audio Mixer | 612.2 / 122.5 | 25.3 / 10.9 | 28.9 / 13.6 | 1.1 / 6.3 |
| Capture Library | 613.5 / 126.0 | 22.0 / 7.7 | 25.5 / 10.5 | 1.1 / 6.8 |
| Controller Mapper | 571.5 / 117.0 | 19.7 / 5.8 | 23.1 / 8.6 | 1.0 / 8.2 |
| Games & Apps | 584.7 / 123.2 | 41.0 / 18.2 | 44.9 / 20.9 | 1.1 / 6.4 |
| Catalogue | 592.7 / 131.1 | 20.4 / 6.0 | 23.8 / 8.7 | 1.5 / 7.4 |
| Now Playing | 549.8 / 108.8 | 24.2 / 8.6 | 27.6 / 11.3 | 1.0 / 6.2 |
| Network Controls | 560.0 / 110.9 | 25.2 / 10.7 | 28.7 / 13.4 | 1.1 / 6.2 |
| Performance Monitor | 544.9 / 111.3 | 24.3 / 8.7 | 27.7 / 11.4 | 1.0 / 6.2 |
| Power | 563.3 / 113.5 | 19.9 / 5.8 | 23.1 / 8.3 | 1.0 / 6.1 |
| Browser | 531.7 / 110.2 | 19.2 / 5.1 | 22.4 / 7.5 | 1.0 / 6.0 |
| Display Controls | 565.5 / 112.5 | 19.9 / 5.7 | 23.2 / 8.2 | 1.0 / 6.2 |
| MapGenie | 533.0 / 109.4 | 19.4 / 5.1 | 22.7 / 7.5 | 1.0 / 5.9 |

Across the twelve widget medians, first view fell from 564 to 113 ms, active private RAM from 21.2 to 6.8 MiB and private commit from 24.6 to 9.6 MiB. Median resume was 2.43 versus 1.16 ms. The twelve CLI archives together grew from 13.0 to 77.9 MiB. Package size is measured from the test archives, not the installer. Do not add process medians to predict the actual live overlay footprint.

YouTube was measured separately as a full-access application. Five launches per format reached a background snapshot and shut down, without activating a live session. The first-view medians were 797 ms managed and 371 ms native, with 22.5 and 8.1 MiB private commit respectively. Other work overlapped the YouTube smoke test. Its absolute timings do not represent interactive playback.

## Decision after each step

- Reject any new OOM, crash, unexpected worker restart, invalid frame, authorization change, lost action, stuck focus, failed shutdown or unexplained sustained growth. Confirm the failure on the baseline when possible. Do not loosen existing timeouts or tests.
- Treat a repeatable p95 or p99 regression beyond baseline noise, extra visible stutter, or longer GC pauses that affect input as a blocker. As initial investigation thresholds, flag a 5% p95 or 10% p99 increase and every new user-visible stall. These are review triggers, not a tolerance for noticeable regressions.
- Require repeatable gains beyond A/A noise for runtime knobs. Check peak and steady private commit as well as resident memory across the whole session. Smaller heaps alone do not justify tuning. Recheck the final combination against both the original and previous accepted baselines.
- Keep a separate reversible change and results record per experiment. Record accepted, rejected or deferred with a reason. Verify rollback to the unchanged managed path before distributing any runtime or packaging change.
