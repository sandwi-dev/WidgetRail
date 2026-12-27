using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private readonly PinnedLayoutHandle compactLayout, upNextLayout;
    private long? pinReadingRevision;
    private readonly WidgetToastSlot queueNotice;

    public override ValueTask OnPinnedLayoutSelectionChangedAsync(string? layoutId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using (EnterState())
        {
            if (!upNextLayout.IsSelected) queueNotice.Clear();
            if (layoutId != "music.lyrics") pinReadingRevision = null;
        }
        return ValueTask.CompletedTask;
    }

    private static WidgetSurfaceHints PinHints(int width, int height) => new()
    {
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic, Mode = WidgetSurfaceMode.Compact,
        PreferredWidth = width, PreferredHeight = height, MinimumWidth = 320, MinimumHeight = height
    };

    private string? PinEntry(string id, Destinations moves) =>
        loaded != null || pendingFile != null || CanRetryHere ? id + ".play" :
        moves.Next != null ? id + ".next" : moves.Previous != null ? id + ".prev" : null;

    private PinnedPresentationLayout Pin(string id, string title, WidgetSurfaceHints hints, Destinations moves) =>
        WidgetView.PinnedLayout(id, title, hints, PlayerBody(id, moves, false), initialFocusId: PinEntry(id, moves));

    private PinnedPresentationLayout PlayerPanel(PinnedLayoutHandle layout, Destinations moves) =>
        layout.PresentWithDock(() => PlayerBody(layout.Id, moves, false),
            () => PlayerBody(layout.Id, moves, true),
            new(layout == compactLayout ? 360 : 400, 320, HideHeading: true), PinEntry(layout.Id, moves));

    private WidgetElement PlayerBody(string id, Destinations moves, bool dock)
    {
        var player = loaded == null ? null : Player(id + ".player");
        var song = library.Current!;
        bool big = id == "music.cover", queue = id == "music.upcoming", lyrics = id == "music.lyrics";
        bool full = big || (dock && !queue);
        var title = UI.Text(song.Tags.Title, id + ".title").Classes("pin-title");
        var artist = UI.Text(song.Tags.Credit, id + ".artist").Classes("credit");
        var parts = new List<WidgetElement>();
        if (big) parts.Add(UI.Row(id+".art.frame", Sleeve(id + ".art", song, player).AddClasses("pin-art")).Classes("pin-cover"));
        var header = new List<WidgetElement>();
        if (!big && !lyrics) header.Add(Sleeve(id + ".art", song, player).AddClasses("pin-thumbnail"));
        header.Add(UI.Stack(id + ".copy",title,artist).Classes("stretch"));
        // Keep the identity beside the cover while levels are quiet or paused.
        if (player != null && library.Preferences.VisualizeAudio)
            header.Add(UI.AudioVisualizer(player,id+".levels", new(Count:6, Width:30, Height:18, FallbackOpacity:0))
                .Classes("pin-levels"));
        if (full)
        {
            var favorite = library.Favorites.Contains(song.Id);
            header.Add(UI.IconButton(favorite ? WidgetGlyph.FavoriteFilled : WidgetGlyph.Favorite,
                "pin.star." + library.CurrentId, id + ".star", favorite ? "Remove from favorites" : "Add to favorites")
                .Selected(favorite).Classes("action"));
        }
        if (lyrics && loaded is { Lyrics.Cues.Length: > 0 } timed)
            header.Add(UI.Button(pinReadingRevision == timed.Revision ? "Follow song" : "All lyrics",
                "pin.lyrics." + timed.Revision, id + ".mode").Classes("secondary"));
        parts.Add(UI.Row(id + ".header", header.ToArray()).Classes("filters","pin-header"));
        if (lyrics)
        {
            parts.Add(PinnedLyrics(id, player));
            if (player != null && loaded is { Lyrics.Cues.Length: > 0 } active)
                parts.Add(UI.Row(id + ".cue", player.CueButton(id + ".earlier", "Previous line", active.Lyrics.Cues, false).Classes("secondary","stretch"),
                    player.CueButton(id + ".later", "Next line", active.Lyrics.Cues, true).Classes("secondary","stretch")).Classes("filters"));
        }
        parts.Add(Progress(id, player));
        parts.Add(Transport(id, player, full, moves));
        if (full) parts.Add(VolumeRow(id, player));
        if (queue)
        {
            parts.Add(UI.Text("Up next", id + ".heading").Classes("label"));
            parts.Add(UpcomingRows(id, dock));
            if (queueNotice.Current is { } toast) parts.Add(toast);
        }
        var root = UI.Stack(id + ".root", parts.ToArray()).Classes(dock ? "player-flyout" : "pin");
        if (queue && !dock) root = root.AddClasses("pin-short-queue");
        if (moves.Previous != null) root = root.Shortcut(ControllerButton.LeftBumper, "previous", "Previous song");
        if (moves.Next != null) root = root.Shortcut(ControllerButton.RightBumper, "next", "Next song");
        return root;
    }

    private WidgetElement PinnedLyrics(string id, MediaPlayerElement? player)
    {
        if (player != null && loaded is { Lyrics.Cues.Length: > 0 } session && pinReadingRevision != session.Revision)
        {
            var sheet = session.Lyrics;
            return UI.Stack(id + ".stage",
                player.TimedText(id + ".before", sheet.Previous, "").Classes("lyric-neighbor","pin-neighbor"),
                player.TimedText(id + ".current", sheet.Cues, "♪").Classes("lyric-active","pin-current"),
                player.TimedText(id + ".after", sheet.Next, sheet.Cues[0].Text).Classes("lyric-neighbor","pin-neighbor"))
                .Classes("lyric-stage","pin-stage");
        }
        var lyrics = lists[Page.Lyrics];
        return lyrics.Items.Count > 0 ? UI.CollectionList(id + ".lines", lyrics, 46, "Lyrics").Classes("list") :
            UI.Text("No lyrics for this song", id + ".empty").Classes("list", "hint");
    }

    private IEnumerable<Occurrence> UpcomingEntries()
    {
        var index = library.Index;
        for (int i = 0; i < 10 && library.Neighbor(index, 1) is { } entry && entry.Id != library.CurrentId; i++)
        {
            yield return entry;
            index = (index + 1) % library.Queue.Count;
        }
    }

    private readonly record struct UpcomingTarget(Occurrence Entry, Recording Track, string? Artwork,
        bool First, bool Available, bool Playable);

    private readonly WidgetCollectionItems<UpcomingTarget> upcomingRows;

    private static bool CanUseUpcoming(UpcomingTarget target, string command) => command switch
    {
        "pin.play" => target.Playable,
        "pin.next" => target.Playable && !target.First,
        "pin.remove" => target.Available,
        _ => false
    };

    private UpcomingTarget[] UpcomingTargets(bool artwork = false) =>
        UpcomingEntries().Select((entry, index) =>
        {
            var track = library.Songs[entry.RecordingId];
            bool visible = Visible(track);
            bool playable = visible && CanAttempt(track);
            return new UpcomingTarget(entry, track, artwork && playable ? Art(track) : null, index == 0, visible, playable);
        }).ToArray();

    private void EditUpcoming(UpcomingTarget target, bool next)
    {
        if (next ? library.QueueSong(target.Track.Id, true, target.Entry.Id) == null :
            !library.EditQueue(target.Entry.Id, null)) return;
        queueNotice.Show(UI.Toast(next ? "Playing next" : "Removed from queue",
            WidgetPlayerTimeline.Label(target.Track.Tags.Title), ToastTone.Success, "queue.feedback", TimeSpan.FromSeconds(2)));
        Save();
    }

    private WidgetElement UpcomingRows(string id, bool dock)
    {
        var rows = upcomingRows.Capture(UpcomingTargets(artwork: true));
        return rows.Count == 0 ? UI.Text("End of queue", id + ".end").Classes("hint") :
            UI.VerticalScroll(id + ".preview", rows.ToArray()).Classes(dock ? "queue-flyout" : "queue-preview");
    }

    private static WidgetElement UpcomingRow(UpcomingTarget target, WidgetItemActions actions)
    {
        var track = target.Track;
        var key = "upcoming." + target.Entry.Id;
        if (!CanUseUpcoming(target, "pin.play"))
        {
            var label = target.Available ? track.Tags.Title : "Unavailable track";
            var details = UI.Stack(key + ".copy", UI.Text(label, key + ".title").Classes("review-title"),
                UI.Text("Source unavailable", key + ".hint").Classes("credit")).Classes("stretch");
            // Disabled primary buttons cannot open a menu.
            return CanUseUpcoming(target, "pin.remove") ? UI.Row(key, details,
                UI.IconButton(WidgetGlyph.Delete, actions.Bind("pin.remove"), key + ".remove",
                    WidgetPlayerTimeline.Label("Remove from queue · " + label)).Classes("action"))
                .Classes("filters", "pin-queue-row") : details;
        }
        var row = SongLine(track.Tags.Title, track.Tags.Credit, track.Tags.Clock,
            target.Artwork, actions.Bind("pin.play"), key).Classes("entry","pin-queue-row")
            .ContextMenuShortcut(ControllerButton.Menu);
        if (CanUseUpcoming(target, "pin.next")) row = row.ContextAction(actions.Bind("pin.next"), "Play next");
        return row.ContextAction(actions.Bind("pin.remove"), "Remove from queue");
    }

    private void HandlePinAction(string action)
    {
        if (action == "pin.star." + library.CurrentId && library.Current is { } song)
            Favorite(song.Id);
        else if (action == "pin.retry." + revision && CanRetryHere && library.Index >= 0)
            _ = Play(library.Queue[library.Index]);
        else if (loaded is { } session && action == "pin.lyrics." + session.Revision)
            pinReadingRevision = pinReadingRevision == session.Revision ? null : session.Revision;
        else
        {
            if (!upcomingRows.TryResolve(action, UpcomingTargets(), out var command)) return;
            if (command.Command == "pin.play") _ = Play(command.Item.Entry);
            else EditUpcoming(command.Item, command.Command == "pin.next");
        }
        Refresh();
    }
}
