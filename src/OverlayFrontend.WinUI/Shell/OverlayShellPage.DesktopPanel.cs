using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // One transient use of the normal pinned projection contract. Never put it
    // in the user's pin list, persist placement or replace another selection.
    private sealed class DesktopPanel(BridgeWidgetDescriptor item, WidgetDockPanel definition,
        ContentControl body, Func<bool> shown)
    {
        internal readonly BridgeWidgetDescriptor Item = item;
        internal readonly WidgetDockPanel Definition = definition;
        internal readonly ContentControl Body = body;
        internal readonly Func<bool> Shown = shown;
        internal WidgetPinnedSelection? Selection;
        internal WidgetViewPresenter? Presenter;
        internal long Revision;
        internal Microsoft.UI.Dispatching.DispatcherQueueTimer? VariantDeadline;
        internal volatile bool Closed;
    }
    private DesktopPanel? desktopPanel;
    private readonly Dictionary<string, Task> closingPanels = new(StringComparer.Ordinal);
    partial void ObservePanelStage(string stage);
    private bool PanelCurrent(DesktopPanel panel) => !retired && !visible && desktopPanel == panel &&
        panel.Shown() && CanOpenDesktopTile(panel.Item);

    private Action PresentDesktopPanel(BridgeWidgetDescriptor item, WidgetDockPanel definition, ContentControl body, Func<bool> shown)
    {
        ObservePanelStage("request");
        var panel = new DesktopPanel(item, definition, body, shown);
        if (desktopPanel is { } old) CloseDesktopPanel(old);
        desktopPanel = panel;
        _ = LoadDesktopPanelAsync(panel);
        return () => CloseDesktopPanel(panel);
    }

    // Keep the two worker round trips off the XAML dispatcher. Only use
    // immutable descriptors and the session's guarded state here. Closing
    // while selection is in flight is handled by ReleaseDesktopPanelAsync.
    private static async Task<(WidgetPinnedProjection? Projection, WidgetPinnedSelection? Selection)> PrepareDesktopPanelAsync(
        WidgetRail.WidgetPresentationSession.WidgetPresentationSession session, DesktopPanel panel, CancellationToken token)
    {
        var item = panel.Item;
        var layout = panel.Definition.LayoutId;
        var frame = await session.EstablishPresentationAsync(session.GetTarget(item.Id),
            WidgetLifecycleState.Visible, token).ConfigureAwait(false);
        if (panel.Closed || !SameSurfaceOwner(item, frame.Descriptor)) return default;
        if (session.GetState(item.Id) is not { Failure: null, LastGood: { } latest } ||
            !SameSurfaceOwner(item, latest.Descriptor) || latest.Authority.WorkerRun != frame.Authority.WorkerRun ||
            latest.Authority.SessionGeneration != frame.Authority.SessionGeneration) return default;
        if (panel.Definition.Contextual && !latest.Snapshot.PinnedLayouts.Any(l => l.Id == layout && l.Root != null))
            return default;
        var projection = session.ResolvePinnedProjection(latest, layout);
        if (panel.Closed) return default;
        var selection = await session.TrySelectAvailablePinnedLayoutAsync(projection, token).ConfigureAwait(false);
        return (projection, selection);
    }

    private async Task LoadDesktopPanelAsync(DesktopPanel panel)
    {
        try
        {
            await transitions.WaitAsync(lifetime.Token);
            try
            {
                if (owner == null || !PanelCurrent(panel) || !panel.Item.PinningSupported || panel.Item.IsStopped ||
                    panel.Item.DockPanels?.Contains(panel.Definition) != true) return;
                if (panel.Definition.Contextual && !HasPanelContext(panel.Item, panel.Definition))
                {
                    panel.Body.Content = PanelNotice("Open the widget to start this activity.");
                    return;
                }
                ObservePanelStage("gate");
                var session = owner.Session;
                var id = panel.Item.Id;
                var layout = panel.Definition.LayoutId;
                var (projection, selection) = await PrepareDesktopPanelAsync(session, panel, lifetime.Token);
                panel.Selection = selection;
                if (!PanelCurrent(panel)) return;
                if (panel.Definition.Contextual && !HasPanelContext(panel.Item, panel.Definition))
                {
                    RetireDesktopContext(panel);
                    return;
                }
                if (selection == null || projection == null)
                {
                    panel.Body.Content = PanelNotice("This view is already pinned or unavailable.");
                    return;
                }
                ObservePanelStage("selection");
                if (!selection.IsCurrent) throw new WidgetPresentationSessionException("pinned_input_stale", "The panel was replaced during activation.");
                var presenter = panel.Presenter = new WidgetViewPresenter
                {
                    Session = session,
                    NativePlayback = nativePlayback,
                    NativeAudioChanged = ReportNativeAudio
                };
                presenter.ApplyAppearance(Appearance, systemUi.AnimationsEnabled);
                presenter.SetAutomaticFocusEnabled(false);
                presenter.EnsureInteractionAsync = async (authority, token) =>
                {
                    if (authority.WidgetId != id || !PanelCurrent(panel) || !selection.IsCurrent) return false;
                    await transitions.WaitAsync(token);
                    try
                    {
                        if (!PanelCurrent(panel) || !selection.IsCurrent) return false;
                        await session.SetLifecycleAsync(session.GetTarget(id), WidgetLifecycleState.Interactive, token);
                        return PanelCurrent(panel) && selection.IsCurrent;
                    }
                    finally { transitions.Release(); }
                };
                presenter.Failed = e => PanelError(panel, e);
                // Selection can publish a newer view. Reuse the projection
                // only for the identical frame, and skip queued publications
                // already represented by this first paint.
                if (session.GetState(id) is { Failure: null, LastGood: { } active } current)
                {
                    if (!ReferenceEquals(active, projection.Frame))
                        projection = session.ResolvePinnedProjection(active, layout);
                    panel.Revision = current.PublicationRevision;
                }
                ApplyPanelProjection(panel, presenter, selection, projection);
            }
            finally { transitions.Release(); }
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception e) { PanelError(panel, e); }
    }

    private static TextBlock PanelNotice(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(14) };

    private void PanelError(DesktopPanel panel, Exception error)
    {
        if (!PanelCurrent(panel)) return;
        Diagnostics.FrontendFailureLog.Current.Write("dock-panel", error);
        panel.Body.Content = PanelNotice("This view isn’t available. Open the widget to continue.");
        CloseDesktopPanel(panel);
    }

    private void ApplyDesktopPanel(WidgetPresentationState state)
    {
        if (owner == null || desktopPanel is not { Presenter: { } presenter, Selection: { } selection } panel ||
            state.WidgetId != panel.Item.Id || !PanelCurrent(panel) || state.PublicationRevision <= panel.Revision) return;
        panel.Revision = state.PublicationRevision;
        if (state.Failure != null || !selection.IsCurrent ||
            panel.Definition.Contextual && !HasPanelContext(panel.Item, panel.Definition))
        {
            panel.Body.Content = PanelNotice("The widget changed. Open it to continue.");
            CloseDesktopPanel(panel);
            return;
        }
        try
        {
            if (state.LastGood is { } frame)
                ApplyPanelProjection(panel, presenter, selection, owner.Session.ResolvePinnedProjection(frame, panel.Definition.LayoutId));
        }
        catch (Exception e) { PanelError(panel, e); }
    }

    private void ApplyPanelProjection(DesktopPanel panel, WidgetViewPresenter presenter, WidgetPinnedSelection selection,
        WidgetPinnedProjection projection)
    {
        // Selection invalidates the widget. Never paint the gameplay body while
        // its dock variant is being prepared, or bind events across variants.
        if (selection.IsDockPanel && projection.Dock?.Active != true)
        {
            if (projection.Dock == null || ReferenceEquals(panel.Body.Content, presenter))
            {
                RetireDesktopContext(panel);
                return;
            }
            // An acknowledged selection is not a promise that a third-party
            // worker will publish. Never leave the loading surface there forever.
            if (panel.VariantDeadline == null)
            {
                var deadline = panel.VariantDeadline = DispatcherQueue.CreateTimer();
                deadline.Interval = TimeSpan.FromSeconds(5);
                deadline.IsRepeating = false;
                deadline.Tick += (_, _) =>
                {
                    if (PanelCurrent(panel) && panel.VariantDeadline == deadline)
                        PanelError(panel, new TimeoutException("The selected dock layout did not arrive."));
                };
                deadline.Start();
            }
            return;
        }
        panel.VariantDeadline?.Stop();
        panel.VariantDeadline = null;
        bool interactive = projection.SupportsOrdinaryInput && projection.Interaction == PinnedInteractionMode.Interactive;
        if (!interactive) presenter.SetPresentationInputEnabled(false);
        presenter.ApplyPinned(selection, projection);
        if (interactive) presenter.SetPresentationInputEnabled(true);
        if (ReferenceEquals(panel.Body.Content, presenter)) return;
        if (panel.Body is DesktopPanelBody body) body.Configure?.Invoke(projection.Dock);
        panel.Body.Content = presenter;
        ObservePanelStage("applied");
    }

    private void RetireDesktopContext(DesktopPanel panel)
    {
        if (desktopPanel != panel) return;
        panel.Body.Content = PanelNotice("This activity ended. Open the widget to start it again.");
        CloseDesktopPanel(panel);
    }

    private void CloseDesktopPanel(DesktopPanel panel)
    {
        if (desktopPanel != panel) return;
        panel.Closed = true;
        panel.VariantDeadline?.Stop();
        panel.VariantDeadline = null;
        desktopPanel = null;
        panel.Presenter?.SetPresentationInputEnabled(false);
        _ = TrackPanelReleaseAsync(panel);
    }

    // The popup disappears before the bridge finishes returning its widget
    // from Interactive to Visible or Background. Only commands for that widget
    // need to wait. The transitions gate serializes successive releases.
    private async Task TrackPanelReleaseAsync(DesktopPanel panel)
    {
        var id = panel.Item.Id;
        var release = ReleaseDesktopPanelAsync(panel);
        closingPanels[id] = release;
        try { await release; }
        finally
        {
            if (closingPanels.GetValueOrDefault(id) == release) closingPanels.Remove(id);
        }
    }

    private async Task ReleaseDesktopPanelAsync(DesktopPanel panel)
    {
        try
        {
            // Close may race the selection acknowledgement. Wait for its owner
            // before revoking, and always use the selection we actually obtained.
            await transitions.WaitAsync();
            try
            {
                var id = panel.Item.Id;
                if (panel.Presenter != null) await panel.Presenter.DisposeAsync();
                if (owner == null || retired || owner.Session.GetState(id)?.LastGood is not { } frame) return;
                if (panel.Selection is { IsCurrent: true } selection) await RevokePinSelectionAsync(selection, frame);
                if (SameSurfaceOwner(frame.Descriptor, panel.Item))
                    await owner.Session.SetLifecycleAsync(owner.Session.GetTarget(id), LifecycleFor(id), lifetime.Token);
            }
            finally { transitions.Release(); }
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception e) { Diagnostics.FrontendFailureLog.Current.Write("dock-panel-close", e); }
    }
}
