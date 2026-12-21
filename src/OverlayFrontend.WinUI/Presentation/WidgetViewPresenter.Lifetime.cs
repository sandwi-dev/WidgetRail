using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Previews;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private bool presentationActive = true;
    private Task suspension = Task.CompletedTask;
    internal bool IsPresentationActive => presentationActive;

    /// <summary>
    /// Revoke presentation demand before Background; retain native layout and
    /// logical identity. Apply the foreground frame while inactive, then resume.
    /// The shell serializes these transitions and owns visibility/entry focus.
    /// </summary>
    internal Task SetPresentationActiveAsync(bool active)
    {
        if (!DispatcherQueue.HasThreadAccess) throw new InvalidOperationException("Change presentation lifetime on its WinUI dispatcher.");
        ObjectDisposedException.ThrowIf(disposed, this);
        if (presentationActive == active) return active ? Task.CompletedTask : suspension;
        if (active && !suspension.IsCompleted) throw new InvalidOperationException("Await presentation suspension before resuming.");
        if (active && !suspension.IsCompletedSuccessfully) throw new InvalidOperationException("Presentation suspension failed.", suspension.Exception);
        var pendingReturn = !active ? CapturePendingCollectionReturn() : null;
        if (!active) { readingGroupBackPressed = false; RememberFocus(); ClearFocusPreview(); ClearDeferredPreviews(); }
        presentationActive = active;
        if (active) RefreshToast(); else RemoveToast();
        RefreshElementAnimations();
        RefreshArtworkPlayback();
        RefreshReadingFocus();
        RefreshMediaPlayers();
        RefreshContextIndicators();
        IsHitTestVisible = active && presentationInputEnabled;
        // Preview controls configure against the renderer's admitted frame.
        // Publish it before resuming bindings, including first cold activation.
        if (active && !presentationOnly && frame is { } current) WindowPreviews?.Apply(current);
        var work = new List<Task>();
        if (!active) work.AddRange(bindings.Values.Select(binding => binding.Element).OfType<Media.MediaPlayerView>().Select(media => media.PlaybackRetirement));
        if (!active)
        {
            CancelScrollReveal();
            CancelPassiveScrollFocus();
            scrollGesture = null;
            directionalScroll = null;
            foreach (var reveal in artworkReveals.Values) reveal.Cancel();
            SettleWidgetResize();
            ClearEntryLayoutWait(); CancelGroupEntry(); DismissTransientControl();
            if (pendingReturn is not null && frame is not null)
                suspendedCollectionReturn = (PresentationMemoryOwner.From(frame.Authority), pendingReturn);
            ResetPressedStyles(); SettleTransitions(); SettleModalExit();
            foreach (var (binding, demand) in imageDemands.ToArray())
                if (!demand.Completed)
                {
                    imageDemands.Remove(binding); demand.Lifetime.Cancel(); demand.Lifetime.Dispose();
                }
        }
        bool hasPlaybackBindings = false;
        foreach (var binding in bindings.Values)
        {
            if (nativeStyles.TryGetValue(binding, out var adapter)) adapter.FocusDecoration?.RefreshSettledVisibility();
            if (!active && binding.Children is WidgetActionPanel face) face.EndLighting();
            if (!active && binding.Element is WidgetPresentationSurface surface)
            {
                surface.ResetFragmentMotion();
                surface.ArtworkMotion.SetSuspended(true);
            }
            if (binding.Element is WidgetDrawing drawing) drawing.SetActive(active);
            if (binding.Element is WidgetIndexedCollectionView collection) work.Add(collection.SetPresentationActiveAsync(active));
            if (!active && binding.Element is WidgetPresentationSurface { Fragment: { } fragment }) work.Add(fragment.SetPresentationActiveAsync(false));
            if (!active)
            {
                if (binding.Element is Browser.BrowserSlot browser) { browser.Active = false; browser.AcceptsInput = false; BrowserOwner?.Unbind(browser); }
                if (binding.Element is Media.WidgetMediaViewport viewport)
                {
                    MediaOwner?.Unbind(viewport);
                    viewport.ScopeActive = false;
                }
                if (binding.Element is WidgetWindowPreview preview) preview.Dispose();
            }
            else if (declarations.TryGetValue(binding.Identity.Id, out var declaration))
            {
                Update(binding, declaration.Node);
                hasPlaybackBindings |= declaration.Node.PlaybackBinding != null;
            }
        }
        if (active)
        {
            // Update restores authored button icons and accessible names. Bind
            // after the whole tree, just like Apply. The player may have kept
            // playing throughout suspension, so no state change will repair them.
            if (hasPlaybackBindings) BindNativeControls();
            // Update reapplies authored dimensions to each retained layout host.
            // Restore the modal's viewport constraints after that pass, just as
            // snapshot, appearance and responsive updates do. The viewport may
            // be unchanged on resume, so SizeChanged cannot repair this later.
            UpdateModalGeometry();
            foreach (var icon in buttonIcons.Values) icon.RetryTransientFailure();
            foreach (var binding in bindings.Values)
                if (binding.Element is WidgetPackageIconView icon) icon.RetryTransientFailure();
            QueueSurfaceUpdate(); QueueMediaRefresh();
            ResumeSuspendedCollectionReturn();
            // A cold frame can finish while the shell prepares this presenter
            // hidden. Admit its never-consumed reveal without depending on a
            // later widget publication; canceled/consumed IDs remain rejected.
            if(fragmentRootId is null && effectiveView is {} view)UpdateScrollReveal(view);
        }
        else work.AddRange(retirements.ToArray());
        var completion = Task.WhenAll(work);
        if (!active) suspension = completion;
        NotifyControllerGuideChanged();
        return completion;
    }
}
