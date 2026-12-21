using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly HashSet<string> runningDesktopCommands = new(StringComparer.Ordinal);

    // A visible transport controls a different player through the broker. Its
    // exact offer must keep receiving provider events, even between gestures.
    // Use the same Visible lifetime as a panel, never background read access.
    private readonly Dictionary<string, DesktopDockStrip> desktopMediaOwners = new(StringComparer.Ordinal);

    private void SetDesktopMediaVisible(DesktopDockStrip strip, BridgeWidgetDescriptor item, bool shown)
    {
        var id = item.Id;
        desktopMediaOwners.TryGetValue(id, out var previous);
        if (shown && !visible && !retired && CanOpenDesktopTile(item) && !item.IsStopped)
        {
            if (previous == strip) return;
            if (owner?.Session.GetState(id) is not { Failure: null, LastGood: { } frame } ||
                frame.Authority.WorkerRun == null || !SameSurfaceOwner(item, frame.Descriptor) ||
                !frame.Snapshot.QuickActions.Any(action => action.TrayOffer?.MediaCommand != null &&
                    action.Capability?.CapabilityId == WidgetMediaCapabilities.Control.CapabilityId &&
                    action.Capability.OperationId == WidgetMediaCapabilities.Control.OperationId)) return;
            desktopMediaOwners[id] = strip;
            if (previous != null) return;
        }
        else
        {
            if (previous != strip) return;
            desktopMediaOwners.Remove(id);
        }
        if (!retired) _ = ReconcileDesktopMediaAsync(item);
    }

    private async Task ReconcileDesktopMediaAsync(BridgeWidgetDescriptor item)
    {
        try
        {
            await transitions.WaitAsync(lifetime.Token);
            try
            {
                // Re-evaluate after any concurrent selection, pin or strip change.
                if (retired || !CanOpenDesktopTile(item) || item.IsStopped || owner == null) return;
                await TryBackgroundAsync(item.Id);
            }
            finally { transitions.Release(); }
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception e) { Diagnostics.FrontendFailureLog.Current.Write("dock-media-lifecycle", e); }
    }

    private DesktopDockCommand[] DesktopCommands(BridgeWidgetDescriptor item, Func<bool>? railContext = null)
    {
        if (item.IsStopped || item.AvailableTrayActions.Count == 0 ||
            !CanOpenDesktopTile(item)) return [];
        var status = StatusFor(item);
        var result = new List<DesktopDockCommand>();
        foreach (var definition in item.AvailableTrayActions)
        {
            var binding = new TrayActionBinding(item.Id, definition.Id, item.PublisherId, Package: item.PackageId);
            var shown = ResolveTrayOffer(binding);
            // A save button must never silently start a new recording. Fallback
            // commands only apply to a shortcut explicitly assigned with one.
            var available = shown.Command == definition.Id && shown.Action?.TrayOffer?.NeedsPermission != true;
            // A context menu can act on a live offer, never wake a provider
            // to discover one, or take ownership of a capture target.
            if (railContext != null && (!available || shown.Frame == null || shown.Prepare != null ||
                shown.Action?.TrayOffer?.CaptureCommand?.Operation is "capture.save-screenshot" or "capture.record-clip" or "capture.replay.start")) continue;
            if (!available && definition.Dock == null) continue;
            var presentation = definition.Dock;
            // A command's own confirmed state takes precedence over ambient
            // playback. Never infer toggle state from the label or target key.
            var selected = shown.Action?.DockSelected;
            var toggled = selected == true && presentation?.SelectedGlyph != null;
            var playing = selected == null && (status.Audio || status.RemotePlayback) && presentation?.PlayingGlyph != null;
            var glyph = toggled ? presentation!.SelectedGlyph : playing ? presentation!.PlayingGlyph : presentation?.Glyph;
            var icon = toggled ? presentation!.SelectedPackageIcon : playing ? presentation!.PlayingPackageIcon : presentation?.PackageIcon;
            // A declared slot has no authority of its own. Drop the callback
            // as soon as its offer is withdrawn, retaining only its appearance.
            result.Add(new(definition.Id, shown.Label, presentation, glyph,
                available ? () => RunDesktopCommandAsync(item, binding, shown, railContext) : null, icon));
        }
        // A native queue can expose its host-owned transport without a worker
        // round trip. Keep authored actions, and never displace a third slot.
        if (railContext == null && nativePlayback?.QueueTransport(item.Id) is { } transport &&
            result.Count(a => a.Presentation != null) < 3 &&
            !result.Any(a => a.Presentation?.Glyph is WidgetGlyph.Play or WidgetGlyph.Pause))
        {
            var generation = selectionVersion;
            var visibility = visibleSince;
            var glyph = transport.Playing ? WidgetGlyph.Pause : WidgetGlyph.Play;
            result.Add(new(DesktopDockCommands.NativeTransport, transport.Playing ? "Pause" : "Play",
                new(WidgetGlyph.Play, 1) { PlayingGlyph = WidgetGlyph.Pause }, glyph, () =>
                {
                    bool current = !visible && !retired && !reordering && !HostChoiceActive && !LocalInstallActive &&
                        !SystemFilePickerOpen && !PinnedInputActive && generation == selectionVersion &&
                        visibility == visibleSince && CanOpenDesktopTile(item) && !runningDesktopCommands.Contains(item.Id);
                    return Task.FromResult(current && transport.Apply() ? TrayActionResult.Success :
                        TrayActionResult.Unavailable("Playback changed. Try again."));
                }));
        }
        return result.ToArray();
    }

    private async Task<TrayActionResult> RunDesktopCommandAsync(BridgeWidgetDescriptor item, TrayActionBinding binding, Favorite shown, Func<bool>? railContext)
    {
        var generation = selectionVersion;
        var visibility = visibleSince;
        bool Current() => (railContext?.Invoke() ?? !visible) && !retired && !reordering && !HostChoiceActive && !LocalInstallActive &&
            !SystemFilePickerOpen && !PinnedInputActive && generation == selectionVersion && visibility == visibleSince &&
            CanOpenDesktopTile(item);
        var unavailable = TrayActionResult.Unavailable("The action changed. Open the widget to check its current state.");
        if (owner == null || !Current()) return unavailable;
        if (!runningDesktopCommands.Add(item.Id)) return TrayActionResult.Unavailable("An action is already in progress.");
        try
        {
            if (closingPanels.TryGetValue(item.Id, out var release))
            {
                await release;
                if (!Current() || owner == null || desktopPanel?.Item.Id == item.Id ||
                    closingPanels.TryGetValue(item.Id, out var later) && later != release)
                    return unavailable;
            }
            var current = ResolveTrayOffer(binding);
            if (shown.Command != current.Command || shown.Action != current.Action ||
                shown.ExpectedCommand != current.ExpectedCommand || shown.Frame?.Authority.WorkerRun != current.Frame?.Authority.WorkerRun)
                return unavailable;
            var frame = current.Frame;
            if (current.Prepare != null)
            {
                frame = await owner.Session.PrepareTrayActionAsync(owner.Session.GetTarget(item.Id), binding.Action, lifetime.Token);
                if (!Current() || !SameSurfaceOwner(item, frame.Descriptor)) return unavailable;
                current = ResolveTrayOffer(binding, frame);
                if (current.Command != shown.Command || shown.ExpectedCommand is { } expected &&
                    current.Action?.TrayOffer?.CaptureCommand != expected) return unavailable;
            }
            if (frame == null || current.Action is not { TrayOffer: { NeedsPermission: false } offer } action) return unavailable;
            if (offer.CaptureCommand?.Operation is "capture.save-screenshot" or "capture.record-clip" or "capture.replay.start")
                return TrayActionResult.Unavailable("Open the overlay to choose a capture target.");
            var followQueue = nativePlayback?.PrepareQueueCommand(frame);
            var result = await owner.Session.RunTrayActionAsync(frame, action, ++dashboardInputSequence,
                ControllerInputOrigin.AccessibilityAutomation, lifetime.Token, null);
            if (result.Handled && followQueue != null) await followQueue();
            return result;
        }
        catch (OperationCanceledException) when (retired) { return unavailable; }
        catch (WidgetRail.WidgetPresentationSession.WidgetPresentationSessionException e)
            when (e.Code == "stale_controller_input_authority") { return unavailable; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-command", e);
            return TrayActionResult.Unavailable(shown.Action?.TrayOffer?.MediaCommand != null
                ? "Couldn’t confirm playback. Open the widget to check."
                : "Couldn’t confirm the action. Open the widget to check.");
        }
        finally
        {
            runningDesktopCommands.Remove(item.Id);
            QueueWidgetStatusRefresh();
        }
    }
}
