using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private readonly HashSet<string> failedStatusWidgets = new(StringComparer.Ordinal);
    private void ObserveWidgetStatusState(WidgetPresentationState state)
    {
        var changed = state.Failure is not null ? failedStatusWidgets.Add(state.WidgetId) : failedStatusWidgets.Remove(state.WidgetId);
        if (changed || reportedActivities.TryGetValue(state.WidgetId, out var reported) && owner?.Session.IsHostEffectAuthorityCurrent(reported.Authority) != true)
            QueueWidgetStatusRefresh();
    }
    private void ReceiveWidgetActivity(object? sender, WidgetActivityEventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (retired || owner?.Session.IsHostEffectAuthorityCurrent(args.Activity.Authority) != true) return;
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
    private static string? IconImage(WidgetRail.WidgetProtocol.ViewNode node)
    {
        if (node.ImageSource is not null) return node.ImageSource;
        foreach (var child in node.Children)
            if (IconImage(child) is { } uri) return uri;
        return null;
    }

    private void QueueWidgetStatusRefresh()
    {
        if (retired || statusRefreshQueued) return;
        statusRefreshQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            statusRefreshQueued = false;
            if (retired) return;
            foreach (var entry in reportedActivities.ToArray())
                if (owner?.Session.IsHostEffectAuthorityCurrent(entry.Value.Authority) != true) reportedActivities.Remove(entry.Key);
            pendingByWidget = browserOwner?.Notifications.Entries.GroupBy(entry => entry.Widget, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            var peak = ProductionShellGeometry.Lens(0, RailIconSize, railGeometry.TileSize + dock.Gap, dock.Magnification);
            var motion = DockMotion;
            foreach (var tile in statusTiles)
            {
                tile.SetDockQuality(peak, motion);
                if (tile.Descriptor is not { } descriptor) continue;
                tile.SetRailPalette(palette, dock.Dividers.Contains(descriptor.Id));
                var status = StatusFor(descriptor);
                var folder = dock.FolderFor(descriptor.Id);
                if (folder is not null)
                {
                    var members = catalogItems.Where(m => folder.Members.Contains(m.Id)).ToArray();
                    tile.SetFolder(members.Take(4).ToArray(), palette);
                    var states = members.Select(StatusFor).ToArray();
                    status = new(states.Sum(s => s.Pending), states.Any(s => s.Audio), states.Any(s => s.RemotePlayback),
                        states.All(s => s.Stopped), states.Any(s => s.Failed), states.Any(s => s.Recording));
                }
                else tile.SetFolder(null, palette);
                var decorate = visible && !IsMediaFullscreen && folder == null && !status.Stopped && !status.Failed &&
                    dock.LiveIcons && !palette.HighContrast && !dock.StaticIcons.Contains(descriptor.Id) && DockSlotVisible(descriptor);
                var ready = decorate ? ReplayFill(descriptor.Id) : null;
                tile.SetReplayRing(ready);
                var activity = decorate && ready is null
                    ? reportedActivities.GetValueOrDefault(descriptor.Id) : null;
                ImageSource? artwork = null;
                if (activity?.Activity.Icon is { } content && IconImage(content.Root) is { } uri)
                {
                    artwork = retainedSurfaces.GetValueOrDefault(descriptor.Id)?.Presenter.BorrowDockArtwork(uri, activity);
                    if (artwork is null) activity = null;
                }
                var live = tile.SetLiveIcon(activity, artwork, Appearance, systemUi.AnimationsEnabled);
                var description = status.Describe(folder == null ? descriptor.Name : folder.Name + " group");
                if (live) description += ". " + activity!.Activity.Icon!.AccessibleName;
                tile.SetStatus(status, palette);
                if (Tray.ContainerFromItem(descriptor) is Control target && AutomationProperties.GetName(target) != description)
                {
                    AutomationProperties.SetName(target, description);
                    Presentation.NativePopupTheme.SetToolTip(target, description);
                }
            }
            UpdateDockLens();
            radialView?.RefreshBadges();
        })) statusRefreshQueued = false;
    }
}
