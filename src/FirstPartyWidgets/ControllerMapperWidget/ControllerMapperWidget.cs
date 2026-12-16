using System.Collections.Immutable;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget : Widget
{
    private enum Panel { None, Profiles, Choose, Conflict, Review, Edit, Replace, Delete, Discard, Import, Inputs, Slots }

    private sealed record Draft(Guid Id, string Name, ControllerLayout Base, ControllerLayout Layout,
        bool Automatic, Guid? Link = null, bool Unlink = false)
    {
        internal static Draft From(ControllerMappingItem? item)
        {
            var layout = item is null ? ControllerLayout.Default : new ControllerLayout(item.Bindings.ToImmutableDictionary());
            return new(item?.Id ?? Guid.Empty, item?.Name ?? "Default", layout, layout, item?.Automatic ?? true);
        }

        internal static Draft Copy(ControllerLayout layout, string name) =>
            new(Guid.Empty, name, ControllerLayout.Default, layout, true);

        internal bool IsDefault => Id == Guid.Empty && Name == "Default";
        internal bool Dirty(ControllerMappingSnapshot data) =>
            Link.HasValue || Unlink || Layout.ChangesFrom(Base).Length > 0 ||
            (!IsDefault && (data.Profiles.FirstOrDefault(p => p.Id == Id) is not { } existing ||
                existing.Name != Name || existing.Automatic != Automatic));
    }

    private sealed record State(ControllerMappingSnapshot? Data = null, Draft? Editor = null,
        Panel Panel = Panel.None, Button Source = Button.A, Button? Destination = null,
        ControllerLayout? Previous = null, string? Message = null, bool Busy = false,
        bool Testing = false, string? Pending = null, Guid? Replacement = null,
        ImportReview? Import = null, int InputIndex = 0, bool Stale = false);

    private readonly WidgetModel<State> model;
    public ControllerMapperWidget() => model = CreateModel(new State());

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        Request(new("read"));
        return ValueTask.CompletedTask;
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        model.Update(s => s with { Panel = Panel.None, Testing = false, Busy = false, Import = null, Pending = null });
        return ValueTask.CompletedTask;
    }

    private void Request(ControllerMappingCommand command)
    {
        model.Update(s => s with { Busy = true, Message = null });
        Operations.RunLatest("mapper.operation", async context =>
        {
            try
            {
                var result = await HostServices.Capabilities.InvokeAsync(
                    new WidgetCapabilityOperation<ControllerMappingCommand, ControllerMappingSnapshot>(
                        "controllers.profiles.v1", "profiles." + command.Action), command, context.CancellationToken)
                    ?? throw new InvalidDataException();
                if (!context.IsCurrent) return;
                model.Update(s => Commit(s, command, result));
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (!context.IsCurrent) return;
                var code = (error as WidgetCapabilityException)?.ErrorCode;
                model.Update(s => s with { Busy = false, Panel = Panel.None, Message = code switch
                {
                    "controller_name_conflict" => "Choose a different profile name.",
                    "controller_target_changed" => "The app changed. Refresh and choose it again.",
                    "controller_profile_changed" => "Profiles changed. Refresh before saving.",
                    "controller_unavailable" => "Enable Exclusive control and connect your controller first.",
                    _ => "Couldn’t access profiles. Refresh to try again."
                }});
            }
        });
    }

    private void Identify(Button? source = null)
    {
        var current = model.Value;
        var prompt = new ControllerButtonPrompt(!current.Testing && current.Import is null, source);
        // Release the widget modal before the trusted host prompt is shown.
        model.Update(s => s with { Busy = true, Panel = Panel.None, Message = null });
        Operations.RunLatest("mapper.operation", async context =>
        {
            try
            {
                var result = await HostServices.Capabilities.InvokeAsync(
                    new WidgetCapabilityOperation<ControllerButtonPrompt, ControllerButtonChoice>(
                        "controllers.profiles.v1", "profiles.identify"), prompt, context.CancellationToken);
                if (!context.IsCurrent) return;
                model.Update(s =>
                {
                    var next = Identified(s with { Busy = false }, result?.Button);
                    return next.Panel == Panel.Choose && result?.Output is { } output ? Choose(next, output) : next;
                });
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (context.IsCurrent) model.Update(s => s with
                    { Busy = false, Source = source ?? s.Source,
                        Panel = s.Import is not null ? Panel.Inputs : source.HasValue ? Panel.Choose : Panel.None,
                        Message = "Couldn’t read the controller. Choose a button in the list." });
            }
        });
    }

    private static State Identified(State state, Button? button)
    {
        if (button is not { } key || !ControllerLayout.Buttons.Contains(key) ||
            state.Editor is not { } editor || state.Data is not { } data)
            return state with { Panel = state.Import is null ? Panel.None : Panel.Inputs };
        if (state.Import is { } review)
        {
            if (review.Slot.Inputs.Where((_, index) => index != state.InputIndex).Any(i => i.Source == key))
                return state with { Panel = Panel.Inputs, Message = "That button already has a match." };
            return state with { Import = review.Identify(state.InputIndex, key), Panel = Panel.Import };
        }
        return state with { Source = key, Panel = state.Testing ? Panel.None : Panel.Choose,
            Message = state.Testing ? $"Last test · {Name(key, data)} → {Name(editor.Layout.Bindings[key], data)}" : null };
    }

    private static State Commit(State s, ControllerMappingCommand command, ControllerMappingSnapshot result)
    {
        if (command.Action == "read" && s.Data is { } old && s.Editor is { } editing && editing.Dirty(old))
        {
            var stale = old.Revision != result.Revision || s.Stale;
            var expired = editing.Link.HasValue && editing.Link != result.TargetTicket;
            return s with { Data = result, Busy = false, Panel = Panel.None, Stale = stale,
                Editor = expired ? editing with { Link = null } : editing,
                Message = stale ? "Profiles changed. Save a copy or discard this draft." :
                    expired ? "The app changed. Choose the app again." : null };
        }
        var item = command.Action switch
        {
            "save" => result.Profiles.FirstOrDefault(p => p.Name == command.Name),
            "delete" => null,
            "apply" => result.Profiles.FirstOrDefault(p => p.Id == command.ProfileId),
            _ => result.Profiles.FirstOrDefault(p => p.Id == result.SelectedProfile) ??
                 result.Profiles.FirstOrDefault(p => p.Id == s.Editor?.Id)
        };
        return new(result, Draft.From(item), Source: s.Source, Message: command.Action switch
        {
            "save" => "Layout saved.", "delete" => "Profile deleted.",
            "apply" => "Applies when you return to the app.", _ => null
        });
    }

    private static string NextName(ControllerMappingSnapshot data)
    {
        for (var n = 1; n <= data.Profiles.Count + 1; n++)
        {
            var name = "Layout " + n;
            if (!data.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
        }
        throw new InvalidDataException();
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (action.Phase != ControllerEventPhase.Pressed) return ValueTask.CompletedTask;
        var s = model.Value;
        if (s.Busy) return ValueTask.CompletedTask;
        var id = action.ActionId;
        if (id == "refresh") Request(new("read"));
        else if (s.Data is { } data && s.Editor is { } draft) Handle(s, data, draft, id, action);
        return ValueTask.CompletedTask;
    }

    private static State Changed(State state, ControllerLayout layout)
    {
        var draft = state.Editor!;
        var editing = draft.IsDefault ? Draft.Copy(layout, NextName(state.Data!)) : draft with { Layout = layout };
        return state with { Editor = editing, Panel = Panel.None, Previous = draft.Layout,
            Message = draft.IsDefault ? "Editing a copy of Default." : null };
    }

    private static State Choose(State state, Button? target)
    {
        var layout = state.Editor!.Layout;
        if (layout.Bindings[state.Source] == target) return state with { Panel = Panel.None };
        if (target is { } output && !layout.SourcesFor(output).IsEmpty)
            return state with { Panel = Panel.Conflict, Destination = output };
        return Changed(state, layout.Assign(state.Source, target));
    }

    private void Handle(State s, ControllerMappingSnapshot data, Draft draft, string id, WidgetActionEvent action)
    {
        var clear = s with { Message = null };
        void Edit(ControllerLayout layout) => model.Set(Changed(clear, layout));
        if (id == "dismiss")
        {
            var back = s.Panel switch { Panel.Conflict => Panel.Choose, Panel.Replace => Panel.Review,
                Panel.Inputs => Panel.Import, Panel.Import when s.Import?.Slots.Length > 1 => Panel.Slots, _ => Panel.None };
            model.Set(clear with { Panel = back, Pending = null, Import = back is Panel.Import or Panel.Slots ? s.Import : null });
            return;
        }
        if (id == "discard" && s.Panel == Panel.Discard && s.Pending is { } pending)
        {
            SwitchProfile(new(data, Draft.From(null)), data, pending);
            return;
        }
        if (id is "new" or "copy" or "import" || id.StartsWith("load.", StringComparison.Ordinal))
        {
            if (id != "copy" && draft.Dirty(data)) model.Set(clear with { Panel = Panel.Discard, Pending = id });
            else SwitchProfile(s, data, id);
            return;
        }
        if (s.Panel == Panel.Review && id.StartsWith("review.edit.", StringComparison.Ordinal))
            id = id["review.".Length..];
        if (id.StartsWith("edit.", StringComparison.Ordinal) && TryButton(id[5..], out var source))
        {
            if (s.Testing) model.Set(Identified(clear, source));
            else Identify(source);
            return;
        }
        if (s.Panel == Panel.Choose && id.StartsWith("send.", StringComparison.Ordinal))
        {
            if (id == "send.disable") model.Set(Choose(clear, null));
            else if (TryButton(id[5..], out var target)) model.Set(Choose(clear, target));
            return;
        }
        if (s.Import is not null && HandleImport(s, id)) return;
        switch (id)
        {
            case "identify" when s.Panel == Panel.None: Identify(); break;
            case "profiles": model.Set(clear with { Panel = Panel.Profiles }); break;
            case "options": model.Set(clear with { Panel = Panel.Edit }); break;
            case "test": model.Set(clear with { Testing = !s.Testing }); break;
            case var reset when !s.Testing && s.Panel == Panel.None &&
                reset.StartsWith("reset.", StringComparison.Ordinal) && TryButton(reset[6..], out var button):
                var previous = draft.Layout.Bindings[button];
                var restored = draft.Layout.Assign(button, button);
                if (previous is { } paired && paired != button && draft.Layout.Bindings[paired] == button)
                    restored = restored.Assign(paired, paired);
                if (restored != draft.Layout) Edit(restored);
                break;
            case "undo" when s.Previous is { } undo:
                model.Set(clear with { Editor = draft with { Layout = undo }, Previous = null }); break;
            case "both" or "swap" when s.Panel == Panel.Conflict && s.Destination.HasValue:
                Edit(draft.Layout.Assign(s.Source, s.Destination, id == "swap")); break;
            case "rename" when !draft.IsDefault && action.CommittedText?.Trim() is { Length: > 0 and <= 64 } name:
                if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) || name.Any(char.IsControl))
                    model.Set(clear with { Message = "Choose a different name." });
                else model.Set(clear with { Editor = draft with { Name = name } });
                break;
            case "automatic" when !draft.IsDefault:
                model.Set(clear with { Editor = draft with { Automatic = !draft.Automatic } }); break;
            case "link" when !draft.IsDefault && data.TargetTicket.HasValue:
                model.Set(clear with { Editor = draft with { Link = data.TargetTicket, Unlink = false } }); break;
            case "unlink" when !draft.IsDefault:
                model.Set(clear with { Editor = draft with { Link = null, Unlink = true } }); break;
            case "delete" when draft.Id != Guid.Empty:
                model.Set(clear with { Panel = Panel.Delete }); break;
            case "delete.confirm" when s.Panel == Panel.Delete && draft.Id != Guid.Empty:
                Request(new("delete", data.Revision, draft.Id)); break;
            case "review" when draft.Dirty(data) && !s.Stale:
                model.Set(clear with { Panel = Panel.Review }); break;
            case "save" when s.Panel == Panel.Review && !s.Stale:
            case "replace" when s.Panel == Panel.Replace && !s.Stale:
                var matches = draft.Link.HasValue || !draft.Unlink && data.Profiles.Any(p => p.Id == draft.Id && p.MatchesTarget);
                var prior = matches && draft.Automatic ? data.Profiles.FirstOrDefault(p =>
                    p.Id != draft.Id && p.MatchesTarget && p.Automatic) : null;
                if (prior is not null && (id != "replace" || s.Replacement != prior.Id))
                    model.Set(clear with { Panel = Panel.Replace, Replacement = prior.Id });
                else if (!draft.IsDefault) Request(new("save", data.Revision, draft.Id, draft.Name, draft.Layout.Bindings,
                    draft.Automatic, draft.Link, draft.Unlink, prior?.Id));
                break;
            case "apply" when !s.Stale && !draft.Dirty(data) && data.TargetTicket.HasValue && data.Exclusive:
                Request(new("apply", data.Revision, draft.Id, TargetTicket: data.TargetTicket)); break;
        }
    }

    private void SwitchProfile(State s, ControllerMappingSnapshot data, string action)
    {
        if (action == "import") { Import(data, s.Editor!); return; }
        if (action is "copy" or "new")
        {
            var layout = action == "copy" && s.Editor is { } item ? item.Layout : ControllerLayout.Default;
            model.Set(new(data, Draft.Copy(layout, NextName(data)), Panel.Edit));
        }
        else if (action.StartsWith("load.", StringComparison.Ordinal) && Guid.TryParseExact(action[5..], "N", out var id))
        {
            var item = data.Profiles.FirstOrDefault(p => p.Id == id);
            if (item is not null || id == Guid.Empty) model.Set(new(data, Draft.From(item)));
        }
    }

    private static bool TryButton(string key, out Button button) =>
        Enum.TryParse(key, out button) && button.ToString() == key && ControllerLayout.Buttons.Contains(button);
}
