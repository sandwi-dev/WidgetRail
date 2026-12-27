using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    // A song lookup is nested under Search. Back must restore the original
    // results and indexed collection identity without another provider call.
    private sealed record SearchReply(AddonTrack[] Items, string? Problem = null, string? Song = null, string[]? Failed = null, string? RetryTerm = null)
    {
        public static readonly SearchReply Empty = new([]);
    }
    private SearchReply online = SearchReply.Empty, sourceMatches = SearchReply.Empty;
    private AddonTrack? correction;
    // Artist and album are separate indexed routes. The SDK owns history and
    // focus. Keep only the bounded data for those two presentation sources.
    private sealed record ProviderCollection(AddonTrack Item, AddonTrack[] Items);
    private readonly Dictionary<Page,ProviderCollection> collections = [];
    private Page? detailRoute;
    private ProviderCollection? CurrentCollection => collections.GetValueOrDefault(navigation.Value.Route);
    private long onlineVersion;
    private readonly Dictionary<string, AddonTrack> covers = new();
    private readonly Dictionary<string, AddonTrack> direct = new();

    private void ResetOnline(bool preservePlayback = false)
    {
        Operations.Cancel("online");
        Operations.Cancel("online.matches");
        Operations.Cancel("artist.search");
        exploration = null;
        mixIds = null;
        featuredArtists = [];
        featuredAlbums = [];
        if (preservePlayback) Eclipse.ClearResponses();
        else Eclipse.Forget();
        onlineVersion++;
        online = sourceMatches = SearchReply.Empty;
        collections.Clear();
        correction = null;
        Operations.Cancel("cover.lookup");
        Operations.Cancel("details");
        coverDemand = null;
        playbackCover = null;
        editions.Clear();
        missingCovers.Clear();
        covers.Clear();
        direct.Clear();
        ClearShelves();
    }

    private void SearchOnline(string term, Recording? target = null, bool retryFailed = false)
    {
        var lane = target == null ? "online" : "online.matches";
        Operations.Cancel(lane);
        var prior = retryFailed ? (target == null ? online : sourceMatches) : SearchReply.Empty;
        if (target == null)
        {
            if (!retryFailed) onlineVersion++;
            online = prior;
        }
        else sourceMatches = prior;
        var services = providers.Where(p => p.Enabled && p.Supports("search") && (target == null ? IncludeRemote(p.Key) : p.Plays)).ToArray();
        if (term.Length == 0 || services.Length == 0) return;
        var route = navigation.Value;
        var owner = target == null ? route.RootRouteCancellationToken : route.RouteCancellationToken;
        var lookup = Operations.RunLatest(lane, async context =>
        {
            await Task.Delay(220, context.CancellationToken).ConfigureAwait(false);
            async Task<(AddonTrack[] Items, string? Problem)> QueryAsync(MusicAddon source)
            {
                // Keep successful providers (including empty results) when retrying.
                // This remains true even if response caching has been disabled.
                if (prior.Failed != null && !prior.Failed.Contains(source.Key))
                    return (prior.Items.Where(i => i.Provider.Key == source.Key).ToArray(), null);
                try
                {
                    var items = await Eclipse.BrowseAsync(source, term, context.CancellationToken).ConfigureAwait(false);
                    return (items, null);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return ([], SearchProblem(ex, ShortName(source.Name)));
                }
            }
            var found = await Task.WhenAll(services.Select(QueryAsync)).ConfigureAwait(false);
            var items = found.SelectMany(reply => reply.Items).Where(i => target == null || i.Kind == "track").ToArray();
            var failures = found.Where(reply => reply.Problem != null).ToArray();
            var problem = failures.Length switch
            {
                0 => null,
                1 => failures[0].Problem,
                _ when failures.All(f => f.Problem == failures[0].Problem) => failures[0].Problem,
                _ when failures.Length == found.Length => "The connected sources couldn’t complete this search.",
                _ => $"Couldn’t search {failures.Length} of {found.Length} sources. Other results are shown."
            };
            var reply = new SearchReply(items, problem, target?.Id,
                services.Where((_, i) => found[i].Problem != null).Select(source => source.Key).ToArray(),
                problem == null ? null : term);
            TryCommitState(context, () =>
            {
                if (target != null && Detail?.Id != target.Id) return false;
                if (target == null) online = reply;
                else sourceMatches = reply;
                Refresh();
                return true;
            });
        }, owner: owner);
        if (!lookup.IsAccepted) message = "Couldn’t start search. Try again.";
    }

    private void LookupMetadata(Recording target)
    {
        var origin = navigation.Value.Revision;
        Operations.RunLatest("metadata", async context =>
        {
            Tags? result;
            try { result = await RecordingMetadata.LookupAsync(target.Tags, context.CancellationToken,Eclipse.Cooldowns).ConfigureAwait(false); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                using (EnterState()) if (context.IsCurrent && navigation.Value.Revision == origin)
                    message = "MusicBrainz is unavailable. Try again later.";
                return;
            }
            using (EnterState())
            {
                if (!context.IsCurrent || navigation.Value.Revision != origin || Detail != target) return;
                if (result == null || result == target.Tags) message = "MusicBrainz found no unique new details for this edition.";
                else
                {
                    var enriched = target with { Tags = result };
                    library.Songs[target.Id] = enriched with { Details = new("musicbrainz", RecordingDetails.Revision(enriched),
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds(), target.Details?.Image, Match:target.Details?.Match) };
                    Confirm("Track details updated", "Missing details filled in from MusicBrainz.");
                    Refresh();
                    Save();
                }
            }
        });
    }

    private void OpenCollection(AddonTrack item)
    {
        var route = navigation.Value.Route;
        detailRoute = route;
        collections[route] = new(item, []);
        Operations.RunLatest("details", async context =>
        {
            AddonTrack[]? found;
            try { found = await Eclipse.DetailsAsync(item, context.CancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { found = null; }
            using (EnterState())
            {
                if (!context.IsCurrent || navigation.Value.Route != route || CurrentCollection?.Item != item ||
                    !providers.Any(p => p.Key == item.Provider.Key && p.Enabled)) return;
                collections[route] = new(item, found ?? []);
                if (found == null) message = "Couldn’t open this collection. Try again.";
                Refresh();
            }
        });
    }

    private string? Cover(AddonTrack? item)
    {
        if (item == null || item.Artwork == null && (item.ShelfCover == null || !Shelves.Has(item.ShelfCover)) ||
            !providers.Any(p=>p.Key==item.Provider.Key && p.Enabled)) return null;
        var key = Library.Id(item.Key, item.ShelfCover ?? item.Artwork!);
        if (covers.Count >= 1024 && !covers.ContainsKey(key)) covers.Remove(covers.Keys.First());
        covers[key] = item;
        return key;
    }

    private IEnumerable<Row> OnlineRows(AddonTrack[] items, Recording? wanted = null)
    {
        // Index only the listener's saved favorites once per result page.
        // Keep provider identity separate from release/recording agreement.
        var favorites = wanted == null && library.Favorites.Count > 0 && items.Any(t => t.Kind == "track")
            ? library.Favorites.Select(id => library.Songs.GetValueOrDefault(id)).OfType<Recording>().Where(Visible).ToArray()
            : [];
        var linked = favorites.Where(s => s.Link != null).ToLookup(s => s.Link!.Key);
        var titles = favorites.ToLookup(s => Library.Normal(s.Tags.Title));
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            string? favoriteId = null;
            if (item.Kind == "track" && favorites.Length > 0)
            {
                var linkedSongs = linked[item.Key];
                var matches = linkedSongs.Any() ? linkedSongs :
                    titles[Library.Normal(item.Tags.Title)].Where(s => OnlineMatch(s, item));
                if (matches.Take(2).ToArray() is [var saved]) favoriteId = saved.Id;
            }
            var badge = item.Kind == "track" ? item.Tags.Clock : item.Kind;
            var key = item.Key;
            var codeMatch = wanted?.Tags.Isrc != null && item.Kind == "track" &&
                (wanted.Explicit == null || item.Explicit == null || wanted.Explicit == item.Explicit) &&
                Library.CompareRecording(wanted.Tags,item.Tags) == Library.RecordingMatch.Identifier;
            var failed = wanted != null && wanted.Id == library.Current?.Id && playbackProblem?.FailedItem == key;
            yield return new("online." + i + "." + key, Kind.Online, key, item.Tags.Title,
                WidgetPlayerTimeline.Label(string.Join(" · ", new[] { item.Tags.Artist,item.Tags.Album,
                    item.Explicit == true ? "Explicit" : "", codeMatch ? "Code match" : "" }.Where(s => s != ""))),
                WidgetPlayerTimeline.Label((failed ? "Playback failed · " : "") + item.Provider.Name +
                    (badge == "" ? "" : " · " + badge)), Cover(item), Favorite: favoriteId != null,
                RemoteSong: item.Kind == "track", Representative: favoriteId);
        }
    }

    private static bool OnlineMatch(Recording song, AddonTrack item) =>
        (song.Explicit == null || item.Explicit == null || song.Explicit == item.Explicit) &&
        Library.CompareRecording(song.Tags, item.Tags) is Library.RecordingMatch.Metadata or Library.RecordingMatch.Identifier;

    private static Recording RemoteRecording(AddonTrack item) => new(Guid.NewGuid().ToString("N"),
        item.Tags with { Tagged=false },[]) { Explicit=item.Explicit, Link=TrackLink.From(item,false) };

    // The queue stores only recording references. Keep direct delivery URLs
    // in the bounded session map and resolve the next song only on demand.
    private void StartRemoteList(AddonTrack[] page, int selected)
    {
        if ((uint)selected>=page.Length || page[selected].Kind!="track") return;
        var items=page.Where(i=>i.Kind=="track").ToArray();
        if (items.Length==0 || items.Length>Library.QueueLimit ||
            items.Any(i=>!providers.Any(p=>p.Key==i.Provider.Key && p.Enabled))) return;
        int start=page.Take(selected).Count(i=>i.Kind=="track");
        var titles=items.Select(i=>Library.Normal(i.Tags.Title)).ToHashSet();
        var links=items.Select(i=>i.Key).ToHashSet();
        var known=new Dictionary<string,Recording>();
        var matches=new Dictionary<string,List<Recording>>();
        foreach (var song in library.Songs.Values)
        {
            if(!Visible(song)) continue;
            if(song.Link!=null && links.Contains(song.Link.Key)) known.TryAdd(song.Link.Key,song);
            var title=Library.Normal(song.Tags.Title);
            if(!titles.Contains(title)) continue;
            if(!matches.TryGetValue(title,out var group)) matches.Add(title,group=[]);
            group.Add(song);
        }
        var staged=new List<Recording>();
        var queue=new Occurrence[items.Length];
        for(int i=0;i<items.Length;++i)
        {
            var item=items[i];
            if(!known.TryGetValue(item.Key,out var song))
            {
                var group=matches.GetValueOrDefault(Library.Normal(item.Tags.Title));
                if(group is { Count: <=128 } && group.Where(s=>OnlineMatch(s,item)).Take(2).ToArray() is [var existing])
                    song=existing;
                else
                {
                    song=RemoteRecording(item);
                    staged.Add(song);
                }
                known.Add(item.Key,song);
            }
            if(i==start && !CanAttempt(song))
            {
                message="Connect a playback source in Settings to listen. Your queue hasn’t changed.";
                return;
            }
            queue[i]=Occurrence.Create(song.Id);
        }
        foreach(var song in staged) library.StageRecording(song);
        foreach(var item in items) RememberResult(item);
        PlayList(queue,start);
    }

    private void RememberResult(AddonTrack item)
    {
        if(direct.Count>=256 && !direct.ContainsKey(item.Key)) direct.Remove(direct.Keys.First());
        direct[item.Key]=item;
    }

    private void UseOnline(AddonTrack item, string action, bool manual, Row? displayed = null)
    {
        if (!providers.Any(p => p.Key == item.Provider.Key && p.Enabled) || !item.Provider.Enabled || item.Kind != "track") return;
        if (action == "unfavorite")
        {
            if (displayed is { Favorite: true, Representative: { } id } && displayed.Target == item.Key &&
                library.Songs.TryGetValue(id, out var saved) && Visible(saved) && library.Favorites.Contains(id) &&
                (saved.Link?.Key == item.Key || OnlineMatch(saved, item))) Favorite(id);
            return;
        }
        bool queueOnly = action is "play.next" or "append";
        if (queueOnly && library.Queue.Count >= Library.QueueLimit) { message = "Queue full"; return; }
        var matchKey = item.Key;
        var song = manual ? Detail : library.Songs.Values.FirstOrDefault(s => s.Link?.Key == matchKey && Visible(s));
        if (manual && (song == null || sourceMatches.Song != song.Id || !item.Provider.Plays)) return;
        if (!manual && song == null)
        {
            var matches = library.Songs.Values.Where(s => Visible(s) && OnlineMatch(s,item))
                .Take(2).ToArray();
            if (matches.Length == 1) song = matches[0];
        }
        // A favorite is independent of the chosen recording source. Only new
        // imports need a link. Never rewrite the active track on a star click.
        if (action == "favorite" && song != null)
        {
            if (!library.Favorites.Contains(song.Id)) Favorite(song.Id);
            return;
        }
        if (song == null)
        {
            if (!queueOnly && library.SavedCount >= Library.Capacity) { message = "Song limit reached."; return; }
            song = RemoteRecording(item);
            if (queueOnly) library.StageRecording(song);
            else library.Add(song);
        }
        else if (action=="keep" && !library.Keep([song.Id])) { message="Song limit reached."; return; }
        if (manual || song.Link is not { Manual: true } && song.Preferred == null &&
            (!queueOnly || song.Link == null && song.Id != library.Current?.Id))
        {
            song = song with { Link = TrackLink.From(item, manual), Preferred = null, Details = manual ? null : song.Details };
            library.Songs[song.Id] = song;
        }
        RememberResult(item);
        if (queueOnly)
        {
            QueueSong(song.Id,action=="play.next");
            return;
        }
        if (manual)
        {
            navigation.Back();
            Confirm("Source saved", song.Tags.Title);
            if (library.Current?.Id == song.Id && (loaded != null || pendingFile != null || retry))
                Play(library.Queue[library.Index], confirmed ? playing : true, EstimatedPosition());
        }
        else if (action == "favorite") Favorite(song.Id);
        else if (action == "keep") Confirm("Saved to your library", song.Tags.Title);
        else if (!CanAttempt(song)) message = "Saved to your library. Connect a playback source in Settings to listen.";
        else PlayIndividual(song.Id);
        Save();
    }
}
