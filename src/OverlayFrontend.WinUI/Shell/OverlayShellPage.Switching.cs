using System.Diagnostics;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private RetainedWidgetSurface? preparingSurface;
    private CancellationTokenSource? switchCancellation;
    private (long Selection, Exception Error)? preparationFailure;
    private readonly PlatformInputDiagnostics? switchDiagnostics;

    private async Task<bool> SelectAsync(string id, bool enterWidget = true, bool preserveIntent = false,
        Func<WidgetPresentationFrame, CancellationToken, Task>? beforeReveal = null, CancellationToken selectionCancellation = default,
        bool retainIntentSource = false, bool homeFallbackAvailable = false, bool overlayReopen = false)
    {
        if (retired || owner is null) return false;
        if (BridgeDisconnected) { ShowBridgeRecovery(); return false; }
        // Commit the reveal with this selection, never on a wheel preview.
        var enteringFromRadial = enterWidget && RadialOpen;
        var reopeningRun = overlayReopen && !enterWidget && id == activeWidget ? surface?.CurrentBinding?.Frame.Authority.WorkerRun : null;
        if (id != activeWidget) cataloguePreviewCancellation?.Cancel();
        if (enterWidget || id != activeWidget) CloseUtilityPanel();
        if (!preserveIntent) intentCancellation?.Cancel();
        // Closing focused switcher chrome can synchronously give XAML focus to
        // the preview's first control. Capture/revoke before that happens so a
        // native fallback cannot replace the widget's remembered user target.
        StopDesktopReveal();
        switching = true;
        surface?.SetPresentationInputEnabled(false);
        surface?.SetAutomaticFocusEnabled(false);
        ResetTrayInteraction();
        ClearTrayFocus();
        interactionAdmission.Invalidate();
        switchCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, selectionCancellation);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        switchCancellation = cancellation;
        var token = cancellation.Token;
        var started = Stopwatch.GetTimestamp();
        var inputPublished = false;
        requestedWidget = id;
        var version = ++selectionVersion;
        BeginOpening(version, id, overlayReopen);
        preparationFailure = null;
        interactive = enterWidget;
        UpdateTrayHelp();
        surface?.ResetPressedStyles();
        surface?.DismissTransientControl();
        ReconcileMediaHostState();
        Mark("requested");
        try
        {
            await transitions.WaitAsync(token);
            string? deferredSourceLifecycle = null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (!visible) return false;
                // Reopening the same widget can already activate it in TryBackgroundAsync.
                // Only the profile reader depends on the bridge accepting this opening's
                // target. Never cancel the shared exchange when a selection is superseded.
                if (id == ControllerMapperId && mappingPublication is { } publication)
                {
                    var result = await publication.WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (result is null || publication != mappingPublication)
                        throw new InvalidOperationException("Could not confirm the current app. Reopen Controller Mapper.");
                }
                var previousId = activeWidget;
                var previous = previousId is not null && retainedSurfaces.TryGetValue(previousId, out var displayed) ? displayed : null;
                if (previous is not null && previous.Presenter.CapturePresentationState() is { } memory)
                    presentationMemory.Remember(StateOwner(previous.Descriptor), memory);
                // The outgoing tree remains drawable, including live regions, but
                // neither it nor the incoming tree may dispatch input during preparation.
                if (previousId is not null)
                {
                    // An already-admitted intent still needs its exact source
                    // declaration during commit. Native input was revoked above;
                    // defer source lifecycle retirement until that bounded handoff
                    // finishes, rather than exempting stale leases from checks.
                    if (beforeReveal is not null && retainIntentSource) deferredSourceLifecycle = previousId;
                    else await TryBackgroundAsync(previousId);
                }
                token.ThrowIfCancellationRequested();
                if (owner.Session.GetTarget(id).Descriptor is { IsStopped: true } stopped)
                {
                    if (homeFallbackAvailable) return false;
                    await PresentStoppedWidgetAsync(stopped);
                    switching = false;
                    inputPublished = true;
                    PublishInputOwnership();
                    Mark("stopped");
                    return false;
                }
                // Keep a resumed game card drawable through a worker replacement. The
                // new worker must own its own tree and all input is still revoked.
                var returnPaint = overlayReopen && previousId == id ? previous?.Presenter.CaptureForegroundReturn() : null;
                WidgetPresentationFrame? resumed = null;
                var requestedLifecycle = interactive && foreground && !PinnedInteractionRequested
                    ? WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive : LifecycleFor(id);
                if (returnPaint is not null)
                    resumed = await owner.Session.EstablishPresentationAsync(owner.Session.GetTarget(id), requestedLifecycle, token);
                bool replace = resumed is not null && SameSurfaceOwner(previous!.Descriptor, resumed.Descriptor) &&
                    resumed.Authority.WorkerRun != previous.Frame!.Authority.WorkerRun;
                if (returnPaint is not null) Mark(replace ? "staging-cold-return" : "reusing-warm-return");
                var incoming = await PrepareWidgetSurfaceAsync(id, token, replaceDisplayed: replace);
                if (replace) incoming.Presenter.PrepareForegroundReturn(returnPaint);
                preparingSurface = incoming;
                try
                {
                    Mark("preparing");
                    // Prepare the declaration for the destination input mode.
                    // Host input remains revoked until commit; preparing as
                    // Visible first exposes disabled preview rows to entry focus.
                    var preparedLifecycle = interactive && foreground && !PinnedInteractionRequested
                        ? WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive : LifecycleFor(id);
                    if (resumed is not null && requestedLifecycle == preparedLifecycle)
                    {
                        // A publication can arrive while establishment is in flight.
                        var latest = owner.Session.GetState(id)?.LastGood;
                        ApplyWidgetSurfaceFrame(incoming, latest is not null && latest.Authority.WorkerRun == resumed.Authority.WorkerRun &&
                            SameSurfaceOwner(latest.Descriptor, resumed.Descriptor) && latest.Authority.SnapshotSequence > resumed.Authority.SnapshotSequence
                            ? latest : resumed);
                        incoming.PresentedLifecycle = preparedLifecycle;
                    }
                    else await EstablishWidgetPresentationAsync(incoming, preparedLifecycle, token);
                    if (reopeningRun is not null && incoming.Frame?.Authority.WorkerRun is { } currentRun &&
                        currentRun != reopeningRun && visible && version == selectionVersion &&
                        !RadialOpen && utilityPanel is null && !PinnedInteractionRequested && !PinnedAdjustmentActive &&
                        !HostChoiceActive && !LocalInstallActive && !SystemFilePickerOpen && !IntroductionRunning && !IsMediaFullscreen)
                    {
                        // A cold reopen enters the restarted widget even if the
                        // rail owned its previous run. The admission below still
                        // requires foreground and the new worker's declaration.
                        interactive = true;
                    }
                    if (beforeReveal is not null)
                    {
                        // A navigation intent is accepted while the incoming
                        // presenter is still hidden. Reveal its destination or
                        // loading state, rather than flashing its default home.
                        await beforeReveal(incoming.Frame!, token);
                        token.ThrowIfCancellationRequested();
                        if (deferredSourceLifecycle is { } sourceId)
                        {
                            await TryBackgroundAsync(sourceId);
                            deferredSourceLifecycle = null;
                        }
                        await EstablishWidgetPresentationAsync(incoming, preparedLifecycle, token);
                    }
                    SizePreparingSurface(incoming);
                    incoming.Presenter.Opacity = ReferenceEquals(surface, incoming.Presenter) ? 1 : 0;
                    incoming.Presenter.Visibility = Visibility.Visible;
                    await incoming.Presenter.SetPresentationActiveAsync(true);
                    // Admission must already be acknowledged before exposing an
                    // interactive page. Outgoing cleanup remains serialized and
                    // awaited, but is not part of the incoming input lifetime.
                    await interactionAdmission.EstablishSerializedAsync(
                        InteractionOwner(incoming.Presenter, incoming.Frame!.Authority),
                        () => version == selectionVersion && !retired && visible && foreground && interactive &&
                            !PinnedInteractionRequested && !RadialOpen,
                        async cancellationToken =>
                        {
                            if (preparedLifecycle == WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive) return;
                            // A lifecycle acknowledgement does not publish its UI.
                            // Restore focus only against the Interactive declaration;
                            // Visible-state rows may still be disabled in the preview.
                            await EstablishWidgetPresentationAsync(incoming, WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive, cancellationToken);
                        }, token);
                    // Lifecycle callbacks can publish a newer declaration. Its
                    // final native layout must still precede visible publication.
                    await WidgetPresentationReadiness.WaitAsync(incoming.Presenter, token, replace ? returnPaint : null);
                    token.ThrowIfCancellationRequested();
                    Mark("layout-ready");
                    // No await inside this publication: identity, extent, background,
                    // native content and authority change in one dispatcher operation.
                    var previousSize = previous?.Presenter.PresentedWidgetSize;
                    previous?.Presenter.SettleWidgetResize();
                    // Freeze loading chrome in its presented position before
                    // the incoming extent changes. Its fade does not gate input.
                    var fromDesktop = awaitingDesktopSurface;
                    openingIndicator?.Complete(version, quickDismiss: fromDesktop);
                    CommitPreparedSurface(incoming);
                    awaitingDesktopSurface = false;
                    if (!fromDesktop && previousId != id && previousSize is { X: > 0, Y: > 0 } extent)
                        incoming.Presenter.ResizeWidgetContent(extent, WidgetSurface);
                    Mark("committed");
                    ShowPresentationStatus(incoming.Descriptor.Name);
                    if (fromDesktop && !RecoveryVisible) _ = RevealDesktopSurfaceAsync();
                    var slot = RailRepresentative(id);
                    Tray.SelectedItem = slot;
                    if (enteringFromRadial && slot != null) RevealDockSlot(slot);
                    if (dock.FolderFor(id) is { } folder) lastFolderItem[folder.Name] = id;
                    preferences = preferences with { LastWidget = id, ReopenWidget = true };
                    Task outgoingSuspension = Task.CompletedTask;
                    if (previous is not null && !ReferenceEquals(previous, incoming))
                    {
                        previous.Previews?.SetVisible(false);
                        previous.Presenter.Visibility = Visibility.Collapsed;
                        // Revoke the old tree while native focus fallback still
                        // observes a switch; only the asynchronous drain remains.
                        outgoingSuspension = previous.Presenter.SetPresentationActiveAsync(false);
                    }
                    preparingSurface = null;
                    switching = false;
                    inputPublished = true;
                    PublishInputOwnership();
                    if (replace && MainFocusEnabled)
                        incoming.Presenter.RestoreRetainedFocusPresentation(requireVisible: true);
                    Mark("input-ready");
                    if (previous is not null && !ReferenceEquals(previous, incoming))
                    {
                        await outgoingSuspension;
                        if (previousId == id) await DisposeRetainedSurfaceAsync(previous);
                        else await TryBackgroundAsync(previousId!);
                    }
                }
                finally
                {
                    preparingSurface = null;
                    if (!ReferenceEquals(surface, incoming.Presenter))
                    {
                        incoming.Presenter.Visibility = Visibility.Collapsed;
                        incoming.Presenter.Opacity = 1;
                        await incoming.Presenter.SetPresentationActiveAsync(false);
                        if (!retainedSurfaces.TryGetValue(id, out var cached) || !ReferenceEquals(cached, incoming))
                            await DisposeRetainedSurfaceAsync(incoming);
                        await TryBackgroundAsync(id);
                    }
                }
            }
            finally
            {
                // Failure, cancellation, stopped targets and supersession must
                // not leave the old source lifecycle admitted. This runs while
                // the same selection still owns the serialized transition lane.
                try { if (deferredSourceLifecycle is { } sourceId) await TryBackgroundAsync(sourceId); }
                finally { transitions.Release(); }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Mark(retired || !visible ? "hidden-or-retired" : version != selectionVersion ? "superseded" :
                preparationFailure is { } failed && failed.Selection == version ? "failed" :
                selectionCancellation.IsCancellationRequested ? "cancelled" : "timed-out");
            if (!retired && visible && version == selectionVersion)
            {
                if (preparationFailure is { } failure && failure.Selection == version) ReportSelectionFailure(failure.Error);
                else if (!selectionCancellation.IsCancellationRequested && !homeFallbackAvailable)
                    ShowRecovery("The widget is taking too long to open. Try again.", true);
            }
        }
        catch (Exception error)
        {
            Mark("failed");
            if (version == selectionVersion) ReportSelectionFailure(error);
        }
        finally
        {
            if (ReferenceEquals(switchCancellation, cancellation)) switchCancellation = null;
            if (version == selectionVersion)
            {
                openingIndicator?.Complete(version);
                switching = false;
                // Cleanup completion cannot re-enter or reset a page the user
                // has already started navigating (or deliberately left).
                if (!inputPublished) PublishInputOwnership();
                ReconcilePreviewVisibility();
                ReconcileMediaHostState();
                if (!retired && activeWidget == requestedWidget && owner?.Session.GetState(id) is { } latest) ApplyState(latest);
                UpdateDiagnostics();
                if (!retired) _ = ReconcileLifecycleAsync(restore: false);
            }
        }
        return inputPublished;

        void ReportSelectionFailure(Exception error)
        {
            if (homeFallbackAvailable) Diagnostics.FrontendFailureLog.Current.Write("home-widget", error);
            else ReportFailure(error);
        }
        void PublishInputOwnership()
        {
            surface?.SetPresentationInputEnabled(visible && activeWidget == requestedWidget);
            surface?.SetAutomaticFocusEnabled(MainFocusEnabled && activeWidget == requestedWidget);
            if (MainFocusEnabled && activeWidget == requestedWidget) surface?.Enter(restoreNativeFocus: true);
            else if (visible && !interactive && activeWidget == requestedWidget) FocusTray();
            ReconcileMediaHostState();
            UpdateTrayHelp();
        }
        void Mark(string phase)
        {
            if (version == selectionVersion)
                Diagnostics.FrontendFailureLog.Current.SetContext(
                    $"phase={phase} selection={version} active={activeWidget} requested={id}");
            switchDiagnostics?.Write(new System.Text.Json.Nodes.JsonObject
            {
                ["phase"] = phase, ["version"] = version, ["requested"] = id, ["displayed"] = activeWidget,
                ["elapsedMilliseconds"] = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                ["monotonicTimestamp"] = Stopwatch.GetTimestamp(),
            }.ToJsonString());
        }
    }

    private void CommitPreparedSurface(RetainedWidgetSurface incoming)
    {
        var next = incoming.Frame!;
        ObserveCommittedNavigation(incoming.Descriptor.Id, next.Snapshot.ActiveInputScopeId);
        surface = incoming.Presenter;
        previewRenderer = incoming.Previews;
        activeWidget = incoming.Descriptor.Id;
        retainedSurfaces[activeWidget] = incoming;
        publication = 0;
        surface.Opacity = 1;
        UpdateSurfaceHints(next.Snapshot.Surface);
        if (shellViewport.Width > 0) ConfigureProductionViewport(shellViewport);
        ReconcilePreviewVisibility();
        ReconcileMediaHostState();
    }

    partial void ObserveCommittedNavigation(string widgetId, string? scopeId);

    private void SizePreparingSurface(RetainedWidgetSurface incoming)
    {
        if (incoming.Frame is null || shellViewport.Width <= 0) return;
        var zoom = Appearance.InterfaceScale;
        var bands = ProductionShellGeometry.Bands(Math.Max(1, shellViewport.Height - 38 / zoom));
        var available = new SurfaceExtent(Math.Max(1, shellViewport.Width - 48 / zoom), bands.ContentHeight);
        var presenter = incoming.Presenter;
        var extent = OverlaySurfaceSizing.Resolve(incoming.Frame.Snapshot.Surface, available, new(0, 0), Appearance.TextScale,
            constraint =>
            {
                var measured = presenter.MeasureSurfaceContent(new(constraint.Width, constraint.Height), incoming.Frame.Snapshot.Surface);
                return new(measured.Width, measured.Height);
            });
        ConfigurePresenterExtent(presenter, extent);
    }

    private void ConfigurePresenterExtent(WidgetViewPresenter presenter, SurfaceExtent extent)
    {
        presenter.SetSurfaceCornerRadius(OverlaySurfacePaint.CornerRadius(ShellPalette));
        presenter.Width = extent.Width;
        presenter.Height = extent.Height;
        presenter.VerticalAlignment = ContentAnchor;
        presenter.HorizontalAlignment = Appearance.OverlayPosition switch
        {
            OverlayPosition.BottomLeft => HorizontalAlignment.Left,
            OverlayPosition.BottomRight => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };
    }
}
