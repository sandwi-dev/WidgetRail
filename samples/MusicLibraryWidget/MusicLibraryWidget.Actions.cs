using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private static readonly Page[] Tabs = [Page.Home, Page.Discover, Page.Search, Page.Library, Page.Now];
    private static readonly string[] Filters = ["Songs", "Albums", "Artists", "Playlists", "Favorites", "History"];
    private static readonly string[] SearchKinds = ["All", "Songs", "Albums", "Artists", "Playlists"];
    private string searchKind = "All";
    private IEnumerable<(string Key, string Name)> SearchSources()
    {
        yield return ("All", "All sources");
        yield return ("Library", "My library");
        yield return ("Local", "Local files");
        yield return ("TorBox", "TorBox");
        foreach (var source in providers.Where(p => p.Enabled && p.Supports("search")))
            yield return (source.Key, ShortName(source.Name));
    }
    private bool IncludeRemote(string key) => searchSource == "All" || searchSource == key;
    private bool settingsOpen;
    private Playlist? pendingUnlink;
    private string? detailOccurrence;

    private void ChangeSection(string action)
    {
        int index = Array.IndexOf(Tabs,navigation.Value.RootRoute);
        navigation.NavigateRoot(Tabs[(index+(action=="tab.next" ? 1 : -1)+Tabs.Length)%Tabs.Length]);
    }

    private ValueTask HandleRow(Query query, Row row, WidgetActionEvent action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (EnterState())
        {
            if (!IsActive || settingsOpen || navigation.Value.Route != query.Page || !CheckAccount()) return ValueTask.CompletedTask;
            var list = lists[query.Page];
            if (query != list.Context || !list.Items.Contains(row)) return ValueTask.CompletedTask;
            void Push(Page page) => navigation.PushFromCollectionAction(page, action, list.Descriptor);
            var previousRevision = revision;
            var previousRoute = navigation.Value.Route;
            message = null;
            switch (row.Kind)
            {
                case Kind.Online:
                    if (action.ActionId=="open" && row.RemoteSong && query.Page is Page.Collection or Page.ProviderAlbum or Page.Shelf)
                    {
                        var sourcePage = query.Page==Page.Shelf ? CurrentShelf?.Items : CurrentCollection?.Items;
                        var selectedIndex = list.Items.TakeWhile(r=>r.Key!=row.Key).Count();
                        if (sourcePage != null && selectedIndex<sourcePage.Length && sourcePage[selectedIndex].Key==row.Target)
                            StartRemoteList(sourcePage,selectedIndex);
                        break;
                    }
                    var onlineItem = (query.Page == Page.Shelf ? CurrentShelf?.Items ?? [] :
                        query.Page == Page.Sources ? sourceMatches.Items :
                        query.Page == Page.Explore ? exploration?.Items ?? [] : CurrentCollection?.Items ?? online.Items).FirstOrDefault(t => t.Key == row.Target);
                    if (onlineItem == null) break;
                    if (onlineItem.Kind == "track" && query.Page == Page.Sources)
                    {
                        correction = onlineItem;
                        Push(Page.Match);
                    }
                    else if (onlineItem.Kind == "track") UseOnline(onlineItem,action.ActionId,false,row);
                    else
                    {
                        if (query.Page == Page.ProviderAlbum) break;
                        var route = query.Page == Page.Collection ? Page.ProviderAlbum : Page.Collection;
                        if (navigation.PushFromCollectionAction(route, action, list.Descriptor) == WidgetNavigationResult.Changed)
                            OpenCollection(onlineItem);
                    }
                    break;
                case Kind.Archive when results.Albums.FirstOrDefault(a => a.Id == row.Target) is { } selectedAlbum:
                    Find("album",selectedAlbum);
                    break;
                case Kind.Proposal:
                    proposal = (query.Page == Page.Files ? tracks : results.Files).FirstOrDefault(f => f.Id == row.Target);
                    if (proposal != null) Push(Page.SourceReview);
                    break;
                case Kind.Credit when action.ActionId == "open" && CanCheckCredits:
                    if (query.Page == Page.ArtistMatches && namesakes?.Items?.FirstOrDefault(i=>i.Id==row.Target) is { } match &&
                        navigation.PushFromCollectionAction(Page.Credits,action,list.Descriptor)==WidgetNavigationResult.Changed)
                        LoadCredits(match.Name, Guid.ParseExact(match.Id,"N"));
                    else if (query.Page == Page.Credits && discography is { } profile && CreditSource is { } service &&
                        profile.Items?.FirstOrDefault(i=>i.Id==row.Target && i.Name==row.Title) is { } selectedCredit &&
                        navigation.PushFromCollectionAction(Page.Explore,action,list.Descriptor)==WidgetNavigationResult.Changed)
                        ExploreArtist(selectedCredit.Album ? profile.Artist : selectedCredit.Name,service,
                            selectedCredit.Album ? selectedCredit.Name : null);
                    break;
                case Kind.Album: album = row.Target; Push(Page.Album); break;
                case Kind.Artist: artist = row.Target; Push(Page.Artist); break;
                case Kind.Playlist: playlist = row.Target; Push(Page.List); break;
                case Kind.Export when exports.TryGetValue(row.Target, out var item):
                    preview = PlaylistImport.FromService(item.Provider, item.Collection, library, Visible);
                    Push(Page.Review);
                    break;
                case Kind.Choice when PlaylistSong is { } addition:
                    int listIndex = library.Playlists.FindIndex(l => l.Id == row.Target);
                    if (listIndex < 0) break;
                    var target = library.Playlists[listIndex];
                    if (target.Entries.Length >= Library.PlaylistLimit || library.Playlists.Sum(p => p.Entries.Length) >= Library.MaxPlaylistPositions)
                    { message = "Playlist full"; break; }
                    if (!library.Keep([addition.Id])) { message="Song limit reached."; break; }
                    library.Playlists[listIndex] = target with { Entries = [.. target.Entries, addition.Id] };
                    navigation.Back();
                    Confirm("Added to playlist", target.Name);
                    Save();
                    break;
                case Kind.Source when Detail != null:
                    var file = library.File(row.Target);
                    if (action.ActionId == "split" && row.CanSplit)
                    {
                        if (loaded?.File.Id == row.Target || pendingFile?.Id == row.Target)
                        { message = "Stop this file before separating it."; break; }
                        library.Split(Detail.Id, row.Target);
                        Confirm("Recording separated", file?.Name ?? Detail.Tags.Title);
                        Save();
                    }
                    else if (file?.Eligible(library.Account) != true) message = "Add this file again to use it.";
                    else if (Detail.Files.Any(f => f.Id == file.Id)) ChooseSource(file.Id);
                    else { candidate = file.Id; Push(Page.Confirm); }
                    break;
                case Kind.Song or Kind.Queued:
                    if (!library.Songs.TryGetValue(row.Target, out var song) || !Visible(song)) break;
                    switch (action.ActionId)
                    {
                        case "info":
                            detail = row.Target;
                            detailOccurrence = row.Kind == Kind.Queued ? row.Key :
                                row.PlaylistIndex >= 0 ? library.Queue.FirstOrDefault(q => q.PlaylistRow == row.Key)?.Id : null;
                            Push(Page.Details);
                            break;
                        case "sources": detail = row.Target; sourceSearch = ""; Push(Page.Sources); break;
                        case "favorite": Favorite(row.Target); break;
                        case "add-list": playlistSong = row.Target; Push(Page.AddTo); break;
                        case "remove-list" when SelectedList is { } selected && row.PlaylistIndex >= 0 &&
                            row.PlaylistIndex < selected.Entries.Length && selected.Entries[row.PlaylistIndex] == song.Id:
                            library.Playlists[library.Playlists.IndexOf(selected)] = selected with
                            {
                                Entries = selected.Entries.Where((_, i) => i != row.PlaylistIndex).ToArray()
                            };
                            Save();
                            break;
                        case "play.next":
                        case "append":
                            QueueSong(row.Target,action.ActionId=="play.next",row.Kind == Kind.Queued ? row.Key : null);
                            break;
                        case "earlier" or "later" or "remove" when row.Kind == Kind.Queued:
                            if (library.EditQueue(row.Key, action.ActionId switch { "earlier" => -1, "later" => 1, _ => null }))
                                Save();
                            break;
                        case "open" when row.Kind == Kind.Queued:
                            if (!CanAttempt(song)) { detail = row.Target; sourceSearch = ""; Push(Page.Sources); }
                            else if (library.Queue.FirstOrDefault(q => q.Id == row.Key) is { } live) Play(live);
                            break;
                        case "open":
                            if (!CanAttempt(song)) { detail = row.Target; sourceSearch = ""; Push(Page.Sources); }
                            else StartList(list.Items, row.Key);
                            break;
                    }
                    break;
            }
            if (revision==previousRevision || navigation.Value.Route!=previousRoute) Refresh();
        }
        return ValueTask.CompletedTask;
    }

    private void QueueSong(string song, bool next, string? occurrence = null)
    {
        bool idle = library.Index < 0;
        if (library.QueueSong(song,next,occurrence) == null)
        {
            message = occurrence == null ? "Queue full" : "The queue changed. Choose another song.";
            return;
        }
        Confirm(next ? idle ? "First in queue" : "Playing next" : "Added to queue", library.Songs[song].Tags.Title);
        Save();
    }

    private void Favorite(string song)
    {
        if (!library.Keep([song])) { message="Song limit reached."; return; }
        if (!library.Favorites.Add(song)) library.Favorites.Remove(song);
        for (int i = 0; i < rails.Count; ++i)
            if (pages.TryGetValue(rails[i].Context.Scope, out var shelf) && shelf.Shelf.Row.Type == "track")
                PublishShelf(i, shelf);
        Save();
    }

    private void ChooseSource(string? id)
    {
        if (Detail == null) return;
        library.SelectSource(Detail.Id, id);
        if (Detail.Id == library.Current?.Id && (loaded != null || pendingFile != null || retry && id != null) &&
            library.Selected(Detail)?.Id != (pendingFile ?? loaded?.File)?.Id)
            Play(library.Queue[library.Index], confirmed ? playing : loaded?.AutoPlay ?? true, EstimatedPosition());
        if (navigation.Value.Route == Page.Confirm) navigation.Back();
        navigation.Back();
        Confirm(id == null ? "Automatic source selection" : "Preferred source saved", Detail.Tags.Title);
        Save();
    }

    // An individual result has no new list to replace the queue with.
    // Honor an exact queue row, especially when a playlist repeats a song.
    private void PlayIndividual(string song, long position = 0, string? occurrence = null)
    {
        var index = library.Index;
        var selected = occurrence == null ? null :
            library.Queue.FirstOrDefault(q => q.Id == occurrence && q.RecordingId == song);
        if (selected == null && index >= 0 && library.Queue[index].RecordingId == song)
            selected = library.Queue[index];
        if (selected == null)
        {
            var matches = library.Queue.Where(q => q.RecordingId == song).Take(2).ToArray();
            if (matches.Length == 1) selected = matches[0];
        }
        selected ??= library.QueueSong(song,next:true);
        if (selected == null) { message = "Queue full"; return; }
        Play(selected, position: position);
    }

    private void StartList(IReadOnlyList<Row> rows, string? from = null)
    {
        var tracks = rows.Where(row => row.Kind == Kind.Song).ToArray();
        int index = from == null ? 0 : Array.FindIndex(tracks, row => row.Key == from);
        if ((uint)index >= tracks.Length) return;
        // Play all must not discard a working queue just to discover that
        // the first imported song has no recording yet.
        if (!CanAttempt(library.Songs[tracks[index].Target]))
        {
            detail = tracks[index].Target;
            sourceSearch = "";
            navigation.Push(Page.Sources, navigation.Value.Route == Page.Home ? "intro.play" : HeaderTarget(navigation.Value.Route));
            return;
        }
        if (tracks.Length == 1 && navigation.Value.Route == Page.Search)
        {
            PlayIndividual(tracks[0].Target);
            return;
        }
        int start = Math.Max(0, Math.Min(index, tracks.Length - Library.QueueLimit));
        PlayList(tracks.Skip(start).Select(row => Occurrence.Create(row.Target) with
            { PlaylistRow = row.PlaylistIndex >= 0 ? row.Key : null }), index - start);
    }

    private void CommitSearch(string value)
    {
        using var state = EnterState();
        if (!IsActive || !initialized || !CheckAccount() || settingsOpen || pendingUnlink != null ||
            navigation.Value.Route != Page.Search) return;
        jumpRequest = null;
        jump = null;
        message = null;
        search = WidgetPlayerTimeline.Label(value.Trim());
        SearchOnline(search);
        Refresh();
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsActive || action.Phase != ControllerEventPhase.Pressed) return ValueTask.CompletedTask;
        using (EnterState())
        {
            if (!initialized)
            {
                // The stable tabs are visible while the catalogue loads. Preserve
                // the requested destination even if the worker is still reading.
                if (Tabs.Any(tab => action.ActionId=="tab."+tab))
                    navigation.NavigateRoot(Tabs.Single(tab=>action.ActionId=="tab."+tab));
                else if (action.ActionId is "tab.next" or "tab.previous")
                    ChangeSection(action.ActionId);
                else if (action.ActionId=="jump.search") navigation.NavigateRoot(Page.Search);
                Invalidate();
                return ValueTask.CompletedTask;
            }
            if (!CheckAccount()) return ValueTask.CompletedTask;
            var nav = navigation.Value;
            var previousRevision = revision;
            var previousRoute = nav.Route;
            var id = action.ActionId;
            if (id.StartsWith("pin.", StringComparison.Ordinal))
            {
                HandlePinAction(id);
                return ValueTask.CompletedTask;
            }
            if (pendingUnlink is { } linked && id is not ("next" or "previous"))
            {
                if (id == "unlink.cancel") pendingUnlink = null;
                else if (id == "unlink.confirm." + linked.Id)
                {
                    pendingUnlink = null;
                    if (nav.Route == Page.List && ReferenceEquals(SelectedList, linked) && writable)
                    {
                        playlist = Guid.NewGuid().ToString("N");
                        library.Playlists[library.Playlists.IndexOf(linked)] = linked with { Link = null, Id = playlist };
                        Confirm("Playlist unlinked", "The playlist and songs are still in your library.");
                        Save();
                        Refresh();
                    }
                }
                Invalidate();
                return ValueTask.CompletedTask;
            }
            // Leave review data, collection identity and the active playback owner in place.
            if (id is "settings" or "settings.close" or "settings.back" || settingsOpen && id is not ("settings.sync" or "next" or "previous"))
            {
                bool wasOpen = settingsOpen;
                SetupAction(id,action.CommittedText?.Trim());
                if (!wasOpen && settingsOpen) { SuspendShelfRequests(); Operations.Cancel("artist.credits"); }
                if (wasOpen && !settingsOpen)
                {
                    if (navigation.Value.Route is Page.Credits or Page.ArtistMatches) Refresh();
                    else UpdateShelves(navigation.Value.Route);
                }
                Invalidate();
                return ValueTask.CompletedTask;
            }
            var text = action.CommittedText?.Trim();
            message = null;
            if (id is "jump.header" or "jump.player" or "jump.search")
            {
                if (id == "jump.search") navigation.NavigateRoot(Page.Search);
                JumpTo(action, id == "jump.search" ? "search" : id == "jump.header" ? HeaderTarget(nav.Route) : TransportTarget);
                if (id == "jump.search") Refresh();
                return ValueTask.CompletedTask;
            }
            jumpRequest = null;
            jump = null;
            if (navigation.TryHandleBack(action)) { Operations.Cancel("find"); Refresh(); return ValueTask.CompletedTask; }
            void Push(Page page) => navigation.Push(page, action.FocusedElementId ?? action.SourceElementId);
            void PlayerPage(Page page)
            {
                if (nav.Route == page) navigation.ReplaceCurrent(page);
                else navigation.Push(page, "current.more");
            }
            if (nav.Route == Page.Discover && id.StartsWith("discover.album.", StringComparison.Ordinal))
            {
                var songId = id["discover.album.".Length..];
                if (featuredAlbums.Contains(songId) && library.SavedSong(songId) &&
                    library.Songs.TryGetValue(songId,out var release) && Visible(release))
                {
                    album = release.Release;
                    Push(Page.Album);
                    Refresh();
                }
                return ValueTask.CompletedTask;
            }
            if (nav.Route == Page.Discover && id.StartsWith("discover.artist.", StringComparison.Ordinal))
            {
                if (featuredArtists.FirstOrDefault(name => id=="discover.artist."+Library.Id(name)) is { } credit)
                {
                    artist = credit;
                    Push(Page.Artist);
                    Refresh();
                }
                return ValueTask.CompletedTask;
            }
            if (id == CreditAction && artist != null && CanCheckCredits && !Operations.IsBusy("artist.credits"))
            {
                if (nav.Route == Page.Artist)
                {
                    Push(Page.ArtistMatches);
                    LoadCredits(artist,null);
                }
                else if ((nav.Route == Page.ArtistMatches ? namesakes : nav.Route == Page.Credits ? discography : null)
                    is { Error: not null } retryCredit)
                    LoadCredits(retryCredit.Artist,retryCredit.Identity);
                Refresh();
                return ValueTask.CompletedTask;
            }
            if (nav.Route==Page.Credits && ArtistSources().FirstOrDefault(p=>"credits.source."+p.Key==id) is { } nextCredit)
            {
                creditSource=nextCredit.Key;
                Refresh();
                return ValueTask.CompletedTask;
            }
            if (id.StartsWith("explore.", StringComparison.Ordinal) && artist != null)
            {
                if (nav.Route == Page.Artist && !IndexOnlySearch && lists[Page.Artist].Items.Count>0 &&
                    ArtistSources().FirstOrDefault(p=>ArtistAction(artist,p)==id) is { } source)
                {
                    Push(Page.Explore);
                    ExploreArtist(artist,source);
                    Refresh();
                }
                else if (nav.Route == Page.Explore && exploration is { Error: not null } failed &&
                    failed.Key == id && (failed.Artist == artist || discography != null) && ArtistSources().Contains(failed.Source))
                {
                    ExploreArtist(failed.Artist,failed.Source,failed.Album);
                    Refresh();
                }
                return ValueTask.CompletedTask;
            }
            if (id == "discover.mix" && nav.Route == Page.Discover && lists[Page.Discover].Items.Count > 0)
            {
                Push(Page.Mix);
                Refresh();
                return ValueTask.CompletedTask;
            }
            if (nav.Route is Page.Home or Page.Discover && id.StartsWith("shelf.all.", StringComparison.Ordinal))
            {
                var key = id["shelf.all.".Length..];
                if(pages.TryGetValue(key,out var selectedShelf) && selectedShelf.Items.Length>0)
                {
                    openedShelf=key;
                    Push(Page.Shelf);
                    Refresh();
                }
                return ValueTask.CompletedTask;
            }
            if (nav.Route==Page.Shelf && id=="shelf.more."+openedShelf && shelfRoute is { } origin)
            {
                ShelfAction(origin,id);
                return ValueTask.CompletedTask;
            }
            if (nav.Route is Page.Home or Page.Discover &&
                (id is "shelves.next" or "shelves.back" || id.StartsWith("shelf.",StringComparison.Ordinal)) &&
                ShelfAction(nav.Route,id)) { Refresh(); return ValueTask.CompletedTask; }
            if (nav.Route == Page.Home && id.StartsWith("home.",StringComparison.Ordinal) && FeaturedList() is { } saved)
            {
                playlist = saved.Id;
                if (id.StartsWith("home.next.",StringComparison.Ordinal))
                {
                    var song = id["home.next.".Length..];
                    if (saved.Entries.Take(3).Contains(song) && library.Songs.TryGetValue(song,out var featured) && Visible(featured))
                        QueueSong(song,true);
                }
                else if (id == "home.list") Push(Page.List);
                else
                {
                    if (saved.Entries.Length==0) { message="This playlist is empty."; Invalidate(); return ValueTask.CompletedTask; }
                    var entries = Entries(Page.List).Take(Library.QueueLimit).ToArray();
                    if (id == "home.shuffle") Random.Shared.Shuffle(entries.AsSpan());
                    var start = id.StartsWith("home.start.",StringComparison.Ordinal) ? entries.FirstOrDefault(e=>id=="home.start."+e.Target)?.Key : null;
                    if (id is "home.shuffle" or "home.play" || start != null) StartList(entries,start);
                }
            }
            else if (Tabs.Any(tab => id == "tab." + tab))
                navigation.NavigateRoot(Tabs.Single(tab => id == "tab." + tab));
            else if (Filters.Any(option => id == "filter." + option))
            {
                filter = Filters.Single(option => id == "filter." + option);
                navigation.NavigateRoot(Page.Library);
            }
            else if (nav.Route == Page.Search && SearchKinds.Any(k => id == "type." + k))
                searchKind = id["type.".Length..];
            else if (nav.Route == Page.Search && SearchSources().Any(s => id == "source." + s.Key))
            {
                searchSource = id["source.".Length..];
                SearchOnline(search);
            }
            else switch (id)
            {
                case "tab.next" or "tab.previous":
                    ChangeSection(id);
                    break;
                case "add": Push(Page.Add); break;
                case "find" when nav.Route is Page.Sources or Page.Search: StartDiscovery(nav.Route == Page.Sources); break;
                case "find.title" when nav.Route == Page.Find: lookup = lookup with { Title = WidgetPlayerTimeline.Label(text) }; break;
                case "find.artist" when nav.Route == Page.Find: lookup = lookup with { Artist = WidgetPlayerTimeline.Label(text) }; break;
                case "find.expand" or "find.collapse" when nav.Route == Page.Find:
                    showEdition = id == "find.expand";
                    Invalidate();
                    return ValueTask.CompletedTask;
                case "find.album" when nav.Route == Page.Find && showEdition: lookup = lookup with { Album = WidgetPlayerTimeline.Label(text) }; break;
                case "find.edition" when nav.Route == Page.Find && showEdition: lookup = lookup with { Edition = WidgetPlayerTimeline.Label(text) }; break;
                case "find.torbox" when nav.Route == Page.Find: Find("torbox"); break;
                case "find.archive" when nav.Route == Page.Find: Find("archive"); break;
                case "advanced.show" or "advanced.hide" when nav.Route is Page.Add or Page.Home:
                    advancedSources = id == "advanced.show";
                    Invalidate();
                    return ValueTask.CompletedTask;
                case "cache.open" when advancedSources && nav.Route is Page.Add or Page.Home && torBox is ITorBoxSearch:
                    Push(Page.Cache);
                    break;
                case "cache.hash" when nav.Route == Page.Cache: hash = text?.ToLowerInvariant() ?? ""; cache = null; break;
                case "cache.check" when nav.Route == Page.Cache: CheckCache(false); break;
                case "cache.submit" when nav.Route == Page.Cache: CheckCache(true); break;
                case "source.accept" when nav.Route == Page.SourceReview: AcceptSource(); break;
                case "settings.sync" when settingsOpen:
                    settingsOpen = false;
                    Sync();
                    break;
                case "streaming" when settingsOpen || nav.Route == Page.SourceReview:
                    if (CommitSources(providers.Select(p => p.Key == "archive" ? p with { Enabled = !p.Enabled } : p).ToArray())) Save();
                    break;
                case "pick": Import(null, choose: true); break;
                case var request when nav.Route == Page.List && writable &&
                    SelectedList is { Link: not null } listToUnlink && request == "unlink." + listToUnlink.Id:
                    pendingUnlink = listToUnlink;
                    Invalidate();
                    return ValueTask.CompletedTask;
                case "exports" when nav.Route is Page.Add or Page.Home: ChooseExports(); break;
                case "import" when text?.Length > 0: Import(text, choose: false); break;
                case "save.import" when nav.Route == Page.Review && preview != null:
                    SaveImport(preview);
                    break;
                case "sync": Sync(); break;
                case "retry.search" when nav.Route == Page.Search && online.Problem != null && !Operations.IsBusy("online"):
                    SearchOnline(search, retryFailed: true);
                    break;
                case "retry.collection" when CurrentCollection is { } collection: OpenCollection(collection.Item); break;
                case "use.match" when nav.Route == Page.Match && correction != null && sourceMatches.Song == Detail?.Id:
                    navigation.Back();
                    UseOnline(correction,"open",true);
                    correction = null;
                    break;
                case "retry.matches" when nav.Route == Page.Sources && Detail is { } song &&
                    sourceMatches.Song == song.Id && sourceMatches.RetryTerm is { } term && !Operations.IsBusy("online.matches"):
                    SearchOnline(term, song, retryFailed: true);
                    break;
                case "matches" when nav.Route == Page.Sources && Detail != null && !Operations.IsBusy("online.matches"):
                    SearchOnline(Detail.Tags.Artist+" "+Detail.Tags.Title, Detail);
                    break;
                case "lookup" when nav.Route == Page.Sources:
                    sourceSearch = WidgetPlayerTimeline.Label(text);
                    if (Detail != null) SearchOnline(sourceSearch,Detail);
                    break;
                case "play.current" when retryHold != null: return ValueTask.CompletedTask;
                case "current.sources" when library.Current != null:
                case "play.current" when library.Current is { } current && Visible(current) && (reviewMatches || !CanAttempt(current)):
                    detail = library.Current.Id;
                    sourceSearch = "";
                    if (nav.Route != Page.Sources) Push(Page.Sources);
                    if (reviewMatches) SearchOnline(library.Current.Tags.Artist + " " + library.Current.Tags.Title, library.Current);
                    break;
                case "play.current" when library.Index >= 0: Play(library.Queue[library.Index], true, library.PositionMs); break;
                case "play.detail" or "resume.detail" when nav.Route != Page.Details || Detail is { } activeSong && HasTransport(activeSong):
                    return ValueTask.CompletedTask;
                case "play.detail" or "resume.detail" when Detail is { } missing && !CanAttempt(missing):
                    sourceSearch = "";
                    Push(Page.Sources);
                    break;
                case "resume.detail" when Detail != null && library.Positions.TryGetValue(Detail.Id, out var bookmark):
                    PlayIndividual(Detail.Id, bookmark, detailOccurrence);
                    break;
                case "play.detail" when Detail != null: PlayIndividual(Detail.Id, occurrence: detailOccurrence); break;

                case "next.detail" when nav.Route == Page.Details && Detail != null:
                    QueueSong(Detail.Id,true,detailOccurrence == library.CurrentId ? null : detailOccurrence);
                    break;
                case "favorite.detail" when Detail != null: Favorite(Detail.Id); break;
                case "favorite.current" when library.Current != null: Favorite(library.Current.Id); break;
                case "current.info" when library.Current is { } info && Visible(info):
                    detail = info.Id;
                    detailOccurrence = library.CurrentId;
                    PlayerPage(Page.Details);
                    break;
                case "current.add" when library.Current is { } songToAdd && Visible(songToAdd):
                    playlistSong = songToAdd.Id;
                    PlayerPage(Page.AddTo);
                    break;
                case "current.album" when library.Current is { Tags.Album.Length: > 0 } release && Visible(release):
                    album = release.Release;
                    PlayerPage(Page.Album);
                    break;
                case "current.artist" when library.Current is { Tags.Artist.Length: > 0 } performer && Visible(performer):
                    artist = performer.Tags.Credit;
                    PlayerPage(Page.Artist);
                    break;

                case "metadata.retry" when nav.Route == Page.Details && Detail != null:
                    BeginMetadata(MetadataMode.All,[Detail.Id]); break;
                case "metadata" when nav.Route==Page.Details && Detail is { } recording: LookupMetadata(recording); break;
                case "detail.sources": sourceSearch = ""; Push(Page.Sources); break;
                case "confirm.source" when nav.Route == Page.Confirm && candidate != null &&
                    library.File(candidate)?.Eligible(library.Account) == true:
                    ChooseSource(candidate); break;
                case "auto.source" when nav.Route == Page.Sources: ChooseSource(null); break;
                case "detail.add" when Detail != null: playlistSong = Detail.Id; Push(Page.AddTo); break;
                case "playlist.new" when writable && text?.Length > 0 &&
                    (nav.Route == Page.AddTo && PlaylistSong != null || nav.Route == Page.Library && filter == "Playlists"):
                case "queue.save" when writable && text?.Length > 0 && nav.Route == Page.Now && library.Queue.Count > 0:
                    if (library.Playlists.Count >= 100) { message = "Playlist limit reached"; break; }
                    var name = WidgetPlayerTimeline.Label(text);
                    if (name.Length == 0) break;
                    var entries = id == "queue.save" ? library.Queue.Select(entry => entry.RecordingId).ToArray() :
                        nav.Route == Page.AddTo && PlaylistSong is { } addition ? [addition.Id] : Array.Empty<string>();
                    if (library.Playlists.Sum(p => p.Entries.Length) + entries.Length > Library.MaxPlaylistPositions)
                    { message = "Playlist storage full"; break; }
                    if (!library.Keep(entries)) { message="Song limit reached."; break; }
                    library.Playlists.Add(new(Guid.NewGuid().ToString("N"), name, entries));
                    if (nav.Route == Page.AddTo) navigation.Back();
                    Confirm("Playlist saved", name);
                    Save();
                    break;
                case "repeat":
                    library.Repeat = library.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
                    Confirm("Repeat", library.Repeat switch { RepeatMode.All => "All songs", RepeatMode.One => "Current song", _ => "Off" }, ToastTone.Info);
                    Save();
                    break;
                case "shuffle": library.Shuffle(); Save(); break;
                case "next" or "previous":
                    var direction = id == "next" ? 1 : -1;
                    if (Destination(direction) != null && library.Adjacent(direction) is { } adjacent) _ = AdvanceAsync(adjacent,new(direction));
                    break;
                case "lyrics": readingRevision = null; Push(Page.Lyrics); break;
                case "lyrics.file" when nav.Route == Page.Lyrics: ChooseLyrics(); break;
                case "lyrics.follow" when nav.Route == Page.Lyrics && FollowingLyrics: RevealLine(); break;
                case "lyrics.sync" when nav.Route == Page.Lyrics: readingRevision = null; break;
                case "stop": Stop(); break;
            }
            if (revision==previousRevision || navigation.Value.Route!=previousRoute) Refresh();
        }
        return ValueTask.CompletedTask;
    }
}
