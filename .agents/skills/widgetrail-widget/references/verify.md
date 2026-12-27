# Test and package

**Public.** From the skill folder run the following with a CLI built alongside the target SDK. The script creates fresh projects and never installs or publishes them.

```powershell
./scripts/Test-Recipes.ps1 -Cli $wrail -Destination (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
```

This builds the one-button example, the data profile, and the multipage profile with [Library](../examples/Library.cs.txt), [Level](../examples/Level.cs.txt), [tests](../examples/Checks.cs.txt) and the reading list below. The examples are test subjects alongside the generated entry point. To make Library the entry point, update the manifest type and scenario factory and declare optional system.power.read.v1. The example acknowledges permission only. It does not issue power commands.

| Evidence | Tool |
| --- | --- |
| Text, slider or selection commit | EnterText, SetSlider or SelectOption with the element ID, then WaitForActions. Use option IDs, never labels or action IDs. Manual WidgetTestHost calls need the widget and its current RenderSnapshot. |
| Raw handler state | WidgetScenario.InvokeHandler invokes OnActionAsync directly and skips bound callbacks |
| Controller binding in rendered main scope | Press with the focused element ID. Exercise a control shortcut with its owner focused and again from an unrelated sibling. WaitForActions drains the serial queue. A delayed service needs its own barrier |
| Independent reply or slow call | WidgetScenarioOperationBarrier or a test-owned TaskCompletionSource. Release after Back, second selection or deactivation. Assert the newer state survives |
| Requested initial focus | ExpectInitialFocus checks the snapshot’s InitialFocusId |
| Actual focus, media continuity, clipping, input latency | Exercise the target host. Check native focus and viewport separately |
| Indexed, pinned and tray input | Use the matching WidgetTestHost facility. A main-scope Press cannot stand in for these |

## Trace one press

Build the generated project in Release. Use its matching CLI and scenario. Replace primary with the actual button ID.

```powershell
& $wrail preview . --scenario ready --trace-action primary
```

This presses A in a disposable worker with scenario services. It never opens the user's profile. Use it on a button or action surface in the active scope. The trace shows queue events and counts of SDK operations. An executed callback can still be waiting for a provider. Dispatched means a raw handler ran. Unhandled means the default handler did nothing. Check Bind, target identity and lifetimes when a command is dropped.

Use `wrail dev . --inspect` with a supported development host for the actual native tree, focus and layout. A simulated press cannot prove focus.

```csharp
.EnterText("search", "query", "Lake").WaitForActions("searched")
.SelectOption("quality", "quality-menu", "high").WaitForActions("selected")
.SetSlider("volume", "volume-slider", 70).WaitForActions("adjusted")
```

Each edit publishes a frame. Use AdmitAction only to test low-level events, including intentionally malformed ones. Explicitly wait before a later step depends on a changed page or value.

## Test a redraw while a command waits

See [Reading list](../examples/ReadingList.cs.txt) and [its tests](../examples/ReadingListChecks.cs.txt).
Delay the first save with a controlled task. Queue a second book and issue a typed
edit. The edit publishes a new frame before it queues. Release the first action
and wait for both saves before asserting the exact book IDs and values. Add a
deadline so a missing signal fails the test. Let WidgetScenario own its instance
and sequence throughout. A separate RenderSnapshot with a guessed instance ID
retires the very bindings this test exercises.

The Library tests use WidgetTestHostServicesBuilder.WithHandler for checked and requested permissions. The pin test uses CreatePinnedLayoutHost, SelectAsync, ReplaceSnapshotAsync and RevokeAsync. For a separate flyout use `await pins.SelectDockAsync("home")` followed by `await pins.ReplaceSnapshotAsync()` on SDK builds offering dock selection. Route an action unique to the flyout through RouteActionAsync. Switch back with SelectAsync and render again. Calling the body factory directly can miss a broken selection path. The snapshot's pin collection and body can be absent. Always check both. A handler completing does not mean a provider finished. Wait for an observable condition with a deadline, then check the result.

If preferences affect the initial view, supply `new WidgetTestHostServicesBuilder().WithPrivateState(new WidgetTestPrivateState()).Build()` to the scenario. Reuse the fake store across instances for persistence tests. Preview JSON is a scenario result. Extract its `snapshot` member for render and replay. If the isolated worker rejects a presentation, render the same fixture in a test and inspect `ProtocolValidationException.Errors` locally without logging provider credentials.

Use the generated tests project and `wrail preview . --scenario ready` for credential-free fixtures. Use the CLI help from your build before packing. Compare manifest ID, architecture, permissions, worker runtime, payload, entry type and SDK against the output. For Native AOT exercise the actual generated executable and inspect trim warnings. An unsigned development artifact requires a development workflow. Keep signing, user profile changes and publishing separate.

[Testing](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/widget-tests.md) · [Packaging](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/widget-packaging.md)
