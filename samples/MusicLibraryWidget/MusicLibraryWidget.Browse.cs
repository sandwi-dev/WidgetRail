using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private enum Page { Home, Search, Library, Now, Add, Album, Artist, List, Details, Sources, Confirm, AddTo, Lyrics, Discover, Review, Exports,
        Find, Results, Files, Cache, SourceReview, Collection, Match, ProviderAlbum, Mix, Explore, Shelf, ArtistMatches, Credits }
    private enum Kind { Song, Album, Artist, Playlist, Queued, Source, Choice, Line, Export, Archive, Proposal, Online, Credit }
    private sealed record Row(string Key, Kind Kind, string Target, string Title, string Subtitle,
        string Badge, string? Artwork = null, bool Selected = false, bool Favorite = false,
        int PlaylistIndex = -1, bool CanSplit = false, bool RemoteSong = false, string? Representative = null);
    private sealed record Query(Page Page, string Scope, bool Posters = false);
    private readonly Dictionary<Page, WidgetLoadedCollection<Query, Row>> lists = [];
    private ScrollRevealRequest? queueReveal;
    private string filter = "Songs", searchSource = "All", search = "", sourceSearch = "";
    private string? album, artist, detail, playlist, candidate, playlistSong;
    private Recording? PlaylistSong => playlistSong != null && library.Songs.TryGetValue(playlistSong, out var song) && Visible(song) ? song : null;
    private Recording? Detail => detail != null && library.Songs.TryGetValue(detail, out var song) && Visible(song) ? song : null;
    private Playlist? SelectedList => library.Playlists.FirstOrDefault(list => list.Id == playlist);
    private static string Scroll(Page page) => "music.list." + page;

    private void InitializeLists()
    {
        InitializeRails();
        foreach (var page in Enum.GetValues<Page>())
        {
            if (page is Page.Add or Page.Details or Page.Confirm or Page.Find or Page.Cache or Page.SourceReview or Page.Match) continue;
            lists[page] = CreateLoadedCollection<Query, Row>("songs." + page, page + ".", new(page, ""), [], new()
            {
                PreserveOccurrences = true,
                ReportLargeMoves = page == Page.Now,
                ItemKey = item => new(item.Key),
                RenderItem = (query, row, _) => RenderRow(query, row),
                OnAction = HandleRow,
                ResolveArtwork = (_, row, handle, token) => row.Artwork == handle.Value ?
                    OnResolveArtworkAsync(handle, token) : ValueTask.FromResult<WidgetEncodedArtwork?>(null)
            });
        }
    }

    private bool Visible(Recording song) => song.Files.Length == 0 ||
        song.Files.Any(f => f.Cloud == null || f.Cloud.AccountId == library.Account);
    private static bool Contains(Tags metadata, string term) =>
        metadata.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        metadata.Artist.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        metadata.Album.Contains(term, StringComparison.OrdinalIgnoreCase);
    // A cover URL learned on Home still causes a network request when an
    // indexed row is realized. Keep restricted searches and their local detail
    // lists on embedded or saved images. The active player has its own scope.
    private bool IndexOnlySearch => searchSource is "Local" or "Library" or "TorBox" &&
        navigation.Value.RootRoute == Page.Search;
    private string? LocalArt(Recording song) => song.Files.FirstOrDefault(f =>
        f.Available && f.Cloud == null && f.Tags.HasArt)?.Id ?? StoredCover(song);
    private string? Art(Recording song) => LocalArt(song) ?? RemoteCover(song);
    private string? RowArt(Recording song) => LocalArt(song) ?? (IndexOnlySearch ? null : RemoteCover(song));

    private string? RemoteCover(Recording song)
    {
        // A stream opened by recording ID may contain no artwork. It must
        // not hide the matching image obtained separately from the catalogue.
        var source = library.Current?.Id == song.Id ? loaded?.File.Stream : null;
        if (source?.Artwork == null) source = LinkedCover(song);
        if (source?.Artwork == null && editions.Count > 0) source = editions.GetValueOrDefault(Edition(song)).Cover;
        return source?.Artwork == null || SavedLocally(song) ? null : Cover(source);
    }

    private AddonTrack? LinkedCover(Recording song) => song.Link == null ? null : direct.GetValueOrDefault(song.Link.Key);

    private enum RefreshReason { Content, Playback, Transport }

    // The SDK already retains immutable rows by occurrence key. Recreate only
    // affected highlights when the membership and ordering are known to hold.
    private IReadOnlyList<Row>? PlaybackRows(Page page, IReadOnlyList<Row> rows, RefreshReason reason)
    {
        // Starting another recording can import a new result or invalidate a
        // local file. Only a state report for the current decoder can skip
        // rebuilding results in these views. Groups and remote rows have no
        // playback badge. Local song results are unique by recording ID.
        if (reason == RefreshReason.Transport && page is Page.Search or Page.Album or Page.Artist)
        {
            if (library.Current is not { } song) return rows;
            for (int i=0; i<rows.Count; i++)
            {
                if (rows[i].Kind != Kind.Song || rows[i].Target != song.Id) continue;
                var updatedSong = TrackRow(song,song.Id);
                if (rows[i] == updatedSong) return rows;
                var results = rows.ToArray();
                results[i] = updatedSong;
                return results;
            }
            return rows;
        }
        if (page == Page.Now && rows.Count == library.Queue.Count && rows.Count > 0)
        {
            var queue = rows.ToArray();
            for (int i=0;i<queue.Length;i++)
            {
                var previous = queue[i];
                if (previous.Key != library.Queue[i].Id || previous.Target != library.Queue[i].RecordingId) return null;
                if (!previous.Selected && previous.Key!=library.CurrentId) continue;
                var song = library.Songs[previous.Target];
                if (!Visible(song)) return null;
                queue[i] = TrackRow(song,null,previous.Key);
            }
            return queue;
        }
        if (page != Page.List && !(page == Page.Library && filter=="Songs") ||
            rows.Count==0 || rows[0].Kind!=Kind.Song) return null;
        var current = library.Current;
        var index = library.Index;
        var origin = index>=0 ? library.Queue[index].PlaylistRow : null;
        bool repeated = current != null && page==Page.List && SelectedList is { } list &&
            Array.IndexOf(list.Entries,current.Id)!=Array.LastIndexOf(list.Entries,current.Id);
        var updated = rows.ToArray();
        for (int i=0; i<updated.Length; i++)
        {
            var row = updated[i];
            if (!row.Selected && row.Target!=current?.Id) continue;
            updated[i] = TrackRow(library.Songs[row.Target], !repeated || origin==row.Key ? current?.Id : null,
                listKey:row.Key) with { PlaylistIndex=row.PlaylistIndex };
        }
        return updated;
    }

    private void Refresh(RefreshReason reason = RefreshReason.Content)
    {
        ScheduleNext();
        UpdateRetryAvailability();
        var page = navigation.Value.Route;
        if (navigation.Value.RootRoute != Page.Discover && mixIds != null &&
            (mixIds.Contains(library.Current?.Id) || library.History.Any(id => mixIds.Contains(id))))
            mixIds = null;
        if (IndexOnlySearch)
        {
            Operations.Cancel("cover.lookup");
            coverDemand = null;
        }
        // A per-song lookup can open before the parent search completes.
        // Keep the two SDK operations independent for the history of this tab.
        if (navigation.Value.RootRoute != Page.Search && Operations.IsBusy("online")) Operations.Cancel("online");
        if (page != Page.Sources && Operations.IsBusy("online.matches")) Operations.Cancel("online.matches");
        if (page is not (Page.Sources or Page.Match or Page.Confirm or Page.Find or Page.Results or Page.Files or Page.SourceReview))
            sourceMatches = SearchReply.Empty;
        LeaveCredits(page);
        if (page != Page.Explore && Operations.IsBusy("artist.search")) Operations.Cancel("artist.search");
        if (page is not (Page.Explore or Page.Collection or Page.ProviderAlbum)) exploration = null;
        if (page is not (Page.Collection or Page.ProviderAlbum)) collections.Clear();
        else if (page == Page.Collection) collections.Remove(Page.ProviderAlbum);
        if (detailRoute != page && Operations.IsBusy("details")) Operations.Cancel("details");
        if (page != Page.Details && Operations.IsBusy("metadata")) Operations.Cancel("metadata");
        UpdateShelves(page);
        if (page != Page.Match) correction = null;
        if (page is not (Page.Find or Page.Cache or Page.Results or Page.Files or Page.SourceReview))
        {
            if (results != Results.Empty)
            {
                results = Results.Empty;
                tracks = [];
                lists[Page.Results].Publish("Results",new(Page.Results, ""),[]);
                lists[Page.Files].Publish("Files",new(Page.Files, ""),[]);
            }
            proposal = null;
            cache = null;
            hash = "";
        }
        if (page != Page.Review && preview != null)
        {
            preview = null;
            lists[Page.Review].Publish("Review", new(Page.Review, ""), []);
        }
        if (page is not (Page.Review or Page.Exports) && exports.Count > 0)
        {
            exports.Clear();
            lists[Page.Exports].Publish("Exports", new(Page.Exports, ""), []);
        }
        if (page != Page.Now) queueReveal = null;
        var lyrics = lists[Page.Lyrics];
        string lyricScope = loaded == null ? "" : $"{loaded.Revision}.{lyricVersion}";
        if (lyrics.Context.Scope != lyricScope)
            lyrics.Publish("Lyrics." + lyricScope, new(Page.Lyrics, lyricScope), Entries(Page.Lyrics).ToArray());
        if (page != Page.Lyrics && lists.TryGetValue(page, out var list))
        {
            var scope = page switch
            {
                Page.Album => album,
                Page.Artist => artist,
                Page.Explore => exploration?.Key,
                Page.ArtistMatches => artist,
                Page.Credits => Library.Id(discography?.Identity?.ToString("N") ?? "",creditSource ?? ""),
                Page.Shelf => openedShelf,
                Page.List => playlist,
                Page.Library => filter,
                Page.Search => Library.Id(searchSource, searchKind, search, onlineVersion.ToString()),
                Page.Collection or Page.ProviderAlbum => CurrentCollection?.Item.Key,
                Page.Sources => Library.Id(detail ?? "", sourceSearch),
                Page.AddTo => playlistSong,
                Page.Results or Page.Files => searchVersion.ToString(),
                _ => ""
            };
            var query = new Query(page, scope ?? "", page is Page.Home or Page.Discover ||
                page == Page.Library && filter == "Albums");
            var rows = (reason != RefreshReason.Content && list.Context == query ? PlaybackRows(page,list.Items,reason) : null) ?? Entries(page).ToArray();
            list.Publish(page + "." + query.Scope, query, rows);
            if (page == Page.Now)
            {
                int index = library.Index;
                if (index < 0 || navigation.Value.CollectionReturnFocus != null) queueReveal = null;
                else
                {
                    string id = Scroll(page);
                    var target = list.FocusTarget(id, new(library.Queue[index].Id), index);
                    // Reordering the same playing occurrence is not a request to scroll back to it.
                    if (queueReveal?.IndexedItem?.ItemKey != target.ItemKey)
                        queueReveal = CreateFocusRequest().RevealCollection(list, id, target);
                    else if (queueReveal.IndexedItem != target)
                        queueReveal = queueReveal with { IndexedItem = target };
                }
            }
        }
        RefreshCovers(page);
        Invalidate();
    }

    private Row TrackRow(Recording song, string? active, string? occurrence = null, string? listKey = null)
    {
        var badge = SourcePreview(song).Label;
        var clock = song.Tags.Clock;
        if (clock.Length > 0) badge = badge.Length == 0 ? clock : badge + " · " + clock;
        bool selected = occurrence == null ? active == song.Id : occurrence == library.CurrentId;
        return new(occurrence ?? listKey ?? song.Id, occurrence == null ? Kind.Song : Kind.Queued,
            song.Id, song.Tags.Title, song.Tags.Credit + " · " + song.Tags.Edition,
            selected && loaded != null ? (playing ? "Playing" : confirmed ? "Paused" : "Loaded") :
                selected && occurrence != null ? badge.Length == 0 ? "Current" : "Current · " + badge : badge,
            RowArt(song), selected && (loaded != null || occurrence != null), library.Favorites.Contains(song.Id));
    }

    private string MixHeading { get; set; } = "Your library mix";

    // Keep the shelf and its expanded list in the same order while the user
    // browses. The queue still owns occurrences and order after selection.
    private string[]? mixIds;
    private int mixLibrarySize;
    private string? mixAccount;
    private IEnumerable<Recording> LocalMix()
    {
        if (mixIds == null || library.SavedCount != mixLibrarySize || mixAccount != library.Account)
        {
            var recent = library.History.ToHashSet();
            var artists = library.History.Select(id => library.Songs.GetValueOrDefault(id))
                .OfType<Recording>().Where(Visible).Select(s => s.Tags.Artist).Where(a => a.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var current = library.Current?.Id;
            var candidates = library.Saved.Where(song => song.Id != current && !recent.Contains(song.Id) &&
                Visible(song) && CanAttempt(song));
            mixIds = LibraryMix.Build(candidates, library.Favorites, artists);
            MixHeading = recent.Count == 0 ? "Your library mix" : "Outside your recent plays";
            if (mixIds.Length == 0 && recent.Count > 0)
            {
                // All playable songs may fit in the 100-item history. Give the
                // oldest half another turn, excluding the current recording.
                var revisits = library.History.AsEnumerable().Reverse()
                    .Select(id => library.Songs.GetValueOrDefault(id)).OfType<Recording>()
                    .Where(s => library.SavedSong(s.Id) && s.Id != current && Visible(s) && CanAttempt(s))
                    .ToArray();
                mixIds = LibraryMix.Build(revisits.Take((revisits.Length + 1) / 2), library.Favorites, artists);
                MixHeading = "Listen again";
            }
            SelectArtists();
            mixAccount = library.Account;
            mixLibrarySize = library.SavedCount;
        }
        foreach (var id in mixIds)
            if (library.Songs.TryGetValue(id, out var song) && Visible(song) && CanAttempt(song))
                yield return song;
    }

    private IEnumerable<Row> Entries(Page page)
    {
        IEnumerable<Recording> Tracks(IEnumerable<string> ids) =>
            ids.Select(id => library.Songs.GetValueOrDefault(id)).OfType<Recording>().Where(Visible);
        IEnumerable<Recording> all = library.Saved.Where(Visible);
        string? active = library.Current?.Id;
        IEnumerable<Recording> tracks;
        switch (page)
        {
            case Page.Files or Page.Results:
                foreach (var entry in DiscoveryRows(page)) yield return entry;
                yield break;
            case Page.Exports:
                foreach (var (key, export) in exports)
                    yield return new(key, Kind.Export, key, export.Collection.Name, export.Provider, Count(export.Collection.Tracks.Length));
                yield break;
            case Page.Review when preview != null:
                for (int index = 0; index < preview.Tracks.Length; index++)
                {
                    var entry = preview.Tracks[index];
                    var song = library.Songs.GetValueOrDefault(entry.Id) ?? entry;
                    var status = preview.States?[index] ?? library.Selected(song)?.Origin ?? "Needs a source";
                    yield return new("review." + index, Kind.Line, "", WidgetPlayerTimeline.Label(
                        $"{index + 1}.  {song.Tags.Title}"), song.Tags.Artist, status);
                }
                yield break;
            case Page.Home:
                var recent = Tracks(library.History).Where(s=>library.SavedSong(s.Id)).Take(16).ToArray();
                var releases = recent.Concat(all.Reverse()).DistinctBy(s => s.Release).Take(12).ToArray();
                foreach (var song in releases)
                    yield return new("album." + song.Release, Kind.Album, song.Release,
                        song.Tags.Edition, song.Tags.Credit, recent.Length == 0 ? "Recently added" : "Recently played", Art(song),Representative:song.Id);
                yield break;
            case Page.Library when filter == "Albums":
                foreach (var group in all.GroupBy(s => s.Release).OrderBy(g => g.First().Tags.Edition))
                {
                    var track = group.First();
                    var credit = track.Tags.AlbumArtist.Length > 0 ? track.Tags.AlbumArtist : track.Tags.Credit;
                    yield return new(group.Key, Kind.Album, group.Key, track.Tags.Edition, credit, Count(group.Count()), Art(track));
                }
                yield break;
            case Page.Library when filter == "Artists":
                foreach (var group in all.GroupBy(s => s.Tags.Credit).OrderBy(g => g.Key))
                    yield return new(Library.Id(group.Key), Kind.Artist, group.Key, group.Key,
                        Count(group.Count()), "Artist", Art(group.First()));
                yield break;
            case Page.Library when filter == "Favorites": tracks = Tracks(library.Favorites); break;
            case Page.Library when filter == "History": tracks = Tracks(library.History); break;
            case Page.Discover or Page.Mix:
                tracks = LocalMix();
                break;
            case Page.Library when filter != "Playlists": tracks = all.OrderBy(s => s.Tags.Title); break;
            case Page.Album: tracks = all.Where(s => s.Release == album).OrderBy(s => s.Tags.Disc)
                .ThenBy(s => s.Tags.Track).ThenBy(s => s.Tags.Title); break;
            case Page.Artist: tracks = all.Where(s => s.Tags.Credit == artist).OrderBy(s => s.Tags.Album)
                .ThenBy(s => s.Tags.Disc).ThenBy(s => s.Tags.Track); break;
            case Page.Shelf:
                if (CurrentShelf is { } shelf)
                    foreach (var entry in OnlineRows(shelf.Items)) yield return entry with { Key=entry.Target };
                yield break;
            case Page.ArtistMatches or Page.Credits:
                var credits = page == Page.ArtistMatches ? namesakes : discography;
                if (CanCheckCredits && credits?.Items is { } foundCredits)
                    foreach (var entry in foundCredits)
                        yield return new((entry.Album ? "album." : "artist.") + entry.Id,Kind.Credit,entry.Id,
                            entry.Name,WidgetPlayerTimeline.Label(entry.Description),entry.Label);
                yield break;
            case Page.Explore:
                if (exploration != null)
                    foreach (var match in ArtistRows(exploration)) yield return match;
                yield break;
            case Page.Collection or Page.ProviderAlbum:
                foreach (var remote in OnlineRows(CurrentCollection?.Items ?? [])) yield return remote;
                yield break;
            case Page.Search:
                bool Want(string kind) => searchKind == "All" || searchKind == kind;
                var kind = searchKind switch
                {
                    "Artists" => "artist", "Albums" => "album", "Playlists" => "playlist",
                    "Songs" => "track", _ => null
                };
                foreach (var remote in OnlineRows(online.Items.Where(t => IncludeRemote(t.Provider.Key) &&
                    (kind == null || t.Kind == kind)).ToArray())) yield return remote;
                if (searchSource is not ("All" or "Library" or "Local" or "TorBox")) yield break;
                bool InSource(Recording s) => searchSource is "All" or "Library" ||
                    s.Files.Any(f => f.SourceKey == (searchSource == "Local" ? "local" : "torbox") && f.Eligible(library.Account));
                var found = all.Where(song => Contains(song.Tags, search) && InSource(song)).ToArray();
                bool IncludeGroup(string name) => searchKind != "All" ||
                    search.Length > 0 && name.Contains(search, StringComparison.OrdinalIgnoreCase);
                if (Want("Albums"))
                    foreach (var group in found.Where(s => s.Tags.Album.Length > 0 && IncludeGroup(s.Tags.Album))
                        .GroupBy(s => s.Release).OrderBy(g => g.First().Tags.Edition))
                    {
                        var track = group.First();
                        yield return new("album." + group.Key, Kind.Album, group.Key, track.Tags.Edition,
                            track.Tags.Credit, "Album", RowArt(track));
                    }
                if (Want("Artists"))
                    foreach (var group in found.Where(s => s.Tags.Artist.Length > 0 && IncludeGroup(s.Tags.Credit))
                        .GroupBy(s => s.Tags.Credit).OrderBy(g => g.Key))
                        yield return new("artist." + Library.Id(group.Key), Kind.Artist, group.Key, group.Key,
                            "Artist", "", RowArt(group.First()));
                if (Want("Playlists"))
                    foreach (var list in library.Playlists.Where(p => IncludeGroup(p.Name) &&
                        p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                        (searchSource is "All" or "Library" || Tracks(p.Entries).Any(InSource))))
                        yield return new("playlist." + list.Id, Kind.Playlist, list.Id, list.Name, Count(list.Entries.Length), "Playlist");
                if (!Want("Songs")) yield break;
                tracks = found.OrderBy(s => s.Tags.Title);
                break;
            case Page.Library when filter == "Playlists":
            case Page.AddTo:
                foreach (var list in library.Playlists)
                    yield return new(list.Id, page != Page.AddTo ? Kind.Playlist : Kind.Choice, list.Id, list.Name,
                        Count(list.Entries.Length), page != Page.AddTo ? list.Link?.Service ?? "Playlist" : "Add here");
                yield break;
            case Page.List:
                if (SelectedList != null)
                {
                    // A single copy is unambiguous even if playback began
                    // elsewhere. Never guess between two copies of a song.
                    bool repeated = active != null && Array.IndexOf(SelectedList.Entries, active) !=
                        Array.LastIndexOf(SelectedList.Entries, active);
                    var origin = repeated ? library.Queue.FirstOrDefault(entry => entry.Id == library.CurrentId)?.PlaylistRow : null;
                    for (int index = 0; index < SelectedList.Entries.Length; index++)
                    {
                        var song = library.Songs[SelectedList.Entries[index]];
                        if (!Visible(song)) continue;
                        var key = Library.Id(playlist!, song.Id, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        yield return TrackRow(song, !repeated || origin == key ? active : null, listKey: key) with
                            { PlaylistIndex = index };
                    }
                }
                yield break;
            case Page.Now:
                foreach (var entry in library.Queue)
                {
                    var song = library.Songs[entry.RecordingId];
                    yield return Visible(song) ? TrackRow(song, active, entry.Id) :
                        new(entry.Id, Kind.Queued, song.Id, "Unavailable track", "Account disconnected", "Unavailable");
                }
                yield break;
            case Page.Sources when Detail != null:
                if (sourceMatches.Song == Detail.Id)
                    foreach (var remote in OnlineRows(sourceMatches.Items, Detail)) yield return remote;
                var own = Detail.Files.Select(file => file.Id).ToHashSet();
                foreach (var file in all.SelectMany(song => song.Files)
                    .Where(f => f.Cloud == null || f.Cloud.AccountId == library.Account)
                    .Where(f => own.Contains(f.Id) || f.Id == Detail.Preferred || f.Available &&
                        (sourceSearch.Length == 0 ? f.Tags.Title.Equals(Detail.Tags.Title, StringComparison.OrdinalIgnoreCase) :
                            Contains(f.Tags, sourceSearch) || f.Name.Contains(sourceSearch, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(f => own.Contains(f.Id)))
                {
                    var status = !file.Eligible(library.Account) ? "Unavailable" :
                        file.Id == Detail.Preferred ? "Preferred" : own.Contains(file.Id) ? file.Origin : "Review match";
                    yield return new(file.Id, Kind.Source, file.Id, WidgetPlayerTimeline.Label(file.Name),
                        WidgetPlayerTimeline.Label($"{file.Origin} · {file.Tags.Credit} · {file.Tags.Edition} · {file.Tags.Details}"),
                        status, file.Tags.HasArt ? file.Id : null, file.Id == Detail.Preferred,
                        CanSplit: own.Contains(file.Id) && own.Count > 1);
                }
                yield break;
            case Page.Lyrics:
                if (loaded != null)
                    for (int i = 0; i < loaded.Lyrics.Lines.Length; i++)
                        yield return new("line." + i, Kind.Line, "", loaded.Lyrics.Lines[i], "", "");
                yield break;
            default: yield break;
        }
        foreach (var song in tracks) yield return TrackRow(song, active);
    }

    private static string Count(int n) => n == 1 ? "1 song" : $"{n} songs";

    // Tile requires a state line. A recording without a verified duration or
    // source needs only a title and credit. Avoid manufacturing a type label.
    // Keep missing sleeves distinct without loading more artwork. Take whole
    // text elements so combining marks and multi-codepoint emoji stay intact.
    private static WidgetElement AlbumFallback(string id, string title)
    {
        return UI.Stack(id + ".disc", UI.Text(Initials(title),id+".initials").Classes("monogram"))
            .Classes("album-disc","sleeve-tone-"+(title.Length%3));
    }

    private static string Initials(string title)
    {
        var words = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Concat(words.Take(2).Select(word => System.Globalization.StringInfo.GetNextTextElement(word)))
            .ToUpperInvariant();
        if (initials.Length is 0 or > 16) initials = "♪";
        return initials;
    }

    private static ActionSurfaceElement SongLine(string title,string credit,string clock,string? artwork,string action,string id,
        bool? playingNow = null, bool navigate = false)
    {
        WidgetElement icon = artwork == null
            ? UI.Stack(id+".placeholder", UI.Icon(WidgetGlyph.Music,id+".icon","Song").Classes("track-note")).Classes("line-art","track-placeholder")
            : UI.Artwork(new(artwork),id+".cover","Album artwork").Classes("line-art");
        var state = playingNow switch { true => "Playing", false => "Paused", null => "" };
        var label = WidgetPlayerTimeline.Label(string.Join(" · ", new[] {state,title,credit,clock}.Where(s=>s.Length>0)));
        var content = UI.Stack(id+".content",UI.Text(title,id+".title").Classes("review-title"),
            UI.Text(credit,id+".subtitle").Classes("credit")).Classes("stretch");
        if (navigate)
            return UI.ActionSurface(action,id,label,ActionSurfaceOrientation.Horizontal,icon,content,
                UI.Icon(WidgetGlyph.ChevronRight, id+".arrow","Open album").Classes("destination-arrow"));
        var duration = UI.Text(clock,id+".time").Classes("time");
        return playingNow is bool active
            ? UI.ActionSurface(action,id,label,ActionSurfaceOrientation.Horizontal,icon,content,
                UI.Icon(active ? WidgetGlyph.Play : WidgetGlyph.Pause, id+".activity",state).Classes("playing-mark"),duration)
            : UI.ActionSurface(action,id,label,ActionSurfaceOrientation.Horizontal,icon,content,duration);
    }

    private static ActionSurfaceElement OnlineActions(ActionSurfaceElement tile, Row row) =>
        tile.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("play.next","Play next")
            .ContextAction("append","Add to queue")
            .ContextAction("keep","Save to library")
            .ContextAction(row.Favorite ? "unfavorite" : "favorite", row.Favorite ? "Remove from favorites" : "Add to favorites");

    private static ActionSurfaceElement SongActions(ActionSurfaceElement tile, Row row)
    {
        tile = tile.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("play.next", "Play next", disabled: row.Kind == Kind.Queued && row.Selected)
            .ContextAction("info", "Track information")
            .ContextAction("favorite", row.Favorite ? "Remove from favorites" : "Add to favorites")
            .ContextAction("add-list", "Add to playlist")
            .ContextAction("sources", "Choose source");
        if (row.Kind == Kind.Queued)
            return tile.ContextAction("earlier", "Move up").ContextAction("later", "Move down")
                .ContextAction("remove", "Remove from queue", disabled: row.Selected);
        tile = tile.ContextAction("append", "Add to queue");
        return row.PlaylistIndex >= 0 ? tile.ContextAction("remove-list", "Remove from playlist") : tile;
    }

    private WidgetElement RenderRow(Query query, Row row)
    {
        string id = "row." + row.Key;
        if (query.Page == Page.Review)
        {
            var caption = row.Subtitle.Length > 0 ? WidgetPlayerTimeline.Label(row.Subtitle + "  ·  " + row.Badge) : row.Badge;
            return UI.ReadingGroup(id, WidgetPlayerTimeline.Label(row.Title + "  " + caption), ActionSurfaceOrientation.Vertical,
                UI.Text(row.Title, id + ".title").Classes("review-title"),
                UI.Text(caption, id + ".status").Classes("credit","review-caption")).Classes("review-item");
        }
        if (row.Kind == Kind.Credit && query.Page == Page.Credits && CreditSource == null)
            return UI.ReadingGroup(id, row.Title, ActionSurfaceOrientation.Vertical,
                UI.Text(row.Title,id+".name").Classes("label"),
                UI.Text(row.Subtitle+" · "+row.Badge,id+".credit").Classes("hint"));
        if (row.Kind == Kind.Line) return UI.ReadingGroup(id, row.Title, ActionSurfaceOrientation.Vertical,
            UI.Text(row.Title, id + ".text").Classes("lyric"));
        if (query.Posters)
        {
            var poster = UI.ActionSurface("open", id, WidgetPlayerTimeline.Label(string.IsNullOrWhiteSpace(row.Subtitle) ?
                row.Title : row.Title + " · " + row.Subtitle),
                ActionSurfaceOrientation.Vertical,
                row.Artwork != null ? UI.Artwork(new(row.Artwork),id+".cover","Album artwork").Classes("album-cover") :
                    AlbumFallback(id,row.Title),
                UI.Text(row.Title, id + ".name").Classes("album-name"),
                UI.Text(row.Subtitle, id + ".artist").Classes("credit","album-credit")).Classes("release");
            return row.RemoteSong ? OnlineActions(poster, row) : row.Kind == Kind.Song ? SongActions(poster, row) : poster;
        }
        var artwork = row.Artwork != null ? TileArtwork.FromHandle(new(row.Artwork), "Album artwork") :
            TileArtwork.FromGlyph(WidgetGlyph.Music, "Music");
        var tile = (row.Badge.Length == 0
            ? SongLine(row.Title,row.Subtitle,"",row.Artwork,"open",id)
            : UI.Tile(row.Title,row.Badge,"open",id,subtitle:string.IsNullOrWhiteSpace(row.Subtitle) ? null : row.Subtitle, artwork:artwork))
            .Selected(row.Selected).Classes("track");
        if (row.RemoteSong && query.Page != Page.Sources)
            tile = OnlineActions(tile, row);
        if (row.Favorite)
            tile = tile with
            {
                AccessibilityLabel = WidgetPlayerTimeline.Label("Favorite · " + tile.AccessibilityLabel),
                Children = [.. tile.Children, UI.Icon(WidgetGlyph.FavoriteFilled, id + ".star", "Favorite").Classes("saved-star")]
            };
        if (row.Kind is Kind.Song or Kind.Queued)
            return SongActions(tile, row);
        if (row.CanSplit) tile = tile.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("split", "Keep as a separate recording");
        return tile;
    }

    public override async ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(WidgetArtworkHandle handle,
        CancellationToken cancellationToken = default)
    {
        if (SavedArtwork.Valid(handle.Value))
        {
            var saved = await artwork.ReadAsync(handle.Value,cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                if (!AllowedImage(handle.Value)) return null;
                if (saved == null && IsActive)
                {
                    coverDemand = null;
                    RefreshCovers(navigation.Value.Route);
                }
                return saved;
            }
        }
        MusicFile? file;
        PickedAudioCover? selected;
        AddonTrack? remote;
        lock (gate)
        {
            file = library.File(handle.Value);
            selected = file?.Picked != null && loaded?.File.Picked == file.Picked ? loaded.Cover : null;
            remote = covers.GetValueOrDefault(handle.Value);
        }
        if (remote?.ShelfCover is { } alias)
        {
            int epoch = Shelves.Generation, generation = artwork.Generation;
            var saved = await Task.Run(()=>Shelves.Cover(alias,epoch),cancellationToken).ConfigureAwait(false);
            var image = saved == null ? null : await artwork.ReadAsync(saved,cancellationToken).ConfigureAwait(false);
            if (image == null && remote.Artwork != null &&
                await Eclipse.ReadCoverAsync(remote.Artwork,cancellationToken).ConfigureAwait(false) is { } response)
            {
                image = response.Image;
                if (response.MayStore && await artwork.PutAsync(remote.Provider.Key,image,generation,cancellationToken)
                        .ConfigureAwait(false) is { } handleKey)
                    await Task.Run(()=>Shelves.RememberCover(alias,handleKey,epoch,cancellationToken),cancellationToken)
                        .ConfigureAwait(false);
            }
            lock (gate) return covers.GetValueOrDefault(handle.Value)==remote && epoch==Shelves.Generation &&
                generation==artwork.Generation ? image : null;
        }
        if (remote?.Artwork != null)
        {
            var art = await Eclipse.ArtworkAsync(remote.Artwork,cancellationToken).ConfigureAwait(false);
            lock (gate) return covers.GetValueOrDefault(handle.Value) == remote ? art : null;
        }
        if (file is not { Tags.HasArt: true, Available: true }) return null;
        try
        {
            if (selected != null)
            {
                var cover = await selected.GetAsync(HostServices.Files, cancellationToken).ConfigureAwait(false);
                lock (gate) return loaded?.Cover == selected && library.File(handle.Value)?.Picked == file.Picked ? cover : null;
            }
            await using var stream = file.Picked != null ?
                await HostServices.Files.OpenReadAsync(file.Picked, cancellationToken).ConfigureAwait(false) :
                LocalMusic.Unchanged(file) ? LocalMusic.Open(file.Path!) : null;
            return stream == null ? null :
                (await AudioTags.ReadAsync(stream, file.Name, true, cancellationToken).ConfigureAwait(false)).Cover;
        }
        catch (Exception e) when (LocalMusic.InvalidFile(e) || e is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        { return null; }
    }
}
