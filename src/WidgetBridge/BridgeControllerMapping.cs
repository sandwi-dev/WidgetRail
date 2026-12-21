using System.Collections.Immutable;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

// A worker sees only an opaque saved-assignment handle or the current foreground
// ticket. It never supplies an executable key, a process ID or an application name.
internal sealed class BridgeControllerMapping(ControllerProfileStore store, BridgeControllerControl controllers)
{
    private readonly object gate = new();
    private BridgeMappingTarget target = new(null, null, null, null, false);

    internal BridgeMappingSelection Observe(BridgeMappingTarget next)
    {
        if (next.Ticket.HasValue != (next.Key is not null) || next.Ticket.HasValue != (next.Name is not null) ||
            next.Ticket == Guid.Empty || next.Observation < 0 ||
            next.AppliedProfile.HasValue != next.AppliedRevision.HasValue ||
            next.Key is { } key && (!ControllerSettings.IsControllerKey(key) || next.DetectionFailed ||
                string.IsNullOrWhiteSpace(next.Name) || next.Name.Trim() != next.Name || next.Name.Length > 160 || next.Name.Any(char.IsControl)))
            throw new BridgeProtocolException("Invalid controller target.");
        lock (gate)
        {
            if (next.Observation == 0 && target.Observation == 0 || next.Observation > target.Observation)
            {
                if (target.Ticket.HasValue && target.Ticket == next.Ticket && target.Key != next.Key)
                    throw new BridgeProtocolException("The controller target identity changed under an existing ticket.");
                target = next;
            }
            // Preserve the existing response envelope. Persisted modes supersede
            // the previous one-window and session-only overrides.
            return new(null, null, Guid.Empty);
        }
    }

    internal async ValueTask<ControllerMappingSnapshot> ExecuteAsync(ControllerMappingCommand request, CancellationToken token)
    {
        try
        {
            var document = await store.LoadAsync(token).ConfigureAwait(false);
            if ((request.Action != "read" || request.Page > 0) && document.Revision != request.Revision)
                throw new BrokerException("controller_profile_changed", "Reload the profile before saving.");
            var existing = document.Find(request.ProfileId);
            if (request.ProfileId != Guid.Empty && existing is null)
                throw new BrokerException("controller_profile_changed", "That profile no longer exists.");
            Guid? saved = null;
            switch (request.Action)
            {
                case "read": break;
                case "save":
                    var item = new ControllerProfile(existing?.Id ?? Guid.NewGuid(), request.Name!,
                        new ControllerLayout(request.Bindings!.ToImmutableDictionary(), request.Controls));
                    var app = request.TargetTicket.HasValue ? CurrentApplication(request) : null;
                    document = await store.SaveAsync(request.Revision, item, app, request.ReplaceAutomatic, token,
                        app is null ? null : Guard(request)).ConfigureAwait(false);
                    saved = item.Id;
                    break;
                case "delete":
                    document = await store.DeleteAsync(request.Revision, request.ProfileId, token).ConfigureAwait(false);
                    break;
                case "mode" when request.Mode is { } mode:
                    document = await store.SetModeAsync(request.Revision, mode, token).ConfigureAwait(false);
                    break;
                case "assign":
                    var application = request.TargetTicket.HasValue ? CurrentApplication(request) :
                        document.Assignments.FirstOrDefault(a => a.Id == request.AssignmentId)?.Application ?? throw Changed();
                    document = await store.AssignAsync(request.Revision, application, request.ProfileId, token,
                        request.TargetTicket.HasValue ? Guard(request) : null).ConfigureAwait(false);
                    break;
                default: throw new BrokerException("invalid_payload", "Unsupported profile command.");
            }
            return Snapshot(document, controllers.Status, saved, request.Page);
        }
        catch (PlatformSettingsException error) { throw new BrokerException(error.Code, error.Message); }
        catch (JsonException) { throw new BrokerException("invalid_payload", "Invalid controller mapping."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new BrokerException("controller_profiles_io", "Controller profiles could not be accessed."); }
    }

    private ControllerMappingSnapshot Snapshot(ControllerProfiles document, ControllerControlStatus status, Guid? saved, int page)
    {
        var active = status.State == ControllerControlState.Active;
        BridgeMappingTarget current;
        lock (gate) current = target;
        var assigned = document.AssignmentFor(current.Key);
        const int apps = ControllerMappingSnapshot.AssignmentsPerPage;
        const int profiles = ControllerMappingSnapshot.ProfilesPerPage;
        var assignments = document.Assignments.Skip(page * apps).Take(apps).Select(a => new ControllerMappingAssignment(
            a.Id, a.Application.Name, a.ProfileId, a.Id == assigned?.Id)).ToArray();
        var items = document.Items.Prepend(document.Desktop).Skip(page * profiles).Take(profiles).Select(profile => new ControllerMappingItem(
            profile.Id, profile.Name, profile.Layout.Bindings, profile.Id == assigned?.ProfileId,
            profile.Id == assigned?.ProfileId ? current.Name : null, profile.Id == assigned?.ProfileId,
            profile.Layout.Controls.Active ? profile.Layout.Controls : null)).ToArray();
        var selected = document.Resolve(current.Key)?.Id ?? Guid.Empty;
        return new(document.Revision, items, active, current.Ticket, current.Name,
            active ? selected : null, current.DetectionFailed, current.PlayStation,
            status.State == ControllerControlState.WaitingForController, active && status.UsingDualSense)
        {
            DesktopId = document.Desktop.Id, Mode = document.Mode, Assignments = assignments,
            PausedForXboxMode = status.State == ControllerControlState.PausedForXboxMode,
            OutputUnavailable = status.State is not (ControllerControlState.Active or ControllerControlState.Off
                or ControllerControlState.WaitingForController),
            AppliedProfile = active && current.AppliedRevision == document.Revision && current.AppliedProfile == selected
                ? selected : null,
            SavedProfileId = saved, MigrationNotice = document.MigrationNotice,
            HasMorePages = document.Items.Length + 1 > (page + 1) * profiles || document.Assignments.Length > (page + 1) * apps,
        };
    }

    private ControllerApplication CurrentApplication(ControllerMappingCommand request)
    {
        lock (gate)
        {
            if (target.Ticket is null || target.Ticket != request.TargetTicket) throw Changed();
            return new(target.Key!, target.Name!);
        }
    }

    // The store may wait for another writer or flush a temporary file. Check
    // again at publication, serializing only the final rename with Observe.
    private Action<Action> Guard(ControllerMappingCommand request) => publish =>
    {
        lock (gate)
        {
            if (target.Ticket is null || target.Ticket != request.TargetTicket) throw Changed();
            publish();
        }
    };

    private static BrokerException Changed() =>
        new("controller_target_changed", "The application changed. Choose it again.");
}
