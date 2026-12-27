# Direct command bindings

Give an ordinary control a method and a stable ID. A shortcut invokes the same method.

```csharp
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

public sealed class Counter : Widget
{
    private int count;

    public override WidgetView Render() => new(
        UI.Stack("page",
            UI.Text($"Count {count}", "status"),
            UI.Button("Add", Add, "add").Shortcut(ControllerButton.Y)),
        InitialFocusId: "add");

    private void Add()
    {
        count++;
        Invalidate();
    }
}
```

## Bind a value

These examples assume your widget defines the named methods and values.

```csharp
UI.Switch("Shuffle", shuffle, SetShuffle, "shuffle")
UI.Slider(volume, 0, 100, 1, SetVolume, "volume", "Volume")
UI.TextEntry(query, "Search", Search, "query", 100)
UI.SensitiveTextEntry("Access key", SaveKeyAsync, "key", 96)
UI.Select("Quality", [("low", "Low"), ("high", "High")], quality, SetQuality, "quality")
```

The switch supplies the requested boolean. Assign it directly. The slider supplies
a validated double and coalesces adjacent pending changes. Text arrives on commit.
Select supplies the stable option ID. Avoid logging secrets, including in exceptions.
`IconButton` and `ActionSurface` take the same callbacks as `Button`.

A method may return void or Task. For queue cancellation take a final
`CancellationToken` and return ValueTask. Avoid async void. The serial queue
awaits your handler, so start slow reads with the operation or resource helpers
and return promptly. Use [permission actions](capabilities.md) for privileged
work. A binding conveys input, never permission.

## Capture the right target

```csharp
UI.Button("Favorite", Bind(song.Id, Favorite, page.RouteCancellationToken), "favorite")
```

Use an immutable ID and a stable method. Include an occurrence or revision when
that changes the meaning. The optional owner prevents dispatch after retirement.
Recheck eligibility and authority at the actual write. Cancellation cannot undo
an external effect. Capturing a changing field in a lambda reads it at invocation.
Creating a fresh closure on each render can also discard an otherwise valid click.

The SDK publishes callbacks only for the current interactive scope and active
layout bodies. Reusing a method or equivalent bound target preserves queued
input across redraws. Removing a control, disabling it, changing the target,
switching the active scope or ending a selection retires queued input. A modal
blocks the underlying page. Teardown releases the latest callbacks.
The host sees the usual IDs and values. No delegate crosses the process boundary.

## When an action ID matters

- Keep `OnActionAsync` for shared controller commands, context menus,
  host events and operations needing the original input metadata. A direct
  callback already handles its own activation.
- Use [finite collection actions](collections.md) for membership, ordering,
  duplicates or revision checks. Keep `actions.Bind` and `TryResolve` together.
- Use the [indexed collection](../developers/indexed-collections.md) handler
  for lazy rows. Their leases select the correct query and item.
- Use [Press and typed edits](widget-tests.md) and wait for the queue.
  Calling `OnActionAsync` directly skips the control.

## Compiler warnings

The offline SDK from template 6 includes a C# analyzer. It runs during build
and in compatible editors. Widget packages do not need the analyzer or Roslyn at runtime.
Generated projects keep these as warnings even with other warnings treated as errors.

| Code | Detected pattern | Suggested fix |
| --- | --- | --- |
| WR1001 | A callback captures a local or parameter from outside the lambda | Bind the immutable target or use a stable method. |
| WR1002 | A directly bound async void method | Return Task or use a final cancellation token and return ValueTask. |
| WR1003 | Creating a model or resource directly in Render | Create it once and read its state in Render. |
| WR1004 | A click passes a mutable field as a target | Use Bind for the displayed target. Read live state in a method only when intentional. |
| WR1005 | Setting busy or loading immediately before discarding an operation handle | Check IsAccepted or use Operations.IsBusy. |
| WR1006 | Discarding Task.Run directly in Render | Start work from activation or a command under an owner lifetime. |

The analyzer checks common source patterns. It cannot establish the intent of
every field read or follow work through arbitrary helpers. Keep targeted queue tests.
