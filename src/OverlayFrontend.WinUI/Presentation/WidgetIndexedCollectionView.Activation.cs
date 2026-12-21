using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Collections;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetIndexedCollectionView
{
    // This is one short-lived user intent, never a stale lease or a queue of
    // worker actions. The worker still validates the replacement row normally.
    private sealed record PendingActivation(WidgetIndexedRows Source, IndexedItem<WidgetIndexedRow> Slot,
        string Key, string Scope, long Query, string OwnerId, ViewNodeKind Kind, string? Action,
        long? SelectionEpoch, bool WasSelected,
        PropertyChangedEventHandler Changed, DispatcherQueueTimer Expiry,
        ScopeShortcut? Back, Task? Publication, Action? Playback);
    private sealed record ScopeShortcut(string Id, ViewNodeKind Kind, ControllerShortcut Shortcut);
    private PendingActivation? pendingActivation;
    private bool activationQueued;

    // A playback observation can replace the visible row between input and
    // admission. Back requires a single scope shortcut with no competing row
    // gesture. Resolve again before sending the first and only command.
    private ScopeShortcut? ScopeBack(WidgetIndexedRow row)
    {
        if (source == null || SelectionActive || row.Item.Root.IsReadingGroup ||
            row.Item.Root.Shortcuts.Any(s => s.Button == ControllerButton.B) ||
            source.Presentation.View.Root is not { } root || root.InputScopeId != source.ActiveScope)
            return null;
        var result = ControllerShortcutResolver.Resolve(root, source.Declaration.Id,
            ControllerButton.B, ControllerEventPhase.Pressed);
        return result.Status == ControllerShortcutResolutionStatus.Resolved && ReferenceEquals(root, result.Owner) &&
            result.Shortcut is { } shortcut && root.Shortcuts.Count(s => s.Button == ControllerButton.B) == 1
            ? new(root.Id, root.Kind, shortcut) : null;
    }

    internal bool DeferPlaybackShortcut(WidgetIndexedRow row, Task publication, Action afterRefresh) =>
        !SelectionActive && !row.Item.Root.IsReadingGroup && !row.Lease.IsCurrent &&
        DeferActivation(row, publication: publication, playback: afterRefresh);

    private bool DeferActivation(WidgetIndexedRow row, ScopeShortcut? back = null, Task? publication = null, Action? playback = null)
    {
        if (pendingActivation is not null) return true;
        if (source is null || !ReferenceEquals(row.Owner, source) || FocusedIndex() is not { } index ||
            source.Items[index] is not IndexedItem<WidgetIndexedRow> slot || !ReferenceEquals(slot.Value, row) ||
            source.Declaration.IndexedCollection is not { } query ||
            row.Item.Root is not { IsDisabled: not true, IsBusy: not true } root) return false;
        var selection = source.Declaration.IndexedSelection is { IsActive:true } active ? active : null;
        if (selection == null && root.ActionId == null) return false;
        PropertyChangedEventHandler changed = (_, _) => QueueActivation();
        var expiry = DispatcherQueue.CreateTimer();
        expiry.Interval = back == null && playback == null ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(500);
        expiry.IsRepeating = false;
        expiry.Tick += (_, _) => { if (ReferenceEquals(pendingActivation?.Expiry, expiry)) CancelPendingActivation(); };
        pendingActivation = new(source, slot, row.Item.Key, source.ActiveScope,
            query.QueryGeneration, root.Id, root.Kind, root.ActionId, selection?.Epoch,
            selection?.Indices.Contains(index) == true, changed, expiry, back, publication, playback);
        slot.PropertyChanged += changed;
        expiry.Start();
        if (publication != null) _ = AfterPublicationAsync(publication, pendingActivation);
        return true;
    }

    private async Task AfterPublicationAsync(Task publication, PendingActivation pending)
    {
        try { await publication.WaitAsync(pending.Expiry.Interval); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(pendingActivation, pending)) CancelPendingActivation();
            return;
        }
        if (ReferenceEquals(pendingActivation, pending)) QueueActivation();
    }

    internal void CancelPendingActivation()
    {
        if (pendingActivation is not { } pending) return;
        pendingActivation = null;
        pending.Slot.PropertyChanged -= pending.Changed;
        pending.Expiry.Stop();
    }

    private bool ActivationOwnerCurrent(PendingActivation pending) => !disposed && IsLoaded && CanReceiveInput &&
        ReferenceEquals(source, pending.Source) && FocusedIndex() == pending.Slot.Index &&
        source.ActiveScope == pending.Scope && pending.Slot.Key == pending.Key &&
        source.Declaration.IndexedCollection?.QueryGeneration == pending.Query &&
        (pending.SelectionEpoch is { } epoch
            ? source.Declaration.IndexedSelection is { IsActive:true } selection &&
                selection.Epoch == epoch && selection.Indices.Contains(pending.Slot.Index) == pending.WasSelected
            : !SelectionActive);

    private void ValidatePendingActivation()
    {
        if (pendingActivation is { } pending && (!ActivationOwnerCurrent(pending) || pending.Slot.Failed)) CancelPendingActivation();
    }

    private void QueueActivation()
    {
        if (activationQueued || pendingActivation is null) return;
        activationQueued = true;
        // Slot notifications also update the native row template. Dispatch only
        // after that synchronous publication has completed, using its new frame.
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CompleteActivation))
        { activationQueued = false; CancelPendingActivation(); }
    }

    private void CompleteActivation()
    {
        activationQueued = false;
        ValidatePendingActivation();
        if (pendingActivation is not { } pending || pending.Slot.Value is not { } row || !row.Lease.IsCurrent) return;
        if (pending.Publication != null && (!pending.Publication.IsCompletedSuccessfully || pending.Source.HasPendingPresentation))
            return;
        CancelPendingActivation(); // Consume before dispatch/reentrancy: at most once.
        // The original gesture must stay the same. A toggle cannot become
        // Open, apply after a new selection, or cross into another query.
        // For an ordinary action, never replay Play as Install.
        if (row.Item.Root is { IsDisabled: not true, IsBusy: not true } root && root.Id == pending.OwnerId &&
            root.Kind == pending.Kind && root.ActionId == pending.Action &&
            (pending.Back == null || ScopeBack(row) == pending.Back))
        {
            if (pending.Playback != null)
            {
                try { pending.Playback(); }
                catch (Exception error) when (error is not OutOfMemoryException) { failed(error); }
            }
            else _ = InvokeAsync(row, pending.Back == null ? ControllerButton.A : ControllerButton.B, allowDeferredActivation: false);
        }
    }
}
