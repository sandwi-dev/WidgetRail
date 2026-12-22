using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private readonly PinnedLayoutHandle compactLayout, upNextLayout;
    private long? pinReadingRevision;
    private long upcomingSelection;
    private readonly WidgetToastSlot queueNotice;

    public override ValueTask OnPinnedLayoutSelectionChangedAsync(string? layoutId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            ++upcomingSelection;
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

    private WidgetElement UpcomingRows(string id, bool dock)
    {
        var rows = new List<WidgetElement>();
        foreach (var entry in UpcomingEntries())
        {
            var track = library.Songs[entry.RecordingId];
            var available = Visible(track);
            var playable = available && CanAttempt(track);
            // The row follows its occurrence across updates. Actions belong to
            // the selection and order in which the user saw that occurrence.
            var key = "upcoming." + entry.Id;
            var target = $"{entry.Id}.{upcomingSelection}.{rows.Count}";
            if (!playable)
            {
                // A disabled Play control also disables its menu. Leave a separate
                // removal target for known recordings with no playable source.
                var label = available ? track.Tags.Title : "Unavailable track";
                var details = UI.Stack(key + ".copy", UI.Text(label, key + ".title").Classes("review-title"),
                    UI.Text("Source unavailable", key + ".hint").Classes("credit")).Classes("stretch");
                rows.Add(available ? UI.Row(key, details,
                    UI.IconButton(WidgetGlyph.Delete, "pin.remove." + target, key + ".remove",
                        WidgetPlayerTimeline.Label("Remove from queue · " + label)).Classes("action"))
                    .Classes("filters", "pin-queue-row") : details);
                continue;
            }
            var row = SongLine(track.Tags.Title, track.Tags.Credit, track.Tags.Clock,
                Art(track), "pin.play." + target, key).Classes("entry","pin-queue-row")
                .ContextMenuShortcut(ControllerButton.Menu);
            if (rows.Count > 0) row = row.ContextAction("pin.next." + target, "Play next");
            rows.Add(row.ContextAction("pin.remove." + target, "Remove from queue"));
        }
        return rows.Count == 0 ? UI.Text("End of queue", id + ".end").Classes("hint") :
            UI.VerticalScroll(id + ".preview", rows.ToArray()).Classes(dock ? "queue-flyout" : "queue-preview");
    }

    private void HandlePinAction(string action)
    {
        if (action == "pin.star." + library.CurrentId && library.Current is { } song)
            Favorite(song.Id);
        else if (action == "pin.retry." + revision && CanRetryHere && library.Index >= 0)
            _ = Play(library.Queue[library.Index]);
        else if (loaded is { } session && action == "pin.lyrics." + session.Revision)
            pinReadingRevision = pinReadingRevision == session.Revision ? null : session.Revision;
        else if (action.Split('.') is ["pin", var command, var key, var selection, var position] &&
            upNextLayout.IsSelected && !upNextLayout.SelectionCancellationToken.IsCancellationRequested &&
            long.TryParse(selection, out var generation) && generation == upcomingSelection &&
            int.TryParse(position, out var index) && index is >= 0 and < 10 &&
            UpcomingEntries().ElementAtOrDefault(index) is { } selected && selected.Id == key &&
            library.Songs.TryGetValue(selected.RecordingId, out var track) && Visible(track))
        {
            if (command == "play" && CanAttempt(track)) _ = Play(selected);
            else if ((command == "next" && index > 0 && CanAttempt(track) && library.QueueSong(track.Id, true, selected.Id) != null) ||
                     (command == "remove" && library.EditQueue(selected.Id, null)))
            {
                queueNotice.Show(UI.Toast(command == "next" ? "Playing next" : "Removed from queue",
                    WidgetPlayerTimeline.Label(track.Tags.Title), ToastTone.Success, "queue.feedback", TimeSpan.FromSeconds(2)));
                Save();
            }
            else return;
        }
        else return;
        Refresh();
    }
}
