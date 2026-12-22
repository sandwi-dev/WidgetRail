using PresentationSession = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.OverlayFrontend.WinUI.Motion;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed record WidgetElementIdentity(string Scope, string Id, ViewNodeKind Kind, string ItemPath);
internal sealed record WidgetActionRequest(WidgetPresentationFrame Displayed, WidgetActionEvent Action)
{
    internal WidgetPresentationAuthority Authority => Displayed.Authority;
    internal WidgetPinnedSelection? PinnedSelection { get; init; }
    internal WidgetPinnedProjection? PinnedProjection { get; init; }
    internal WidgetPresentationIndexedLease? IndexedLease { get; init; }
    internal string? IndexedItemKey { get; init; }
    internal bool IsPreviewIntent { get; init; }
}

/// <summary>
/// Trusted declaration-to-control adapter. WinUI owns all layout, focus traversal,
/// control behavior and painting. This adapter retains controls by semantic identity
/// and reconciles declaration membership; it contains no geometry or frame scheduler.
/// </summary>
internal sealed partial class WidgetViewPresenter : ContentControl, IAsyncDisposable
{
    private sealed record Declaration(ViewNode Node, WidgetElementIdentity Identity, string? ParentId);
    private sealed record Binding(WidgetElementIdentity Identity, FrameworkElement Element, Panel? Children, object Token,
        WidgetMotionHost? MotionHost = null)
    { internal FrameworkElement LayoutElement => MotionHost ?? Element; }
    private Dictionary<string, Declaration> declarations = new(StringComparer.Ordinal);
    private Dictionary<string, Binding> bindings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WidgetElementIdentity> remembered = new(StringComparer.Ordinal);
    private WidgetPresentationFrame? frame;
    private WidgetPresentationBinding? presentation;
    private ViewSnapshot? effectiveView => presentation?.View;
    private string activeScope => presentation?.Scope ?? string.Empty;
    private bool CanDispatchAction => presentationInputEnabled && (IndexedActionDispatch is not null || (presentation?.Selection is not null ? Session is not null : DispatchActionAsync is not null));
    private bool applying;
    internal bool IsApplyingPresentation => applying;
    private bool needsEntry;
    private bool focusQueued;
    private bool restoreNativeFocus;
    private bool automaticFocusEnabled = true;
    private sealed record NativeFocusRestore(Binding Target, DependencyObject? NativeFallback);
    private NativeFocusRestore? pendingRestore;
    private long actionSequence;
    private readonly bool presentationOnly;
    private readonly double nativeBaseFontSize;
    public PresentationSession? Session { get; set; }
    internal Previews.WindowPreviewRenderer? WindowPreviews { get; set; }
    public Func<WidgetActionRequest, Task>? DispatchActionAsync { get; set; }
    public Func<WidgetPresentationAuthority, CancellationToken, Task<bool>>? EnsureInteractionAsync { get; set; }
    internal bool IsInteractionCurrent(WidgetPresentationAuthority authority) => presentationInputEnabled && presentationActive && !disposed && !applying &&
        !presentationOnly && frame is not null && SameOwner(authority, frame.Authority) &&
        presentation?.IsCurrent == true && (presentation.Selection is not null || authority.ActiveInputScopeId == activeScope);
    private Task<bool> AdmitInteractionAsync(WidgetPresentationAuthority authority, CancellationToken cancellationToken = default) =>
        !presentationActive || !presentationInputEnabled ? Task.FromResult(false) :
        EnsureInteractionAsync?.Invoke(authority, cancellationToken) ?? Task.FromResult(IsInteractionCurrent(authority));

    /// <summary>Explicit page/window entry. Ordinary data updates do not call this.</summary>
    public void Enter(bool restoreNativeFocus = false)
    {
        TraceFocus("entry-request");
        this.restoreNativeFocus |= restoreNativeFocus;
        needsEntry = needsEntry || FocusedBinding() is not { } focused || !Navigable(focused) ||
            focused.Element is WidgetIndexedCollectionView { IsFocusParked: true, IsEntryPending: false } ||
            RememberedBinding() is { } preferred && !ReferenceEquals(preferred, focused);
        CaptureEntryOwnership(replace: true);
        // A pin can already have foreground and an attached decoder when
        // controller routing starts. Waiting for a low-priority callback here
        // loses the first transport press. Keep ordinary entry ownership and
        // layout recovery, and never redirect an existing focus choice.
        if (restoreNativeFocus && needsEntry && presentationInputEnabled && !presentationOnly &&
            presentation?.Selection != null && XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) == null &&
            ReadyPlaybackEntry(EntryTarget()))
            RestoreFocus();
        QueueEntryFocus();
    }

    private bool ReadyPlaybackEntry(Binding? entry)
    {
        if (entry?.Element is Media.MediaPlayerView media)
            return media.IsLoaded && media.HasNativeTrack && media.AcceptsPlaybackInput;
        return entry?.Element is Button { IsLoaded: true, IsEnabled: true } &&
            declarations[entry.Identity.Id].Node.PlaybackBinding is { Role: NativeMediaRole.PlayPause } control &&
            bindings.GetValueOrDefault(control.PlayerId)?.Element is Media.MediaPlayerView
                { IsLoaded: true, HasNativeTrack: true, AcceptsPlaybackInput: true };
    }

    /// <summary>Tray/background previews still update but cannot steal native focus.</summary>
    internal void SetAutomaticFocusEnabled(bool enabled)
    {
        if (automaticFocusEnabled == enabled) return;
        TraceFocus(enabled ? "enable-focus" : "disable-focus");
        if (!enabled) RememberFocus();
        automaticFocusEnabled = enabled;
        if (!enabled)
        {
            pendingEntryRestore = null;
            SuspendCollectionReturn();
            CancelPassiveScrollFocus();
            scrollGesture = null;
            directionalScroll = null;
            ClearEntryLayoutWait();
            foreach (var binding in bindings.Values)
                if (binding.Element is WidgetIndexedCollectionView collection) collection.CancelHostNavigation();
            return;
        }
        // Pointer or UIA focus is an explicit choice; enabling host interaction
        // must not replace it with an old pending initial-focus request.
        if (FocusedBinding() is { } focused && Navigable(focused) &&
            (RememberedBinding() is not { } preferred || ReferenceEquals(preferred, focused))) needsEntry = false;
        ResumeSuspendedCollectionReturn();
    }

    public WidgetViewPresenter(bool presentationOnly = false)
    {
        this.presentationOnly = presentationOnly;
        if (!presentationOnly) Content = motionStage = new();
        nativeBaseFontSize = FontSize;
        WidgetControllerPrompts.Changed += ControllerPromptsChanged;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = false;
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        Loaded += (_, _) => { QueueEntryFocus(); RefreshToast(); };
        SizeChanged += (_, _) => { SettleTransitions(); SettleModalExit(); RefreshResponsiveLayout(); };
        Unloaded += (_, _) => { DismissTransientControl(); if (!IsLoaded) { RemoveToast(); directionalScroll = null; SettleTransitions(); SettleModalExit(); } };
        AttachPresentationInput(this);
    }

    public void Apply(WidgetPresentationFrame next) => ApplyBinding(WidgetPresentationBinding.ForMain(next));

    // The shell resolves destination sizing after content is measured but before
    // content motion starts. False selects the shell's resize animation only.
    internal void Apply(WidgetPresentationFrame next, Func<bool> prepareLayout) =>
        ApplyBinding(WidgetPresentationBinding.ForMain(next), prepareLayout);

    internal void ApplyPinned(WidgetPinnedSelection selection, WidgetPinnedProjection projection) =>
        ApplyBinding(WidgetPresentationBinding.ForPinned(Session ?? throw new InvalidOperationException("Pinned presentation requires its session."), selection, projection));

    private void ApplyBinding(WidgetPresentationBinding next, Func<bool>? prepareLayout = null) => ApplyCore(next, next.View.Root,
        next.View.Root.InputScopeId ?? next.View.Root.Id, prepareLayout);

    internal void ApplyFragment(WidgetPresentationFrame parent, ViewNode root, string scope) =>
        ApplyFragment(WidgetPresentationBinding.ForMain(parent), root, scope);
    internal void ApplyFragment(WidgetPresentationBinding parent, ViewNode root, string scope)
    { fragmentRootId = root.Id; ApplyCore(parent, root, scope); }

    private void ApplyCore(WidgetPresentationBinding nextPresentation, ViewNode root, string rootScope, Func<bool>? prepareLayout = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!DispatcherQueue.HasThreadAccess) throw new InvalidOperationException("Widget presentation must use its WinUI dispatcher.");
        ArgumentNullException.ThrowIfNull(nextPresentation);
        var next = nextPresentation.Frame;
        var sameOwner = nextPresentation.SameSurface(presentation);
        var sameToastOwner = sameOwner && frame?.Authority.WorkerRun == next.Authority.WorkerRun;
        if (fragmentRootId is null && !presentationOnly && sameOwner && (frame!.Authority.SnapshotSequence > next.Authority.SnapshotSequence ||
            frame.Authority.SnapshotSequence == next.Authority.SnapshotSequence && frame.AppearanceRevision >= next.AppearanceRevision)) return;
        if (fragmentRootId is null && !presentationOnly && nextPresentation.IsAppearanceUpdateOf(presentation))
        { ApplyAppearanceFrame(nextPresentation); return; }
        var plan = Plan(root, rootScope, !presentationOnly && fragmentRootId == null, out var nextToast);
        PreparePreviewRefreshFocus(plan,nextPresentation);
        // Transition preparation already revokes and detaches native controls.
        // Capture logical focus and enter the publication transaction before any
        // such mutation can trigger WinUI's focused-element-removal recovery.
        var focused = FocusedBinding();
        TraceFocus("apply-capture");
        // Several publications may commit before the queued native restoration
        // runs. Preserve its existing authority while WinUI has no focused leaf
        // or retains the fallback produced by that structural transaction. A
        // later real focus choice supersedes that authority instead.
        var restoreIntent = entryIntentVersion;
        var entryFocusBeforePublication = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var entryOwnedBeforePublication = pendingEntryRestore is { } entryBefore && NativeRestoreStillOwnsFocus(EntryTarget(), entryBefore.NativeFallback);
        // Moving a retained row can temporarily give another live binding focus.
        // It has no stronger claim than an empty focus slot on the next update.
        if (sameOwner && IsStructuralFallback(entryFocusBeforePublication)) focused = null;
        var pendingFocus = sameOwner && focused is null && pendingRestore is { } pending &&
            NativeRestoreStillOwnsFocus(pending.Target, pending.NativeFallback, entryFocusBeforePublication) ? pending.Target : null;
        var reconciliationFocus = focused ?? pendingFocus;
        var oldScope = activeScope;
        if (!sameOwner || oldScope != nextPresentation.Scope) pendingEntryRestore = null;
        var collapsedHeader = hasExpandedDisclosures && sameOwner && oldScope == nextPresentation.Scope && presentationActive &&
            presentationInputEnabled && automaticFocusEnabled && !presentationOnly
                ? CollapsedDisclosureHeader(plan, focused) : null;
        if (root.Kind == ViewNodeKind.ModalLayer) ClearFocusPreview();
        // Native Focus() can complete before routed GotFocus. Preserve the
        // actual opener before changing scopes and detaching its input subtree.
        if (sameOwner && oldScope != nextPresentation.Scope && focused is not null)
            RememberFocus(focused);
        TransitionCommit transition;
        CachedPage? restoredPage;
        ModalExit? modalExit;
        applying = true;
        try
        {
            CaptureReturnViewport(plan, sameOwner, focused, oldScope != nextPresentation.Scope);
            PreparePageMemory(plan, sameOwner);
            restoredPage = PreparePageCache(plan, sameOwner && frame!.Authority.WorkerRun == next.Authority.WorkerRun &&
                frame.Descriptor.PackageContentDigest == next.Descriptor.PackageContentDigest);
            transition = PrepareTransitions(plan, sameOwner);
            modalExit = PrepareModalExit(plan, sameOwner);
            var nextBindings = new Dictionary<string, Binding>(StringComparer.Ordinal);
            var nextHasExpandedDisclosures = false;
            foreach (var declaration in plan.Values)
            {
                nextHasExpandedDisclosures |= declaration.Node.Disclosure?.IsExpanded == true;
                nextBindings.Add(declaration.Node.Id, restoredPage?.Bindings.GetValueOrDefault(declaration.Node.Id) ?? (sameOwner && !transition.ReplacedIds.Contains(declaration.Node.Id)
                    && bindings.TryGetValue(declaration.Node.Id, out var retained)
                    && !IsCachedBinding(retained)
                    && retained.Identity == declaration.Identity
                    && (declarations[declaration.Node.Id].Node.Disclosure is null) == (declaration.Node.Disclosure is null)
                    && SameGridLayoutMode(declarations[declaration.Node.Id].Node, declaration.Node)
                    && SameSurfaceOwnership(declaration, plan)
                    && IsInlineLink(declaration, plan) == IsInlineLink(declarations[declaration.Node.Id], declarations)
                    && declarations[declaration.Node.Id].Node.Transition?.Kind == declaration.Node.Transition?.Kind
                    && declarations[declaration.Node.Id].Node.ActionSurfacePresentation == declaration.Node.ActionSurfacePresentation
                    && (declaration.Node.Kind != ViewNodeKind.ActionSurface ||
                        (declarations[declaration.Node.Id].Node.ActionId is null) == (declaration.Node.ActionId is null))
                    ? retained : Create(declaration, IsModalDialog(declaration, plan), IsInlineLink(declaration, plan))));
            }
            var currentRoot = nextBindings[root.Kind == ViewNodeKind.ModalLayer ? root.Children[0].Id : root.Id].LayoutElement;
            if (sameOwner && oldScope != nextPresentation.Scope)
                foreach (var (id, replacement) in nextBindings)
                    if (replacement.Element is WidgetIndexedCollectionView incomingCollection &&
                        bindings.TryGetValue(id, out var previousCollection) && !ReferenceEquals(replacement, previousCollection) &&
                        previousCollection.Element is WidgetIndexedCollectionView outgoingCollection)
                        incomingCollection.SeedSameQueryPaint(outgoingCollection, nextPresentation, plan[id].Node);
            if (sameOwner) RetainBackgroundPaint(nextBindings, plan);
            // Keep package paint separate from input identity. Recreated buttons
            // retain only matching admitted images, never old controls/actions.
            // Duplicate resources so outgoing animations can still use theirs.
            if (sameOwner && frame!.Descriptor.PackageContentDigest == next.Descriptor.PackageContentDigest)
            {
                RetainPackageIconPaint(nextBindings, plan);
                if (frame.Authority.WorkerRun == next.Authority.WorkerRun) RetainStaticArtworkPaint(nextBindings, plan);
            }
            var currentModal = root.Kind == ViewNodeKind.ModalLayer ? nextBindings[root.Id].LayoutElement : null;
            // Detach only changed parentage before any insert. In-place property
            // updates and adjacent insertions never clear surviving child controls.
            if (motionStage is not null)
            {
                if (!ReferenceEquals(motionStage.Current, currentRoot)) motionStage.SetCurrent(null);
                if (!ReferenceEquals(motionStage.Modal, currentModal)) motionStage.SetModal(null);
            }
            else if (Content is FrameworkElement previousRoot && !ReferenceEquals(previousRoot, nextBindings[root.Id].LayoutElement)) Content = null;
            foreach (var (id, binding) in bindings)
            {
                if (IsCachedBinding(binding)) continue;
                if (binding.Element is WidgetRichTextView rich)
                    rich.DetachExcept(child => child.Tag is WidgetElementIdentity childIdentity &&
                        plan.TryGetValue(childIdentity.Id, out var nextChild) && nextChild.ParentId == id &&
                        nextBindings.TryGetValue(id, out var nextParent) && ReferenceEquals(nextParent, binding) &&
                        ReferenceEquals(nextBindings[childIdentity.Id].LayoutElement, child));
                if (transition.Retained.Contains(binding) || modalExit?.Retained.Contains(binding) == true) continue;
                if (!nextBindings.TryGetValue(id, out var replacement) || !ReferenceEquals(binding, replacement)) Retire(binding);
                if (binding.Children is null) continue;
                if (binding.Children is WidgetMotionStage scoped)
                {
                    if (!ReferenceEquals(binding, replacement) ||
                        !ReferenceEquals(scoped.Current, nextBindings[plan[id].Node.Children[0].Id].LayoutElement))
                        scoped.SetCurrent(null);
                    continue;
                }
                for (var index = binding.Children.Children.Count - 1; index >= 0; --index)
                {
                    var child = binding.Children.Children[index];
                    if (binding.Element is WidgetModalLayer layer && ReferenceEquals(child, layer.BackdropLayer)) continue;
                    var childId = ((FrameworkElement)child).Tag is WidgetElementIdentity identity ? identity.Id : string.Empty;
                    if (!plan.TryGetValue(childId, out var nextChild) || nextChild.ParentId != id
                        || !nextBindings.TryGetValue(id, out var nextParent) || !ReferenceEquals(nextParent, binding)
                        || !ReferenceEquals(nextBindings[childId].LayoutElement, child))
                        binding.Children.Children.RemoveAt(index);
                }
            }
            if (!sameOwner)
            {
                remembered.Clear();
                ResetGroupFocus();
                CancelScrollReveal(); lastScrollRevealRequest = 0;
                ClearSurfaceState();
            }
            declarations = plan;
            hasReadingPane = false;
            bindings = nextBindings;
            hasExpandedDisclosures = nextHasExpandedDisclosures;
            frame = next;
            presentation = nextPresentation;
            if (!sameOwner || oldScope != nextPresentation.Scope) { scrollGesture=null;directionalScroll = null; }
            if (presentationActive && !presentationOnly) WindowPreviews?.Apply(next);
            UpdateResponsiveVisibility();
            // Scope memory survives transient/loading declarations. It is
            // validated when used and cleared with the owning incarnation.
            foreach (var declaration in plan.Values)
            {
                var binding = bindings[declaration.Node.Id];
                Update(binding, declaration.Node);
                if (binding.Children is WidgetMotionStage scoped)
                    scoped.SetCurrent(bindings[declaration.Node.Children[0].Id].LayoutElement);
                else if (binding.Children is { } panel)
                    for (var index = 0; index < declaration.Node.Children.Count; ++index)
                    {
                        // The authoritative parent remains in the stable stage;
                        // modal chrome overlays it without native unload/reload.
                        if (binding.Element is WidgetModalLayer && index == 0) continue;
                        var child = bindings[declaration.Node.Children[index].Id].LayoutElement;
                        if (index < panel.Children.Count && ReferenceEquals(panel.Children[index], child)) continue;
                        var oldIndex = panel.Children.IndexOf(child);
                        if (oldIndex >= 0) panel.Children.RemoveAt(oldIndex);
                        panel.Children.Insert(index, child);
                    }
            }
            BindNativeControls();
            RefreshRichText();
            UpdateModalGeometry();
            if (motionStage is not null) { motionStage.SetCurrent(currentRoot); motionStage.SetModal(currentModal); Content = motionStage; }
            else Content = bindings[root.Id].LayoutElement;
            ParkCachedPage();
            ResumeCachedPage(restoredPage);
            RefreshReadingFocus();
            needsEntry = needsEntry || !sameOwner || oldScope != nextPresentation.Scope
                || focused?.Element is WidgetIndexedCollectionView parked && NeedsCollectionEntry(parked)
                || (reconciliationFocus is not null && (!bindings.TryGetValue(reconciliationFocus.Identity.Id, out var current)
                    || !ReferenceEquals(current, reconciliationFocus) || !Navigable(current)));
            if (!presentationOnly && fragmentRootId is null) UpdateFocusPolicy(nextPresentation.View);
            else needsEntry = false;
            CaptureEntryOwnership(beforePublication: entryFocusBeforePublication, ownedBeforePublication: entryOwnedBeforePublication);
            if (pendingEntryRestore is { } entry && sameOwner && oldScope == nextPresentation.Scope && focused is not null &&
                focused.Identity.Id == nextPresentation.View.InitialFocusId &&
                bindings.TryGetValue(focused.Identity.Id, out var successor) && !ReferenceEquals(successor, focused) &&
                successor.Identity.ItemPath == focused.Identity.ItemPath && successor.Identity.Scope == focused.Identity.Scope)
                pendingEntryRestore = entry with { Replacement = successor.Identity };
            // New group/navigation intent can cancel restoration during policy
            // reconciliation. Never resurrect that cancelled target.
            var restoreTarget = focused ?? (restoreIntent == entryIntentVersion ? pendingFocus : null);
            pendingRestore = CaptureNativeRestore(!needsEntry && restoreTarget is not null &&
                bindings.TryGetValue(restoreTarget.Identity.Id, out var retainedRestore) && ReferenceEquals(retainedRestore, restoreTarget) &&
                Navigable(restoreTarget) && !ReferenceEquals(FocusedBinding(), restoreTarget) ? restoreTarget : null);
            if (collapsedHeader is { } headerIdentity && pendingGroupEntry is null &&
                (focused is null || !bindings.TryGetValue(focused.Identity.Id, out var surviving) ||
                    surviving.Identity != focused.Identity || !Navigable(surviving)) &&
                bindings.TryGetValue(headerIdentity.Id, out var header) && header.Identity == headerIdentity && Navigable(header))
            {
                pendingRestore = CaptureNativeRestore(header);
                needsEntry = false;
            }
        }
        finally { scopeHandoff.Clear(); applying = false; }
        TraceFocus($"apply-complete captured={focused?.Identity.Id} pendingRestore={pendingRestore?.Target.Identity.Id}");
        if (!sameToastOwner || oldScope != activeScope) RemoveToast();
        toastNode = nextToast;
        RefreshToast();
        var animateContent = prepareLayout?.Invoke() != false;
        NotifyControllerGuideChanged();
        ValidateTransientControl();
        ValidateSliderAdjustment();
        QueueMediaRefresh();
        RestorePageMemory();
        if (restoredPage is not null && needsEntry && automaticFocusEnabled && presentationInputEnabled)
            RestoreRetainedFocusPresentation(requireVisible: true);
        if (needsEntry || pendingRestore is not null || pendingGroupEntry is not null) QueueEntryFocus();
        if (fragmentRootId is null) UpdateScrollReveal(nextPresentation.View);
        QueueSurfaceUpdate();
        if (presentationActive)
        {
            if (animateContent) StartTransitions(transition); else SettleTransitions();
            StartModalExit(modalExit);
        }
        else { SettleTransitions(); SettleModalExit(); }
    }

    private void QueueEntryFocus()
    {
        if (!presentationActive || presentationOnly || !automaticFocusEnabled) return;
        if (focusQueued) return;
        focusQueued = true;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { focusQueued = false; RestoreFocus(); QueueMemoryRestoration(); })) focusQueued = false;
    }

    private void RestoreFocus()
    {
        TraceFocus("restore-focus");
        if (!presentationActive || !automaticFocusEnabled || !IsLoaded || XamlRoot is null || frame is null || applying) return;
        var reassertFocus = restoreNativeFocus;
        restoreNativeFocus = false;
        if (TryRestoreTransientFocus()) return;
        if (TryRestoreGroupEntry()) return;
        if (needsEntry && !EntryStillOwnsNativeFocus()) return;
        if (reassertFocus && FocusedBinding() is { } current && Navigable(current) &&
            current.Element is not WidgetIndexedCollectionView { IsFocusParked: true } &&
            (RememberedBinding() is not { } preferred || ReferenceEquals(preferred, current)) &&
            FocusManager.GetFocusedElement(XamlRoot) is Control leaf && leaf.Focus(FocusState.Keyboard))
        { needsEntry = false; pendingEntryRestore = null; }
        if (pendingRestore is { } pending)
        {
            pendingRestore = null;
            // A new native focus choice can arrive after the last publication
            // but before this callback. Structural fallback focus is the only
            // outside focus this restoration is allowed to replace.
            if (!NativeRestoreStillOwnsFocus(pending)) return;
            var restore = pending.Target;
            TraceFocus($"restore-pending target={restore.Identity.Id} loaded={restore.Element.IsLoaded} eligible={bindings.ContainsKey(restore.Identity.Id) && Eligible(restore)}");
            if (bindings.TryGetValue(restore.Identity.Id, out var retained) && ReferenceEquals(retained, restore) && Navigable(restore)
                && !ReferenceEquals(FocusedBinding(), restore))
            {
                var restored = FocusBinding(restore);
                TraceFocus($"restore-pending-result target={restore.Identity.Id} restored={restored}");
            }
        }
        if (!needsEntry) return;
        var target = EntryTarget();
        if (target is not null)
        {
            if (FocusBinding(target)) { needsEntry = false; pendingEntryRestore = null; ClearEntryLayoutWait(); }
            else WaitForEntryLayout(target);
        }
    }

    private NativeFocusRestore? CaptureNativeRestore(Binding? target) => target is null ? null :
        new(target, XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject);

    private bool IsStructuralFallback(DependencyObject? current) =>
        current is not null && ReferenceEquals(current, pendingRestore?.NativeFallback);

    private bool NativeRestoreStillOwnsFocus(NativeFocusRestore restore) => NativeRestoreStillOwnsFocus(restore.Target, restore.NativeFallback);

    private bool NativeRestoreStillOwnsFocus(Binding? target, DependencyObject? fallback)
    {
        var current = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        return NativeRestoreStillOwnsFocus(target,fallback,current);
    }
    private bool NativeRestoreStillOwnsFocus(Binding? target,DependencyObject? fallback,DependencyObject? current)
    {
        return current is null || ReferenceEquals(current, fallback) ||
            target is not null && ReferenceEquals(FindBinding(current), target);
    }

    public bool MoveFocus(FocusNavigationDirection direction, bool isRepeat = false)
    {
        if (NavigationObserved is null) return MoveFocusCore(direction, isRepeat);
        var before = InspectionFocusId();
        var handled = MoveFocusCore(direction, isRepeat);
        NavigationObserved?.Invoke($"{direction}: {before} → {InspectionFocusId()} ({(handled ? "handled" : "boundary")})");
        return handled;
    }

    private bool MoveFocusCore(FocusNavigationDirection direction, bool isRepeat)
    {
        if (previewEntered && previewSurface?.Fragment is { } preview) { preview.MoveFocus(direction, isRepeat); return true; }
        if (!presentationActive || applying || !IsLoaded || frame is null) return true;
        if (!presentationInputEnabled) return true;
        UseFocusedPreviewSource();
        // No row is focused yet. Directions cannot use the parking container as
        // a spatial target or cancel the only pending route back to real content.
        if (AwaitingDirectionalEntry()) return true;
        if (FocusedBrowser is { IsInteracting: true } browser && browser.MoveFocus(direction)) return true;
        CancelPassiveScrollFocus();
        scrollGesture?.Stop();
        if (!SettleScrollFocus()) return true;
        CancelPassiveScrollFocus();
        CancelGroupEntry();
        if (textEntryPopup is { } edit) { edit.Dialog.MoveFocus(direction); return true; }
        if (MoveContextFocus(direction) || MoveSelectFocus(direction) || MoveSlider(direction)) return true;
        return MoveDirectionalFocus(direction, isRepeat);
    }

    public void ActivateFocused()
    {
        if (previewEntered && previewSurface?.Fragment is { } preview) { preview.ActivateFocused(); return; }
        if (!presentationActive || applying || disposed || presentationOnly) return;
        // Parking is not an actionable row. Do not cancel its pending entry or
        // activate a future row which the user has not seen yet.
        if (FindIndexedCollection() is { IsFocusParked: true, IsEntryPending: true }) return;
        CancelGroupEntry();
        if (ActivateContextMenu() || ActivateTextEntry() || ActivateSelect() || HandleSliderButton(ControllerButton.A, ControllerEventPhase.Pressed)) return;
        if (FocusedBinding() is { Identity.Kind: ViewNodeKind.Slider } slider && Eligible(slider))
        { _ = InvokeAsync(slider.Identity, slider.Token); return; }
        if (TryEnterFocusPreview(ControllerButton.A, ControllerEventPhase.Pressed)) return;
        if (FocusedBrowser is { } browser) { browser.Enter(); return; }
        if (FocusedMediaPlayer is { } captured) { captured.ActivateFocusedControl(); return; }
        if (FindIndexedCollection()?.ActivateFocused() == true) return;
        if (EnterStaticReadingGroup()) return;
        if (!applying && FocusedBinding() is { Element: ButtonBase { Command: { } command } button } binding
            && Eligible(binding) && command.CanExecute(button.CommandParameter)) command.Execute(button.CommandParameter);
    }

    // Busy is an action-admission state, not removal of the user's focus target.
    private bool Eligible(Binding binding) => Navigable(binding) && declarations[binding.Identity.Id].Node.IsBusy != true;
    private bool Navigable(Binding binding) => presentationActive && presentation?.IsCurrent == true && frame is not null && binding.Identity.Scope == activeScope
        && (declarations[binding.Identity.Id].Node.IsFocusable || binding.Element is WidgetIndexedCollectionView ||
            binding.Element is ScrollViewer { IsTabStop: true })
        && declarations[binding.Identity.Id].Node.IsDisabled != true
        && IsMemoryVisible(binding.Element);

    private Binding? FocusedBinding() => XamlRoot is null ? null : FindBinding(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject);

    private Binding? FindBinding(DependencyObject? element)
    {
        for (var focused = element; focused is not null && !ReferenceEquals(focused, this);
            focused = PresentationLayers.LogicalParent(focused))
        {
            var id = focused is FrameworkElement { Tag: WidgetElementIdentity identity } ? identity.Id : string.Empty;
            if (bindings.TryGetValue(id, out var binding) && ReferenceEquals(binding.Element, focused)) return binding;
        }
        return null;
    }

    partial void TraceFocus(string phase);
    partial void ConfigureCollectionTrace(WidgetIndexedCollectionView collection);

    private void RememberFocus(Binding? nativeTarget = null)
    {
        if (!applying && automaticFocusEnabled && presentationInputEnabled && (nativeTarget ?? FocusedBinding()) is { } binding && Navigable(binding))
        {
            // GotFocus for the synchronous native removal fallback can arrive after
            // Apply. Its delayed notification is still part of that replacement.
            if (nativeTarget is null && pendingRestore is not null && XamlRoot is not null &&
                IsStructuralFallback(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject)) return;
            if (pendingEntryRestore is { NativeFallback: { } fallback } entry && XamlRoot is not null &&
                ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), fallback))
            {
                if (entry.Replacement is { } replacement && binding.Identity != replacement) return;
                // Dialog teardown can focus a temporary control before Enter,
                // then deliver GotFocus after we queue the remembered target.
                // Only ignore that exact fallback while restoring native focus.
                if (nativeTarget is null && restoreNativeFocus && RememberedBinding() is { } preferred &&
                    !ReferenceEquals(preferred, binding) && Navigable(preferred)) return;
            }
            // A new native/pointer/automation focus choice after structural
            // reconciliation supersedes the pending low-priority restoration.
            pendingRestore = null;
            pendingEntryRestore = null;
            if (waitingEntry is not null) { needsEntry = false; ClearEntryLayoutWait(); }
            remembered.Remove(binding.Identity.Scope);
            remembered[binding.Identity.Scope] = binding.Identity;
            if (remembered.Count > MaximumMemoryEntries) remembered.Remove(remembered.Keys.First());
            // Native Focus() can settle before its routed GotFocus notification.
            // Capture the exact item when yielding input, not just its collection.
            if (binding.Element is WidgetIndexedCollectionView collection && collection.CaptureFocusedItem() is { } item)
                RememberCollectionFocus(binding.Identity, item);
            RememberGroupFocus(binding);
            UpdateNativeNeighbors();
            TraceFocus("remember-focus");
        }
        QueueMediaRefresh();
        QueueSurfaceUpdate();
    }

    private async Task InvokeAsync(WidgetElementIdentity identity, object token)
    {
        if (applying || presentationOnly || frame is null || !bindings.TryGetValue(identity.Id, out var binding)
            || binding.Identity != identity || !ReferenceEquals(binding.Token, token) || !Eligible(binding)) return;
        if (TryActivatePrimaryPreview(binding.Element)) return;
        if (declarations[identity.Id].Node.PlaybackBinding is { } native)
        {
            var player = NativeControlOwner(identity, native);
            if (player?.Track is not { } track || presentation is not { } origin) return;
            TraceFocus($"native-invoke {native.Role}");
            if (await AdmitBindingAsync(origin) && bindings.GetValueOrDefault(identity.Id) == binding && Eligible(binding) &&
                NativeControlOwner(identity, native) == player && player.Track == track &&
                SameNativeCommand(native, declarations[identity.Id].Node.PlaybackBinding))
            {
                InvokeNativeControl(identity, native);
                TraceFocus($"native-dispatched {native.Role}");
            }
            else TraceFocus($"native-retired {native.Role}");
            return;
        }
        if (!CanDispatchAction || declarations[identity.Id].Node.ActionId is not { } action) return;
        if (previewOwner is { } owner && !owner.EnterFocusPreview(focusFirst: false)) return;
        CancelGroupEntry();
        var displayed = presentation!;
        try
        {
            await DispatchCapturedActionAsync(displayed, new(action, identity.Id, Sequence: ++actionSequence,
                MonotonicTimestampMicroseconds: Environment.TickCount64 * 1000, InputScopeId: displayed.Scope)
                { FocusedElementId = identity.Id });
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private Binding Create(Declaration declaration, bool modalDialog, bool inlineLink)
    {
        var node = declaration.Node;
        var token = new object();
        Panel? children = null;
        FrameworkElement element;
        switch (node.Kind)
        {
            case ViewNodeKind.Stack:
            case ViewNodeKind.Row:
                element = children = modalDialog ? new WidgetModalPanel() : new Grid();
                break;
            case ViewNodeKind.ModalLayer:
                element = children = new WidgetModalLayer();
                break;
            case ViewNodeKind.Grid:
                if (node.GridLayout?.RevealBodyOnFocus == true)
                {
                    var reveal = new WidgetFocusRevealGrid();
                    element = reveal;
                    children = reveal.Tracks;
                }
                else element = children = node.GridLayout is null ? new WidgetResponsiveGrid() : new WidgetExplicitGrid();
                break;
            case ViewNodeKind.Icon:
                element = new WidgetPackageIconView();
                break;
            case ViewNodeKind.ControllerGlyph:
                element = new FontIcon();
                break;
            case ViewNodeKind.IndexedCollection:
                if (Session is null) throw new InvalidOperationException("Indexed widgets require a presentation session.");
                element = new WidgetIndexedCollectionView(Session, ReportFailure)
                { EnsureInteractionAsync = AdmitInteractionAsync, DispatchIntentAsync = request => DispatchActionAsync?.Invoke(request) ?? Task.CompletedTask, FocusRemembered = item =>
                    {
                        if (!applying && automaticFocusEnabled && presentationActive && presentationInputEnabled)
                            RememberCollectionFocus(declaration.Identity, item);
                    }, PresentationChanged = QueueSurfaceUpdate, ScrollOwnerChanging = retainedViewport => ChangeCollectionScrolling(declaration.Identity.Id, retainedViewport),
                    DeferredQueryCommitted = DeferredIndexedQueryCommitted,
                    ContextChanged = IndexedContextChanged, PrimaryPreviewRequested = TryActivatePrimaryPreview,
                    ContextButtonInvoked = anchor => OpenNativeContextMenu(anchor, keyboard: false),
                    HasPendingViewportScroll = CollectionScrollPending,
                    BoundaryObservationReady = CollectionBoundaryReady,
                    HasReadingPreview = collection => IsFocusPreviewOpen && ReferenceEquals(previewSource?.Source.Element, collection) };
                ConfigureCollectionTrace((WidgetIndexedCollectionView)element);
                break;
            case ViewNodeKind.BackgroundSurface:
            case ViewNodeKind.FocusPresentationSurface:
                var surface = new WidgetPresentationSurface(node.Kind, node.FocusPreview?.EnterButton is not null, node.FocusSelectionMotion != null);
                element = surface;
                children = surface.ContentPanel;
                if (node.Kind == ViewNodeKind.BackgroundSurface && node.Children is [{ InputScopeId: not null }])
                {
                    var scopedStage = new WidgetMotionStage();
                    surface.ContentPanel.Children.Add(scopedStage);
                    children = scopedStage;
                }
                break;
            case ViewNodeKind.Scroll:
                children = new StackPanel { Spacing = 12 };
                children.PointerWheelChanged += WidgetFocusRevealGrid.GuardInnerWheel;
                var readingScroll = new ScrollViewer { Content = children, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                readingScrolls.Add(readingScroll,new(readingScroll,QueueReadingFocusRefresh));
                element=readingScroll;
                break;
            case ViewNodeKind.ActionSurface:
                children = node.ActionSurfacePresentation == ActionSurfacePresentation.Poster
                    ? new WidgetPosterPanel() : new WidgetActionPanel();
                // Worker admission owns action sequencing. A pending IPC response
                // must not suppress another deliberate press on an enabled control.
                element = presentationOnly || indexedRootStyleOnContainer && node.Id == fragmentRootId && node.IsReadingGroup ? children : node.ActionId is null
                    ? new WidgetReadingSurface { Content = children, IsTabStop = true, HorizontalContentAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = true }
                    : new Button { Content = children, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Command = new AsyncRelayCommand(() => InvokeAsync(declaration.Identity, token), AsyncRelayCommandOptions.AllowConcurrentExecutions) };
                break;
            case ViewNodeKind.TextEntry:
                element = presentationOnly ? new TextBlock() : CreateTextEntry(declaration.Identity, token);
                break;
            case ViewNodeKind.Select:
                element = presentationOnly ? new TextBlock() : CreateSelect(declaration.Identity, token);
                break;
            case ViewNodeKind.Button:
                element = presentationOnly ? new TextBlock { TextWrapping = TextWrapping.Wrap } : node.Disclosure is not null ?
                    new WidgetDisclosureButton { Command = new AsyncRelayCommand(() => InvokeAsync(declaration.Identity, token), AsyncRelayCommandOptions.AllowConcurrentExecutions) } : inlineLink ?
                    new HyperlinkButton { Command = new AsyncRelayCommand(() => InvokeAsync(declaration.Identity, token), AsyncRelayCommandOptions.AllowConcurrentExecutions), UseSystemFocusVisuals = true } :
                    new Button { Command = new AsyncRelayCommand(() => InvokeAsync(declaration.Identity, token), AsyncRelayCommandOptions.AllowConcurrentExecutions) };
                break;
            case ViewNodeKind.RichText: element = new WidgetRichTextView(); break;
            case ViewNodeKind.Slider: element = presentationOnly ? new TextBlock() : CreateSlider(declaration.Identity, token); break;
            case ViewNodeKind.Image: element = new WidgetArtworkView(); break;
            case ViewNodeKind.MediaViewport: element = new Media.WidgetMediaViewport(); break;
            case ViewNodeKind.MediaPlayer:
            case ViewNodeKind.CapturedMedia: element = new Media.MediaPlayerView(); break;
            case ViewNodeKind.WebBrowser: element = new Browser.BrowserSlot(); break;
            case ViewNodeKind.WindowPreview: element = new Previews.WidgetWindowPreview(); break;
            case ViewNodeKind.Text:
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                if (IsDockFragment)
                {
                    // Give unstyled live tiles the same overflow signal as styled tiles.
                    // The text style adapter can still override this default.
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    label.IsTextTrimmedChanged += (_, _) => DockTextChanged?.Invoke();
                }
                element = label;
                break;
            case ViewNodeKind.Progress: element = new ProgressBar(); break;
            case ViewNodeKind.Drawing: element = new WidgetDrawing(); break;
            case ViewNodeKind.LineGraph: element = new WidgetLineGraph(IsDockFragment); break;
            case ViewNodeKind.LoadingIndicator: element = new ProgressRing { IsActive = true }; break;
            case ViewNodeKind.Spacer: element = new WidgetSpacer(); break;
            default: throw new NotSupportedException($"WinUI presentation for {node.Kind} is not implemented.");
        }
        if (element is WidgetReadingSurface reading)
        {
            reading.HasPrimary = () => HasPrimaryPreview(reading);
            reading.PrimaryExpanded = () => IsPrimaryPreviewExpanded(reading);
            reading.PrimaryRequested = () => TryActivatePrimaryPreview(reading);
            reading.CollapseRequested = () => CollapsePrimaryPreview(reading);
            element.Tapped += (_, args) => { if (TryActivatePrimaryPreview(element)) args.Handled = true; };
            element.KeyDown += (_, args) =>
            {
                if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space &&
                    TryActivatePrimaryPreview(element)) args.Handled = true;
            };
        }
        element.Tag = declaration.Identity;
        if (element is HyperlinkButton inlineControl) ConfigureInlineLinkInput(inlineControl);
        if (element is Button depthButton)
        {
            depthButton.Template = (ControlTemplate)Application.Current.Resources["WidgetDepthButtonTemplate"];
            depthButton.UseSystemFocusVisuals = true;
        }
        AutomationProperties.SetAutomationId(element, $"Widget.{node.Id}");
        var host = node.Transition is not null || element is Panel and not WidgetModalLayer || element is Border or WidgetPresentationSurface or Image
            ? new WidgetMotionHost(element, node.Transition?.Kind == WidgetTransitionKind.Selection, node.Transition is not null) { Tag = declaration.Identity } : null;
        return new(declaration.Identity, element, children, token, host);
    }

    private void Update(Binding binding, ViewNode node)
    {
        var element = binding.Element;
        if (element is WidgetIndexedCollectionView indexed)
        {
            indexed.SetRowAppearance(appearance, systemAnimationsEnabled);
            if (!presentationActive) _ = indexed.SetPresentationActiveAsync(false);
            if (node.IndexedCollection is { } nextQuery)
            {
                var rememberedItem = collectionMemory.LastOrDefault(pair => pair.Key.Identity == binding.Identity &&
                    pair.Value.SourceId == nextQuery.SourceId).Value;
                if (rememberedItem is not null && indexed.RebaseRememberedFocus(rememberedItem, node) is { } rebased)
                    RememberCollectionFocus(binding.Identity, rebased);
            }
            indexed.Apply(presentation!, node, binding.Identity.Scope, HasNewIndexedReveal(binding, node),
                RowEntrance(node));
        }
        if (element is WidgetReadingSurface readingSurface) readingSurface.SetPrimaryPresentation(DeclaresPrimaryPreview(binding.Identity.Id));
        if (element is WidgetArtworkView image) UpdateImage(binding, image, node);
        UpdateContainerLayout(binding, node);
        if (binding.Children is WidgetPosterPanel poster) UpdatePoster(poster, node);
        ApplySizeAndTypography(element, node);
        if (element is Media.WidgetMediaViewport viewport) UpdateMediaViewport(viewport, node, binding.Identity.Scope);
        if (element is Browser.BrowserSlot browser) UpdateBrowserSlot(browser, node, binding.Identity.Scope);
        if (element is Media.MediaPlayerView captured)
        { UpdateMediaPlayer(captured, node, binding.Identity.Scope); UpdateMediaPoster(binding, captured, node); }
        if (element is Previews.WidgetWindowPreview preview) preview.Configure(presentationOnly || !presentationActive ? null : WindowPreviews, frame!, node);
        var accessibleName = node.AccessibilityLabel ?? node.Text ?? node.Id;
        if (node.Kind == ViewNodeKind.Text && element is TextBlock status)
        {
            if (node.AnnounceChanges)
            {
                AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
                if (!presentationOnly && presentationActive && presentationInputEnabled && AutomationProperties.GetName(status) != accessibleName &&
                    AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (presentationActive && presentationInputEnabled && status.IsLoaded && !disposed &&
                            AutomationProperties.GetLiveSetting(status) == AutomationLiveSetting.Polite && AutomationProperties.GetName(status) == accessibleName)
                            FrameworkElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                    });
            }
            else if (AutomationProperties.GetLiveSetting(status) != AutomationLiveSetting.Off)
                AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Off);
        }
        AutomationProperties.SetName(element, accessibleName);
        if (element is WidgetValueButton valueButton)
        {
            valueButton.IsCommandMenu = node.IsCommandMenu == true;
            valueButton.SetMenuHint(valueButton.IsCommandMenu && node.ContextMenuButton == ControllerButton.Menu, playStationPrompts);
            valueButton.SetAccessibleValue(node.AccessibilityValue ?? (node.Kind == ViewNodeKind.Select
                ? node.SelectOptions.FirstOrDefault(option => option.IsSelected)?.Label : node.TextEntryValue),
                node.Kind == ViewNodeKind.TextEntry && node.TextEntryInputKind == TextEntryInputKind.Sensitive);
        }
        if (element is FontIcon icon) WidgetGlyphs.Apply(icon, node, playStationPrompts);
        if (element is WidgetPackageIconView packageIcon) UpdateNativeIcon(packageIcon, node);
        if (element is TextBlock text) WidgetTextStyleAdapter.SetSource(text, node.Kind == ViewNodeKind.TextEntry ? TextEntryLabel(node) : node.Text ?? string.Empty);
        if (element is Control control)
        {
            // An ordinary action can reuse the play button's ID during loading.
            // Do not inherit its temporary decoder handoff focus policy.
            if (control is Button { AllowFocusWhenDisabled: true } &&
                (node.PlaybackBinding?.Role != NativeMediaRole.PlayPause || node.IsDisabled == true))
                control.AllowFocusWhenDisabled = false;
            control.IsEnabled = node.IsDisabled != true;
            // Selection is authored state, not a ToggleButton command. Preserve
            // native Invoke semantics while announcing both selection and work.
            AutomationProperties.SetItemStatus(control, WidgetAccessibleState.ItemStatus(node));
            if (control is not ScrollViewer)
                control.IsTabStop = element is not WidgetIndexedCollectionView && node.IsFocusable && binding.Identity.Scope == activeScope;
            control.IsHitTestVisible = element is not (WidgetPackageIconView or Media.WidgetMediaViewport or Previews.WidgetWindowPreview or WidgetLineGraph or WidgetDrawing) && (!node.IsFocusable || binding.Identity.Scope == activeScope);
        }
        if (element is WidgetDisclosureButton disclosure) disclosure.SetExpanded(node.Disclosure!.IsExpanded);
        // BindNativeControls selects the live glyph after every snapshot. Do
        // not first reset a retained Pause/Mute SVG to the declaration default
        // and start a second icon request just to switch it back.
        if (element is Button button && node.Kind is ViewNodeKind.Button or ViewNodeKind.Select &&
            (node.PlaybackBinding?.Role is not (NativeMediaRole.PlayPause or NativeMediaRole.Mute) ||
             !buttonIcons.ContainsKey(binding)))
            UpdateButtonContent(binding, button, node);
        if (element is HyperlinkButton link) UpdateInlineLink(link, node.Text ?? string.Empty);
        if (element is Button entry && node.Kind == ViewNodeKind.TextEntry) UpdateButtonLabel(entry, TextEntryLabel(node));
        if (element is ScrollViewer scroll)
        {
            var horizontal = node.ScrollAxis == ScrollAxis.Horizontal;
            scroll.HorizontalScrollMode = horizontal ? ScrollMode.Enabled : ScrollMode.Disabled;
            scroll.VerticalScrollMode = horizontal ? ScrollMode.Disabled : ScrollMode.Enabled;
            // Hidden suppresses a bar but still permits unbounded measurement
            // and focus-driven offsets on that axis. Disable the inactive axis
            // so native Grid stars/text wrapping receive a finite viewport.
            scroll.HorizontalScrollBarVisibility = !horizontal ? ScrollBarVisibility.Disabled :
                node.ShowScrollbar != false ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            scroll.VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled :
                node.ShowScrollbar != false ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            ((StackPanel)binding.Children!).Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        }
        if (element is Slider slider) UpdateSlider(slider, node);
        if (element is ProgressBar progress)
        {
            progress.Minimum = node.Minimum ?? 0;
            progress.Maximum = node.Maximum ?? 100;
            progress.Value = node.Value ?? 0;
        }
        ApplyComputedStyles(binding, node);
        ApplyMotionGeometry(binding);
        if (binding.MotionHost?.SelectionSurface is not null)
            Canvas.SetZIndex(binding.LayoutElement, node.IsSelected is true ? -1 : 0);
    }

    private static Dictionary<string, Declaration> Plan(ViewNode root, string rootScope, bool floatToasts, out ViewNode? toast)
    {
        var result = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        ViewNode? latest = null;
        Visit(root, rootScope, null, "", false, floatToasts);
        toast = latest;
        return result;

        ViewNode Visit(ViewNode node, string inheritedScope, string? parent, string itemPath, bool backdrop, bool eligible)
        {
            var unsupported = WinUiPresentationContract.ValidateNode(node, "$");
            if (unsupported.Count != 0)
            {
                // Build diagnostic paths only on failure, not on every rendered node.
                var indices = new Stack<int>();
                var child = node;
                for (var owner = parent; owner is not null; owner = result[owner].ParentId)
                {
                    var children = result[owner].Node.Children;
                    for (var index = 0; index < children.Count; ++index)
                        if (ReferenceEquals(children[index], child)) { indices.Push(index); break; }
                    child = result[owner].Node;
                }
                var declarationPath = "$.root" + string.Concat(indices.Select(index => $".children[{index}]"));
                throw new NotSupportedException(string.Join(Environment.NewLine, unsupported.Select(error =>
                    $"{declarationPath}{error.Path[1..]} ({error.Code}): {error.Message}")));
            }
            var scope = node.InputScopeId ?? inheritedScope;
            var path = node.CollectionItemKey is { } key ? itemPath + key.Length + ":" + key : itemPath;
            result.Add(node.Id, new(node, new(scope, node.Id, node.Kind, path), parent));
            // Project the complete paint tree, including ancestors used by
            // modal exit and retained-page traversal. Leave authority intact.
            eligible &= path.Length == 0 && node.VisibleWhen is null && !node.IsFocusable &&
                node.Disclosure == null && node.ActionId == null && !node.IsReadingGroup;
            bool allow = eligible &&
                node.Kind is ViewNodeKind.Stack or ViewNodeKind.Row or ViewNodeKind.Grid;
            List<ViewNode>? projected = null;
            for (var i = 0; i < node.Children.Count; i++)
            {
                var child = node.Children[i];
                if (allow && ToastElement.IsPassiveToast(child))
                {
                    projected ??= node.Children.Take(i).ToList();
                    if (!backdrop) latest = child;
                    continue;
                }
                var rendered = Visit(child, scope, node.Id, path, backdrop || node.Kind == ViewNodeKind.ModalLayer && i == 0, eligible);
                if (!ReferenceEquals(rendered, child)) projected ??= node.Children.Take(i).ToList();
                projected?.Add(rendered);
            }
            if (projected == null) return node;
            var paint = node with { Children = projected };
            result[node.Id] = result[node.Id] with { Node = paint };
            return paint;
        }
    }

    private static bool SameOwner(WidgetPresentationAuthority first, WidgetPresentationAuthority second) =>
        first.WidgetId == second.WidgetId && first.RuntimeGeneration == second.RuntimeGeneration
        && first.PresentationGeneration == second.PresentationGeneration && first.SessionGeneration == second.SessionGeneration
        && first.WidgetInstanceId == second.WidgetInstanceId;
}
