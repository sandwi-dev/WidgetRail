using System.Security.Cryptography;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.Widgets;

namespace WidgetRail.FirstPartyWidgets.MediaSessions;

public sealed partial class MediaSessionsWidget
{
    private readonly object tileGate = new();
    private WidgetMediaSession? tileSession;
    private string? tileHandle;

    private ValueTask ClearSessionTile()
    {
        lock (tileGate)
        {
            if (tileSession == null) return ValueTask.CompletedTask;
            tileSession = null;
            tileHandle = null;
            return LiveRailTile.UpdateAsync(HostServices);
        }
    }

    private void UpdateSessionTile()
    {
        lock (tileGate)
        {
            var state = _model.Value;
            if (!IsActive || !state.LiveUpdatesAvailable ||
                Selected(state) is not { PlaybackStatus: WidgetMediaPlaybackStatus.Playing or WidgetMediaPlaybackStatus.Paused } selected)
            {
                _ = ClearSessionTile();
                return;
            }
            if (tileSession == selected) return;
            if (selected.ArtworkPngBase64 != tileSession?.ArtworkPngBase64)
            {
                // The sanitized PNG may exceed the icon wire budget. Give the
                // host a content identity and serve the current bytes on demand.
                tileHandle = selected.ArtworkPngBase64 is { Length: > 0 } png
                    ? "media." + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(png))) : null;
            }
            tileSession = selected;
            var playing = selected.PlaybackStatus == WidgetMediaPlaybackStatus.Playing;
            var label = playing ? "Playing" : "Paused";
            WidgetElement compact = tileHandle == null
                ? UI.Icon(playing ? WidgetGlyph.Music : WidgetGlyph.Pause, "session.music", label)
                : UI.Artwork(new(tileHandle), "session.cover", "Album cover", ImageFit.Cover);
            _ = LiveRailTile.UpdateAsync(HostServices, compact, TrackTitle(selected),
                playing ? TrackDetail(selected) : "Paused · " + SourceName(selected),
                tileHandle == null ? UI.Icon(playing ? WidgetGlyph.Music : WidgetGlyph.Pause, "session.note", label) : null,
                ProjectPosition(selected) / 1000d, selected.DurationMilliseconds / 1000d, playing && selected.PlaybackRate == 1);
        }
    }

    public override ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(WidgetArtworkHandle handle,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (tileGate)
            return ValueTask.FromResult<WidgetEncodedArtwork?>(IsActive && handle.Value == tileHandle &&
                tileSession?.ArtworkPngBase64 is { } png
                ? new(WidgetArtworkContentType.Png, Convert.FromBase64String(png)) : null);
    }
}
