using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetPresentationSession;
using Session = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    // Only one decoded thumbnail per visible tile. A seek or a change in
    // playback status can reuse an in-flight load for the same worker and URL.
    private sealed class Cover(WidgetPresentationActivity report, ViewNode image)
    {
        internal readonly WidgetPresentationActivity Owner = report;
        internal readonly ViewNode Image = image;
        internal CancellationTokenSource? Pending;
        internal ImageSource? Pixels;
        internal bool HoldPrevious;
        internal long RetryAfter;

        internal bool Matches(WidgetPresentationActivity next, ViewNode source) =>
            Owner.Authority == next.Authority && Owner.WorkerRun == next.WorkerRun &&
            Image.ImageSource == source.ImageSource && Image.ArtworkHandle == source.ArtworkHandle &&
            (source.ArtworkHandle == null || Pixels != null || Owner.Sequence == next.Sequence);
    }

    private Cover? cover;
    private void ReleaseCover()
    {
        var previous = cover;
        cover = null;
        previous?.Pending?.Cancel();
    }

    internal void SuspendCover()
    {
        decoration?.SuspendElementMotion(true);
        clock?.Stop();
        if (cover?.Pending != null) ReleaseCover();
    }

    internal bool PresentDockIcon(WidgetPresentationActivity? report, ImageSource? borrowed,
        AppearanceSettings appearance, bool animations, Action refresh, Session? session)
    {
        var image = report?.Activity.Icon?.ImageNode();
        if (report?.WorkerRun is null || report.IconStyles is null || report.Activity.Icon is null ||
            disposed || !IsLoaded || item is null || report.Authority.WidgetId != item.Id ||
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

        if (cover is not null && !cover.Matches(report, image)) ReleaseCover();
        if (borrowed != null && cover?.Pixels is null)
        {
            ReleaseCover();
            return SetLiveIcon(report, borrowed, appearance, animations);
        }
        if (cover is null || cover.RetryAfter > 0 && Environment.TickCount64 >= cover.RetryAfter &&
            report.Sequence > cover.Owner.Sequence)
        {
            var previous = lastReport;
            cover = new(report, image)
            {
                HoldPrevious = decoration?.DockArtwork != null && previous?.WorkerRun == report.WorkerRun &&
                    previous?.Authority == report.Authority
            };
            _ = LoadCoverAsync(cover, refresh, session);
        }
        if (cover.Pixels is { } pixels) return SetLiveIcon(report, pixels, appearance, animations);
        if (cover.HoldPrevious && cover.Pending != null) return true;
        return SetLiveIcon(IsWide && report.Activity.Icon.WideRoot != null ? report : null, null, appearance, animations);
    }

    private static async Task<NativeArtworkDecode?> DecodeCoverAsync(Cover request, Session? session, CancellationToken token)
    {
        await Task.Delay(80, token);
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
            if (request.HoldPrevious && !load.IsCompleted &&
                await Task.WhenAny(load, Task.Delay(400, token)) != load && ReferenceEquals(request, cover))
            {
                request.HoldPrevious = false;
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
