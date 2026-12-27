using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    // Names come from the local library. Only an explicit search on the
    // artist page shares one name with one named provider.
    private sealed record ArtistResults(string Key, string Artist, MusicAddon Source, AddonTrack[] Items,
        string? Error = null, bool Multiple = false, string? Album = null);
    private ArtistResults? exploration;
    private string[] featuredArtists = [];
    private string[] featuredAlbums = [];

    private void AddArtistLinks(List<WidgetElement> body)
    {
        if (featuredArtists.Length == 0) return;
        body.Add(UI.Row("artist.header",
            UI.Text("Explore artists", "artist.heading").Classes("heading","stretch"),
            Destination("All artists","filter.Artists","browse.artists")).Classes("section-header"));
        foreach (var name in featuredArtists)
        {
            var key = "artist." + Library.Id(name);
            body.Add(UI.ActionSurface("discover."+key, key, WidgetPlayerTimeline.Label(name), ActionSurfaceOrientation.Horizontal,
                UI.Stack(key+".badge", UI.Text(Initials(name), key+".initials").Classes("artist-initials")).Classes("artist-badge"),
                UI.Text(WidgetPlayerTimeline.Label(name), key+".name").Classes("destination-label","stretch"),
                UI.Icon(WidgetGlyph.ChevronRight,key+".open","Open artist").Classes("destination-arrow"))
                .Classes("destination","artist-link"));
        }
    }

    private void AddLibraryAlbums(List<WidgetElement> body)
    {
        if (library.SavedCount == 0) return;
        body.Add(UI.Row("album.header",
            UI.Text("Albums in your library", "album.heading").Classes("heading","stretch"),
            Destination("All albums","filter.Albums","browse.albums")).Classes("section-header"));
        foreach (var id in featuredAlbums)
        {
            if (!library.Songs.TryGetValue(id,out var song) || !library.SavedSong(id) || !Visible(song)) continue;
            var key = "discover.album." + id;
            var tags = song.Tags;
            var credit = tags.AlbumArtist.Length > 0 ? tags.AlbumArtist : tags.Credit;
            var row = SongLine(tags.Edition, credit, "", LocalArt(song), key, key, navigate: true);
            body.Add(row.Classes("destination","album-link"));
        }
    }

    private void SelectArtists()
    {
        // Skip groups without artist tags. Use at most three examples and keep
        // the section stable when the player advances on another surface.
        featuredArtists = library.History.Concat(library.Favorites).Concat(library.Songs.Keys)
            .Select(id => library.Songs.GetValueOrDefault(id)).OfType<Recording>().Where(s=>library.SavedSong(s.Id) && Visible(s))
            .Select(s => s.Tags.Artist).Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
        // Use already stored covers only. Do not ask a provider for the
        // listener's favorite artists or albums when opening Discover.
        var displayed = (mixIds ?? []).Take(5).Select(id=>library.Songs[id].Release).ToHashSet();
        var options = library.Saved.Where(s => s.Tags.Album.Length > 0 && Visible(s) && !displayed.Contains(s.Release))
            .DistinctBy(s=>s.Release).Take(24).ToArray();
        featuredAlbums = options.DistinctBy(s=>s.Tags.Artist,StringComparer.OrdinalIgnoreCase)
            .Concat(options).DistinctBy(s=>s.Id).Take(3).Select(s=>s.Id).ToArray();
    }

    private IEnumerable<MusicAddon> ArtistSources() =>
        providers.Where(p => !p.Native && p.Enabled && p.Supports("search"));

    private static string ArtistAction(string name, MusicAddon source) =>
        "explore." + Library.Id(name, source.Key);

    private void ExploreArtist(string name, MusicAddon source, string? albumTitle = null)
    {
        var request = new ArtistResults(ArtistAction(albumTitle == null ? name : Library.Id(name,albumTitle),source),
            name,source,[],Album:albumTitle);
        exploration = request;
        Operations.RunLatest("artist.search", async context =>
        {
            ArtistResults result;
            try
            {
                var query = albumTitle == null ? name : name+" "+albumTitle;
                var items = await Eclipse.BrowseAsync(source,query,context.CancellationToken).ConfigureAwait(false);
                var normalized = Library.Normal(name);
                bool Agrees(string value) => normalized.Length > 0
                    ? Library.Normal(value) == normalized : string.Equals(name,value,StringComparison.OrdinalIgnoreCase);
                var artists = items.Where(i=>albumTitle==null && i.Kind=="artist" && Agrees(i.Tags.Title)).ToArray();
                // Never pick one artist ID by position. A name is a search
                // query, not authority to merge two artists' discographies.
                var matches = items.Where(i=>i.Kind is "album" or "track" && Agrees(i.Tags.Artist))
                    .Where(i=>albumTitle==null || Library.AlbumName(i.Kind=="album" ? i.Tags.Title : i.Tags.Album)==Library.AlbumName(albumTitle))
                    .OrderBy(i=>i.Kind=="album" ? 0 : 1);
                result = request with { Items = [..artists, ..matches], Multiple = artists.Length>1 };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                result = request with { Error = SearchProblem(error, ShortName(source.Name)) };
            }
            using (EnterState())
            {
                if (!context.IsCurrent || exploration != request || navigation.Value.Route != Page.Explore ||
                    !ArtistSources().Contains(source)) return;
                exploration = result;
                Refresh();
            }
        });
    }

    private IEnumerable<Row> ArtistRows(ArtistResults result)
    {
        // Only compare against this artist's saved rows. Never walk the entire
        // collection once per remote result.
        var byTitle = lists[Page.Artist].Items.Select(row=>library.Songs.GetValueOrDefault(row.Target))
            .OfType<Recording>().Where(Visible).ToLookup(s=>Library.Normal(s.Tags.Title));
        int artists = 0;
        foreach (var (row,item) in OnlineRows(result.Items).Zip(result.Items))
        {
            if (item.Kind == "artist")
                yield return row with { Subtitle = result.Multiple ? $"Artist match {++artists} · View releases" : "View releases" };
            else if (item.Kind == "track" && byTitle[Library.Normal(item.Tags.Title)]
                .Any(s=>s.Link?.Key==item.Key || OnlineMatch(s,item)))
                yield return row with { Badge = WidgetPlayerTimeline.Label("In library · "+row.Badge) };
            else yield return row;
        }
    }
}
