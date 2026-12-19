using System.Collections.Immutable;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget : Widget
{
    private enum Panel { None, Profiles, Activate, Choose, Conflict, Review, Edit, Replace, Delete, Discard, Import, Inputs, Slots }

    private sealed record Draft(Guid Id, string Name, ControllerLayout Base, ControllerLayout Layout,
        bool Automatic, Guid? Link = null, bool Unlink = false)
    {
        internal static Draft From(ControllerMappingItem? item)
        {
            var layout = item is null ? ControllerLayout.Default : new ControllerLayout(item.Bindings.ToImmutableDictionary(), item.Controls);
            return new(item?.Id ?? Guid.Empty, item?.Name ?? "Default", layout, layout, item?.Automatic ?? true);
        }

        internal static Draft Copy(ControllerLayout layout, string name) =>
            new(Guid.Empty, name, ControllerLayout.Default, layout, !layout.Controls.Active);

        internal bool IsDefault => Id == Guid.Empty && Name == "Default";
        internal bool HasMappingChanges => Layout.ChangesFrom(Base).Length > 0 ||
            Layout.Controls.Left != Base.Controls.Left || Layout.Controls.Right != Base.Controls.Right;
        internal bool NeedsFirstReview => Id == Guid.Empty && HasMappingChanges;
        internal bool OptionsChanged(ControllerMappingSnapshot data) =>
            !IsDefault && (data.Profiles.FirstOrDefault(p => p.Id == Id) is not { } existing ||
                existing.Name != Name || existing.Automatic != Automatic ||
                Link.HasValue && !existing.MatchesTarget || Unlink && existing.AppName != null);
        internal bool Dirty(ControllerMappingSnapshot data) => HasMappingChanges || OptionsChanged(data);
    }

    private sealed record State(ControllerMappingSnapshot? Data = null, Draft? Editor = null,
        Panel Panel = Panel.None, Button Source = Button.A, Button? Destination = null,
        ControllerLayout? Previous = null, string? Message = null, bool Busy = false,
        bool Testing = false, string? Pending = null, Guid? Replacement = null,
        ImportReview? Import = null, int InputIndex = 0, bool Stale = false, Draft? OptionsOrigin = null,
        Guid? ActivationFromList = null);

    private readonly WidgetModel<State> model;
    public ControllerMapperWidget() => model = CreateModel(new State());

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        Request(new("read"));
        return ValueTask.CompletedTask;
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        model.Update(s => s with { Editor = s.OptionsOrigin ?? s.Editor, OptionsOrigin = null,
            Panel = Panel.None, Testing = false, Busy = false, Import = null, Pending = null, ActivationFromList = null });
        return ValueTask.CompletedTask;
    }

    private void Request(ControllerMappingCommand command, bool optionsOnly = false)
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
                model.Update(s => Commit(s, command, result, optionsOnly));
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (!context.IsCurrent) return;
                var code = (error as WidgetCapabilityException)?.ErrorCode;
                model.Update(s => s with { Busy = false,
                    Panel = optionsOnly ? Panel.Edit : Panel.None, OptionsOrigin = optionsOnly ? s.OptionsOrigin : null,
                    Replacement = null, Message = code switch
                {
                    "controller_name_conflict" => "Choose a different profile name.",
                    "controller_target_changed" => "The app changed. Refresh and choose it again.",
                    "controller_profile_changed" or "controller_activation_changed" => "Profiles changed. Refresh before saving.",
                    "controller_unavailable" => "Enable Exclusive control and connect your controller first.",
                    _ => "Couldn’t load controller profiles. Select Retry to reload them."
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
                    if (next.Panel != Panel.Choose || result is null) return next;
                    if (result.Desktop is { Valid: true } desktop)
                        return Changed(next, next.Editor!.Layout.AssignDesktop(next.Source, desktop));
                    return result.Disable || result.Output.HasValue ? Choose(next, result.Output) : next;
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
        if (button is not { } key || !ControllerLayout.Inputs.Contains(key) ||
            state.Editor is not { } editor || state.Data is not { } data)
            return state with { Panel = state.Import is null ? Panel.None : Panel.Inputs };
        if (state.Import is { } review)
        {
            if (ControllerLayout.IsTrigger(key) && review.Slot.Inputs[state.InputIndex].Desktop is null)
                return state with { Panel = Panel.Inputs, Message = "Triggers support only mouse and keyboard actions." };
            if (review.Slot.Inputs.Where((_, index) => index != state.InputIndex).Any(i => i.Source == key))
                return state with { Panel = Panel.Inputs, Message = "That button already has a match." };
            return state with { Import = review.Identify(state.InputIndex, key), Panel = Panel.Import };
        }
        return state with { Source = key, Panel = state.Testing ? Panel.None : Panel.Choose,
            Message = state.Testing ? $"Last test · {Name(key, data)} → {Destination(editor.Layout, key, data)}" : null };
    }

    private static State Commit(State s, ControllerMappingCommand command, ControllerMappingSnapshot result, bool optionsOnly)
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
        if (command.Action == "apply")
        {
            // Switching the active profile never rewrites the layout being edited.
            return s with { Data = result, Panel = Panel.None, Busy = false, ActivationFromList = null,
                Message = command.DesktopSession
                    ? command.ProfileId == Guid.Empty ? "Manual override cleared." : "Active across all apps."
                    : "Active until you switch apps." };
        }
        var item = command.Action switch
        {
            "save" => result.Profiles.FirstOrDefault(p => command.ProfileId == Guid.Empty
                ? p.Name == command.Name : p.Id == command.ProfileId),
            "delete" => null,
            _ => result.Profiles.FirstOrDefault(p => p.Id == result.SelectedProfile) ??
                 result.Profiles.FirstOrDefault(p => p.Id == s.Editor?.Id)
        };
        if (optionsOnly && s.Editor is { } editor && item != null)
        {
            // The store rewrites a complete profile. Rebase unsaved remaps on
            // the returned revision without losing the editor's undo state.
            var saved = Draft.From(item) with { Layout = editor.Layout };
            return s with { Editor = saved, Data = result, Panel = Panel.None, OptionsOrigin = null,
                Busy = false, Replacement = null, Message = saved.HasMappingChanges ? null : "Profile options saved." };
        }
        return new(result, Draft.From(item), Source: s.Source, Message: command.Action switch
        {
            "save" => "Layout saved.", "delete" => "Profile deleted.",
            _ => null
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
        if (ControllerLayout.IsTrigger(state.Source)) return Changed(state, layout.Reset(state.Source));
        if (layout.Bindings[state.Source] == target && !layout.Controls.Buttons.ContainsKey(state.Source)) return state with { Panel = Panel.None };
        if (target is { } output && !layout.SourcesFor(output).IsEmpty)
            return state with { Panel = Panel.Conflict, Destination = output };
        return Changed(state, layout.Assign(state.Source, target));
    }

    private void Handle(State s, ControllerMappingSnapshot data, Draft draft, string id, WidgetActionEvent action)
    {
        var clear = s with { Message = null, ActivationFromList = null };
        void Edit(ControllerLayout layout) => model.Set(Changed(clear, layout));
        if (id == "dismiss")
        {
            if (s.Panel == Panel.Edit && s.OptionsOrigin != null)
            {
                model.Set(clear with { Editor = s.OptionsOrigin, Panel = Panel.None, OptionsOrigin = null });
                return;
            }
            var back = s.Panel switch { Panel.Conflict => Panel.Choose,
                Panel.Activate when s.ActivationFromList.HasValue => Panel.Profiles,
                Panel.Replace => s.OptionsOrigin != null ? Panel.Edit : Panel.Review,
                Panel.Delete => Panel.Edit,
                Panel.Inputs => Panel.Import, Panel.Import when s.Import?.Slots.Length > 1 => Panel.Slots, _ => Panel.None };
            model.Set(clear with { Panel = back, Pending = null, Import = back is Panel.Import or Panel.Slots ? s.Import : null });
            return;
        }
        if (data.Exclusive && !s.Testing && !s.Stale)
        {
            if (s.Panel == Panel.Profiles && id.StartsWith("activate.", StringComparison.Ordinal) &&
                Guid.TryParseExact(id["activate.".Length..], "N", out var saved) &&
                data.Profiles.Any(p => p.Id == saved))
            {
                model.Set(clear with { Panel = Panel.Activate, ActivationFromList = saved });
                return;
            }
            if (id == "activate" && s.Panel == Panel.None && !draft.Dirty(data))
            {
                model.Set(clear with { Panel = Panel.Activate });
                return;
            }
            if (id == "automatic.resume" && s.Panel is Panel.None or Panel.Activate &&
                (data.DesktopSession.HasValue || data.ManualForTarget))
            {
                Request(new("apply", data.Revision, DesktopSession: true));
                return;
            }
            if (s.Panel == Panel.Activate)
            {
                var chosen = s.ActivationFromList ?? draft.Id;
                if (id == "apply" && data.TargetTicket.HasValue)
                    Request(new("apply", data.Revision, chosen, TargetTicket: data.TargetTicket));
                if (id == "apply.all" && chosen != Guid.Empty)
                    Request(new("apply", data.Revision, chosen, DesktopSession: true));
                return;
            }
        }
        if (id == "discard" && s.Panel == Panel.Discard && s.Pending is { } pending)
        {
            SwitchProfile(new(data, Draft.From(null)), data, pending);
            return;
        }
        if (id is "desktop" or "new" or "copy" or "import" || id.StartsWith("load.", StringComparison.Ordinal))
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
            else if (TryButton(id[5..], out var target) && !ControllerLayout.IsTrigger(target)) model.Set(Choose(clear, target));
            return;
        }
        if (s.Import is not null && HandleImport(s, id)) return;
        switch (id)
        {
            case "identify" when s.Panel == Panel.None: Identify(); break;
            case var stick when !s.Testing && s.Panel == Panel.None && stick.StartsWith("mapper.stick.", StringComparison.Ordinal):
                var controls = draft.Layout.Controls;
                foreach (var mode in Enum.GetValues<StickAction>())
                {
                    var changed = stick == "mapper.stick.left." + mode ? controls with { Left = mode } :
                        stick == "mapper.stick.right." + mode ? controls with { Right = mode } : controls;
                    if (changed != controls) { Edit(new(draft.Layout.Bindings, changed)); break; }
                }
                break;
            case "profiles": model.Set(clear with { Panel = Panel.Profiles }); break;
            case "options" when s.Panel == Panel.None:
                model.Set(clear with { Panel = Panel.Edit, OptionsOrigin = draft.Id == Guid.Empty ? null : draft });
                break;
            case "test": model.Set(clear with { Testing = !s.Testing }); break;
            case var reset when !s.Testing && s.Panel == Panel.None &&
                reset.StartsWith("reset.", StringComparison.Ordinal) && TryButton(reset[6..], out var button):
                var previous = draft.Layout.ControllerOutput(button);
                var restored = draft.Layout.Reset(button);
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
                model.Set(clear with { Panel = Panel.Review, OptionsOrigin = null }); break;
            case "done" when s.Panel == Panel.Edit && !draft.IsDefault && !s.Stale && !draft.NeedsFirstReview:
                if (!draft.OptionsChanged(data))
                    model.Set(clear with { Panel = Panel.None, OptionsOrigin = null, Editor = draft with { Link = null, Unlink = false } });
                else Save(s, data, draft, optionsOnly: true);
                break;
            case "save" when s.Panel == Panel.Review && !s.Stale:
            case "replace" when s.Panel == Panel.Replace && !s.Stale:
                Save(s, data, draft, optionsOnly: s.OptionsOrigin != null);
                break;
        }
    }

    private void Save(State s, ControllerMappingSnapshot data, Draft draft, bool optionsOnly)
    {
        var matches = draft.Link.HasValue || !draft.Unlink && data.Profiles.Any(p => p.Id == draft.Id && p.MatchesTarget);
        var prior = matches && draft.Automatic ? data.Profiles.FirstOrDefault(p =>
            p.Id != draft.Id && p.MatchesTarget && p.Automatic) : null;
        if (prior != null && (s.Panel != Panel.Replace || s.Replacement != prior.Id))
        {
            model.Set(s with { Panel = Panel.Replace, Replacement = prior.Id, Message = null,
                OptionsOrigin = optionsOnly ? s.OptionsOrigin ?? draft : null });
            return;
        }
        if (draft.IsDefault) return;
        var layout = optionsOnly ? draft.Base : draft.Layout;
        Request(new("save", data.Revision, draft.Id, draft.Name, layout.Bindings, draft.Automatic,
            draft.Link, draft.Unlink, prior?.Id, layout.Controls.Active ? layout.Controls : null), optionsOnly);
    }

    private void SwitchProfile(State s, ControllerMappingSnapshot data, string action)
    {
        if (action == "import") { Import(data, s.Editor!); return; }
        if (action == "desktop")
        {
            var name = "Desktop";
            for (var n = 2; data.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); ++n)
                name = $"Desktop {n}";
            model.Set(new(data, Draft.Copy(ControllerLayout.Desktop, name), Panel.Edit));
        }
        else if (action is "copy" or "new")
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
        Enum.TryParse(key, out button) && button.ToString() == key && ControllerLayout.Inputs.Contains(button);
}
