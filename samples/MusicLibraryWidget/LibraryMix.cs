namespace WidgetRail.Samples.MusicLibrary;

// Round robin avoids a run of tracks by one artist. For a single artist,
// walk the albums instead. Only the resulting recording IDs survive a build.
internal static class LibraryMix
{
    internal static string[] Build(IEnumerable<Recording> candidates, HashSet<string> favorites,
        HashSet<string> familiarArtists)
    {
        var artists = candidates.GroupBy(s => s.Tags.Artist, StringComparer.OrdinalIgnoreCase).ToArray();
        if (artists.Length == 0) return [];
        var buckets = artists.Length == 1
            ? artists[0].GroupBy(s => s.Tags.Album, StringComparer.OrdinalIgnoreCase)
            : artists.AsEnumerable();
        // Rank groups first. A large import can have thousands of artists,
        // but the first forty distinct lanes can already fill the entire mix.
        var lanes = new Queue<Queue<Recording>>(buckets
            .OrderByDescending(group => group.Any(s => favorites.Contains(s.Id)))
            .ThenByDescending(group => familiarArtists.Contains(group.First().Tags.Artist))
            .Take(40)
            .Select(group => new Queue<Recording>(group.OrderByDescending(s => favorites.Contains(s.Id)).Take(40))));
        var results = new List<string>(40);
        var seen = new HashSet<(string Code, string Title, string Artist, string Album, long Duration, bool? Explicit)>();
        while (lanes.TryDequeue(out var lane) && results.Count < 40)
        {
            while (lane.TryDequeue(out var song))
            {
                var tags = song.Tags;
                if (tags.Isrc != null && !seen.Add((tags.Isrc, Library.Normal(tags.Title),
                    Library.Normal(tags.Artist), Library.AlbumName(tags.Album), tags.DurationMs, song.Explicit))) continue;
                results.Add(song.Id);
                break;
            }
            if (lane.Count != 0) lanes.Enqueue(lane);
        }
        return results.ToArray();
    }
}
