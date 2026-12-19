using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Previews;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Includes the active widget. Native controls are retained, not worker leases
    // or background artwork/capture demand. Eviction is deliberately bounded.
    private const int RetainedSurfaceLimit = 3;
    private readonly Dictionary<string, RetainedWidgetSurface> retainedSurfaces = new(StringComparer.Ordinal);
    private readonly WidgetStateHistory<WidgetPresentationMemento> presentationMemory = new();
    private long memoryRestoreCount;
    private long surfaceUse;

    private sealed class RetainedWidgetSurface(BridgeWidgetDescriptor descriptor,
        WidgetViewPresenter presenter, WindowPreviewRenderer? previews)
    {
        internal BridgeWidgetDescriptor Descriptor { get; set; } = descriptor;
        internal WidgetViewPresenter Presenter { get; } = presenter;
        internal WindowPreviewRenderer? Previews { get; } = previews;
        internal long LastUse { get; set; }
        internal WidgetPresentationFrame? Frame { get; set; }
        internal WidgetRail.WidgetSdk.WidgetLifecycleState? PresentedLifecycle { get; set; }
        internal bool RestoreMemoryOnFirstApply { get; set; } = true;
    }

    private static bool SameSurfaceOwner(BridgeWidgetDescriptor first, BridgeWidgetDescriptor second) =>
        StateOwner(first) == StateOwner(second);

    private async Task SuspendWidgetSurfaceAsync()
    {
        if (surface is null) return;
        if (surface.IsPresentationActive && surface.IsLoaded && surface.Visibility == Visibility.Visible &&
            activeWidget is { } id && retainedSurfaces.TryGetValue(id, out var retained) &&
            ReferenceEquals(surface, retained.Presenter) && surface.CapturePresentationState() is { } memory)
            presentationMemory.Remember(StateOwner(retained.Descriptor), memory);
        surface.SetAutomaticFocusEnabled(false);
        previewRenderer?.SetVisible(false);
        await surface.SetPresentationActiveAsync(false);
        // The HWND owns overlay visibility. Keeping its selected native tree
        // parented/visible preserves XAML focus while all demand and input are
        // suspended. Collapsing it sends focus to the tray before the next show.
    }

    private async Task<RetainedWidgetSurface> PrepareWidgetSurfaceAsync(string id, CancellationToken cancellationToken, bool replaceDisplayed = false)
    {
        var descriptor = owner!.Session.GetTarget(id).Descriptor;
        retainedSurfaces.TryGetValue(id, out var retained);
        if (replaceDisplayed && ReferenceEquals(surface, retained?.Presenter)) retained = null;
        if (retained is not null && !SameSurfaceOwner(retained.Descriptor, descriptor))
        {
            if (!ReferenceEquals(surface, retained.Presenter)) await RetireWidgetSurfaceAsync(id);
            retained = null; // Keep the displayed incarnation until the replacement commits.
        }
        if (retained is null)
        {
            // A replacement for the displayed ID is a second native tree until
            // commit, even though both incarnations share one dictionary key.
            while (retainedSurfaces.Count >= RetainedSurfaceLimit)
            {
                var oldest = retainedSurfaces.Where(pair => !ReferenceEquals(pair.Value.Presenter, surface))
                    .MinBy(pair => pair.Value.LastUse);
                await RetireWidgetSurfaceAsync(oldest.Key, forgetMemory: false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var previews = CreatePreviewRenderer();
            var presenter = new WidgetViewPresenter
            {
                ArtworkReady = uri =>
                {
                    if (reportedActivities.TryGetValue(id, out var current) &&
                        current.Activity.Icon is { } icon && icon.ImageNode() is { } image && (image.ImageSource == uri || image.ArtworkHandle == uri)) QueueWidgetStatusRefresh();
                },
                NativeAudioChanged = ReportNativeAudio, NativePlayback = nativePlayback, Session = owner.Session, MediaOwner = mediaOwner, BrowserOwner = browserOwner, WindowPreviews = previews,
                DispatchActionAsync = InvokeAsync, EnsureInteractionAsync = EnsureInteractionAsync,
                Visibility = Visibility.Collapsed,
            };
            ConfigureFocusTrace(presenter, id);
            ConfigureDevelopmentInspection(presenter);
            presenter.Failed = error =>
            {
                if (ReferenceEquals(surface, presenter)) ReportFailure(error);
                else System.Diagnostics.Trace.WriteLine("Preparing WinUI widget: " + error.GetType().Name);
            };
            presenter.ControllerGuideChanged += () => { if (ReferenceEquals(surface, presenter)) UpdateTrayHelp(); };
            presenter.SetAutomaticFocusEnabled(false);
            presenter.SetPresentationInputEnabled(false);
            await presenter.SetPresentationActiveAsync(false);
            retained = new(descriptor, presenter, previews);
            // A replacement incarnation occupies the preparation slot until commit.
            if (!retainedSurfaces.ContainsKey(id)) retainedSurfaces.Add(id, retained);
            WidgetSurfaces.Children.Add(presenter);
        }
        retained.LastUse = ++surfaceUse;
        retained.Presenter.SetAutomaticFocusEnabled(false);
        retained.Presenter.SetPresentationInputEnabled(false);
        retained.Presenter.ApplyAppearance(Appearance, systemUi.AnimationsEnabled);
        return retained;
    }

    private void ApplyWidgetSurfaceFrame(WidgetPresentationFrame next)
    {
        if (surface is null || activeWidget is not { } id || !retainedSurfaces.TryGetValue(id, out var retained)) return;
        ApplyWidgetSurfaceFrame(retained, next);
    }

    private async Task EstablishWidgetPresentationAsync(RetainedWidgetSurface retained,
        WidgetRail.WidgetSdk.WidgetLifecycleState lifecycle, CancellationToken cancellationToken)
    {
        var next = await owner!.Session.EstablishPresentationAsync(owner.Session.GetTarget(retained.Descriptor.Id), lifecycle, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ApplyWidgetSurfaceFrame(retained, next);
        retained.PresentedLifecycle = lifecycle;
    }

    private void ApplyWidgetSurfaceFrame(RetainedWidgetSurface retained, WidgetPresentationFrame next)
    {
        retained.Presenter.Apply(next, () =>
        {
            if (!ReferenceEquals(surface, retained.Presenter) || switching) return true;
            var previous = new SurfaceExtent(WidgetSurface.Width, WidgetSurface.Height);
            var hints = next.Snapshot.Surface;
            var resolveSize = SurfaceHints != hints || hints?.WidthMode == WidgetSurfaceAxisMode.Content ||
                hints?.HeightMode == WidgetSurfaceAxisMode.Content;
            UpdateSurfaceHints(hints);
            if (resolveSize && shellViewport.Width > 0 && shellViewport.Height > 0) ConfigureProductionViewport(shellViewport);
            // Compare resolved extents, not hints: viewport constraints can make
            // different preferred sizes resolve to the same on-screen size.
            return previous == new SurfaceExtent(WidgetSurface.Width, WidgetSurface.Height) &&
                retained.Presenter.WidgetResizeCompletion is not { IsCompleted: false };
        });
        retained.Frame = next;
        var id = next.Descriptor.Id;
        if (!SameSurfaceOwner(retained.Descriptor, next.Descriptor)) presentationMemory.Remove(id);
        retained.Descriptor = next.Descriptor;
        if (!retained.RestoreMemoryOnFirstApply) return;
        retained.RestoreMemoryOnFirstApply = false;
        if (presentationMemory.TryGet(StateOwner(next.Descriptor), out var memory))
        {
            if (retained.Presenter.RestorePresentationState(memory!)) ++memoryRestoreCount;
            else presentationMemory.Remove(id);
        }
    }

    private static WidgetStateOwner StateOwner(BridgeWidgetDescriptor descriptor) => new(descriptor.Id,
        descriptor.InstanceId, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, descriptor.PackageContentDigest);

    partial void ConfigureFocusTrace(WidgetViewPresenter presenter, string widgetId);

    private void ReconcilePresentationMemory(WidgetPresentationCatalog catalog) =>
        presentationMemory.Reconcile(catalog.Widgets.Select(StateOwner), catalog.IsComplete);

    private async Task RetireWidgetSurfaceAsync(string id, bool forgetMemory = true)
    {
        if (forgetMemory) presentationMemory.Remove(id);
        if (!retainedSurfaces.Remove(id, out var retained)) return;
        await DisposeRetainedSurfaceAsync(retained);
    }

    private async Task DisposeRetainedSurfaceAsync(RetainedWidgetSurface retained)
    {
        retained.Presenter.SetAutomaticFocusEnabled(false);
        retained.Presenter.SetPresentationInputEnabled(false);
        retained.Previews?.SetVisible(false);
        WidgetSurfaces.Children.Remove(retained.Presenter);
        if (ReferenceEquals(surface, retained.Presenter)) { surface = null; previewRenderer = null; }
        try { await retained.Presenter.DisposeAsync(); }
        finally { if (retained.Previews is not null) await retained.Previews.DisposeAsync(); }
    }

    private async Task DisposeWidgetSurfacesAsync()
    {
        // Attempt every retirement even if one optional resource fails to drain.
        List<Exception>? errors = null;
        foreach (var id in retainedSurfaces.Keys.ToArray())
        {
            try { await RetireWidgetSurfaceAsync(id); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        presentationMemory.Clear();
        if (errors is not null) throw new AggregateException(errors);
    }
}
