using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    internal bool FocusHostTarget(string id)
    {
        if (disposed || applying || !presentationActive || !presentationInputEnabled || !automaticFocusEnabled ||
            !bindings.TryGetValue(id, out var binding) || !Navigable(binding)) return false;
        CancelGroupEntry();
        if (!FocusBinding(binding)) return false;
        needsEntry = false; restoreNativeFocus = false; ClearEntryLayoutWait();
        RememberFocus(binding);
        NotifyControllerGuideChanged();
        return true;
    }

    private bool restoringRetainedFocusPresentation;

    private Binding? RememberedBinding() => remembered.TryGetValue(activeScope, out var identity) &&
        bindings.TryGetValue(identity.Id, out var binding) && binding.Identity == identity ? binding : null;

    // A direction needs a current navigation origin. During page replacement
    // native focus may still belong to the outgoing tree (or to no control),
    // not just the collection's explicit parking control. Do not cancel the
    // only pending handoff in that interval, or replay a backlog after loading.
    private bool AwaitingDirectionalEntry()
    {
        var current = FocusedBinding();
        if (current?.Element is WidgetIndexedCollectionView { IsEntryPending: true }) return true;
        return (current is null || !NavigationTarget(current)) &&
            (needsEntry || pendingGroupEntry is not null || bindings.Values.Any(binding =>
                binding.Element is WidgetIndexedCollectionView { IsEntryPending: true }));
    }

    // As in the native host, selecting a first-frame focus presentation is not
    // an input grant. A retained target can be highlighted before lifecycle
    // admission completes; every command still uses current action authority.
    internal bool RestoreRetainedFocusPresentation(bool requireVisible = false)
    {
        if (disposed || applying || presentationOnly || frame is null || !IsLoaded || XamlRoot is null) return false;
        Control? target = null;
        Binding? targetOwner = null;
        var preferred = pendingGroupEntry is { } requested && bindings.TryGetValue(requested.Group.Id, out var group) && group.Identity == requested.Group
            ? requested.ExactTarget is { } requestedExact && bindings.TryGetValue(requestedExact.Id, out var exactBinding) && exactBinding.Identity == requestedExact
                ? exactBinding : group.Element is WidgetIndexedCollectionView ? group : GroupTarget(group)
            : RememberedBinding();
        if (preferred is { } binding && Available(binding))
        {
            targetOwner = binding;
            target = binding.Element as Control;
            if (target is WidgetIndexedCollectionView collection)
            {
                var query = declarations[binding.Identity.Id].Node.IndexedCollection!;
                var item = pendingGroupEntry?.IndexedItem;
                if (item is null) collectionMemory.TryGetValue(new(binding.Identity, query.SourceId, query.QueryGeneration), out item);
                target = item is null ? null : collection.RetainedFocusTarget(item, requireVisible);
            }
        }
        else if (FocusedBinding() is { } focused && Available(focused) &&
            FocusManager.GetFocusedElement(XamlRoot) is Control leaf) { target = leaf; targetOwner = focused; }
        // A newer explicit destination outranks remembered paint. Leave that
        // handoff to the existing entry path instead of flashing the old target.
        if (pendingGroupEntry is { } entry && (targetOwner is null || !IsDescendant(targetOwner.Identity.Id, entry.Group.Id) ||
            entry.ExactTarget is { } exact && targetOwner.Identity != exact ||
            entry.IndexedItem is { } requestedItem && (targetOwner.Element is not WidgetIndexedCollectionView indexed ||
                !ReferenceEquals(indexed.RetainedFocusTarget(requestedItem, requireVisible), target)))) return false;
        // Only reuse already-realized pixels here. Fetching/scrolling belongs to
        // admitted entry; a native fallback header never replaces logical memory.
        if (target is null || !target.IsLoaded || !target.IsEnabled) return false;
        restoringRetainedFocusPresentation = true;
        try { return target.Focus(FocusState.Keyboard); }
        finally { restoringRetainedFocusPresentation = false; }

        bool Available(Binding binding) => binding.Identity.Scope == activeScope &&
            declarations[binding.Identity.Id].Node.IsDisabled != true &&
            (declarations[binding.Identity.Id].Node.IsFocusable || binding.Element is WidgetIndexedCollectionView ||
                binding.Element is ScrollViewer { IsTabStop: true }) &&
            IsMemoryVisible(binding.Element);
    }

    internal bool CanLeaveRootScope => !disposed && !applying && presentationActive && presentationInputEnabled &&
        frame is not null && !previewEntered && previewOwner is null && !HasTransientControl && effectiveView is { Root.Kind: not ViewNodeKind.ModalLayer } &&
        declarations.Values.Where(declaration => declaration.Node.IsFocusable && bindings[declaration.Node.Id].Element.Visibility == Visibility.Visible)
            .All(declaration => declaration.Identity.Scope == activeScope);
    private sealed record GroupMemory(WidgetElementIdentity Group, WidgetElementIdentity Child);
    private sealed record GroupEntry(long RequestId, WidgetElementIdentity Group,
        IndexedCollectionFocusTarget? IndexedItem, WidgetElementIdentity? ExactTarget = null, bool RestoreViewport = false);
    private sealed record CollectionMemoryKey(WidgetElementIdentity Identity, string SourceId, long QueryGeneration);
    private readonly OrderedDictionary<CollectionMemoryKey, IndexedCollectionFocusTarget> collectionMemory = [];
    private readonly Dictionary<string, GroupMemory> groupMemory = new(StringComparer.Ordinal);
    private GroupEntry? pendingGroupEntry;
    private long lastGroupRequest;
    private long? declaredGroupRequest;
    private long entryIntentVersion;
    private bool redirectingGroupFocus;

    private void ResetGroupFocus()
    {
        groupMemory.Clear();
        collectionMemory.Clear();
        returnViewports.Clear();
        suspendedCollectionReturn = null;
        pendingGroupEntry = null;
        lastGroupRequest = 0;
        pendingEntryRestore = null;
        declaredGroupRequest = null;
        ++entryIntentVersion;
    }

    private void UpdateFocusPolicy(ViewSnapshot snapshot)
    {
        foreach (var id in groupMemory.Keys.ToArray())
        {
            var memory = groupMemory[id];
            if (!bindings.TryGetValue(id, out var group) || group.Identity != memory.Group ||
                !bindings.TryGetValue(memory.Child.Id, out var child) || child.Identity != memory.Child ||
                !IsDescendant(child.Identity.Id, id)) groupMemory.Remove(id);
        }
        UpdateNativeNeighbors();
        if (snapshot.FocusGroupEntryRequest is not { } request)
        {
            if (declaredGroupRequest is {} withdrawn) WithdrawGroupEntry(withdrawn);
            declaredGroupRequest = null;
            return;
        }
        declaredGroupRequest = request.RequestId;
        if (request.RequestId > lastGroupRequest)
        {
            CancelGroupEntry();
            lastGroupRequest = request.RequestId;
            pendingGroupEntry = bindings.TryGetValue(request.GroupId, out var group)
                ? new(request.RequestId, group.Identity, request.IndexedItem, RestoreViewport: request.RestoreViewport) : null;
            if (request.TargetId is { } targetId)
                pendingGroupEntry = pendingGroupEntry is { } pending &&
                    bindings.TryGetValue(targetId, out var target) && target.Identity.Scope == pending.Group.Scope &&
                    declarations[targetId].Node.IsDisabled != true && IsMemoryVisible(target.Element) &&
                    IsDescendant(targetId, pending.Group.Id)
                    ? pending with { ExactTarget = target.Identity } : null;
        }
        if (pendingGroupEntry is { } entry &&
            (!bindings.TryGetValue(entry.Group.Id, out var current) || current.Identity != entry.Group ||
             current.Identity.Scope != snapshot.ActiveInputScopeId)) pendingGroupEntry = null;
    }

    private void CancelGroupEntry()
    {
        if (pendingEntryRestore is not null) { pendingEntryRestore = null; needsEntry = false; ClearEntryLayoutWait(); }
        suspendedCollectionReturn = null;
        CancelMemoryRestoration();
        pendingRestore = null;
        ++entryIntentVersion;
        pendingGroupEntry = null;
        foreach (var binding in bindings.Values)
            if (binding.Element is WidgetIndexedCollectionView collection) collection.CancelEntry();
    }

    private void WithdrawGroupEntry(long requestId)
    {
        // A completed request may remain in repeated widget snapshots. Its
        // withdrawal retires only work it still owns, never a later native entry
        // or another navigation-return viewport.
        if(pendingGroupEntry?.RequestId==requestId){CancelGroupEntry();return;}
        foreach(var binding in bindings.Values)
            if(binding.Element is WidgetIndexedCollectionView collection)collection.CancelEntry(requestId);
        if(suspendedCollectionReturn?.Request.RequestId==requestId)suspendedCollectionReturn=null;
        foreach(var pending in pendingIndexedViewports.Where(item=>item.ReturnIntent?.RequestId==requestId).ToArray())
        {ReleaseViewport(pending);pendingIndexedViewports.Remove(pending);}
        if(!HasPendingMemoryRestore)CancelMemoryRestoration();
    }

    private void RememberCollectionFocus(WidgetElementIdentity identity, IndexedCollectionFocusTarget item)
    {
        var key = new CollectionMemoryKey(identity, item.SourceId, item.QueryGeneration);
        // Retain only lightweight identities across page removal, with a bounded
        // least-recently-focused history; never retain item leases or controls.
        collectionMemory.Remove(key);
        collectionMemory[key] = item;
        if (collectionMemory.Count > 64) collectionMemory.Remove(collectionMemory.Keys.First());
        TraceFocus("remember-item");
    }

    private bool FocusBinding(Binding binding,FocusNavigationDirection direction=FocusNavigationDirection.None,FrameworkElement? directionalOrigin=null,long? requestId=null)
    {
        if (binding.Element is WidgetIndexedCollectionView collection)
        {
            if(direction!=FocusNavigationDirection.None && declarations[binding.Identity.Id].Node.IndexedDirectionalEntry==IndexedDirectionalEntryMode.VisibleEdge)
                return collection.EnterVisibleEdge(direction,directionalOrigin);
            var query = declarations[binding.Identity.Id].Node.IndexedCollection!;
            collectionMemory.TryGetValue(new(binding.Identity, query.SourceId, query.QueryGeneration), out var target);
            if(requestId is null && declarations[binding.Identity.Id].Node.IndexedPreferredEntryKey is {} preferred)
                return collection.EnterPreferred(preferred,target,direction);
            // A preview may have restored the exact semantic viewport before
            // automatic focus is enabled. WinUI's posted reveal adds a scroll
            // margin even if the remembered container is already fully visible.
            var keepViewport = requestId is null && direction == FocusNavigationDirection.None &&
                target is not null && collection.RetainedFocusTarget(target, requireVisible: true) is not null;
            return collection.Enter(target, allowFallback: true, requestId: requestId,
                preserveViewport: keepViewport, direction: direction);
        }
        return binding.Element is Control control && control.Focus(FocusState.Keyboard);
    }

    private void UpdateNativeNeighbors()
    {
        foreach (var binding in bindings.Values)
        {
            if (binding.Element is not Control control) continue;
            var neighbors = declarations[binding.Identity.Id].Node.Focus;
            control.XYFocusUp = Neighbor(neighbors?.Up, binding.Identity.Scope);
            control.XYFocusDown = Neighbor(neighbors?.Down, binding.Identity.Scope);
            control.XYFocusLeft = Neighbor(neighbors?.Left, binding.Identity.Scope);
            control.XYFocusRight = Neighbor(neighbors?.Right, binding.Identity.Scope);
        }
    }

    private DependencyObject? Neighbor(string? id, string scope)
    {
        if (id is null || !bindings.TryGetValue(id, out var target) || target.Identity.Scope != scope) return null;
        return Navigable(target) ? target.Element : GroupTarget(target)?.Element;
    }

    private bool IsDescendant(string child, string ancestor)
    {
        for (var current = declarations.GetValueOrDefault(child); current is not null;
             current = current.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
            if (current.Node.Id == ancestor) return true;
        return false;
    }

    private void RememberGroupFocus(Binding child)
    {
        for (var declaration = declarations.GetValueOrDefault(child.Identity.Id); declaration is not null;
             declaration = declaration.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
        {
            if (declaration.Identity.Scope != child.Identity.Scope) break;
            if (declaration.Node.InitialChildFocusId is not null)
                groupMemory[declaration.Node.Id] = new(declaration.Identity, child.Identity);
        }
    }

    private Binding? GroupTarget(Binding group)
    {
        if (frame is null || group.Identity.Scope != activeScope ||
            declarations[group.Identity.Id].Node.InitialChildFocusId is not { } initial) return null;
        if (groupMemory.TryGetValue(group.Identity.Id, out var memory) && memory.Group == group.Identity &&
            bindings.TryGetValue(memory.Child.Id, out var rememberedChild) && rememberedChild.Identity == memory.Child &&
            Navigable(rememberedChild) && IsDescendant(rememberedChild.Identity.Id, group.Identity.Id)) return rememberedChild;
        if (bindings.TryGetValue(initial, out var defaultChild) && Navigable(defaultChild)
            && IsDescendant(defaultChild.Identity.Id, group.Identity.Id)) return defaultChild;
        return bindings.Values.FirstOrDefault(candidate => Navigable(candidate) && IsDescendant(candidate.Identity.Id, group.Identity.Id));
    }

    private bool TryRestoreGroupEntry()
    {
        if (pendingGroupEntry is not { } entry || !bindings.TryGetValue(entry.Group.Id, out var group) ||
            group.Identity != entry.Group) return false;
        if (entry.ExactTarget is { } exact)
        {
            // Never turn an exact intent into remembered-group entry. An unavailable
            // target is consumed so enabling it on a later refresh cannot steal focus.
            pendingGroupEntry = null;
            if (!bindings.TryGetValue(exact.Id, out var target) || target.Identity != exact ||
                !IsDescendant(exact.Id, group.Identity.Id) || !Navigable(target) || !FocusBinding(target,requestId:entry.RequestId)) return false;
        }
        else if (group.Element is WidgetIndexedCollectionView collection)
        {
            if (entry.IndexedItem is { } item)
            {
                if (collection.Enter(item,requestId:entry.RequestId,
                    preserveViewport:entry.RestoreViewport && HasReturnViewport(group.Identity, item)) && entry.RestoreViewport)
                    RestoreReturnViewport(entry.RequestId, group.Identity, item);
            }
            else FocusBinding(group,requestId:entry.RequestId);
            // Even a stale exact target is consumed. It must not fall through
            // to unrelated initial focus or replay on a later content update.
        }
        else if (GroupTarget(group) is not { } target || !FocusBinding(target,requestId:entry.RequestId)) return false;
        pendingGroupEntry = null;
        needsEntry = false;
        pendingEntryRestore = null;
        pendingRestore = null;
        return true;
    }

    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        TraceNativeFocusArrival(args);
        artworkFocusTarget = null;
        if (!applying && args.FocusState == FocusState.Keyboard && args.NewFocusedElement is { } destination)
        {
            var indexedMove = (FindBinding(destination)?.Element as WidgetIndexedCollectionView)?.CommittingDirection;
            artworkFocusDirection = indexedMove is { } move && move != FocusNavigationDirection.None ? move :
                routingDirection != FocusNavigationDirection.None ? routingDirection : args.Direction;
            if (artworkFocusDirection != FocusNavigationDirection.None) artworkFocusTarget = new(destination);
        }
        if (previewOwner is { } owner && !owner.previewEntered && FindBinding(args.NewFocusedElement) is not null)
        {
            if (args.FocusState is not (FocusState.Pointer or FocusState.Programmatic) || !owner.EnterFocusPreview(focusFirst: false)) { args.TryCancel(); return; }
        }
        if (RejectInactiveFocus(args)) return;
        if (RedirectCompletedKeyboardRecovery(args)) return;
        if (!applying && !redirectingGroupFocus && IndexedActionDispatch is null && args.FocusState != FocusState.Pointer &&
            FindBinding(args.NewFocusedElement) is { } reading && declarations[reading.Identity.Id].Node.IsReadingGroup &&
            ReferenceEquals(reading.Element, args.NewFocusedElement) &&
            (FindBinding(args.OldFocusedElement) is not { } oldReading || !IsDescendant(oldReading.Identity.Id, reading.Identity.Id)) &&
            ReadingEntry(reading) is { } inline && args.TrySetNewFocusedElement(inline.Element)) return;
        if (!applying) ObserveReturnFocusDeparture(args);
        if (!applying && !redirectingGroupFocus && args.Direction != FocusNavigationDirection.None) CancelGroupEntry();
        // Pointer focus and explicit programmatic focus retain their exact target.
        // WinUI finds spatial candidates; group policy only chooses the declared
        // remembered/default child when a directional move enters that group.
        if (applying || redirectingGroupFocus || args.Direction == FocusNavigationDirection.None ||
            FindBinding(args.NewFocusedElement) is not { } incoming || !Navigable(incoming)) return;
        var outgoing = FindBinding(args.OldFocusedElement);
        if (incoming.Element is WidgetIndexedCollectionView && !ReferenceEquals(incoming, outgoing))
        {
            // The native neighbor points to the collection. Enter its logical
            // child after this focus transaction so realization can complete.
            args.TryCancel();
            var intent = entryIntentVersion;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!disposed && intent == entryIntentVersion && bindings.TryGetValue(incoming.Identity.Id, out var current) &&
                    ReferenceEquals(current, incoming) && Navigable(current)) FocusBinding(current);
            });
            return;
        }
        var path = new List<Declaration>();
        for (var declaration = declarations.GetValueOrDefault(incoming.Identity.Id); declaration is not null;
             declaration = declaration.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
        {
            if (declaration.Identity.Scope != incoming.Identity.Scope) break;
            path.Add(declaration);
        }
        for (var index = path.Count - 1; index >= 0; --index)
        {
            var declaration = path[index];
            if (declaration.Node.InitialChildFocusId is null ||
                (outgoing is not null && IsDescendant(outgoing.Identity.Id, declaration.Node.Id))) continue;
            if (GroupTarget(bindings[declaration.Node.Id]) is not { } target || ReferenceEquals(target, incoming)) return;
            redirectingGroupFocus = true;
            try { args.TrySetNewFocusedElement(target.Element); }
            finally { redirectingGroupFocus = false; }
            return;
        }
    }
    partial void TraceNativeFocusArrival(GettingFocusEventArgs args);
}
