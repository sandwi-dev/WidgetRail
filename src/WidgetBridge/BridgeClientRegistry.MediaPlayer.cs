using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
namespace WidgetRail.WidgetBridge;

internal sealed partial class BridgeClientRegistry
{
    internal async Task PublishNativePlaybackAsync(BridgeNativePlayback request, CancellationToken token)
    {
        var origin = request.Origin;
        if (origin?.Media is not { Presentation: MediaPlayerPresentation.Persistent, Options.ReportPlayback: true } ||
            origin.IndexedOrigin != null || origin.PinnedLayoutId != null || origin.GalleryItemId != null ||
            request.Playback?.IsWellFormed() != true || origin.ElementId != request.Playback.ElementId ||
            request.Playback.Audio != null && !origin.Media.Options.ReportAudioDetails ||
            origin.Media.Revision != request.Playback.Revision)
            throw new BridgeProtocolException("Invalid playback observation.");
        ClientRegistration registration;
        BridgeClientPublication<ClientRegistration> publication;
        lock (_gate)
        {
            DemandMediaPlayer(origin);
            registration = _clients[origin.WidgetId];
            publication = AdmitPublicationLocked(registration, registration);
        }
        using var held = publication;
        await registration.OperationGate.WaitAsync(token).ConfigureAwait(false);
        Task observation;
        try
        {
            DemandMediaPlayer(origin);
            observation = registration.Client.SendNativePlaybackAsync(request.Playback, token, origin.WorkerRun.StartOrdinal);
        }
        finally { registration.OperationGate.Release(); }
        await observation.ConfigureAwait(false);
        await registration.OperationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // As with tray commands, only the worker that actually handled this
            // observation may supply one fresh hidden presentation.
            if (registration.CachedWorkerRun == origin.WorkerRun && registration.CachedSnapshot is { } previous)
                registration.NativePlaybackRefresh = (origin.WorkerRun, previous.Sequence);
        }
        finally { registration.OperationGate.Release(); }
    }

    internal ConfiguredWidget DemandMediaPlayer(BridgeMediaPlayerRequest request)
    {
        lock (_gate)
        {
            DemandNotDisposed();
            if (!_clients.TryGetValue(request.WidgetId, out var client) || !IsCurrentLocked(client) ||
                !client.HasCurrentSnapshotWorker || client.CachedWorkerRun != request.WorkerRun ||
                client.FindInputOriginSnapshot(request.SnapshotSequence) is not { } origin || client.CachedSnapshot is not { } current ||
                request.Media?.IsWellFormed() != true || !request.Media.DeclaresGalleryItem(request.GalleryItemId))
                throw new BridgeProtocolException("The media source retired.");
            if (request.PinnedLayoutId is { } layout)
            {
                if (!client.Configured.PinningSupported || layout == PinnedSurfaceContract.FullWidgetLayoutId && !client.Configured.FullWidgetPinningSupported)
                    throw new BridgeProtocolException("The media pin retired.");
                origin = PinnedActionContract.Project(origin, layout, inheritRootless: true);
                current = PinnedActionContract.Project(current, layout, inheritRootless: true);
            }
            if (Find(origin.Root, request.ElementId) != request.Media || Find(current.Root, request.ElementId) != request.Media)
                throw new BridgeProtocolException("The media source changed.");
            return client.Configured;
        }
        static MediaPlayerDefinition? Find(ViewNode node, string id) => node.Id == id ? MediaPlayerDefinition.FromNode(node) :
            (node.FocusPresentation is { } preview ? Find(preview, id) : null) ??
            node.Children.Select(child => Find(child, id)).FirstOrDefault(value => value is not null);
    }
}
