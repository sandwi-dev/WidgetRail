using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetPresentationSession;
using Session = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    // One decoded image per tile, including the last visible desktop slots
    // between reveals. A seek or a change in
    // playback status can reuse an in-flight load for the same worker and URL.
    // Bound fallback paint to a real image request. A replacement arriving
    // during the same handoff inherits its deadline, even on rapid skips.
    private const int HandoffMilliseconds = 180;
    internal static readonly ArtworkPixelSize BackgroundTarget = new(448, 288);
    private sealed class Cover(WidgetPresentationActivity report, ViewNode image, bool background)
    {
        internal readonly WidgetPresentationActivity Owner = report;
        internal readonly ViewNode Image = image;
        internal readonly bool Background = background;
        internal CancellationTokenSource? Pending;
        internal ImageSource? Pixels;
        internal long FallbackAt;
        internal bool HoldPrevious;
        internal long RetryAfter;

        internal bool Matches(WidgetPresentationActivity next, ViewNode source) =>
            Owner.Authority == next.Authority && Owner.WorkerRun == next.WorkerRun &&
            Owner.CanLoadPublicIcon == next.CanLoadPublicIcon &&
            Image.ImageSource == source.ImageSource && Image.ArtworkHandle == source.ArtworkHandle &&
            (source.ArtworkHandle == null || Pixels != null || Owner.Sequence == next.Sequence);
    }

    private Cover? cover;
    internal bool AwaitingLiveVisual => cover is { Pending: not null, Pixels: null, FallbackAt: > 0 };
    internal ImageSource? BorrowLiveCover(WidgetPresentationActivity report, bool background = false) =>
        // A progress update can replace the report during the handoff.
        // Only reuse pixels belonging to the current source and worker.
        report.Activity.Icon?.ImageNode() is { } image && cover != null &&
        (!background || cover.Background) && cover.Matches(report, image)
            ? cover.Pixels : null;

    private void ReleaseCover()
    {
        var previous = cover;
        cover = null;
        previous?.Pending?.Cancel();
    }

    internal void DropStaleDesktopCover(WidgetPresentationActivity? current)
    {
        if (cover != null && (item?.IsStopped != false || current?.Activity.Icon?.ImageNode() is not { } image ||
            !cover.Matches(current, image))) ReleaseCover();
    }

    internal void RetireDesktopDecoration(bool keepPixels)
    {
        // Hiding releases the presenter, timers and pending requests as usual.
        // Only a completed decode can survive until the next reveal. The normal
        // PresentDockIcon path rechecks ownership and resolution before paint.
        if (!keepPixels || cover is not { Pixels: not null, Pending: null }) ReleaseCover();
        ClearLiveIcon();
        SetReplayRing(null);
        AnimationBrowser = null;
    }

    internal void SuspendCover()
    {
        decoration?.SuspendElementMotion(true);
        clock?.Stop();
        if (cover?.Pending != null) ReleaseCover();
    }

    internal bool PresentDockIcon(WidgetPresentationActivity? report, ImageSource? borrowed,
        AppearanceSettings appearance, bool animations, Action refresh, Session? session, bool background)
    {
        var image = report?.Activity.Icon?.ImageNode();
        if (report?.WorkerRun is null || report.IconStyles is null || report.Activity.Icon is null ||
            !CanPaintIcon || item is null || report.Authority.WidgetId != item.Id ||
            report.Authority.WidgetInstanceId != item.InstanceId || report.Authority.RuntimeGeneration != item.RuntimeGeneration)
        {
            ReleaseCover();
            return SetLiveIcon(null, null, appearance, animations);
        }
        var inline = image?.ImageSource?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true;
        if (image is null || (image.ArtworkHandle != null ? session is null :
            !inline && (!report.CanLoadPublicIcon || !MediaPlayerSource.IsPublicMediaLocation(image.ImageSource))))
        {
            ReleaseCover();
            return SetLiveIcon(image is null || borrowed != null ? report : null, borrowed, appearance, animations);
        }

        var deadline = cover is { Pending: not null } loading && loading.Owner.Authority == report.Authority &&
            loading.Owner.WorkerRun == report.WorkerRun ? loading.FallbackAt : Environment.TickCount64 + HandoffMilliseconds;
        if (cover is not null && (!cover.Matches(report, image) || (background && !cover.Background))) ReleaseCover();
        if (borrowed != null && cover?.Pixels is null)
        {
            ReleaseCover();
            // Retain the same immutable pixels after the outgoing rail retires.
            // A later status repaint must not replace them with a pending icon.
            cover = new(report, image, background) { Pixels = borrowed };
            return SetLiveIcon(report, borrowed, appearance, animations);
        }
        if (cover is null || cover.RetryAfter > 0 && Environment.TickCount64 >= cover.RetryAfter &&
            report.Sequence > cover.Owner.Sequence)
        {
            var previous = lastReport;
            cover = new(report, image, background)
            {
                FallbackAt = deadline,
                HoldPrevious = decoration?.DockArtwork != null && previous?.WorkerRun == report.WorkerRun &&
                    previous?.Authority == report.Authority
            };
            _ = LoadCoverAsync(cover, refresh, session);
        }
        if (cover.Pixels is { } pixels) return SetLiveIcon(report, pixels, appearance, animations);
        if (cover.HoldPrevious && AwaitingLiveVisual) return true;
        return SetLiveIcon(IsWide && report.Activity.Icon.WideRoot != null ? report : null, null, appearance, animations);
    }

    private async Task<NativeArtworkDecode?> DecodeCoverAsync(Cover request, Session? session, CancellationToken token)
    {
        await Task.Delay(80, token);
#if ENABLE_WIDGET_VALIDATION
        if (ValidationCoverGate != null) await ValidationCoverGate.WaitAsync(token);
#endif
        var node = request.Image;
        var remote = node.ImageSource is { } source && MediaPlayerSource.IsPublicMediaLocation(source);
        // Public media already acquires this budget in NativeArtworkDecoder.
        using var slot = remote ? null : await Media.NativePublicMediaTransport.AdmitDecodeAsync(token);
        NativeArtworkPayload payload;
        if (node.ArtworkHandle != null)
        {
            var artwork = await session!.ResolveRailArtworkAsync(request.Owner, token, allowFileSource: true);
            payload = new(artwork.EncodedBytes, File: artwork.File, Fallback: artwork.File is null ? null : async ct =>
                new((await session.ResolveRailArtworkAsync(request.Owner, ct)).EncodedBytes));
        }
        else if (remote)
            payload = new(ReadOnlyMemory<byte>.Empty, new Uri(node.ImageSource!, UriKind.Absolute), IsPublicMedia: true);
        else
            payload = new(await Task.Run(() => WidgetViewPresenter.DecodeInlineArtwork(node.ImageSource!), token));
        if (request.Background)
            return await NativeArtworkDecoder.DecodeAsync(payload, BackgroundTarget, ImageFit.Cover, token, autoPlay: false);
        return await NativeArtworkDecoder.DecodeAsync(payload, new(192, 192), ImageFit.Contain, token, autoPlay: false);
    }

    private async Task LoadCoverAsync(Cover request, Action refresh, Session? session)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        request.Pending = lifetime;
        var token = lifetime.Token;
        try
        {
            // Let a simultaneous main-view decode win, and avoid downloading
            // art for slots crossed briefly while scrolling.
            var load = DecodeCoverAsync(request, session, token);
            int remaining = (int)Math.Clamp(request.FallbackAt - Environment.TickCount64, 0, HandoffMilliseconds);
            if (remaining == 0) request.FallbackAt = 0;
            else if (!load.IsCompleted && await Task.WhenAny(load, Task.Delay(remaining, token)) != load &&
                ReferenceEquals(request, cover) && !load.IsCompleted)
            {
                // Reveal ordinary fallback now, but let a slow valid image
                // complete. The normal refresh rechecks current authority.
                request.FallbackAt = 0;
                refresh();
            }
            var decoded = await load;
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(request, cover)) request.Pixels = decoded?.Image;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(request, cover))
                Diagnostics.FrontendFailureLog.Current.Write("dock-artwork", null, error.GetType().Name);
        }
        finally
        {
            request.Pending = null;
            if (ReferenceEquals(request, cover))
            {
                if (request.Pixels is null) request.RetryAfter = Environment.TickCount64 + 30000;
                // Never paint from a completion. Re-evaluate visibility,
                // worker ownership, opt-out and the latest activity together.
                refresh();
            }
        }
    }
}
