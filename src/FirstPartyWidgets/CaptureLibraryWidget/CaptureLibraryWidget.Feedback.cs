using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.CaptureLibrary;

public sealed partial class CaptureLibraryWidget
{
    private readonly WidgetNotificationPublisher feedback;
    private readonly WidgetToastSlot refreshNotice;
    private const string ManualRefresh = "capture-library.manual-refresh";

    private void RefreshFromMenu()
    {
        Operations.RunSingleFlight(ManualRefresh, async context =>
        {
            var token = context.CancellationToken;
            refreshNotice.Clear();
            long navigation;
            lock (galleryGate) navigation = galleryNavigation.Value.Revision;
            try
            {
                // The scan is independent of presentation. Read the latest filter after it settles.
                await HostServices.CaptureLibrary.RefreshAsync(cancellationToken: token);
                await LoadPreferencesAsync(token);
                token.ThrowIfCancellationRequested();
                var read = await StartGalleryRefresh().Completion.WaitAsync(token);
                // A source event or filter change can replace the read without replacing the
                // manual scan. Follow that read to completion without issuing another query.
                if (read.Status == WidgetOperationStatus.Superseded)
                    await Operations.WhenIdleAsync(GalleryRefresh, token);
                else if (read.Status != WidgetOperationStatus.Succeeded) return;
                if (!context.IsCurrent || !galleryReadPublished) return;
                // A new subscription reconciles on acknowledgement. Keep healthy watches.
                if (!Operations.IsBusy(LibraryWatch)) WatchLibrary();
                if (!Operations.IsBusy(ReplayWatch)) WatchReplay();
                lock (galleryGate)
                {
                    if (context.IsCurrent && navigation == galleryNavigation.Value.Revision &&
                        model.Value is { Settings: false, Detail: false, LibraryAccessRequired: false } &&
                        !showSources && !showContexts)
                        refreshNotice.Show(UI.Toast("Capture Library", "Library refreshed", ToastTone.Success,
                            "capture-library.refresh.done"));
                }
            }
            catch (WidgetCapabilityException error) when (context.IsCurrent)
            {
                UpdateFeedback(s => s with { Message = Explain(error.ErrorCode) }, AccessBlocked(error.ErrorCode));
            }
        });
    }

    // Publish at the action result, never from Render or a status subscription.
    // The SDK/host own coalescing, banner placement, expiry and quiet preferences.
    private void UpdateFeedback(Func<State, State> change, bool permissionRequired = false)
    {
        var update = model.Update(state => change(state) with { PermissionRequired = permissionRequired });
        if (update.Current.Message is { } message) PublishFeedback(message);
    }

    private void PublishFeedback(string message) => feedback.Publish(new("capture-result", "Capture Library")
    {
        Body = message,
        Retention = WidgetNotificationRetention.BannerOnly,
        Interaction = WidgetNotificationInteraction.Informational,
        Visibility = WidgetNotificationVisibility.Always,
        DurationMilliseconds = 5000,
    });
}
