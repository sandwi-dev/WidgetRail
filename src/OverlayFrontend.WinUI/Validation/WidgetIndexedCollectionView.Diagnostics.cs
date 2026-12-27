using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Collections;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

public sealed partial class WidgetIndexedRowView
{
    internal bool HasCoverForValidation => presenter?.HasCoverForValidation == true;
}

internal sealed partial class WidgetIndexedCollectionView
{
    internal bool ParkPagingFocusForValidation() => ParkCollectionFocus();
    internal bool EnterRowForValidation(int index) => ParkCollectionFocus() && BeginEntry(index,null);
    internal int? FocusIndexForValidation => FocusedIndex();
    internal (int Index, string? Key, double Y, double Height)[] VisibleRowsForValidation() =>
        NativeViewport is { } scroll ? VisibleOccurrences(scroll)
            .Where(item => item.Slot.Value?.Lease.IsCurrent == true)
            .Select(item => (item.Slot.Index, item.Slot.Key, item.Bounds.Y, item.Bounds.Height)).ToArray() : [];
    internal object PerformanceStatistics()=>new
    {
        // Virtualization can retain an isolated first or focused item. A
        // min/max pair would count the entire intervening gap as realized.
        realized = containers.Where(c => c.Key.IsLoaded && c.Value.Slot.Index >= 0 &&
            c.Value.Slot.Value?.Lease.IsCurrent == true &&
            ReferenceEquals(view?.ContainerFromIndex(c.Value.Slot.Index),c.Key))
            .Select(c => c.Value.Slot.Index).Order().ToArray(),
        source?.Items.ResidentSlots,source?.Items.PeakResidentSlots,source?.Items.CompletedLoads,
        source?.Items.CancelledLoads,source?.Items.FailedLoads,source?.Items.LastLoadFailure,source?.Items.PendingReleases,
        source?.Items.FailedDemandCount, source?.Items.LastFailedRevision,
        containers=containers.Count,retiring=retiring.Count,
        cacheLength=view?.ItemsPanelRoot switch{ItemsWrapGrid grid=>grid.CacheLength,ItemsStackPanel stack=>stack.CacheLength,_=>(double?)null}
    };
    internal bool HasPendingNativeNavigation => pendingIndex is not null;
    internal bool PendingPlaybackForValidation => pendingActivation?.Playback != null;
    internal bool PendingToggleForValidation => pendingActivation?.SelectionEpoch != null;
    internal bool HasFailedRowForValidation => source?.Items.FailedDemandCount > 0 || containers.Values.Any(row => row.Slot.Failed);
    internal bool HasPendingContinuityForValidation => pendingContinuity is not null || continuityPanel is not null;
    internal IReadOnlyList<string>? PresentedOccurrenceKeysForValidation => source?.Declaration.IndexedOccurrenceKeys;
    internal long? PresentedQueryForValidation => source?.Declaration.IndexedCollection?.QueryGeneration;
    internal object? ItemsForValidation => source?.Items;
    internal int VisibleCoversForValidation => containers.Count(pair => pair.Key.IsLoaded &&
        pair.Value.LayoutOwner?.HasCoverForValidation == true);
    internal bool HasPendingWindowForValidation => pendingWindow is not null || windowPreparationRunning;
    internal bool HasCurrentPresentedRowsForValidation => containers.Any(pair => pair.Key.IsLoaded && pair.Value.Slot.Value?.Lease.IsCurrent == true);
    internal object ContinuityStateForValidation() => new
    {
        nativeMode=continuityPanel?.ItemsUpdatingScrollMode.ToString(),
        pendingContinuity?.Viewport, pendingContinuity?.Focus, pendingContinuity?.AwaitingFocusLayout,
        pendingContinuity?.FollowEnd, pendingContinuity?.Requested, pendingContinuity?.Offset,
        settled=source?.Items.DemandIsSettled,
        obsoleteContainers=containers.Count(pair=>pair.Key.IsLoaded && (pair.Value.Slot.Index<0 || !ReferenceEquals(view?.ContainerFromIndex(pair.Value.Slot.Index),pair.Key))),
        unresolved=containers.Where(pair=>pair.Key.IsLoaded && source?.Items.IsDemanded(pair.Value.Slot.Index)==true &&
                !pair.Value.Slot.Failed && (pair.Value.Slot.Value is not {Lease.IsCurrent:true} row || !HasCurrentRowLayout(pair.Key,row)))
            .Select(pair=>new { pair.Value.Slot.Index,pair.Value.Slot.Key,current=pair.Value.Slot.Value?.Lease.IsCurrent,
                height=pair.Key.ActualHeight, nativeIndex=view?.IndexFromContainer(pair.Key),
                currentContainer=ReferenceEquals(view?.ContainerFromIndex(pair.Value.Slot.Index),pair.Key),
                rendererLoaded=pair.Value.LayoutOwner?.IsLoaded, rendererHeight=pair.Value.LayoutOwner?.ActualHeight,
                layout=pair.Value.Slot.Value is {} row && HasCurrentRowLayout(pair.Key,row) }).ToArray()
    };
    internal IDisposable RetainItemForValidation(int index) => source!.Items.Retain(index);
    internal WidgetRail.WidgetProtocol.IndexedCollectionFocusTarget? PendingExactEntryForValidation=>entering?pendingEntry:null;
    internal object NavigationDiagnosticState()
    {
        var slot = navigationRetention?.Slot;
        var scroll = view is null ? null : FindNativeScroll(view);
        var native = pendingIndex is { } pending ? view?.ContainerFromIndex(pending) as Microsoft.UI.Xaml.Controls.Primitives.SelectorItem : null;
        var tracked = native is not null && containers.TryGetValue(native, out var binding) ? binding.Slot : null;
        return new { focusedIndex = FocusedIndex(), IsFocusParked, IsEntryPending,
            sourceIdentity = source is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(source),
            pendingIndex, entering, scrollOnly, navigationQueued, navigationNeedsScroll,navigationRequestExtent, CanReceiveInput,
            current = slot?.Value?.Lease.IsCurrent, key = slot?.Key, failed = slot?.Failed,
            targetLayoutCurrent = native is not null && slot?.Value is { } targetRow && HasCurrentRowLayout(native, targetRow),
            targetBounds = native is { IsLoaded: true } && scroll is not null ? LayoutBoundsInScroll(native,scroll) : (Windows.Foundation.Rect?)null,
            revealRequested,revealPendingOffset,
            targetLoaded = pendingIndex is { } index && view?.ContainerFromIndex(index) is FrameworkElement { IsLoaded: true },
            offset = scroll?.VerticalOffset, extent = scroll?.ScrollableHeight, viewport = scroll?.ViewportHeight,
            horizontalOffset = scroll?.HorizontalOffset, horizontalExtent = scroll?.ScrollableWidth, viewportWidth = scroll?.ViewportWidth,
            nativeLoaded = view?.IsLoaded, panel = view?.ItemsPanelRoot?.GetType().Name,
            nativeEnabled = native?.IsEnabled, nativeTabStop = native?.IsTabStop, nativeVisibility = native?.Visibility.ToString(),
            trackedIndex = tracked?.Index, sameSlot = ReferenceEquals(tracked, slot), trackedCurrent = tracked?.Value?.Lease.IsCurrent,
            containers = containers.Keys.Select(item => view?.IndexFromContainer(item)).ToArray() };
    }
    private static readonly bool CaptureEntryFocusStacks = Environment.GetCommandLineArgs().Any(argument =>
        argument.StartsWith("--indexed-entry-validation=", StringComparison.Ordinal));
    partial void TraceFocusDeparture(LosingFocusEventArgs args)
    {
        NavigationTrace?.Invoke($"losing-focus pending={pendingIndex} entering={entering} direction={args.Direction} input={args.InputDevice} old={Describe(args.OldFocusedElement)} enabled={(args.OldFocusedElement as Control)?.IsEnabled} new={Describe(args.NewFocusedElement)}");
        if (CaptureEntryFocusStacks && NavigationTrace is not null && Id(args.NewFocusedElement).EndsWith(".Item.0", StringComparison.Ordinal))
            NavigationTrace("focus-zero-stack " + Environment.StackTrace);
    }
    private string Describe(DependencyObject? element)
    {
        if (element is not Microsoft.UI.Xaml.Controls.Primitives.SelectorItem item) return Id(element);
        var known = containers.TryGetValue(item, out var data);
        return $"{Id(item)} native={view?.IndexFromContainer(item)} tracked={(known ? data.Slot.Index : -1)} currentOwner={(known ? source?.Items.IndexOf(data.Slot) : -1)} object={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item)}";
    }
    private static string Id(DependencyObject? element) => element is null ? "null" : AutomationProperties.GetAutomationId(element);
    internal Action<string>? NavigationTrace { get; set; }
    partial void TraceHeldSelection(string phase)=>NavigationTrace?.Invoke("held-selection "+phase);
    partial void TraceNavigationRealization(int index,double previousExtent,double currentExtent)=>
        NavigationTrace?.Invoke($"realization-retarget index={index} previousExtent={previousExtent} currentExtent={currentExtent}");
    internal Action<WidgetRail.WidgetProtocol.IndexedCollectionBoundary>? BoundaryTraceForValidation { get; set; }
    internal string PrimaryInputForValidation { get; set; } = "not-routed";
    partial void TracePrimaryInput(WidgetRail.WidgetProtocol.ControllerButton button,
        WidgetRail.WidgetProtocol.ControllerEventPhase phase, string stage, WidgetRail.WidgetSdk.WidgetOperationAdmission? admission)
    {
        if (button == WidgetRail.WidgetProtocol.ControllerButton.A && phase == WidgetRail.WidgetProtocol.ControllerEventPhase.Pressed)
            PrimaryInputForValidation = admission?.ToString() ?? stage;
    }

    internal string GuideRowStateForValidation()
    {
        var index=FocusedIndex();
        var row=index is { } i && source is not null && source.Items[i] is IndexedItem<WidgetIndexedRow> slot ? slot.Value : null;
        return $"index={index}, canInput={CanReceiveInput}, active={presentationActive}, input={inputActive}, enabled={view?.IsEnabled}, " +
            $"lease={row?.Lease.IsCurrent}, demanded={source?.Items.IsDemanded(index??-1)}, failed={source?.Items.FailedLoads}, " +
            $"loads={source?.Items.CompletedLoads}, settled={source?.Items.DemandIsSettled}, anchor={view?.ContainerFromIndex(index??-1) is FrameworkElement {IsLoaded:true}}";
    }
    partial void TraceBoundaryDemand(WidgetRail.WidgetProtocol.IndexedCollectionBoundary direction)
    {
        BoundaryTraceForValidation?.Invoke(direction);
        if(NavigationTrace is null || observedScroll is not {} scroll)return;
        var visible=VisibleOccurrences(scroll);
        NavigationTrace($"boundary direction={direction} query={source?.Declaration.IndexedCollection?.QueryGeneration} count={source?.Items.Count} offset={scroll.VerticalOffset} maximum={scroll.ScrollableHeight} viewport={scroll.ViewportHeight} visible={string.Join(",",visible.Select(item=>item.Slot.Index))} pendingIndex={pendingIndex} continuity={pendingContinuity is not null}");
    }
    partial void TraceViewportRestore(int index, double current, double position, double size, double desiredPosition, double desired, double? pendingOffset, bool? accepted) =>
        NavigationTrace?.Invoke($"viewport index={index} current={current} position={position} size={size} targetPosition={desiredPosition} desired={desired} pending={pendingOffset} accepted={accepted}");
    partial void TraceViewportReady(int index, double offset, double position, double size, double extent, double desiredPosition) =>
        NavigationTrace?.Invoke($"viewport-ready index={index} offset={offset} position={position} size={size} extent={extent} targetPosition={desiredPosition} rowLayout=True");
    partial void TraceEntry(string outcome, long? requestId, int? index)
    {
        if (requestId.HasValue)
            NavigationTrace?.Invoke($"entry {outcome} request={requestId} index={index}");
    }

    partial void TraceNavigation(string phase, int index, WidgetIndexedRow row, Control target) =>
        NavigationTrace?.Invoke($"{phase} index={index} entry={pendingEntry?.Index} entering={entering} nativeEnabled={target.IsEnabled} rowDisabled={row.Item.Root.IsDisabled} rowBusy={row.Item.Root.IsBusy} current={row.Lease.IsCurrent}");
    partial void TraceContinuity(string phase, IndexedViewportMemento? viewport)
    {
        if (NavigationTrace is null) return;
        var scroll = view is null ? null : FindNativeScroll(view);
        var container = viewport is null ? null : view?.ContainerFromIndex(viewport.Index) as FrameworkElement;
        var position = container is not null && scroll is not null ? container.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y : (double?)null;
        NavigationTrace($"continuity {phase} index={viewport?.Index} key={viewport?.Key} expected={viewport?.LeadingPosition} actual={position} scroll={scroll?.VerticalOffset} pendingOffset={pendingContinuity?.Offset} pendingFocus={pendingContinuity?.Focus?.Index} loaded={container?.IsLoaded}");
    }
}
