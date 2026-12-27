using System.Collections.Immutable;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget : Widget
{
    private enum Panel { None, Profiles, Create, Mappings, Assign, Choose, Conflict, Review, Edit, Replace, Delete, Discard, Import, Inputs, Slots }

    private sealed record Draft(Guid Id, string Name, ControllerLayout Base, ControllerLayout Layout)
    {
        internal static Draft From(ControllerMappingItem? item)
        {
            var layout = item is null ? ControllerLayout.Default : new ControllerLayout(item.Bindings.ToImmutableDictionary(), item.Controls);
            return new(item?.Id ?? Guid.Empty, item?.Name ?? "Default", layout, layout);
        }

        internal static Draft Copy(ControllerLayout layout, string name) => new(Guid.Empty, name, ControllerLayout.Default, layout);
        internal bool IsDefault => Id == Guid.Empty && Name == "Default";
        internal bool HasMappingChanges => Layout.ChangesFrom(Base).Length > 0 ||
            Layout.Controls.Left != Base.Controls.Left || Layout.Controls.Right != Base.Controls.Right;
        internal bool NeedsFirstReview => Id == Guid.Empty && HasMappingChanges;
        internal bool OptionsChanged(ControllerMappingSnapshot data) =>
            !IsDefault && data.Profiles.FirstOrDefault(p => p.Id == Id)?.Name != Name;
        internal bool Dirty(ControllerMappingSnapshot data) => HasMappingChanges || OptionsChanged(data);
    }

    private sealed record Creation(string Name, Guid? Ticket, bool Desktop = false);

    private sealed record State(ControllerMappingSnapshot? Data = null, Draft? Editor = null,
        Panel Panel = Panel.None, Button Source = Button.A, Button? Destination = null,
        ControllerLayout? Previous = null, string? Message = null, bool Busy = false,
        string? Pending = null, Guid? Candidate = null,
        ImportReview? Import = null, int InputIndex = 0, bool Stale = false, Draft? OptionsOrigin = null,
        Creation? Creating = null, Guid? AssignmentId = null, bool NeedsRefresh = false);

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
            Panel = Panel.None, Busy = false, Import = null, Pending = null, Creating = null, AssignmentId = null, Candidate = null });
        return ValueTask.CompletedTask;
    }

    private async ValueTask<ControllerMappingSnapshot> RequestProfilesAsync(ControllerMappingCommand command, CancellationToken token)
    {
        async ValueTask<ControllerMappingSnapshot> Execute(ControllerMappingCommand request) =>
            await HostServices.Capabilities.InvokeAsync(
                new WidgetCapabilityOperation<ControllerMappingCommand, ControllerMappingSnapshot>(
                    "controllers.profiles.v1", "profiles." + request.Action), request, token) ?? throw new InvalidDataException();

        var first = await Execute(command);
        if (!first.HasMorePages) return first;
        var profiles = first.Profiles.ToList();
        var assignments = first.Assignments.ToList();
        var part = first;
        for (var page = 1; part.HasMorePages; page++)
        {
            if (page >= ControllerMappingSnapshot.PageCountLimit) throw new InvalidDataException();
            part = await Execute(new("read", first.Revision) { Page = page });
            if (part.Revision != first.Revision || part.TargetTicket != first.TargetTicket)
                throw new WidgetCapabilityException("controller_profile_changed", "Refresh the app and profiles.");
            profiles.AddRange(part.Profiles);
            assignments.AddRange(part.Assignments);
        }
        return part with { Profiles = profiles, Assignments = assignments, SavedProfileId = first.SavedProfileId };
    }

    private void Request(ControllerMappingCommand command, bool optionsOnly = false)
    {
        var operation = Operations.RunLatest("mapper.operation", async context =>
        {
            model.Update(s => s with { Busy = true, Message = null });
            try
            {
                var result = await RequestProfilesAsync(command, context.CancellationToken);
                model.UpdateIfCurrent(context, s => Commit(s, command, result, optionsOnly));
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (!context.IsCurrent) return;
                var code = (error as WidgetCapabilityException)?.ErrorCode;
                var refresh = code is "controller_profile_changed" or "controller_target_changed" or "controller_activation_conflict";
                model.UpdateIfCurrent(context, s => s with { Busy = false, NeedsRefresh = refresh || s.NeedsRefresh,
                    Panel = refresh ? Panel.None : s.Creating != null ? Panel.Create : optionsOnly ? Panel.Edit : Panel.None,
                    Editor = refresh ? s.OptionsOrigin ?? s.Editor : s.Editor,
                    Creating = refresh ? null : s.Creating, AssignmentId = null,
                    OptionsOrigin = optionsOnly && !refresh ? s.OptionsOrigin : null,
                    Candidate = null, Message = code switch
                {
                    "controller_name_conflict" => "Choose a different profile name.",
                    "controller_target_changed" => "The app changed. Refresh and choose it again.",
                    "controller_profile_changed" or "controller_activation_conflict" => "Profiles changed. Refresh before saving.",
                    "controller_profile_limit" => "Delete a profile before adding another.",
                    "controller_mapping_limit" => "Remove an app mapping before adding another.",
                    "controller_profile_invalid" => "Check the saved profiles and reload before making changes.",
                    _ => "Couldn’t load controller profiles. Select Retry to reload them."
                }});
            }
        });
        if (!operation.IsAccepted && IsActive)
            model.Update(s => s with { Message = "Couldn’t start this action. Try again." });
    }

    private void Identify(Button? source = null)
    {
        var current = model.Value;
        var prompt = new ControllerButtonPrompt(current.Import is null, source);
        // Release the widget modal before the trusted host prompt is shown.
        var operation = Operations.RunLatest("mapper.operation", async context =>
        {
            model.Update(s => s with { Busy = true, Panel = Panel.None, Message = null });
            try
            {
                var result = await HostServices.Capabilities.InvokeAsync(
                    new WidgetCapabilityOperation<ControllerButtonPrompt, ControllerButtonChoice>(
                        "controllers.profiles.v1", "profiles.identify"), prompt, context.CancellationToken);
                model.UpdateIfCurrent(context, s =>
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
                model.UpdateIfCurrent(context, s => s with
                    { Busy = false, Source = source ?? s.Source,
                        Panel = s.Import is not null ? Panel.Inputs : source.HasValue ? Panel.Choose : Panel.None,
                        Message = "Couldn’t read the controller. Choose a button in the list." });
            }
        });
        if (!operation.IsAccepted && IsActive)
            model.Update(s => s with { Message = "Couldn’t start this action. Try again." });
    }

    private static State Identified(State state, Button? button)
    {
        if (button is not { } key || !ControllerLayout.Inputs.Contains(key) ||
            state.Editor is null || state.Data is null)
            return state with { Panel = state.Import is null ? Panel.None : Panel.Inputs };
        if (state.Import is { } review)
        {
            if (ControllerLayout.IsTrigger(key) && review.Slot.Inputs[state.InputIndex].Desktop is null)
                return state with { Panel = Panel.Inputs, Message = "Triggers support only mouse and keyboard actions." };
            if (review.Slot.Inputs.Where((_, index) => index != state.InputIndex).Any(i => i.Source == key))
                return state with { Panel = Panel.Inputs, Message = "That button already has a match." };
            return state with { Import = review.Identify(state.InputIndex, key), Panel = Panel.Import };
        }
        return state with { Source = key, Panel = Panel.Choose, Message = null };
    }

    private static State Commit(State s, ControllerMappingCommand command, ControllerMappingSnapshot result, bool optionsOnly)
    {
        if (command.Action == "read" && s.Data is { } old && s.Editor is { } editing && editing.Dirty(old))
        {
            var stale = old.Revision != result.Revision || s.Stale;
            return s with { Data = result, Busy = false, Panel = Panel.None, Stale = stale, NeedsRefresh = false,
                Message = stale ? "Profiles changed. Save a copy or discard this draft." : null };
        }
        if (command.Action is "mode" or "assign")
        {
            // Saving a mode or mapping never commits the layout being edited.
            return s with { Data = result, Panel = Panel.None, Busy = false, Candidate = null, AssignmentId = null,
                Message = command.Action == "mode" ? null : result.Mode == ControllerMappingMode.Auto
                    ? "App mappings saved." : "Mapping saved. Switch to Auto to use it." };
        }
        var item = command.Action switch
        {
            "save" => result.Profiles.FirstOrDefault(p => p.Id == result.SavedProfileId),
            "delete" => null,
            _ => result.Profiles.FirstOrDefault(p => p.Id == s.Editor?.Id) ??
                 (s.Editor == null ? result.Profiles.FirstOrDefault(p => p.Id == result.SelectedProfile) : null)
        };
        if (optionsOnly && s.Editor is { } editor && item != null)
        {
            // The store rewrites a complete profile. Rebase unsaved remaps on
            // the returned revision without losing the editor's undo state.
            var saved = Draft.From(item) with { Layout = editor.Layout };
            return s with { Editor = saved, Data = result, Panel = Panel.None, OptionsOrigin = null,
                Busy = false, Message = saved.HasMappingChanges ? null : "Profile options saved." };
        }
        return new(result, Draft.From(item), Source: s.Source, Message: command.Action switch
        {
            "save" when command.TargetTicket.HasValue && result.Mode != ControllerMappingMode.Auto =>
                "Profile assigned. Switch to Auto to use it.",
            "save" => "Layout saved.", "delete" => "Profile deleted.",
            _ => result.MigrationNotice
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

    private void RefreshProfiles()
    {
        if (model.Value is { Busy: false, Panel: Panel.None }) Request(new("read"));
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (action.Phase != ControllerEventPhase.Pressed) return ValueTask.CompletedTask;
        var snapshot = model.Snapshot;
        var s = snapshot.Value;
        if (s.Busy) return ValueTask.CompletedTask;
        var id = action.ActionId;
        if (s.Data is { } data && s.Editor is { } draft) Handle(s, data, draft, id, action, snapshot.Revision);
        return ValueTask.CompletedTask;
    }

    private static State Changed(State state, ControllerLayout layout)
    {
        var draft = state.Editor!;
        var editing = draft.IsDefault ? Draft.Copy(layout, NextName(state.Data!)) : draft with { Layout = layout };
        return state with { Editor = editing, Panel = Panel.None, Previous = draft.Layout, OptionsOrigin = null,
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

    private void Handle(State s, ControllerMappingSnapshot data, Draft draft, string id, WidgetActionEvent action, long revision)
    {
        var clear = s with { Message = null };
        void Edit(ControllerLayout layout) => model.Set(Changed(clear, layout));
        if (id == "dismiss")
        {
            if (s.Panel == Panel.Edit && s.OptionsOrigin != null)
            {
                model.Set(clear with { Editor = s.OptionsOrigin, Panel = Panel.None, OptionsOrigin = null });
                return;
            }
            var back = s.Panel switch { Panel.Conflict => Panel.Choose,
                Panel.Create when s.Creating?.Ticket != null => Panel.Assign,
                Panel.Create => Panel.Profiles,
                Panel.Assign when s.AssignmentId.HasValue => Panel.Mappings,
                Panel.Replace => s.Creating is not null ? Panel.Create : Panel.Assign,
                Panel.Delete => Panel.Edit,
                Panel.Inputs => Panel.Import, Panel.Import when s.Import?.Slots.Length > 1 => Panel.Slots, _ => Panel.None };
            model.Set(clear with { Panel = back, Pending = null, Candidate = null,
                Creating = back == Panel.Create ? s.Creating : null,
                AssignmentId = back == Panel.Assign ? s.AssignmentId : null,
                Import = back is Panel.Import or Panel.Slots ? s.Import : null });
            return;
        }
        if (HandleAssignment(s, data, id, action, revision)) return;
        if (id == "discard" && s.Panel == Panel.Discard && s.Pending is { } pending)
        {
            SwitchProfile(new(data, Draft.From(null)), data, pending);
            return;
        }
        if (s.Stale && s.Panel == Panel.None && id == "copy" ||
            s.Panel == Panel.Assign && id == "new.app" && data.TargetTicket.HasValue && s.AssignmentId is null ||
            s.Panel == Panel.Profiles && (id is "new" or "copy" or "import" || id.StartsWith("load.", StringComparison.Ordinal)) ||
            s.Panel == Panel.Edit && id == "copy")
        {
            if (id != "copy" && draft.Dirty(data)) model.Set(clear with { Panel = Panel.Discard, Pending = id });
            else SwitchProfile(s, data, id);
            return;
        }
        if (s.Panel == Panel.Review && id.StartsWith("review.edit.", StringComparison.Ordinal))
            id = id["review.".Length..];
        if (id.StartsWith("edit.", StringComparison.Ordinal) && TryButton(id[5..], out var source))
        {
            Identify(source);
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
            case var stick when s.Panel == Panel.None && stick.StartsWith("mapper.stick.", StringComparison.Ordinal):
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
            case var reset when s.Panel == Panel.None &&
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
            case "rename" when s.Panel == Panel.Edit && !draft.IsDefault && draft.Id != data.DesktopId &&
                action.CommittedText?.Trim() is { Length: > 0 and <= 64 } name:
                if (Reserved(name) || name.Any(char.IsControl))
                    model.Set(clear with { Message = "Choose a different name." });
                else model.Set(clear with { Editor = draft with { Name = name } });
                break;
            case "reset.desktop" when s.Panel == Panel.Edit && draft.Id == data.DesktopId:
                Edit(ControllerLayout.Desktop);
                break;
            case "delete" when s.Panel == Panel.Edit && draft.Id != Guid.Empty && draft.Id != data.DesktopId:
                model.Set(clear with { Panel = Panel.Delete }); break;
            case "delete.confirm" when s.Panel == Panel.Delete && draft.Id != Guid.Empty && draft.Id != data.DesktopId:
                Request(new("delete", data.Revision, draft.Id)); break;
            case "review" when draft.Dirty(data) && !s.Stale:
                model.Set(clear with { Panel = Panel.Review, OptionsOrigin = null }); break;
            case "done" when s.Panel == Panel.Edit && !draft.IsDefault && !s.Stale && !draft.NeedsFirstReview:
                if (!draft.OptionsChanged(data))
                    model.Set(clear with { Panel = Panel.None, OptionsOrigin = null, Editor = draft });
                else Save(data, draft, optionsOnly: true);
                break;
            case "save" when s.Panel == Panel.Review && !s.Stale:
                Save(data, draft, optionsOnly: false);
                break;
        }
    }

    private void Save(ControllerMappingSnapshot data, Draft draft, bool optionsOnly)
    {
        if (draft.IsDefault) return;
        var layout = optionsOnly ? draft.Base : draft.Layout;
        Request(new("save", data.Revision, draft.Id, draft.Name, layout.Bindings,
            Controls: layout.Controls.Active ? layout.Controls : null), optionsOnly);
    }

    private void SwitchProfile(State s, ControllerMappingSnapshot data, string action)
    {
        if (action == "import") { Import(data, s.Editor!); return; }
        if (action is "new" or "new.app")
        {
            var ticket = action == "new.app" ? data.TargetTicket : null;
            var suggestion = ticket.HasValue ? SuggestedName(data) : NextName(data);
            model.Set(s with { Panel = Panel.Create, Creating = new(suggestion, ticket), Pending = null, Message = null });
        }
        else if (action == "copy")
        {
            var layout = s.Editor!.Layout;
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
