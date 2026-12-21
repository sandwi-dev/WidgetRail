using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly Dictionary<string, WidgetPresentationActivity> reportedActivities = new(StringComparer.Ordinal);
    private readonly Dictionary<object, string> nativeAudioSources = [];
    private readonly HashSet<WidgetCatalogItemContent> statusTiles = [];
    private Dictionary<string, int> pendingByWidget = new(StringComparer.Ordinal);
    private bool statusRefreshQueued;
    private readonly record struct HostDockDetail(string Title, string Detail, bool OverlayOnly = false);
    private readonly Dictionary<string, HostDockDetail> hostDockDetails = new(StringComparer.Ordinal);

    private (string? Title, string? Detail) HostCaptionFor(string id, bool desktop)
    {
        var detail = hostDockDetails.GetValueOrDefault(id);
        return desktop && detail.OverlayOnly ? default : (detail.Title, detail.Detail);
    }

    internal void ShowControllerProfile(string? name, string? application)
    {
        const string id = "controller-mapper";
        if (name == null)
        {
            if (!hostDockDetails.Remove(id)) return;
            dockMeasures.Remove(id);
        }
        else
        {
            // This is the return layout preview. The desktop strip may be
            // prepared before the overlay hides and clears that preview.
            var details = new HostDockDetail(name, application ?? "All apps", OverlayOnly: true);
            if (hostDockDetails.GetValueOrDefault(id) == details) return;
            hostDockDetails[id] = details;
        }
        QueueWidgetStatusRefresh();
    }
    private readonly HashSet<string> failedStatusWidgets = new(StringComparer.Ordinal);
    private void ObserveWidgetStatusState(WidgetPresentationState state)
    {
        var changed = state.Failure is not null ? failedStatusWidgets.Add(state.WidgetId) : failedStatusWidgets.Remove(state.WidgetId);
        // A fixed shortcut is manifest data. A meter/slider update in its
        // open view must not remeasure and repaint the entire dock. Keep
        // watching offers, contextual panels and potential shared pin slots.
        bool dockProvider = !visible && dock.DesktopDock && state.LastGood?.Descriptor is { } provider &&
            (provider.AvailableTrayActions.Count > 0 || provider.DockPanels is { Count: > 0 } panels &&
                (panels.Any(panel => panel.Contextual) || pins.Any(pin => pin.WidgetId == state.WidgetId)));
        if (changed || dockProvider || reportedActivities.TryGetValue(state.WidgetId, out var reported) && owner?.Session.IsHostEffectAuthorityCurrent(reported.Authority) != true)
            QueueWidgetStatusRefresh();
    }
    private void ReceiveWidgetActivity(object? sender, WidgetActivityEventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (retired || owner?.Session.IsHostEffectAuthorityCurrent(args.Activity.Authority) != true) return;
        InvalidateDockMeasure(args.Activity);
        if (args.Activity.Activity == new WidgetRail.WidgetProtocol.WidgetActivity()) reportedActivities.Remove(args.Activity.Authority.WidgetId);
        else reportedActivities[args.Activity.Authority.WidgetId] = args.Activity;
        QueueWidgetStatusRefresh();
    });
    private void ReportNativeAudio(object source, string widget, bool playing)
    {
        if (playing && !retired) nativeAudioSources[source] = widget;
        else nativeAudioSources.Remove(source);
        QueueWidgetStatusRefresh();
    }
    private WidgetStatus StatusFor(BridgeWidgetDescriptor widget)
    {
        var reported = reportedActivities.GetValueOrDefault(widget.Id);
        var activity = reported is not null && owner?.Session.IsHostEffectAuthorityCurrent(reported.Authority) == true ? reported.Activity : null;
        return new(pendingByWidget.GetValueOrDefault(widget.Id),
            Audio: !widget.IsStopped && (activity?.LocalAudio == true || browserOwner?.PlayingAudio(widget.Id) == true ||
                mediaOwner?.PlayingAudio(widget.Id) == true || nativeAudioSources.Values.Contains(widget.Id)),
            RemotePlayback: !widget.IsStopped && activity?.RemotePlayback == true, Stopped: widget.IsStopped,
            Failed: !widget.IsStopped && (owner?.Session.GetState(widget.Id)?.Failure is not null ||
                browserOwner?.NeedsAttention(widget.Id) == true || mediaOwner?.GetFailure(widget.Id) is not null),
            Recording: !widget.IsStopped && (activity?.Recording == true || browserOwner?.Capturing(widget.Id) == true || nativeCaptureActivityWidget==widget.Id || ReplayFill(widget.Id).HasValue));
    }
    private Presentation.WidgetPackageIconView? PreparedRailIcon(BridgeWidgetDescriptor item) =>
        item.IsUserWebApp ? null : statusTiles.FirstOrDefault(tile =>
            tile.IsLoaded && ReferenceEquals(tile.Descriptor, item))?.CatalogIcon;

    private event Action? DesktopTilesChanged;

    private void PaintRailTile(WidgetCatalogItemContent tile, ShellChromePalette palette, double peak,
        Motion.WidgetMotionOptions motion, Button? desktopButton = null, bool individual = false)
    {
        bool desktop = desktopButton != null;
        tile.SetDockQuality(peak, motion, desktop ? dock.Gap : dockLayout?.Gap ?? dock.Gap);
        if (tile.Descriptor is not { } descriptor) return;
        tile.SetRailPalette(palette, !desktop && dock.Dividers.Contains(descriptor.Id));
        var status = StatusFor(descriptor);
        var folder = individual ? null : dock.FolderFor(descriptor.Id);
        if (folder is not null)
        {
            var members = catalogItems.Where(m => folder.Members.Contains(m.Id)).ToArray();
            tile.SetFolder(members.Take(4).ToArray(), palette);
            var states = members.Select(StatusFor).ToArray();
            status = new(states.Sum(s => s.Pending), states.Any(s => s.Audio), states.Any(s => s.RemotePlayback),
                states.All(s => s.Stopped), states.Any(s => s.Failed), states.Any(s => s.Recording));
        }
        else tile.SetFolder(null, palette);
        var decorate = (desktop || visible && !IsMediaFullscreen) && folder == null && !status.Stopped && !status.Failed &&
            dock.LiveIcons && !palette.HighContrast &&
            (desktop ? dock.DesktopMode(descriptor.Id) != "App icon" : !dock.StaticIcons.Contains(descriptor.Id)) && (desktop || DockSlotVisible(descriptor));
        var ready = decorate ? ReplayFill(descriptor.Id) : null;
        tile.SetReplayRing(ready);
        var activity = decorate && ready is null
            ? reportedActivities.GetValueOrDefault(descriptor.Id) : null;
        var image = activity?.Activity.Icon?.ImageNode();
        // The desktop handoff reuses the outgoing rail pixels. Decode a background
        // once at the destination size instead of magnifying a compact thumbnail.
        var background = (desktop || dock.DesktopDock) && activity?.Activity.Icon?.TallArtworkBackground == true;
        var borrowed = image != null && activity != null
            ? retainedSurfaces.GetValueOrDefault(descriptor.Id)?.Presenter.BorrowDockArtwork(image, activity, background ? WidgetCatalogItemContent.BackgroundTarget : null) : null;
        if (desktop && borrowed == null && image != null && activity != null)
            borrowed = statusTiles.FirstOrDefault(source => source.Descriptor?.Id == descriptor.Id)?.BorrowLiveCover(activity, background);
        tile.AnimationBrowser = browserOwner;
        tile.RailSignalTrack = desktop && activity?.Activity.Icon != null ? nativePlayback?.SignalTrack(activity) : null;
        var live = tile.PresentDockIcon(activity, borrowed, Appearance, systemUi.AnimationsEnabled,
            QueueWidgetStatusRefresh, owner?.Session, background);
        var name = folder == null ? descriptor.Name : folder.Name + " group";
        var description = status.Describe(name);
        // A complete report owns its labels and layout immediately. Only
        // the fallback paint waits for the worker's admitted visual.
        var icon = live || tile.AwaitingLiveVisual ? activity?.Activity.Icon : null;
        if (icon != null) description += ". " + icon.AccessibleName;
        var buffered = ready != null ? (int?)owner?.Session.ReplayStatus?.BufferedDurationSeconds : null;
        var detail = decorate ? HostCaptionFor(descriptor.Id, desktop) : default;
        tile.SetWideCaption(ready, buffered, palette, status, live, detail.Title, detail.Detail, icon?.AccessibleName);
        if (detail.Title != null) description += $". {detail.Title}, {detail.Detail}";
        if (ready != null && buffered.HasValue) description += $". {buffered}s ready";
        tile.SetStatus(status, palette, activity?.Activity.LocalAudio == true);
        if ((desktopButton ?? Tray.ContainerFromItem(descriptor) as Control) is { } target)
        {
            if (AutomationProperties.GetName(target) != description)
                AutomationProperties.SetName(target, description);
            // Width and trim state can change without an automation name change.
            var hint = icon?.ToolTip ?? icon?.AccessibleName;
            if (detail.Title != null) hint = $"{detail.Title} · {detail.Detail}";
            if (buffered.HasValue) hint = $"Recording · {buffered}s ready";
            var tooltip = hint == null ? status.Describe(name) :
                tile.ShowsCompleteDetails ? name : $"{name} · {hint}";
            Presentation.NativePopupTheme.SetToolTip(target, tooltip);
        }
    }

    private void QueueWidgetStatusRefresh()
    {
        if (retired || statusRefreshQueued) return;
        statusRefreshQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            statusRefreshQueued = false;
            // Logical hide retires input immediately. Leave the outgoing
            // pixels intact until the window is actually hidden.
            if (retired || retainingExitPresentation) return;
            foreach (var entry in reportedActivities.ToArray())
                if (owner?.Session.IsHostEffectAuthorityCurrent(entry.Value.Authority) != true)
                {
                    reportedActivities.Remove(entry.Key);
                    dockMeasures.Remove(entry.Key);
                }
            pendingByWidget = browserOwner?.Notifications.Entries.GroupBy(entry => entry.Widget, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            dockContrast = palette.HighContrast;
            RefreshSlotLayout();
            var peak = ProductionShellGeometry.Lens(0, RailIconSize, railGeometry.TileSize + dock.Gap, dock.Magnification);
            var motion = DockMotion;
            foreach (var tile in statusTiles)
            {
                PaintRailTile(tile, palette, peak, motion);
            }
            ObserveDesktopChanges();
            DesktopTilesChanged?.Invoke();
            UpdateDockLens();
            radialView?.RefreshBadges();
        })) statusRefreshQueued = false;
    }
}
