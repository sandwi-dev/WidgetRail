using System.Collections.Immutable;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

// The shell is authoritative for the actual foreground window. A mapper
// command can only refer to the exact ticket issued by that shell.
internal sealed class BridgeControllerMapping(ControllerProfileStore store, BridgeControllerControl controllers)
{
    private readonly object gate = new();
    private BridgeMappingTarget target = new(null, null, null, null, false);
    private BridgeMappingSelection selection = new(null, null, Guid.Empty);

    internal BridgeMappingSelection Observe(BridgeMappingTarget next)
    {
        if (next.Ticket.HasValue != (next.Key is not null) || next.Ticket.HasValue != (next.Name is not null) ||
            next.Ticket == Guid.Empty ||
            next.Key is { } key && (!ControllerSettings.IsControllerKey(key) || next.DetectionFailed ||
                string.IsNullOrWhiteSpace(next.Name) || next.Name.Length > 160 || next.Name.Any(char.IsControl)))
            throw new BridgeProtocolException("Invalid controller target.");
        lock (gate)
        {
            if (!selection.DesktopSession.HasValue && (target.Ticket != next.Ticket || target.Key != next.Key))
                selection = new(null, null, Guid.Empty);
            target = next;
            return selection;
        }
    }

    internal async ValueTask<ControllerMappingSnapshot> ExecuteAsync(ControllerMappingCommand request, CancellationToken token)
    {
        try
        {
            var document = await store.LoadAsync(token).ConfigureAwait(false);
            if (request.Action != "read" && document.Revision != request.Revision)
                throw new BrokerException("controller_profile_changed", "Reload the profile before saving.");
            var existing = document.Items.FirstOrDefault(p => p.Id == request.ProfileId);
            if (request.ProfileId != Guid.Empty && existing is null)
                throw new BrokerException("controller_profile_changed", "That profile no longer exists.");
            switch (request.Action)
            {
                case "read": break;
                case "save":
                    var linked = request.ClearAssociation ? null : existing?.Application;
                    if (request.TargetTicket.HasValue) linked = CurrentApplication(request);
                    var item = new ControllerProfile(existing?.Id ?? Guid.NewGuid(), request.Name!,
                        new ControllerLayout(request.Bindings!.ToImmutableDictionary(), request.Controls), linked, request.Automatic);
                    document = await store.SaveAsync(request.Revision, item, request.ReplaceAutomatic, token).ConfigureAwait(false);
                    break;
                case "delete":
                    document = await store.DeleteAsync(request.Revision, request.ProfileId, token).ConfigureAwait(false);
                    break;
                case "apply":
                    if (controllers.Status.State != ControllerControlState.Active)
                        throw new BrokerException("controller_unavailable", "Connect a controller and enable Exclusive control.");
                    if (request.DesktopSession)
                    {
                        // Explicit session scope is independent of the saved
                        // automatic app link. Empty ends either kind of override.
                        lock (gate) selection = new(null, null, document.Revision,
                            request.ProfileId == Guid.Empty ? null : request.ProfileId);
                    }
                    else
                    {
                        // SelectManual rechecks the exact app ticket under the gate.
                        SelectManual(request, document.Revision);
                    }
                    break;
                default: throw new BrokerException("invalid_payload", "Unsupported profile command.");
            }
            return Snapshot(document, controllers.Status);
        }
        catch (PlatformSettingsException error) { throw new BrokerException(error.Code, error.Message); }
        catch (JsonException) { throw new BrokerException("invalid_payload", "Invalid controller mapping."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new BrokerException("controller_profiles_io", "Controller profiles could not be accessed."); }
    }

    // Keep the lock entirely outside the async dispatch state machine.
    // Only capture the immutable selection and target pair here. No projection
    // work, file access, exceptions or asynchronous continuation under the lock.
    private ControllerMappingSnapshot Snapshot(ControllerProfiles document, ControllerControlStatus status)
    {
        var active = status.State == ControllerControlState.Active;
        BridgeMappingTarget current;
        BridgeMappingSelection applied;
        lock (gate) { current = target; applied = selection; }
        var items = document.Items.Select(profile => new ControllerMappingItem(
            profile.Id, profile.Name, profile.Layout.Bindings, profile.Automatic,
            profile.Application?.Name, profile.Application is { } app &&
                string.Equals(app.Key, current.Key, StringComparison.OrdinalIgnoreCase), profile.Layout.Controls.Active ? profile.Layout.Controls : null)).ToArray();
        var desktop = active && applied.Revision == document.Revision ? applied.DesktopSession : null;
        var manual = applied.Revision == document.Revision ? applied.ProfileId : null;
        return new(document.Revision, items, active, current.Ticket, current.Name,
            active ? desktop ?? manual ?? document.AutomaticFor(current.Key)?.Id : null, current.DetectionFailed, current.PlayStation,
            status.State == ControllerControlState.WaitingForController, active && status.UsingDualSense, desktop)
            { ManualForTarget = active && manual.HasValue && applied.Ticket.HasValue && applied.Ticket == current.Ticket };
    }

    private ControllerApplication CurrentApplication(ControllerMappingCommand request)
    {
        BridgeMappingTarget current;
        lock (gate) current = target;
        if (current.Ticket is null || current.Ticket != request.TargetTicket) throw Changed();
        return new(current.Key!, current.Name!);
    }

    private void SelectManual(ControllerMappingCommand request, Guid revision)
    {
        lock (gate)
        {
            if (target.Ticket.HasValue && target.Ticket == request.TargetTicket)
            {
                selection = new(target.Ticket, request.ProfileId, revision);
                return;
            }
        }
        throw Changed();
    }

    private static BrokerException Changed() =>
        new("controller_target_changed", "The application changed. Choose it again.");
}
