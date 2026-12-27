using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget
{
    private static bool Reserved(string name) => name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Desktop", StringComparison.OrdinalIgnoreCase);

    private static bool ValidNewName(ControllerMappingSnapshot data, string name) =>
        name.Length is > 0 and <= 64 && !name.Any(char.IsControl) && !Reserved(name) &&
        !data.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string SuggestedName(ControllerMappingSnapshot data)
    {
        var app = data.TargetName!;
        var name = app.Length <= 64 ? app : app[..(char.IsHighSurrogate(app[63]) ? 63 : 64)].TrimEnd();
        return ValidNewName(data, name) ? name : NextName(data);
    }

    private static ControllerMappingAssignment? Assignment(State state, ControllerMappingSnapshot data) =>
        data.Assignments.FirstOrDefault(row => state.AssignmentId.HasValue
            ? row.Id == state.AssignmentId : row.MatchesTarget);

    private sealed record AssignmentRow(Guid Id, string App, string Profile, bool Current);
    private sealed record ProfileChoice(Guid Id, string Name, bool Selected);

    private static AssignmentRow[] MappingRows(ControllerMappingSnapshot data) =>
        data.Assignments.OrderBy(a => a.AppName, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new AssignmentRow(a.Id, a.AppName, Label(data, a.ProfileId), a.MatchesTarget)).ToArray();

    private static ProfileChoice[] ProfileChoices(ControllerMappingSnapshot data, ControllerMappingAssignment? current) =>
        current is null
            ? data.Profiles.Select(p => new ProfileChoice(p.Id, Label(data, p.Id), false)).ToArray()
            : [new(Guid.Empty, "Remove assignment", false),
                .. data.Profiles.Select(p => new ProfileChoice(p.Id, Label(data, p.Id), current.ProfileId == p.Id))];

    private bool HandleAssignment(State s, ControllerMappingSnapshot data, string id, WidgetActionEvent action, long revision)
    {
        if (s.Stale) return false;
        var clear = s with { Message = null };
        var existing = Assignment(s, data);
        switch (s.Panel)
        {
            case Panel.None:
                if (id == "mappings") model.Set(clear with { Panel = Panel.Mappings });
                else if (id == "assign" && data.TargetTicket.HasValue) model.Set(clear with { Panel = Panel.Assign });
                else if (id.StartsWith("mode.", StringComparison.Ordinal) &&
                    Enum.TryParse<ControllerMappingMode>(id[5..], out var mode) && Enum.IsDefined(mode) && id == "mode." + mode)
                {
                    if (data.Mode != mode) Request(new("mode", data.Revision) { Mode = mode });
                }
                else return false;
                return true;
            case Panel.Mappings:
                if (mappingRows.TryResolve(id, MappingRows(data), out var mapping, revision))
                    model.Set(clear with { Panel = Panel.Assign, AssignmentId = mapping.Item.Id });
                return true;
            case Panel.Create:
                if (s.Creating is not { } creation) return true;
                if (id == "create.name" && action.CommittedText?.Trim() is { } name)
                {
                    if (name.Length > 64 || name.Any(char.IsControl)) name = "";
                    model.Set(s with { Creating = creation with { Name = name },
                        Message = ValidNewName(data, name) ? null : "Choose a different profile name." });
                }
                if (id is "start.default" or "start.desktop")
                    model.Set(s with { Creating = creation with { Desktop = id == "start.desktop" } });
                if (id == "create.save" && ValidNewName(data, creation.Name))
                {
                    if (creation.Ticket.HasValue && existing != null) model.Set(clear with { Panel = Panel.Replace });
                    else CreateProfile(creation, null);
                }
                return true;
            case Panel.Assign when id != "new.app":
                if (!profileChoices.TryResolve(id, ProfileChoices(data, existing), out var choice, revision)) return true;
                var profile = choice.Item.Id;
                if (profile == (existing?.ProfileId ?? Guid.Empty)) return true;
                if (existing != null && profile != Guid.Empty)
                    model.Set(clear with { Panel = Panel.Replace, Candidate = profile });
                else Assign(profile);
                return true;
            case Panel.Replace:
                if (id == "replace" && existing is not null)
                {
                    if (s.Creating is { } pending) CreateProfile(pending, existing.ProfileId);
                    else if (s.Candidate is { } selected) Assign(selected);
                }
                return true;
            default: return false;
        }

        void Assign(Guid profile) => Request(new("assign", data.Revision, profile,
            TargetTicket: s.AssignmentId.HasValue ? null : data.TargetTicket) { AssignmentId = s.AssignmentId });

        void CreateProfile(Creation pending, Guid? previous)
        {
            var layout = pending.Desktop ? ControllerLayout.Desktop : ControllerLayout.Default;
            Request(new("save", data.Revision, Name: pending.Name, Bindings: layout.Bindings,
                TargetTicket: pending.Ticket, ReplaceAutomatic: previous, Controls: layout.Controls.Active ? layout.Controls : null));
        }
    }
}
