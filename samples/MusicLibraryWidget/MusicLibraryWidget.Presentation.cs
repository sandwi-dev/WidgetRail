using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private static readonly WidgetIcon Mark = WidgetIcon.PackageSvg("library.mark",
        WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Music);

    public override WidgetView Render()
    {
        lock (gate)
        {
            var nav = navigation.Value;
            var page = nav.Route;
            var list = lists.GetValueOrDefault(page);
            var moves = new Destinations(Destination(-1),Destination(1));
            var sections = UI.SegmentedTabs("tabs", "tab." + nav.RootRoute,
                Tabs.Select(tab => new SegmentedTab("tab." + tab,
                    tab == Page.Now ? "Now playing" : tab.ToString(), "tab." + tab)).ToArray());
            sections = sections with
            {
                Children = sections.Children.Select(child => child.TransitionSelection("music.tabs",
                    nav.RootRoute.ToString(),Array.IndexOf(Tabs,nav.RootRoute))).ToArray()
            };
            var enabled = providers.Where(p => !p.Native && p.Enabled).ToArray();
            var connected = enabled.Length switch
            {
                0 => "",
                1 => ShortName(enabled[0].Name)+" connected",
                _ => enabled.Length+" sources connected"
            };
            List<WidgetElement> content =
            [
                UI.Row("top", UI.Icon(Mark, "brand.icon", "Music Library").Classes("brand"),
                    UI.Text("Music Library", "brand.name").Classes("title", "stretch"),
                    UI.Text(connected,"connection").Classes("connection"),
                    UI.IconButton(WidgetGlyph.Folder,"add","add","Add music").Disabled(!initialized || page == Page.Add).Classes("action"),
                    UI.IconButton(WidgetGlyph.Settings,"settings","settings","Music Library settings").Disabled(!initialized).Classes("action")).Classes("top"),
                sections.Classes("tabs")
            ];
            string? status = saveWarning ?? (Operations.IsBusy("import") ? "Checking music files…" : message ?? (retryHold == null ? playbackProblem?.Description : playbackProblem?.Summary));
            if (status != null) content.Add(UI.Text(status, "feedback").Classes("feedback"));
            var focus = "tab." + nav.RootRoute;
            if (!initialized) content.Add(UI.LoadingIndicator("opening"));
            else
            {
                // A single transition boundary keeps the player and tab strip mounted.
                var section = Array.IndexOf(Tabs,nav.RootRoute)*16;
                // A filter replaces the list within the same destination.
                var right = UI.Stack("section", Browse(nav,ref focus)).Classes("content")
                    .TransitionContent("music.sections",nav.RootRoute+".view",section);
                content.Add(UI.Row("workspace", MainPlayer(moves), right).Classes("workspace"));
            }
            if (!settingsOpen && notice.Current is { } toast) content.Add(toast);
            var root = navigation.Scope(nav, UI.Stack("root", content.ToArray()).RememberChildFocus("tab."+nav.RootRoute).Classes("surface"))
                .Shortcut(ControllerButton.LeftTrigger, "tab.previous", label: "Previous section")
                .Shortcut(ControllerButton.RightTrigger, "tab.next", label: "Next section");
            if (initialized)
            {
                root = root.Shortcut(ControllerButton.LeftStick,"jump.header","Actions")
                    .Shortcut(ControllerButton.Y,"jump.search","Search");
                if (TransportTarget != null) root = root.Shortcut(ControllerButton.RightStick,"jump.player","Player");
                if (moves.Previous != null) root = root.Shortcut(ControllerButton.LeftBumper,"previous","Previous");
                if (moves.Next != null) root = root.Shortcut(ControllerButton.RightBumper,"next","Next");
            }
            var view = new WidgetView(root, nav.InitialFocusId == Scroll(page) && list?.Items.Count > 0 ? Scroll(page) : focus,
                ActiveInputScopeId: nav.InputScopeId, Surface: new()
                {
                    Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
                    Mode = WidgetSurfaceMode.Adaptive, PreferredWidth = 922, PreferredHeight = 698,
                    MinimumWidth = 710, MinimumHeight = 500
                })
            {
                ScrollRevealRequest = page == Page.Now && queueReveal?.IndexedItem?.QueryGeneration == list?.Descriptor.QueryGeneration ? queueReveal : null,
                FocusGroupEntryRequest = jumpRoute == nav.Revision && jumpRequest != null ? jumpRequest :
                    RestoreShelf(nav) ?? (list != null && list.Items.Count > 0 ?
                        nav.CollectionReturnFocus?.Resolve(Scroll(page), list.Descriptor) : null),
                QuickActions = library.Queue.Count > 0 ?
                [
                    new(ControllerButton.LeftBumper, "previous", "Previous song") { TrayOffer = Offer(-1,moves.Previous) },
                    new(ControllerButton.RightBumper, "next", "Next song") { TrayOffer = Offer(1,moves.Next) }
                ] : [],
                // Withdrawing a layout ends its selected pin or flyout, even for
                // one frame. Queue navigation may temporarily have no decoder.
                PinnedLayouts = loaded == null && !(queueStarted && (pendingFile != null || retry)) ? [] :
                [
                    // Keep space for both metadata lines at 150% text and the
                    // full seek and transport hit targets, even at minimum size.
                    Pin(moves,"music.compact", "Compact player", 432, 224),
                    Pin(moves,"music.cover", "Album artwork", 368, 448),
                    Pin(moves,"music.upcoming", "Up next", 408, 356),
                    Pin(moves,"music.lyrics", "Lyrics", 400, 364)
                ]
            };
            if (settingsOpen)
                return view.WithModal(SourceSettings());
            if (pendingUnlink is { Link: { } connection } saved)
                return view.WithModal(new WidgetModal("unlink.review", "Unlink playlist?",
                    UI.Stack("unlink.content",
                        UI.Text(saved.Name, "unlink.name").Classes("label"),
                        UI.Text($"This keeps the playlist and its songs in Music Library. You won’t be able to refresh it from {connection.Service}. Your account and original playlist stay unchanged.",
                            "unlink.help").Classes("dialog-copy"),
                        UI.Row("unlink.actions",
                            UI.Button("Cancel","unlink.cancel","unlink.cancel").Classes("secondary","stretch"),
                            UI.Button("Unlink playlist","unlink.confirm." + saved.Id,"unlink.confirm").Classes("secondary","stretch"))
                            .Classes("filters")).Classes("preferences"),
                    "unlink.cancel","unlink.cancel") { StyleClass = "music-settings", FadeOnly = true });
            if (loaded == null && !InterruptedQueue)
                return view.WithUnavailableTrayActions("Start playback in Music Library first.", "previous", "next");
            return view.WithUnavailableTrayActions(moves.Previous == null ?
                    "There is no previous song." : "Choose a source for the previous song in Music Library.", "previous")
                .WithUnavailableTrayActions(moves.Next == null ?
                    "There is no next song." : "Choose a source for the next song in Music Library.", "next");
        }
    }

    private bool HasSearchProvider => providers.Any(p => p.Enabled && p.Supports("search"));

    private static void AddFirstSteps(List<WidgetElement> body, bool searchable)
    {
        body.Add(UI.Text(searchable ? "Search your connected sources or add files and playlists." :
            "Connect a music source to search online, or add files and playlists from your collection.",
            "start.help").Classes("hint"));
        if (searchable) body.Add(UI.Button("Search music","tab.Search","explore").Classes("primary"));
        body.Add(UI.Row("start.actions",
            UI.Button("Source settings","settings","start.settings").Classes(searchable ? "secondary" : "primary","stretch"),
            UI.Button("Add music","add","start.add").Classes("secondary","stretch")).Classes("filters"));
    }

    private WidgetElement Browse(WidgetNavigationSnapshot<Page> nav, ref string focus)
    {
        var page = nav.Route;
        if (page == Page.Add || page == Page.Home && lists[Page.Home].Items.Count == 0 && !providers.Any(a=>!a.Native && a.Enabled))
        {
            focus = FirstImportAction;
            return UI.VerticalScroll("import.panel",
                nav.BackActionId == null ? UI.Text("Start your library", "add.heading").Classes("heading") :
                    UI.Row("add.row", UI.IconButton(WidgetGlyph.Back, nav.BackActionId, "back", "Back").Classes("action"),
                        UI.Text("Add music", "add.heading").Classes("heading")).Classes("section-header"),
                UI.Text("From a connected widget", "import.title").Classes("label"),
                UI.Row("import.providers",
                    ImportButton(Shared.MusicTransfer.Spotify, "Spotify", "connect.spotify"),
                    ImportButton(Shared.MusicTransfer.YouTube, "YouTube Music", "connect.youtube")).Classes("filters"),
                UI.Text("Select a playlist in the widget, then review it here. Songs without audio stay in your library.", "add.hint").Classes("hint"),
                UI.Text("From an account export", "export.title").Classes("label","import-section"),
                UI.Button("Choose export files", "exports", "exports").Icon(WidgetGlyph.Folder).Classes("secondary"),
                UI.Text("Select Spotify JSON or Google Takeout CSV files. Include the Takeout music library CSV for song titles.", "export.hint").Classes("hint"),
                UI.Text("From this device", "local.title").Classes("label","import-section"),
                UI.Button("Choose audio files", "pick", "pick").Icon(WidgetGlyph.Folder).Classes("secondary"),
                UI.Text("Folder, song or playlist path", "path.label").Classes("label"),
                UI.TextEntry("", "Enter a path and press Enter", "import", "path", 2048).Classes("entry"),
                UI.Text("Rescan by entering the folder again. Review M3U or CSV playlists before saving.",
                    "path.help").Classes("hint"),
                UI.Disclosure("advanced.sources", "Advanced sources", advancedSources,
                    "advanced.show", "advanced.hide", () =>
                    [
                        UI.Text(torBox == null ? "TorBox isn’t connected. You can manage playback add-ons in Settings." :
                            "Use Search for music already in your TorBox account. Check a hash to review a specific transfer.", "cloud.help").Classes("hint"),
                        torBox is ITorBoxSearch ? Destination("Check a TorBox hash","cache.open","cache.open") :
                            Destination("Source settings","settings","cloud.settings")
                    ]))
                .Classes("content", "form");
        }

        List<WidgetElement> header = [];
        if (nav.BackActionId != null)
            header.Add(UI.IconButton(WidgetGlyph.Back, nav.BackActionId, "back", "Back").Classes("action"));
        var list = lists.GetValueOrDefault(page);
        string title = page switch
        {
            Page.Home => list?.Items.Count > 0 ? "From your library" : "Home",
            Page.Album => list?.Items.FirstOrDefault() is { } first ? library.Songs[first.Target].Tags.Edition : "Album",
            Page.Artist => list?.Items.Count > 0 ? artist ?? "Artist" : "Artist",
            Page.List => SelectedList?.Name ?? "Playlist",
            Page.AddTo => "Add to playlist",
            Page.Details => "Track information",
            Page.Sources => "Choose a source",
            Page.Confirm => "Review this match",
            Page.Now => library.Index < 0 ? "Play queue" : $"Queue  ·  {library.Index + 1} of {library.Queue.Count}",
            Page.Match => "Check this version",
            Page.Collection or Page.ProviderAlbum => CurrentCollection?.Item.Tags.Title ?? "Collection",
            Page.Discover => "Discover",
            Page.Explore => exploration?.Artist ?? "Artist search",
            Page.Shelf => CurrentShelf?.Shelf.Row.Name ?? "Collection",
            Page.ArtistMatches => "Artist matches",
            Page.Credits => discography?.Artist ?? "Releases and credits",
            Page.Mix => MixHeading,
            Page.Review => "Review playlist",
            Page.Exports => "Choose a collection",
            Page.Find => "Find a source",
            Page.Results => resultHeading,
            Page.Files => "Choose an audio file",
            Page.Cache => "TorBox cache",
            Page.SourceReview => "Review source",
            _ => page.ToString()
        };
        header.Add(UI.Text(title, "section.name").Classes("heading", "stretch"));

        if (page == Page.Search)
            header.Add(Destination("Find an audio file", "find", "find"));
        if (page == Page.Home && list?.Items.Count > 0)
            header.Add(Destination("All albums", "filter.Albums", "albums"));
        if (page==Page.Shelf && CurrentShelf is { } shelf && (shelf.More || shelf.Failed))
        {
            var slot = rails.FindIndex(r=>r.Context.Scope==openedShelf);
            if (slot>=0) header.Add(Operations.IsBusy("shelf."+slot) ? UI.LoadingIndicator("catalog.loading") :
                UI.Button(shelf.Failed ? "Retry" : "Load more","shelf.more."+openedShelf,"catalog.more").Classes("secondary"));
        }
        if (page == Page.Lyrics && loaded != null)
        {
            if (loaded.Lyrics.Cues.Length > 0)
                header.Add(UI.Button(FollowingLyrics ? "All lyrics" : "Follow song",
                    FollowingLyrics ? "lyrics.follow" : "lyrics.sync", "lyrics.follow").Classes("secondary"));
            header.Add(UI.Button(loaded.Lyrics.Lines.Length == 0 ? "Open lyrics file" : "Change file","lyrics.file","lyrics.file").Disabled(Operations.IsBusy("lyrics.file")).Classes("secondary"));
        }
        if (page == Page.List && SelectedList is { Link: not null } savedList)
            header.Add(UI.Button("Unlink…", "unlink." + savedList.Id, "unlink").Classes("secondary"));
        if (page == Page.Now && library.Queue.Count > 0)
        {
            header.Add(UI.TextEntry("", "Save queue", "queue.save", "save.queue")
                .Disabled(!writable).Classes("secondary", "save-trigger"));
            if (loaded != null) header.Add(Destination("Lyrics", "lyrics", "lyrics"));
        }
        if (page == Page.Review && preview != null)
            header.Add(UI.Button(preview.ExistingCopy != null ? "Open saved copy" : preview.Replacing ? "Update playlist" : "Save playlist",
                "save.import", "save.import").Classes("secondary"));
        List<WidgetElement> body = [UI.Row("section.header", header.ToArray()).Classes("section-header")];

        if (page is Page.Find or Page.Cache or Page.SourceReview)
        {
            focus = page == Page.Find ? "find.title" : page == Page.Cache ? "cache.hash" : "back";
            body.Add(DiscoveryForm(page));
        }
        else if (page == Page.Details && Detail is { } song)
        {
            var current = HasTransport(song);
            focus = current ? "back" : "play.detail";
            var tags = song.Tags;
            List<WidgetElement> details =
            [
                UI.Stack("details.recording",
                    UI.Text(tags.Title, "details.title").Classes("heading"),
                    UI.Text(tags.Credit, "details.artist").Classes("label"),
                    UI.Text(tags.Edition + (tags.Year.Length > 0 ? " · " + tags.Year : ""), "details.album").Classes("hint"))
                    .Classes("track-heading"),
                FileDetails(song, current)
            ];
            if (!current)
            {
                var playable = CanAttempt(song);
                details.Add(UI.Button(playable ? "Play song" : "Find a source", "play.detail", "play.detail").Classes("primary"));
                if (playable && library.Positions.TryGetValue(song.Id, out var mark))
                    details.Add(UI.Button($"Resume at {mark / 60000}:{mark / 1000 % 60:00}", "resume.detail", "resume.detail").Classes("secondary"));
            }
            details.AddRange([
                UI.Button("Play next", "next.detail", "next.detail").Classes("secondary"),
                Destination("Choose source", "detail.sources", "detail.sources"),
                FavoriteButton(song.Id),
                Destination("Add to playlist", "detail.add", "detail.add")]);
            if (library.Preferences.Enabled("musicbrainz") && tags.Artist.Length>0 && (tags.Isrc==null && tags.DurationMs>0 && tags.Album.Length>0 ||
                tags.Isrc!=null && (tags.DurationMs==0 || tags.Album.Length==0)))
                details.Add(UI.Button("Look up missing details on MusicBrainz","metadata","metadata")
                    .Busy(Operations.IsBusy("metadata")).Classes("secondary"));
            if (CoverProviders().Length > 0)
                details.Add(UI.Button("Refresh details and cover","metadata.retry","metadata.retry")
                    .Disabled(library.Job != null || !writable).Classes("secondary"));
            body.Add(UI.VerticalScroll("details", details.ToArray()).Classes("form", "list"));
        }
        else if (page == Page.Match)
        {
            focus="back";
            if (Detail is { } wanted && correction is { } chosen && providers.Contains(chosen.Provider))
            {
                var choice = new MusicFile(chosen.Key,chosen.Key,chosen.Provider.Name,chosen.Tags){Stream=chosen};
                var review = SourceReview(choice,wanted);
                if (Cover(chosen) is { } cover)
                    review.Insert(0,UI.Artwork(new(cover),"match.art","Album artwork").Classes("review-cover"));
                if (chosen.Explicit != null) review.Add(UI.Text(chosen.Explicit.Value ? "Explicit" : "Not marked explicit","explicit").Classes("hint"));
                review.Add(UI.Button("Use for this song","use.match","use.match").Classes("primary"));
                body.Add(UI.VerticalScroll("review.match",review.ToArray()).Classes("form","list"));
            }
            else body.Add(UI.Text("This source is no longer available.","missing.match").Classes("hint"));
        }
        else if (page == Page.Confirm && candidate != null && Detail != null && library.File(candidate) is { } match &&
            match.Eligible(library.Account))
        {
            var review = SourceReview(match, Detail);
            review.Add(UI.Button("Use this file", "confirm.source", "confirm.source").Classes("primary"));
            body.Add(UI.VerticalScroll("review.file", review.ToArray()).Classes("form", "list"));
            focus = "back";
        }
        else if (list != null)
        {
            var entries = list.Items;
            if (page == Page.Lyrics && loaded != null && library.Current is { } lyricSong)
                body.Add(UI.Text(WidgetPlayerTimeline.Label(lyricSong.Tags.Title + " · " + lyricSong.Tags.Credit),
                    "lyrics.song").Classes("credit"));
            if (page == Page.Lyrics && FollowingLyrics)
            {
                var sheet = loaded!.Lyrics;
                var clock = Player(Viewport);
                body.Add(UI.Stack("lyrics.live",
                    clock.TimedText("lyrics.before", sheet.Previous, "").Classes("lyric-neighbor"),
                    clock.TimedText("lyrics.current", sheet.Cues, "♪").Classes("lyric-active"),
                    clock.TimedText("lyrics.after", sheet.Next, sheet.Cues[0].Text).Classes("lyric-neighbor"))
                    .Classes("lyric-stage"));
                focus = "lyrics.follow";
                return UI.Stack("browse", body.ToArray()).Classes("content");
            }
            if (entries.Count > 0) focus = Scroll(page);
            if (page == Page.Review && preview != null)
            {
                var summary = preview.Summary;
                if (summary == null)
                {
                    int absent = preview.Tracks.Count(s => library.Selected(library.Songs.GetValueOrDefault(s.Id) ?? s) == null);
                    var missing = absent == 1 ? "1 needs a source" : $"{absent} need a source";
                    summary = $"{preview.Name}  ·  {Count(preview.Tracks.Length)}  ·  {missing}";
                }
                body.Add(UI.Text(summary, "review.count").Classes("hint"));
                if (preview.Link is { } origin)
                    body.Add(UI.Text($"Only Music Library will change. Your playlist in {origin.Service} stays the same.",
                        "review.scope").Classes("hint"));
                focus = "back";
            }
            if (page == Page.List && SelectedList is { } displayedList)
            {
                if (displayedList.Link is { } link)
                {
                    var when = DateTimeOffset.FromUnixTimeSeconds(link.Updated).ToLocalTime();
                    body.Add(UI.Text($"{link.Service}  ·  {Count(displayedList.Entries.Length)}  ·  Last import {when:g}  ·  Account {link.AccountLabel}", "linked").Classes("hint"));
                    body.Add(UI.Row("account",
                        ImportButton(link.Service == "Spotify" ? Shared.MusicTransfer.Spotify : Shared.MusicTransfer.YouTube,
                            $"Select again in {link.Service} to refresh", "refresh.link")).Classes("filters"));
                }
                else body.Add(UI.Text(Count(displayedList.Entries.Length), "list.count").Classes("credit"));
            }
            if (page == Page.Library)
            {
                body.Add(FilterBar("library.filters",Filters,"filter.",filter));
                if (filter == "History" && entries.Count > 0)
                    body.Add(UI.Text("Recently played  ·  Most recent first", "history.order").Classes("credit"));
            }
            if (page is Page.Album or Page.Artist && entries.Count > 0)
            {
                var firstTrack = library.Songs[entries[0].Target].Tags;
                var credit = firstTrack.AlbumArtist.Length > 0 ? firstTrack.AlbumArtist : firstTrack.Credit;
                body.Add(UI.Text(WidgetPlayerTimeline.Label(page == Page.Artist ? Count(entries.Count) + " in your library" :
                    credit + (firstTrack.Year.Length == 0 ? "" : "  ·  " + firstTrack.Year) + "  ·  " + Count(entries.Count)),
                    "collection.summary").Classes("credit"));
            }
            if (page == Page.Search)
            {
                body.Add(UI.TextEntry(search, "Song, artist, album or playlist", "search", "search", 160).Classes("entry"));
                body.Add(FilterBar("search.kinds",SearchKinds,"type.",searchKind));
                body.Add(UI.Row("search.options",
                    UI.Select("Source", SearchSources().Select(s => new SelectOption("source." + s.Key,
                        s.Name, "source." + s.Key, searchSource == s.Key)).ToArray(), "source").Classes("stretch")).Classes("filters"));
                focus = "search";
            }
            if (page == Page.AddTo || page == Page.Library && filter == "Playlists")
            {
                if (page == Page.AddTo && PlaylistSong is { } addition)
                    body.Add(UI.Text(WidgetPlayerTimeline.Label(addition.Tags.Title + " · " + addition.Tags.Credit),
                        "playlist.track").Classes("credit"));
                body.Add(UI.TextEntry("", "Create playlist", "playlist.new", "playlist.name").Classes("secondary"));
                if (page == Page.AddTo && entries.Count > 0)
                    body.Add(UI.Text("Choose a playlist", "playlist.existing").Classes("label"));
                if (entries.Count == 0) focus = "playlist.name";
            }
            if (page == Page.Sources && Detail is { } wanted)
            {
                var manual = wanted.Link is { Manual: true } || wanted.Preferred != null;
                var mode = manual ? "Manual" : "Automatic";
                var active = HasTransport(wanted) && loaded != null
                    ? SourceCaption(wanted, loaded.File, null) : null;
                var description = active != null ? mode + "  ·  " + active :
                    manual ? "Manual  ·  " + SourcePreview(wanted).Label : "Automatic  ·  Uses your playback order";
                body.Add(UI.Stack("source.recording",
                    UI.Text(wanted.Tags.Title, "source.title").Classes("heading"),
                    UI.Text(WidgetPlayerTimeline.Label(wanted.Tags.Credit + " · " + wanted.Tags.Edition), "source.credit").Classes("credit"))
                    .Classes("track-heading"));
                var policy = UI.Text(WidgetPlayerTimeline.Label(description), "source.policy").Classes("hint");
                body.Add(manual ? UI.Row("source.policy.row", policy.AddClasses("stretch"),
                    UI.Button("Use automatic", "auto.source", "auto.source").Classes("secondary")).Classes("filters") : policy);
                var searchable = CanSearchPlaybackSources;
                if (!searchable && !library.Songs.Values.Any(s => s.Files.Any(f => f.Cloud == null || f.Cloud.AccountId == library.Account)))
                {
                    focus = "find";
                    body.Add(UI.Text(HasPlayers
                        ? "Your playback sources don’t support song search. Find a file or add a searchable source in Settings."
                        : "This song needs an audio file. Search for a source or use Add music to import files.",
                        "source.help").Classes("hint"));
                    body.Add(Destination("Find an audio file", "find", "find"));
                    return UI.Stack("browse", body.ToArray()).Classes("content");
                }
                var term = UI.TextEntry(sourceSearch, searchable ? "Try a different title or artist" : "Search library files",
                    "lookup", "lookup", 160).Classes("entry");
                if (searchable)
                {
                    var retry = sourceMatches.Song == wanted.Id && sourceMatches.RetryTerm != null;
                    var searchAction = UI.Button(retry ? "Retry failed sources" : "Search connected sources",
                        retry ? "retry.matches" : "matches", "matches").Disabled(Operations.IsBusy("online.matches"))
                        .Classes("secondary", entries.Count == 0 ? "lookup-primary" : "lookup-action");
                    body.Add(UI.Row("source.options", searchAction, term.AddClasses("stretch")).Classes("filters"));
                }
                else body.Add(term);
                if (entries.Count == 0) focus = searchable ? "matches" : "lookup";
            }
            if (page is Page.Collection or Page.ProviderAlbum && CurrentCollection is { } collection)
            {
                var item = collection.Item;
                var kind = item.Kind switch { "album" => "Album", "playlist" => "Playlist", "artist" => "Artist", _ => "Collection" };
                var by = item.Tags.Artist.Length > 0 && item.Tags.Artist != item.Tags.Title ? item.Tags.Artist + " · " : "";
                var source = WidgetPlayerTimeline.Label(kind + " · " + by + ShortName(item.Provider.Name));
                List<WidgetElement> summary = [];
                if (Cover(item) is { } handle)
                    summary.Add(UI.Artwork(new(handle),"collection.art",kind + " artwork").Classes("line-art"));
                summary.Add(UI.Text(source, "collection.credit").Classes("hint", "stretch"));
                body.Add(UI.Row("collection.meta", summary.ToArray()).Classes("filters"));
            }
            if (page==Page.Shelf && CurrentShelf is { } savedShelf)
                body.Add(UI.Text("From "+ShortName(savedShelf.Shelf.Source.Name)+" · Playback follows your source order.",
                    "catalog.origin").Classes("hint"));
            if (page == Page.Artist && !IndexOnlySearch && artist != null && entries.Count>0 &&
                library.Songs[entries[0].Target].Tags.Artist.Length > 0)
            {
                var buttons = ArtistSources().Select(p=>Destination("Search "+ShortName(p.Name),
                    ArtistAction(artist,p), "artist.provider."+p.Key)).ToList();
                if (CanCheckCredits)
                    buttons.Add(Destination("Look up on MusicBrainz",CreditAction,"artist.credits"));
                if (buttons.Count>0)
                    body.Add(UI.HorizontalScroll("artist.sources", buttons.ToArray()).Classes("filter-scroll"));
            }
            if (page == Page.Explore && exploration is { } matches)
            {
                body.Add(UI.Text((matches.Multiple ? "Several artists share this name. Check their releases on " :
                    "Name matches from ") + ShortName(matches.Source.Name), "artist.origin").Classes("hint"));
                if (matches.Error != null)
                    body.Add(UI.Button("Try again",matches.Key,"artist.retry").Classes("secondary"));
            }
            var credits = page == Page.Credits ? discography : page == Page.ArtistMatches ? namesakes : null;
            if (credits != null && CanCheckCredits) CreditHeader(body,page,credits);
            var loading = credits != null && Operations.IsBusy("artist.credits") || page == Page.Explore && Operations.IsBusy("artist.search") ||
                page == Page.Search && Operations.IsBusy("online") ||
                page == Page.Sources && Operations.IsBusy("online.matches") ||
                CurrentCollection != null && Operations.IsBusy("details");
            var searchProblem = page switch
            {
                Page.Search => online.Problem,
                Page.Explore => exploration?.Error,
                Page.Credits or Page.ArtistMatches => CanCheckCredits ? credits?.Error :
                    "MusicBrainz lookup is unavailable. Return to the artist to see saved music.",
                Page.Sources when sourceMatches.Song == Detail?.Id => sourceMatches.Problem,
                _ => null
            };
            if (loading) body.Add(UI.LoadingIndicator("loading.matches"));
            else if (searchProblem != null)
            {
                var hint = UI.Text(searchProblem, "search.problem").Classes("hint", "stretch");
                body.Add(page == Page.Search ? UI.Row("search.recovery", hint,
                    UI.Button("Retry", "retry.search", "retry.search").Classes("secondary")).Classes("filters") : hint);
            }
            else if (CurrentCollection != null && entries.Count == 0)
                body.Add(UI.Button("Try again","retry.collection","retry.collection").Classes("secondary"));
            if (page is Page.Home or Page.Discover)
            {
                if (page == Page.Home && entries.Count > 0)
                    body.Add(UI.CollectionList(Scroll(page),list,132,title,ScrollAxis.Horizontal).Classes("album-rail"));
                if (page == Page.Home && FeaturedList() is { } saved)
                {
                    var caption = (saved.Link?.Service ?? "Playlist") + "  ·  " + Count(saved.Entries.Length);
                    body.Add(UI.Row("latest",
                        UI.ActionSurface("home.list", "home.list", WidgetPlayerTimeline.Label(saved.Name + " · " + caption),
                            ActionSurfaceOrientation.Horizontal,
                            UI.Stack("latest.details",
                                UI.Text(saved.Name, "latest.name").Classes("playlist-name"),
                                UI.Text(caption, "latest.credit").Classes("credit")).Classes("stretch"),
                            UI.Icon(WidgetGlyph.ChevronRight, "latest.arrow", "Open playlist").Classes("destination-arrow"))
                            .Classes("playlist-link", "stretch"),
                        UI.Button("Shuffle","home.shuffle","home.shuffle").Icon(WidgetGlyph.Shuffle).Classes("secondary","shuffle-list"))
                        .Classes("filters"));
                    foreach (var songId in saved.Entries.Take(3).Distinct())
                    {
                        var featured = library.Songs[songId];
                        if (Visible(featured)) body.Add(SongLine(featured.Tags.Title,featured.Tags.Credit,featured.Tags.Clock,
                            Art(featured),"home.start."+featured.Id,"start."+featured.Id,
                            confirmed && library.Current?.Id==featured.Id ? playing : null)
                            .ContextMenuShortcut(ControllerButton.Menu).ContextAction("home.next."+featured.Id,"Play next")
                            .Selected(library.Current?.Id==featured.Id)
                            .Classes("track","feature-track"));
                    }
                }
                if (page == Page.Discover && entries.Count > 0)
                {
                    body.Add(UI.Row("mix.heading",
                        UI.Text(MixHeading,"personal").Classes("heading","stretch"),
                        Destination("See all","discover.mix","mix.all")).Classes("section-header"));
                    body.Add(UI.CollectionList(Scroll(page),list,132,MixHeading,ScrollAxis.Horizontal).Classes("album-rail"));
                }
                if (page == Page.Discover) AddArtistLinks(body);
                AddShelves(body,page);
                if (page == Page.Discover && library.SavedCount>0)
                {
                    AddLibraryAlbums(body);
                    if (featuredArtists.Length == 0)
                        body.Add(Destination("All artists","filter.Artists","browse.artists"));
                    if (entries.Count==0) focus=featuredArtists.Length>0 ? "artist."+Library.Id(featuredArtists[0]) : "browse.albums";
                }

                if (entries.Count == 0 && body.Count == 1)
                {
                    if (library.SavedCount == 0)
                    {
                        bool searchable = HasSearchProvider;
                        focus = searchable ? "explore" : "start.settings";
                        AddFirstSteps(body,searchable);
                    }
                    else
                    {
                        focus = "explore";
                        body.Add(UI.Text("Explore more music by an artist or browse your albums.","start.help").Classes("hint"));
                        body.Add(UI.Button("Search music","tab.Search","explore").Classes("primary"));
                        body.Add(Destination("Browse artists","filter.Artists","explore.artists"));
                    }
                }
                return UI.VerticalScroll("browse",body.ToArray()).Classes("content","feed");
            }
            if (entries.Count > 0)
            {
                WidgetElement rows = list.Context.Posters
                    ? UI.CollectionGrid(Scroll(page), list, 145, 212, title, 3).Classes("list")
                    : UI.CollectionList(Scroll(page), list, page == Page.Lyrics ? 46 : page == Page.Review ? 64 : 80, title).Classes("list");
                body.Add(rows);
            }
            else if (page == Page.Search && !loading && searchProblem == null &&
                searchSource == "All" && library.SavedCount == 0 && !HasSearchProvider)
                AddFirstSteps(body,searchable:false);
            else if (page == Page.Library && filter == "Favorites")
            {
                body.Add(UI.Stack("favorites.empty",
                    UI.Icon(WidgetGlyph.Favorite, "favorites.star", "Favorites").Classes("empty-star"),
                    UI.Text("No favorites yet", "favorites.title").Classes("heading"),
                    UI.Text("Select the star in the player or choose Add to favorites from a song’s menu.", "empty").Classes("hint"),
                    Destination("Browse songs", "filter.Songs", "favorites.browse")).Classes("empty-state"));
            }
            else if (!loading && searchProblem == null) body.Add(UI.Text(page switch
            {
                Page.Lyrics => "Open an LRC or text file for this song. Local music folders also support matching .lrc files.",
                Page.Now => "Choose a song from your library to start a queue.",
                Page.Library when filter == "Playlists" => "Create a playlist, then use Song options to add tracks.",
                Page.AddTo => "Create a playlist to save this song.",
                Page.List => "Use Song options in your library to add tracks.",
                Page.Collection or Page.ProviderAlbum => CurrentCollection == null ?
                    "This source changed. Go back and choose another collection." :
                    "No tracks were returned for this collection.",
                Page.ArtistMatches => "No exact artist names found on MusicBrainz.",
                Page.Credits => "No dated albums or artist credits were found on MusicBrainz.",
                Page.Shelf => "This source changed. Return to Discover to choose another shelf.",
                Page.Explore when exploration?.Album != null => "No matching album returned. Try a different source or use Search.",
                Page.Explore => exploration == null ? "This source changed. Return to the artist to choose another." :
                    "No exact artist names found. Try another source or use Search.",
                Page.Search when search.Length == 0 => "Search by song, artist, album or playlist.",
                Page.Search => "No matches. Try another search or source.",
                Page.Sources when CanSearchPlaybackSources && sourceMatches.Song != Detail?.Id =>
                    "Search connected sources for this song or enter a different title.",
                Page.Sources => "No matches. Try a different title or find an audio file.",
                Page.Discover => "Add other songs from artists you have played to find them here.",
                Page.Library when filter == "History" => "Songs you play will appear here.",
                _ => "No music here yet. Add files or refresh your sources."
            }, "empty").Classes("hint"));
        }
        if (page == Page.Sources && Detail != null)
            body.Add(Destination("Find an audio file", "find", "find"));
        return UI.Stack("browse", body.ToArray()).Classes("content");
    }

    private static List<WidgetElement> SourceReview(MusicFile file, Recording? wanted)
    {
        static string Describe(Tags tags, bool showLength) => string.Join(" · ", new[] { tags.Credit, tags.Edition, tags.Year, showLength ? tags.Clock : "" }
            .Where(s => s.Length > 0));
        var form = new List<WidgetElement>();
        if (wanted != null)
        {
            form.Add(UI.Text("Looking for · " + wanted.Tags.Title, "wanted.title").Classes("label"));
            form.Add(UI.Text(Describe(wanted.Tags, true), "wanted.details").Classes("hint"));
            var match = Library.CompareRecording(wanted.Tags, file.Tags);
            var reason = match switch
            {
                Library.RecordingMatch.ConflictingId => "Different recording IDs (ISRC). Check the version before choosing.",
                Library.RecordingMatch.Duration => "The track lengths differ. Check for an edit or extended version.",
                Library.RecordingMatch.Artist => "The artists differ. Check for a cover or another performer.",
                Library.RecordingMatch.Title => "The title or version differs.",
                Library.RecordingMatch.Album => "The albums differ. Check the edition.",
                Library.RecordingMatch.Year => "The release years differ.",
                Library.RecordingMatch.Identifier => "The recording IDs (ISRC) match.",
                Library.RecordingMatch.Metadata => "Title, artist, album and duration match.",
                _ => "Not enough metadata to confirm a match. Check the file before choosing."
            };
            if (match is Library.RecordingMatch.Identifier or Library.RecordingMatch.Metadata &&
                wanted.Explicit is { } expected && file.Stream?.Explicit is { } actual && actual != expected)
                reason = actual ? "This version is marked explicit. Your saved song is not."
                    : "Your saved song is marked explicit. This version is not.";
            form.Add(UI.Text(reason, "review.evidence").Classes("label"));
        }
        var details = UI.Stack("review.metadata",
            UI.Text((file.Stream == null ? "Selected file · " : "Selected song · ") + file.Tags.Title, "review.title").Classes("label"),
            UI.Text(Describe(file.Tags, false), "review.artist").Classes("hint")).Classes("review-metadata");
        form.Add(file.Tags.HasArt && (file.Path != null || file.Picked != null)
            ? UI.Row("review.recording", UI.Artwork(new(file.Id), "review.cover", "Album artwork").Classes("review-cover"), details)
                .Classes("review-recording")
            : details);
        // An add-on offers a catalogue item. The provider is already in Info
        // and delivery is only checked once the listener chooses to play.
        if (file.Stream == null) form.Add(UI.Text(file.Name, "review.name").Classes("hint"));
        form.Add(UI.Text(Info(file), "review.info").Classes("hint"));
        return form;
    }

    // The same recording can also appear later in the queue. Its other
    // occurrences must still be selectable without restarting this one.
    private bool HasTransport(Recording song) => (loaded != null || pendingFile != null) &&
        song.Id == library.Current?.Id && (detailOccurrence == null || detailOccurrence == library.CurrentId);

    private WidgetElement FileDetails(Recording song, bool current)
    {
        var active = current ? loaded : null;
        var preview = current ? default : SourcePreview(song);
        var file = current ? active?.File : preview.File;
        if (file == null)
            return UI.Text(current ? "Preparing audio…" : preview.Label.Length > 0 ? preview.Label :
                "Play to check connected sources", "details.source").Classes("hint");

        var audio = active?.AudioDetails;
        var tags = file.Tags;
        var offline = active != null && playingOfflineKey != null;
        var local = file.Path != null || file.Picked != null;
        List<WidgetElement> rows = [];
        void Field(string id, string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            rows.Add(UI.Row("details.row." + id,
                UI.Text(label, "details.key." + id).Classes("file-key"),
                UI.Text(value, "details." + id).Classes("file-value", "stretch")).Classes("file-field"));
        }

        Field("source", "Source", file.Origin);
        if (active != null)
            Field("playback", "Playback", offline ? "Offline copy" : local ? "Local file" : "Streaming");
        if (file.Addon == null && file.Name.Length > 0)
            Field("filename", "File", Path.GetFileName(file.Name));
        var format = offline ? Path.GetExtension(active!.Source.Location)?.TrimStart('.').ToUpperInvariant() :
            tags.Format.Length > 0 ? tags.Format : LocalMusic.Supported(file.Name) ?
            Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant() : null;
        var codec = audio?.Codec?.ToUpperInvariant();
        Field("format", "Format", string.IsNullOrEmpty(format) ? codec :
            string.IsNullOrEmpty(codec) || codec == format ? format : $"{format} · {codec}");
        long rate = audio is { SampleRate: > 0 } ? audio.SampleRate : tags.SampleRate;
        long bits = audio is { BitsPerSample: > 0 } ? audio.BitsPerSample : tags.Bits;
        if (rate > 0) Field("rate", "Sample rate", $"{rate / 1000d:0.###} kHz");
        if (bits > 0 && (codec ?? format) is "PCM" or "FLAC" or "WAVE" or "WAV" or "ALAC" or "FLOAT")
            Field("bits", "Bit depth", $"{bits} bit");
        if (audio is { Channels: > 0 })
            Field("channels", "Channels", audio.Channels switch { 1 => "Mono", 2 => "Stereo", _ => $"{audio.Channels}" });
        if (audio is { Bitrate: > 0 }) Field("bitrate", "Bitrate", $"{audio.Bitrate / 1000d:0.#} kbps");
        long bytes = active is { Bytes: > 0 } ? active.Bytes : audio is { ByteLength: > 0 } ? audio.ByteLength :
            file.Picked?.ByteLength ?? file.Cloud?.Size ?? file.Archive?.Bytes ?? 0;
        if (bytes > 0) Field("size", "File size", FormatFileSize(bytes));
        var ms = active != null && durationMs > 0 ? durationMs : tags.DurationMs;
        if (ms > 0) Field("duration", "Duration", $"{ms / 60000}:{ms / 1000 % 60:00}");
        Field("isrc", "ISRC", tags.Isrc ?? song.Tags.Isrc);
        return UI.Stack("details.file", rows.ToArray()).Classes("file-details");
    }

    private static string FormatFileSize(long bytes) => bytes >= 1048576
        ? $"{bytes / 1048576d:0.##} MiB" : $"{bytes / 1024d:0.##} KiB";

    private static string SourceFileDetails(MusicFile file)
    {
        long size = file.Picked?.ByteLength ?? file.Cloud?.Size ?? file.Archive?.Bytes ?? 0;
        var extension = file.Tags.Format == "" && file.Stream == null && LocalMusic.Supported(file.Name)
            ? Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant() : "";
        var details = string.Join(" · ", new[] { extension, file.Tags.Details, size > 0 ? FormatFileSize(size) : "" }
            .Where(s=>s.Length>0));
        return details == "" ? file.Origin : details;
    }

    private static string Info(MusicFile? file)
    {
        if (file == null) return "Source unavailable";
        var details = SourceFileDetails(file);
        return string.Join(" · ", new[] { file.Origin, details == file.Origin ? "" : details, file.Tags.Isrc }
            .Where(s=>!string.IsNullOrEmpty(s)));
    }

    private WidgetElement FavoriteButton(string song)
    {
        bool saved = library.Favorites.Contains(song);
        return UI.Button(saved ? "Remove from favorites" : "Add to favorites", "favorite.detail", "favorite.detail")
            .Icon(saved ? WidgetGlyph.FavoriteFilled : WidgetGlyph.Favorite).Selected(saved).Classes("secondary");
    }

    private static ActionSurfaceElement Destination(string name, string action, string id) =>
        UI.ActionSurface(action, id, name, ActionSurfaceOrientation.Horizontal,
            UI.Text(name, id + ".label").Classes("destination-label"),
            UI.Icon(WidgetGlyph.ChevronRight, id + ".arrow", "Open").Classes("destination-arrow"))
            .Classes("destination");

    private static WidgetElement FilterBar(string id, string[] options, string prefix, string selected) =>
        UI.HorizontalScroll(id, options.Select(value =>
            UI.Button(value, prefix + value, prefix + value).Selected(value == selected).Classes("filter"))
            .ToArray()).RememberChildFocus(prefix + selected).Classes("filter-scroll") with { ShowScrollbar = false };

    private static string ShortName(string name)
    {
        var qualifier = name.IndexOf(" (",StringComparison.Ordinal);
        return qualifier > 0 ? name[..qualifier] : name;
    }

    private WidgetElement MainPlayer(Destinations moves)
    {
        var current = library.Current;
        if (current == null || !Visible(current))
        {
            if (navigation.Value.Route == Page.Home && FeaturedSong() is { } starter)
            {
                return UI.Stack("intro",
                    UI.Text("Start listening","intro.title").Classes("label"),
                    Sleeve("intro.art",starter,null).Classes("main-cover"),
                    UI.Text(starter.Tags.Title,"intro.song").Classes("song"),
                    UI.Text(starter.Tags.Credit,"intro.artist").Classes("credit"),
                    UI.Button("Play playlist","home.play","intro.play").Icon(WidgetGlyph.Play).Classes("primary")
                    ).Classes("player","intro");
            }
            int count = 0, missing = 0;
            var hasPlayers = HasPlayers;
            foreach (var song in library.Saved.Where(Visible))
            {
                count++;
                if (!hasPlayers && !CanAttempt(song)) missing++;
            }
            return UI.Stack("intro", Sleeve("intro.art", null, null).Classes("sleeve"),
                UI.Text(count == 0 ? hasPlayers ? "Choose a song" : "Your music, offline" : Count(count), "intro.title").Classes("heading"),
                UI.Text(hasPlayers ? "Search for music or play a song from your library." : count == 0 ? "No account required." :
                    missing == count ? "Choose a song to link a playback source." :
                    missing > 0 ? $"{missing} of {count} need a playback source." :
                    "Pick an album or search for a song.", "intro.help").Classes("hint")).Classes("player", "intro");
        }
        var favorite = library.Favorites.Contains(current.Id);
        var name = current.Tags.Title;
        var preview = loaded == null ? SourcePreview(current) : default;
        var source = loaded?.File ?? preview.File;
        var credit = WidgetPlayerTimeline.Label(current.Tags.Artist,
            current.Tags.Album.Length > 0 ? current.Tags.Album : current.Tags.Credit);
        // The cache index already accounts for account, recording and active
        // quality. Do not trigger a provider probe or open audio while browsing.
        var sourceName = loaded == null && pendingFile == null && SavedLocally(current)
            ? "Saved offline" : SourceCaption(current, source, preview.Label);
        var player = loaded == null ? null : Player(Viewport);
        List<WidgetElement> children =
        [
            UI.Text(sourceName ?? (CanAttempt(current) ? "Automatic source" : "No source selected"), "current.source.name").Classes("credit","source-caption"),
            CoverPanel(current, player),
            UI.Row("main.line", UI.Stack("main.meta",
                UI.Text(name, "song.name").Classes("song"),
                UI.Text(credit, "song.artist").Classes("credit", "song-credit")).Classes("stretch"),
                UI.IconButton(favorite ? WidgetGlyph.FavoriteFilled : WidgetGlyph.Favorite, "favorite.current", "heart",
                    favorite ? "Remove from favorites" : "Add to favorites").Selected(favorite).Classes("action")).Classes("song-line")
        ];
        if (player != null || pendingFile != null)
        {
            children.Add(Progress("main", player));
            children.Add(Transport("main", player, true, moves));
            children.Add(player != null
                ? UI.Row("main.volume", player.Mute("main.mute").Classes("action"),
                    player.Volume("main.gain").RequireControllerActivation().Classes("stretch")).Classes("volume")
                : UI.Row("main.volume", UI.Icon(WidgetGlyph.Volume, "waiting.volume", "Volume unavailable").Classes("waiting-icon"),
                    UI.Spacer("waiting.level").Classes("waiting-level","stretch")).Classes("volume"));
        }
        else if (retryHold != null)
            children.Add(UI.Text(retryHold, "playback.wait").Classes("waiting-retry"));
        else children.Add(UI.Button(!CanAttempt(current) ? "Find a source" : reviewMatches ? "Review matches" :
            retry ? "Retry" : library.PositionMs > 0 ? "Continue listening" : "Play song",
            "play.current", "continue").Classes("primary"));
        if ((retry || retryHold != null) && library.Queue.Count>1)
            children.Add(UI.Row("pending.controls",
                UI.Button("Previous","previous","pending.previous").Icon(WidgetGlyph.Previous)
                    .Disabled(moves.Previous==null).Classes("secondary","stretch"),
                UI.Button("Next","next","pending.next").Icon(WidgetGlyph.Next)
                    .Disabled(moves.Next==null).Classes("secondary","stretch")).Classes("filters"));
        // The host dismisses a menu when its options change. Scope the option
        // identities to the track so a stale menu cannot act on its successor.
        var commands = new List<SelectOption>
        {
            new($"info.{revision}", "Track information", "current.info"),
            new($"add.{revision}", "Add to playlist", "current.add"),
            new($"album.{revision}", "Go to album", "current.album", IsDisabled: current.Tags.Album.Length == 0),
            new($"artist.{revision}", "Go to artist", "current.artist", IsDisabled: current.Tags.Artist.Length == 0)
        };
        if (loaded != null || pendingFile != null || InterruptedQueue)
            commands.Add(new($"stop.{revision}", "Stop playback", "stop"));
        children.Add(UI.Row("details.row",
            (Destination("Source", "current.sources", "current.sources") with
                { AccessibilityLabel = sourceName == null ? "Choose source" : "Change source · " + sourceName })
                .AddClasses("player-command","stretch"),
            UI.CommandMenu("More", commands, "current.more", "More options").Classes("secondary", "player-more"))
            .Classes("filters", "player-actions"));
        return UI.VerticalScroll("player.panel", children.ToArray()).Classes("player");
    }

    private string? SourceCaption(Recording current, MusicFile? source, string? previewLabel)
    {
        if (source == null)
            return current.Link is { Manual: true } && CanAttempt(current) ? previewLabel : null;
        string name = playingOfflineKey != null ? "Saved offline" : ShortName(source.Origin);
        if (playingOfflineKey == null && source.Stream?.Provider.Options.FirstOrDefault(o=>o.Key=="quality" && o.Type=="select") is { } quality &&
            (quality.Cellular == null || quality.Cellular == quality.Value) &&
            Array.IndexOf(quality.Values, quality.Value) is var tier && tier >= 0 && tier < quality.Labels.Length)
            name += " · "+(quality.Value=="auto" ? "Auto" : quality.Labels[tier]);
        else if (source.Tags.Format is { Length: > 0 } format) name += " · "+format;
        return WidgetPlayerTimeline.Label(name);
    }

    private MediaPlayerElement Player(string id)
    {
        var session = loaded!;
        var tags = library.Current!.Tags;
        return UI.PersistentMediaPlayer(session.Source, id, tags.Title,
            new(AutoPlay: session.AutoPlay, Volume: .45)
            {
                ReportPlayback = true,
                ReportAudioDetails = true,
                EnableAudioSignals = true,
                StartPositionMilliseconds = session.StartMs
            }, session.Revision)
            .WithSystemControls(tags.Tagged ? tags.Title : "Music Library")
            .WithControls(new(MediaControlLayout.None));
    }

    // Keep the declared timeline through decoder startup. Only the native
    // owner enables seeking. While resolving a provider there is no player
    // at all, so the separate pending row must not bind to a retired track.
    private WidgetElement Progress(string prefix, MediaPlayerElement? player)
    {
        if (player != null)
        {
            var viewport = player.Classes("viewport");
            // The invisible audio viewport can still measure nonzero in a
            // vertical stack and clip the seek focus ring. Share one grid cell.
            return UI.Grid(prefix + ".progress", [], [], viewport, Timeline(prefix, player))
                .Classes(prefix == "main" ? "main-progress" : "progress");
        }
        if (pendingFile == null)
            return UI.Text(retryHold ?? (CanRetryHere ? playbackProblem!.Summary :
                "Choose a source in Music Library."), prefix + ".unavailable").Classes("hint","progress");
        var main = prefix == "main";
        var status = !main ? "Loading song…" : preparing == null ? "Finding this song…" : "Preparing on " + preparing + "…";
        return UI.Row(prefix + ".progress", UI.LoadingIndicator(main ? "opening.song" : prefix + ".spinner"),
            UI.Text(status, main ? "preparing.name" : prefix + ".loading").Classes("hint","stretch","preparing"))
            .Classes("filters", main ? "main-progress" : "progress","waiting-progress");
    }

    private WidgetElement Timeline(string prefix, MediaPlayerElement player)
    {
        // From a wide slider, spatial navigation can prefer the adjacent
        // skip button. Make returning to the primary control unambiguous.
        var slider = player.Timeline(prefix + ".seek").FocusDown(prefix + ".play").RequireControllerActivation();
        var compact = prefix is not ("main" or "music.cover");
        DrawingElement Band(bool remaining)
        {
            var element = UI.Drawing(PlaybackScrubber.StreamRibbon, prefix + (remaining ? ".rest" : ".played"))
                .AsSliderTrack(slider.Id, remaining).WithAudioEnvelope(player)
                .Classes(remaining ? "remaining" : "played", "stream-ribbon");
            return compact ? element.AddClasses("short-band") : element;
        }
        var seek = UI.Grid(prefix + ".wave", [], [],
                Band(false).AlignInGrid(vertical: GridCellAlignment.Center),
                Band(true).AlignInGrid(vertical: GridCellAlignment.Center),
                slider.Classes("scrub")).Classes("wave", "stretch");
        var duration = player.Duration(prefix + ".duration");
        var known = loaded?.File.Tags.Clock;
        if (!string.IsNullOrEmpty(known)) duration = duration with { Text = known };
        var elapsed = player.Position(prefix + ".elapsed").Classes("time");
        if (prefix == "main")
            return UI.Stack("main.time",seek.Classes("main-wave"),
                UI.Row("main.times",elapsed, UI.Spacer("main.time.gap").Classes("stretch"), duration.Classes("time","end-time"))
                    .Classes("main-times")).Classes("main-timeline");
        return UI.Row(prefix + ".time", elapsed,seek,duration.Classes("time")).Classes("time-row");
    }

    private bool CanRetryHere => retryHold == null && retry && !reviewMatches && CanAttempt(library.Current);

    private WidgetElement Transport(string prefix, MediaPlayerElement? player, bool extended, Destinations moves)
    {
        var previous = UI.IconButton(WidgetGlyph.Previous, "previous", prefix + ".prev", "Previous song")
            .Disabled(moves.Previous == null).Classes("transport-button");
        var next = UI.IconButton(WidgetGlyph.Next, "next", prefix + ".next", "Next song")
            .Disabled(moves.Next == null).Classes("transport-button");
        WidgetElement play = player != null ? player.PlayPause(prefix + ".play").FocusUp(prefix + ".seek").Classes("play") :
            CanRetryHere ? UI.IconButton(WidgetGlyph.Refresh, "play.current", prefix + ".retry", "Retry song").Classes("play") :
            UI.IconButton(WidgetGlyph.Play, "play.current", prefix + ".waiting",
                pendingFile != null ? "Loading song" : "Playback unavailable").Disabled(true).Classes("play");
        return extended ? UI.Row(prefix + ".controls",
            UI.IconButton(WidgetGlyph.Shuffle, "shuffle", prefix + ".shuffle", "Shuffle", size: IconButtonSize.Small)
                .Selected(library.Shuffled).Classes("action"),
            previous, play, next,
            UI.IconButton(library.Repeat == RepeatMode.One ? WidgetGlyph.RepeatOne : WidgetGlyph.Repeat,
                "repeat", prefix + ".repeat", "Repeat " + library.Repeat.ToString().ToLowerInvariant(), size: IconButtonSize.Small)
                .Selected(library.Repeat != RepeatMode.Off).Classes("action")).Classes("controls") :
            UI.Row(prefix + ".controls", previous, play, next).Classes("controls");
    }

    private PinnedPresentationLayout Pin(Destinations moves, string id, string label, int width, int height)
    {
        var player = loaded == null ? null : Player(id + ".player");
        var song = library.Current!;
        List<WidgetElement> parts = [];
        if (id == "music.cover") parts.Add(Sleeve(id + ".art", song, player).AddClasses("pin-art"));
        var title = UI.Text(song.Tags.Title, id + ".title").Classes("pin-title");
        parts.Add(player != null && library.Preferences.VisualizeAudio
            ? UI.Row(id+".heading.row",
                UI.AudioVisualizer(player,id+".levels", new(Count:6, Width:30, Height:18, FallbackOpacity:0))
                    .Classes("pin-levels"), title.AddClasses("stretch")).Classes("filters")
            : title);
        if (id == "music.upcoming")
        {
            parts.Add(UI.Text("Up next", id + ".heading").Classes("label"));
            var upcoming = library.Queue.Skip(library.Index + 1).Take(3).ToArray();
            List<WidgetElement> preview = [];
            for (int i = 0; i < upcoming.Length; i++)
            {
                var item = library.Songs[upcoming[i].RecordingId];
                preview.Add(UI.Text(Visible(item) ? item.Tags.Title : "Unavailable track", id + ".song" + i).Classes("credit"));
            }
            if (upcoming.Length == 0) preview.Add(UI.Text("End of queue", id + ".end").Classes("hint"));
            parts.Add(UI.Stack(id + ".preview", preview.ToArray()).Classes("queue-preview"));
        }
        else if (id == "music.lyrics")
        {
            var lyrics = lists[Page.Lyrics];
            if (player != null && loaded?.Lyrics.Cues is { Length: > 0 } cues)
                parts.Add(player.TimedText(id + ".current", cues, "♪").Classes("current-line"));
            parts.Add(lyrics.Items.Count > 0 ? UI.CollectionList(id + ".lines", lyrics, 46, "Lyrics").Classes("list") :
                UI.Text("No lyrics for this song", id + ".empty").Classes("list", "hint"));
        }
        else parts.Add(UI.Text(song.Tags.Credit, id + ".artist").Classes("credit"));
        parts.Add(Progress(id, player));
        parts.Add(Transport(id, player, false, moves));
        return WidgetView.PinnedLayout(id, label, new()
        {
            Appearance = WidgetSurfaceAppearance.DesktopAcrylic, Mode = WidgetSurfaceMode.Compact,
            PreferredWidth = width, PreferredHeight = height, MinimumWidth = 320, MinimumHeight = height
        }, UI.Stack(id + ".root", parts.ToArray()).Classes("pin"), initialFocusId:
            player != null ? id + ".play" : CanRetryHere ? id + ".retry" :
            moves.Next != null ? id + ".next" : moves.Previous != null ? id + ".prev" : null);
    }

    // Split the spectrum around the cover, leaving the image and buttons
    // stationary. The narrow outer bands react to higher frequencies.
    private static readonly DrawingDefinition CoverSpectrum = new(260, 192,
        Enumerable.Range(0, 10).Select(i =>
        {
            int band = i % 5;
            double h = 144 - 20*band;
            return new DrawingLayer("tone"+i,DrawingShape.Rectangle,DrawingPaint.Foreground,
                Opacity:.86-.1*band, X:i < 5 ? 25-5.5*band : 231+5.5*band, Y:(192-h)/2, Width:4, Height:h, Radius:2)
                { Audio = new(AudioSignal.Band, AudioProperty.ScaleY, .02, 1, band*3+(i<5 ? 0 : 1)) };
        }).ToArray()) { AudioSmoothingMilliseconds=115, AudioFallbackOpacity=0 };

    private WidgetElement CoverPanel(Recording song, MediaPlayerElement? player)
    {
        var art = Sleeve("main.art",song,player).AddClasses("main-cover")
            .AlignInGrid(GridCellAlignment.Center,GridCellAlignment.Center);
        return (player != null && library.Preferences.VisualizeAudio
            ? UI.Grid("main.cover",[],[],UI.Drawing(CoverSpectrum,"main.spectrum").WhilePlaying(player).Classes("cover-spectrum"),art)
            : UI.Grid("main.cover",[],[],art)).Classes("cover-line");
    }

    private WidgetElement Sleeve(string id, Recording? song, MediaPlayerElement? player)
    {
        if (song != null && Art(song) is { } handle) return UI.Artwork(new(handle), id, "Album artwork");
        // Keep the pressed disc and its centre label legible in light, dark and contrast themes.
        var layers = new List<DrawingLayer>
        {
            new("edge", DrawingShape.Ellipse, DrawingPaint.Surface, DrawingPaint.Muted, 1,
                X: 2, Y: 2, Width: 196, Height: 196),
            new("wax", DrawingShape.Ellipse, DrawingPaint.Text, Opacity: .11, X: 4, Y: 4, Width: 192, Height: 192)
        };
        foreach (var radius in new[] { 42, 48, 51, 54, 60, 63, 66, 69, 75, 78, 81, 84, 87, 93 })
            layers.Add(new("groove" + radius, DrawingShape.Ellipse, Stroke: DrawingPaint.Muted,
                StrokeWidth: .9, Opacity: radius % 3 == 0 ? .28 : .56,
                X: 100 - radius, Y: 100 - radius, Width: radius * 2, Height: radius * 2));
        layers.Add(new("glint", DrawingShape.Path, DrawingPaint.Muted, Opacity: .24, Commands:
        [
            new(DrawingVerb.Move, 126, 65), new(DrawingVerb.Line, 158, 26),
            new(DrawingVerb.Cubic, 184, 58, 170, 36, 178, 46),
            new(DrawingVerb.Line, 139, 80), new(DrawingVerb.Close),
            new(DrawingVerb.Move, 74, 135), new(DrawingVerb.Line, 42, 174),
            new(DrawingVerb.Cubic, 16, 142, 30, 164, 22, 154),
            new(DrawingVerb.Line, 61, 120), new(DrawingVerb.Close)
        ]));
        layers.Add(new("label", DrawingShape.Ellipse, DrawingPaint.Foreground, Opacity: .78,
            X: 62, Y: 62, Width: 76, Height: 76));
        layers.Add(new("rim", DrawingShape.Ellipse, Stroke: DrawingPaint.Surface, Opacity: .7,
            X: 65, Y: 65, Width: 70, Height: 70));
        layers.Add(new("stripes", DrawingShape.Path, Stroke: DrawingPaint.Surface, StrokeWidth: 3, Commands:
        [
            new(DrawingVerb.Move, 85, 79), new(DrawingVerb.Line, 115, 79),
            new(DrawingVerb.Move, 90, 85), new(DrawingVerb.Line, 110, 85),
            new(DrawingVerb.Move, 91, 121), new(DrawingVerb.Line, 109, 121)
        ]));
        layers.Add(new("hole", DrawingShape.Ellipse, DrawingPaint.Surface, DrawingPaint.Text, 1,
            X: 95, Y: 95, Width: 10, Height: 10));
        var art = UI.Drawing(new(200, 200, layers), id);
        return player == null ? art : art.WhilePlaying(player).Classes("spinning");
    }
}
