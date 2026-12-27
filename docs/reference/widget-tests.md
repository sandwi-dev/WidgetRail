# Widget testing helpers

Test widget behavior with known state and fake services before involving live
accounts, controllers, or Windows devices.

## Switch between a pin and a dock flyout

Use a widget attached to test services in the interactive lifecycle. For a
layout that supplies both bodies, use the same test host across the switch.

```csharp
var pins = WidgetTestHost.CreatePinnedLayoutHost(widget, "home.test");
Assert.IsTrue(await pins.SelectAsync("home"));
var pin = await pins.ReplaceSnapshotAsync();
Assert.IsTrue(await pins.SelectDockAsync("home"));
var dock = await pins.ReplaceSnapshotAsync();
Assert.IsTrue(await pins.RouteActionAsync(ControllerButton.A, "dock.action"));
await WidgetTestHost.WaitForActionsAsync(widget);
Assert.IsTrue(await pins.RevokeAsync());
```

Replace the example IDs with your own. Compare the projected roots and check
the result of the action. A layout with no dock presentation refuses dock
selection. This exercises the SDK selection route. Verify the manifest entry,
native focus, scrolling and actual flyout size separately.

## Define a scenario

`WidgetScenarioDefinition` pairs a widget with test host services. The generated
template includes a `ready` definition that can be used by its tests and CLI preview.

`WidgetTestHostServicesBuilder` supplies typed fake host services. It lets a test
provide device lists, values, or failures without using the real Windows provider.

## Describe interactions

`WidgetScenario` builds a sequence of steps. It can activate/deactivate the widget,
invoke actions, wait for work, and check text, busy state, or focus. `RunAsync`
returns a result with the individual step outcomes.

Keep cases small enough that a failure explains which behavior broke. For example,
check that a loading update preserves the selected game before adding provider
failure, filtering, and page eviction to the same scenario.

## Control asynchronous completion

Use `WidgetScenarioOperationBarrier<TRequest,TResponse>` when a test needs to
pause a fake request deliberately. The recorded invocation exposes the request
and cancellation/completion signals; the test can complete it or fail it explicitly.

This is more reliable than sleeping for an arbitrary duration and hoping a
request is still pending. It can reproduce late results and cancellation races.

## Use the right evidence

Scenarios and snapshot/replay checks establish semantic behavior. They do not
prove native pixels, screen-reader timing, real playback, or game compatibility.
Keep those checks separate and state their limits.

Continue with [CLI scenarios](cli-scenarios.md). Source:
[`WidgetTesting.cs`](../../src/WidgetSdk/WidgetTesting.cs),
[`WidgetScenarios.cs`](../../src/WidgetSdk/WidgetScenarios.cs), and
[`WidgetScenarioTesting.cs`](../../src/WidgetSdk/WidgetScenarioTesting.cs).

## Test input separately from the resulting view

The preview.52 SDK adds `WidgetScenario.Press` for a controller action on a
main-view element. It resolves against the latest rendered active scope. The
focus ID is supplied by the test. An accepted press can still be waiting behind
another action. Use `WaitForActions` for the serial queue and a separate
barrier for background operations. Delay a first action, queue a second,
replace its target and release the first. Assert the obsolete action never
changes the new target.

Use the element ID from your view. Each step publishes a frame and resolves the
control in its active input scope. Wait before observing the result.

```csharp
var result = await new WidgetScenario("edit", Scenarios.Ready())
    .Activate()
    .EnterText("rename", "name", "Lake").WaitForActions("renamed")
    .SelectOption("choose", "quality", "high").WaitForActions("chosen")
    .SetSlider("adjust", "volume", 70).WaitForActions("adjusted")
    .RunAsync();
```

Use the option ID even when the option has a different action ID. A missing or
disabled control, a stale frame, an unavailable option or an invalid value fails
the edit. The test host can also take a published frame directly.

```csharp
var frame = widget.RenderSnapshot("test", 1);
WidgetTestHost.EnterText(widget, frame, "name", "Lake");
await WidgetTestHost.WaitForActionsAsync(widget);
```

Use `AdmitAction` for raw worker events when testing the lower-level protocol.
Admission alone cannot establish that a command ran. See the
[development trace](cli-workflows.md#trace-a-button).

`InvokeHandler` calls `OnActionAsync` directly and bypasses direct bindings. `ExpectInitialFocus` reads the requested
InitialFocusId. Neither verifies native focus. Use the dedicated indexed,
tray or pinned test host for those routes and native validation for realization,
visibility and first D-pad movement. See [external examples](../../.agents/skills/widgetrail-widget/examples/Checks.cs.txt).
