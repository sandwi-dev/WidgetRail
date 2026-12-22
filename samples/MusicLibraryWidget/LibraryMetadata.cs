using WidgetRail.Samples.Shared;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record LibraryPreferences(int MemoryMiB = 4, int ArtworkMiB = 128, bool ReuseLinks = true,
    bool AfterImport = false, string[]? Priority = null, string[]? Disabled = null, int OfflineMiB = 0, int SourceSeconds = 15, bool PrepareNext = true,
    bool VisualizeAudio = true, bool WaveformInPins = true)
{
    internal static readonly int[] OfflineLimits = [0, 256, 1024, 4096, 10240, 20480];
    internal static readonly int[] SourceLimits = [5, 15, 30, 60, 120];
    internal bool Valid => SourceLimits.Contains(SourceSeconds) && MemoryMiB is 0 or 1 or 4 or 8 && ArtworkMiB is 0 or 32 or 128 or 512 &&
        Safe(Priority) && Safe(Disabled) && OfflineLimits.Contains(OfflineMiB);
    private static bool Safe(string[]? values) => values == null || values.Length <= 10 &&
        values.All(k => k == "musicbrainz" || Guid.TryParseExact(k,"N",out _));
    internal bool Enabled(string key) => Disabled?.Contains(key) != true;
}

internal sealed record RecordingDetails(string Provider, string Version, long Checked, string? Image = null,
    long RetryAt = 0, TrackLink? Match = null)
{
    // Old records used one deadline. Preserve their image backoff on upgrade,
    // including records created before the first metadata check.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? CoverRetryAt { get; init; }
    internal long NextCoverCheck() => CoverRetryAt ?? RetryAt;

    internal bool Valid => (Provider is "musicbrainz" or "import" or "unknown" || Guid.TryParseExact(Provider, "N",out _)) &&
        Guid.TryParseExact(Version, "N", out _) && (Image == null || SavedArtwork.Valid(Image)) &&
        (Match == null || Guid.TryParseExact(Match.Installation,"N",out _) && Guid.TryParseExact(Match.Key,"N",out _) &&
        !Match.Manual && Match.Item is { Length: > 0 and <= 128 } id &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') &&
        Match.Key == Library.Id(Match.Installation,"track",id));
    internal static string Revision(Recording song) => Library.Id(song.Id, song.Release, song.Tags.Title,
        song.Tags.Artist, song.Tags.DurationMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
        song.Tags.Isrc ?? "", song.Link is { Manual:true } link ? link.Key : "", song.Preferred ?? "");
    internal static Tags Fill(Tags original, Tags update) => original with
    {
        Artist = original.Artist.Length == 0 ? update.Artist : original.Artist,
        Album = original.Album.Length == 0 ? update.Album : original.Album,
        DurationMs = original.DurationMs == 0 ? update.DurationMs : original.DurationMs,
        Isrc = original.Isrc ?? update.Isrc
    };
    internal static Recording MergeImport(Recording song, Tags incoming)
    {
        var t = song.Tags;
        if (song.Link is { Manual:true } || song.Preferred != null ||
            Library.Normal(t.Title) != Library.Normal(incoming.Title) ||
            t.Artist.Length > 0 && incoming.Artist.Length > 0 && Library.Normal(t.Artist) != Library.Normal(incoming.Artist) ||
            t.Album.Length > 0 && incoming.Album.Length > 0 && Library.AlbumName(t.Album) != Library.AlbumName(incoming.Album) ||
            t.Isrc != null && incoming.Isrc != null && t.Isrc != incoming.Isrc ||
            t.DurationMs > 0 && incoming.DurationMs > 0 && Math.Abs(t.DurationMs-incoming.DurationMs)>1500) return song;
        var merged = Fill(t,incoming);
        if (merged == t) return song;
        var result = song with { Tags = merged };
        return result with { Details = new("import",Revision(result), 0,
            song.Details?.Image, Match:song.Details?.Match) };
    }
}

internal enum MetadataMode { Missing, All, Artwork }
internal sealed record MetadataJob(MetadataMode Mode, string[] Songs, int Done = 0, int Updated = 0, int Failed = 0,
    int Review = 0, bool Paused = false, int Waiting = 0)
{
    internal bool Valid => Enum.IsDefined(Mode) && Songs is { Length: > 0 and <= Library.Capacity } &&
        Songs.All(id => Guid.TryParseExact(id, "N", out _)) && Done >= 0 && Done < Songs.Length &&
        Updated >= 0 && Failed >= 0 && Review >= 0 && Waiting >= 0 && (long)Updated + Failed + Review + Waiting <= Done;
    internal string Report => $"{Done:N0} of {Songs.Length:N0}  ·  {Updated:N0} updated  ·  {Done-Updated-Review-Failed-Waiting:N0} unchanged  ·  {Review:N0} to review" +
        (Waiting>0 ? $"  ·  {Waiting:N0} waiting for a source" : "") + $"  ·  {Failed:N0} failed";
}
