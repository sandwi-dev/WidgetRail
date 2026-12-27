using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public abstract partial class Widget
{
    // Only the original target and a method are captured. A replacement
    // cannot redirect a queued click, even when the visual ID is reused.
    private interface ITarget { CancellationToken Owner { get; } }
    private sealed record Target<T>(T Value, Action<T> Handler, CancellationToken Owner) : ITarget
    {
        internal void Invoke() { if (!Owner.IsCancellationRequested) Handler(Value); }
    }

    /// <summary>Capture an immutable target. Use an owner for route/account retirement.</summary>
    protected static Action Bind<T>(T target, Action<T> handler, CancellationToken owner = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(handler);
        return new Target<T>(target, handler, owner).Invoke;
    }

    private sealed record AsyncTarget<T>(T Value, Func<T, Task> Handler, CancellationToken Owner) : ITarget
    {
        internal Task Invoke() => Owner.IsCancellationRequested ? Task.CompletedTask : Handler(Value);
    }

    /// <summary>Capture a target for a queued asynchronous action. The queue awaits the returned task.</summary>
    protected static Func<Task> Bind<T>(T target, Func<T, Task> handler, CancellationToken owner = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(handler);
        return new AsyncTarget<T>(target, handler, owner).Invoke;
    }

    private readonly record struct CommandKey(string Scope, string Element, string Action);
    private sealed record CommandSlot(object Identity, ViewNode Node, string? Pin, bool Dock);
    private Dictionary<CommandKey, CommandSlot>? _commands;

    // Only declarations on the latest published, interactive surface count.
    // Rendering a candidate view for measurement or validation has no effect.
    private void PublishCommands(ViewSnapshot snapshot, bool reset)
    {
        Dictionary<CommandKey, CommandSlot>? next = null;
        void Visit(ViewNode node, string scope, string? pin, bool dock, bool root)
        {
            if (!root && node.InputScopeId is not null) return;
            if (node.LocalCommand is Delegate
                && node.Intent is null && node.PlaybackBinding is null)
            {
                if (node.Kind == ViewNodeKind.Select)
                {
                    foreach (var option in node.SelectOptions)
                        if (!option.IsDisabled && !option.IsBusy) Add(option.ActionId);
                }
                else if ((node.Kind == ViewNodeKind.Slider ? node.ValueChangedActionId : node.ActionId) is { } id)
                    Add(id);
            }
            foreach (var child in node.Children) Visit(child, scope, pin, dock, false);

            void Add(string id)
            {
                var key = new CommandKey(scope, node.Id, id);
                var old = reset ? null : _commands?.GetValueOrDefault(key);
                var identity = old is not null && old.Pin == pin && old.Dock == dock && SameCommand(old.Node, node)
                    ? old.Identity : new object();
                (next ??= new()).Add(key, new(identity, node, pin, dock));
            }
        }

        if (FindInputScope(snapshot.Root, snapshot.ActiveInputScopeId, true) is { } main)
            Visit(main, snapshot.ActiveInputScopeId, null, false, true);
        foreach (var layout in snapshot.PinnedLayouts)
            if (layout.Interaction != PinnedInteractionMode.Passive && layout.ActiveInputScopeId is { } scope &&
                layout.Root is { } body && FindInputScope(body, scope, true) is { } root)
                Visit(root, scope, layout.Id, layout.Dock?.Active == true, true);
        Volatile.Write(ref _commands, next);
    }

    private bool ResolveCommand(WidgetActionEvent action, out WidgetActionExecutionBinding? execution)
    {
        execution = null;
        var commands = Volatile.Read(ref _commands);
        if (commands is null) return true;
        var key = new CommandKey(action.InputScopeId ?? _latestSnapshot?.ActiveInputScopeId ?? "",
            action.SourceElementId, action.ActionId);
        if (!commands.TryGetValue(key, out var slot)) return true;
        var identity = slot.Identity;
        var selection = default(CancellationToken);
        if (slot.Pin is { } pin)
        {
            lock (_pinnedLayoutGate)
            {
                if (_pinnedLayoutHandles.TryGetValue(pin, out var handle))
                    selection = handle.SelectionCancellationToken;
            }
        }
        // Capture the token and intent only. Retaining the old node here would keep a
        // removed subtree (and any captured services) alive behind a slow command.
        var owner = slot.Node.LocalCommand is Delegate { Target: ITarget target } ? target.Owner : default;
        var selected = slot.Node.IsSelected;
        var pinned = slot.Pin is not null;
        if (selection.IsCancellationRequested || !Accepts(slot.Node, action)) return false;
        execution = new(identity, (input, token) =>
        {
            if (token.IsCancellationRequested) return SkipCommand("canceled");
            if (selection.IsCancellationRequested || owner.IsCancellationRequested)
                return SkipCommand("scope-expired");
            var current = Volatile.Read(ref _commands)?.GetValueOrDefault(key);
            if (current is null)
                return SkipCommand(!pinned && Volatile.Read(ref _latestSnapshot)?.ActiveInputScopeId != key.Scope
                    ? "scope-expired" : "control-unavailable");
            if (!Accepts(current.Node, input)) return SkipCommand("control-unavailable");
            if (current.Identity != identity)
                return SkipCommand(selected != current.Node.IsSelected ? "superseded" : "target-changed");
            return InvokeCommand(current.Node, input, token);
        });
        return true;
    }

    private static bool SameCommand(ViewNode previous, ViewNode current)
    {
        if (previous.LocalCommand is not Delegate before || current.LocalCommand is not Delegate after)
            return previous.LocalCommand == current.LocalCommand;
        var toggle = after is Action<bool> or Func<bool, Task> or Func<bool, CancellationToken, ValueTask>;
        return previous.Kind == current.Kind && previous.CollectionItemKey == current.CollectionItemKey &&
            ControllerShortcutResolutionContract.OwnerAvailable(previous) == ControllerShortcutResolutionContract.OwnerAvailable(current) &&
            (!toggle || previous.IsSelected == current.IsSelected) &&
            (before.Equals(after) || before.Target is ITarget target && target.Equals(after.Target));
    }

    private static ValueTask SkipCommand(string reason)
    {
        if (WidgetActionInvocationContext.Current is { } invocation)
            invocation.DiagnosticOutcome = reason;
        return ValueTask.CompletedTask;
    }

    private static ValueTask InvokeCommand(ViewNode node, WidgetActionEvent input, CancellationToken token)
    {
        if (WidgetActionInvocationContext.Current is { } invocation)
            invocation.DiagnosticOutcome = "executed";
        switch (node.LocalCommand)
        {
            case Action click: click(); break;
            case Func<Task> task: return new(task());
            case Func<CancellationToken, ValueTask> run: return run(token);
            case Action<bool> toggle: toggle(node.IsSelected != true); break;
            case Func<bool, Task> toggleTask: return new(toggleTask(node.IsSelected != true));
            case Func<double, Task> slideTask: return new(slideTask(input.RequestedValue!.Value));
            case Func<string, Task> commitTask: return new(commitTask(input.CommittedText ?? input.ActionId));
            case Func<bool, CancellationToken, ValueTask> toggleAsync: return toggleAsync(node.IsSelected != true, token);
            case Func<double, CancellationToken, ValueTask> slideAsync: return slideAsync(input.RequestedValue!.Value, token);
            case Func<string, CancellationToken, ValueTask> commitAsync: return commitAsync(input.CommittedText ?? input.ActionId, token);
            case Action<double> slide: slide(input.RequestedValue!.Value); break;
            case Action<string> commit: commit(input.CommittedText ?? input.ActionId); break;
            default: throw new InvalidOperationException("Unknown command handler.");
        }
        return ValueTask.CompletedTask;
    }

    private static bool Accepts(ViewNode node, WidgetActionEvent input)
    {
        if (!ControllerShortcutResolutionContract.OwnerAvailable(node) ||
            node.LocalCommand is Delegate { Target: ITarget target } && target.Owner.IsCancellationRequested) return false;
        if (node.Kind == ViewNodeKind.Slider)
            return input.CommittedText is null && input.RequestedValue is { } value &&
                node.Minimum is { } min && node.Maximum is { } max && node.Step is { } step &&
                SliderMath.IsValidRequestedValue(value, min, max, step);
        if (input.RequestedValue is not null) return false;
        if (node.Kind == ViewNodeKind.TextEntry)
            return input.Phase == ControllerEventPhase.Pressed && input.CommittedText is { } text &&
                text.Length <= node.TextEntryMaximumLength && !text.Any(char.IsControl);
        return input.CommittedText is null;
    }
}
