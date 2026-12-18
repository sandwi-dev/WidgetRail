using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly HashSet<string> runningDesktopCommands = new(StringComparer.Ordinal);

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
        if (owner == null || !Current() || !runningDesktopCommands.Add(item.Id)) return unavailable;
        try
        {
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
            return await owner.Session.RunTrayActionAsync(frame, action, ++dashboardInputSequence,
                ControllerInputOrigin.AccessibilityAutomation, lifetime.Token, null);
        }
        catch (OperationCanceledException) when (retired) { return unavailable; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-command", e);
            return unavailable;
        }
        finally
        {
            runningDesktopCommands.Remove(item.Id);
            QueueWidgetStatusRefresh();
        }
    }
}
