# Commands and lifetimes

**Public SDK.** Choose the smallest owner that survives as long as the result is useful. Pass ordinary methods directly. Build long-lived operation owners outside Render. Render immutable projections. Never wait for ordinary network I/O inside a serial action handler.

## Start with a method

```csharp
UI.Button("Reload", Reload, "reload")
UI.Switch("Offline", offline, SetOffline, "offline")
UI.TextEntry(query, "Search", Search, "query", 80)
UI.Select("Sort", [("az", "Title A-Z"), ("za", "Title Z-A")], order, Sort, "order")
UI.Slider(progress, 0, 100, 5, SetProgress, "progress", "Progress to save")
UI.Button("Save", Bind(item.Id, Save, page.RouteCancellationToken), "save")
```

Use a stable method for a button, icon or action surface. Switch gets the requested
bool, slider a double, select the option ID and text entry the committed string.
Use void, Task or a final CancellationToken with ValueTask. Never use async void.
Publish the model change or call Invalidate. A queued callback can outlive a redraw.
Use Bind for immutable targets instead of reading a mutable selection later.
Changing closure identity on every render can discard pending input. Verify a
second click with the same ID cannot target a replacement. For a privileged write
check current authority in the handler. Keep OnActionAsync for shared commands,
context actions, host events and keyed collection actions. Indexed rows use OnAction.
See [Library](../examples/Library.cs.txt) for both forms in one widget.

| Intent | Use | Interrupt and check |
| --- | --- | --- |
| Local button | Update a field and Invalidate, or CreateModel and Update | Disabled input must leave the value unchanged |
| Refresh a feed | CreateResource, EnsureLoaded on activation, Refresh on explicit retry. Use CreateQueryResource for a query with identity | Keep last good content. Delay reload, navigate and check Back still works |
| Search under nested details | Operations.RunLatest with owner set to the navigator's RootRouteCancellationToken | A child permits completion. Another root retires it |
| Per-song lookup | RunLatest with owner set to RouteCancellationToken and UpdateIfCurrent on the model | Leave and reenter the same page. Check account, entity and request identity inside the updater |
| Duplicate Submit | RunSingleFlight with one operation key | Join or reject repeat input. A joined call does not run a second continuation |
| Ordered edits | RunSerial, handle refused admission | Do not replace distinct writes. Read back after uncertain success |
| Button waiting for an awaited result | CreateOptimisticCommand | Reject stale results and avoid rolling back a newer observation |
| Later confirmation by event | CreateOutOfBandCommand, as in [Level](../examples/Level.cs.txt) | Check authority, correlation and source order. Expiry requires reconciliation. Never assume a send acknowledgment changed the device |
| Small preview with stable rows | WidgetCollectionItems with row actions as in [Library](../examples/Library.cs.txt) | Rebuild current eligible targets at execution. Reorder two occurrences and release an old click |

**Related changes.** Prefer one immutable model for one coherent screen. UpdateIfCurrent checks the operation before and after the pure calculation. For shared mutable state across surfaces, use `using (EnterState())` around every short read, input and replacement, including Render. After I/O call `TryCommitState(context, () => { ... })`, check the account and target before writing and return true only for a change. Nested invalidations publish once on exit. Committed edits survive an exception. Never await, wait for another job, call a service or invoke a blocking callback inside. A model's Changed observer sees that model only.

**More than one owner.** Pass `owner: WidgetOperationScope.Combine(accountToken, routeToken)` when losing **either** makes work obsolete. For shared demand keep a single subscription until the **last** consumer leaves. OpenSubscriptionAsync before fetching the snapshot, drain ReadAllAsync in order and dispose the lease. Use WidgetTicker.RunAsync only for work without events. Choose WidgetTickSchedule.AfterCompletion when a slow read needs a full delay afterwards.

Check handle.IsAccepted before assuming work started. Use Operations.IsBusy for the owned key where possible. Work normally runs until the widget deactivates. Choose State for a single lifecycle state and Widget only for intentional background work with explicit teardown. A cancellation token cannot undo a write. Keep retry and cleanup scoped to the original owner.

**Last close.** Destroy can cancel the widget lifetime and dispose navigators before OnDeactivatedAsync. Clean up resources there. Restore temporary pages on activation. End a test while loading as well as returning via Back.

**Permission.** Declare the IDs in manifest.json, for example `"optionalPermissions": ["system.power.read.v1"]`. Use HostServices.Permissions.CheckAsync for silent status. From an explicit action use RunPermissionActionAsync with an eligibility check as in Library. Keep a destructive confirmation separate. The broker authorizes the real call. Recheck target and account at execution. Never prompt on render, activation or passive refresh. Exercise grant, denial, dismissed control and a revoked grant.

[Async work](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/async-work.md) · [Permissions](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/widget-permissions.md) · [Private state](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/private-widget-state.md)

## Compiler warnings in generated projects

| Warning | How to respond |
| --- | --- |
| WR1001 | An inline callback captures an outside variable. Use Bind with the immutable ID for a click, or a stable method for a typed edit. |
| WR1002 | Change async void to Task or use a cancellation-aware ValueTask handler. |
| WR1003 | Move the state owner out of Render. Render its current state. |
| WR1004 | A click reads a mutable target. Bind the displayed value, or choose a stable method when live state is intentional. |
| WR1005 | Check the operation handle before leaving the screen busy, or derive busy state from the operation. |
| WR1006 | Move detached work out of Render and choose lifecycle ownership explicitly. |

These checks are intentionally narrow. Test delayed work and redraws even with a clean build. The offline package carries the compiler analyzer separately from runtime code.
