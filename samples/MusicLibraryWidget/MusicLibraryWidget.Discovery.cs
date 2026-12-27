using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WidgetRail.RemoteMediaTransport;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private sealed record Discovery(string Title, string Artist = "", string Album = "", string Edition = "")
    {
        internal string Query => string.Join(" ",new[] {Title,Artist,Album,Edition}.Where(s=>s.Length>0));
    }

    private sealed record Results(ArchiveAlbum[] Albums, MusicFile[] Files)
    {
        internal static readonly Results Empty = new([],[]);
    }

    private Discovery lookup = new("");
    private bool showEdition;
    private string? linkTarget;
    private string hash = "";
    private Results results = Results.Empty;
    private MusicFile[] tracks = [];
    private MusicFile? proposal;
    private CacheReview? cache;
    private string resultHeading = "";
    private long searchVersion;

    private void StartDiscovery(bool fromSong)
    {
        var song = fromSong ? Detail : null;
        linkTarget = song?.Id;
        lookup = song == null ? new(search) : new(song.Tags.Title,song.Tags.Artist,song.Tags.Album);
        showEdition = false;
        hash = "";
        results = Results.Empty;
        tracks = [];
        cache = null;
        proposal = null;
        navigation.Push(Page.Find, "find");
    }

    // Provider exceptions may include account URLs. Keep messages local and
    // distinguish an unavailable connection from a successful empty response.
    private static string SearchProblem(Exception error, string name)
    {
        if (error is MusicRateLimit or PublicMediaException { Failure: PublicMediaFailure.Busy } or
            PublicMediaException { StatusCode: HttpStatusCode.TooManyRequests })
            return $"{name} is busy. Try again later.";
        if (error is TorBoxRequestException { Failure: TorBoxFailure.Access } or
            PublicMediaException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } or
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
            return $"{name} refused the search. Check your access settings.";
        if (error is TorBoxRequestException { Failure: TorBoxFailure.Unavailable })
            return $"{name} is temporarily unavailable. Try again later.";
        if (error is TorBoxRequestException { Failure: TorBoxFailure.InvalidResponse } or
            InvalidDataException or System.Text.Json.JsonException)
            return $"Couldn’t verify the results from {name}.";
        if (error is TorBoxRequestException { Failure: TorBoxFailure.Offline } ||
            error.GetBaseException() is SocketException { SocketErrorCode: SocketError.NetworkDown or SocketError.NetworkUnreachable } ||
            Offline())
            return "You appear to be offline. Check your connection and try again.";
        if (error is TorBoxRequestException { Failure: TorBoxFailure.Timeout } or
            TimeoutException or OperationCanceledException or PublicMediaException { Failure: PublicMediaFailure.Timeout })
            return $"{name} took too long to respond.";
        return $"Couldn’t reach {name}. Try again later.";

        static bool Offline()
        {
            try { return !NetworkInterface.GetIsNetworkAvailable(); }
            catch (NetworkInformationException) { return false; }
        }
    }

    private void Find(string provider, ArchiveAlbum? album = null)
    {
        var origin = navigation.Value;
        var query = lookup.Query;
        if (album == null && query.Length == 0) { message = "Enter a title, artist or album first."; return; }
        var account = library.Account;
        var source = torBox as ITorBoxSearch;
        if (provider == "torbox" && source == null) { message = "Connect TorBox to search your downloads."; return; }
        Operations.RunLatest("find", async context =>
        {
            var token = context.CancellationToken;
            try
            {
                Results loaded = provider switch
                {
                    "torbox" => new([], (await source!.SearchAsync(query,token)).Select(MusicFile.Remote).ToArray()),
                    "album" => new([],await Archive.FilesAsync(album!.Id,token)),
                    _ => new(await Archive.SearchAsync(query,token),[])
                };
                using (EnterState())
                {
                    if (!context.IsCurrent || origin.Revision != navigation.Value.Revision ||
                        query != lookup.Query || !CheckAccount() || account != library.Account) return;
                    if (loaded.Albums.Length + loaded.Files.Length == 0)
                    {
                        message = provider switch
                        {
                            "torbox" => "No audio in the first 50 matching downloads. Try fewer words or just the album.",
                            "album" => "This item has no eligible MP3 or FLAC files.",
                            _ => "No CC0 albums found. Try the artist or album alone."
                        };
                        return;
                    }
                    if (album == null)
                    {
                        results = loaded;
                        resultHeading = provider == "torbox" ? "In your TorBox" : "Internet Archive · CC0";
                        searchVersion++;
                        navigation.Push(Page.Results,"find." + provider);
                    }
                    else
                    {
                        tracks = loaded.Files;
                        navigation.Push(Page.Files, "music.list.Results");
                    }
                    message = null;
                    Refresh();
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                using (EnterState())
                    if (context.IsCurrent && navigation.Value.Revision == origin.Revision && query == lookup.Query)
                        message = e is InvalidDataException && album != null ? "This item’s license or file list could not be verified." :
                            e is ArgumentException ? "Shorten the search and try again." :
                            SearchProblem(e, provider == "torbox" ? "TorBox" : "Internet Archive");
            }
        });
    }

    private void CheckCache(bool confirm)
    {
        var origin = navigation.Value;
        string expectedHash = hash;
        var account = library.Account;
        var review = cache;
        if (torBox is not ITorBoxSearch service || !writable) { message = "A writable library and TorBox connection are required."; return; }
        if (expectedHash.Length != 40 || !expectedHash.All(char.IsAsciiHexDigit))
        { message = "Enter a 40-character torrent info hash. Links are not accepted."; return; }
        if (confirm && (review?.Status != CacheStatus.Cached || review.Example == null ||
            review.Account != library.Account || review.Hash != expectedHash)) return;

        Operations.RunSingleFlight("cache", async context =>
        {
            // The field remains editable during the lookup. A result, including
            // an error, belongs only to the original account, page and hash.
            bool CurrentReview() => context.IsCurrent && origin.Revision == navigation.Value.Revision &&
                expectedHash == hash && CheckAccount() && account == library.Account;

            var token = context.CancellationToken;
            try
            {
                var current = confirm ? await service.ConfirmAsync(review!,receipts,token) :
                    TorBoxProvider.Reconcile(receipts,await service.InspectAsync(expectedHash,token));
                using (EnterState())
                {
                    if (!CurrentReview() || current.Account != account) return;
                    cache = current;
                    if (origin.Route != Page.Cache) navigation.Push(Page.Cache,"cache.check");
                    if (confirm && current.Status == CacheStatus.Cached)
                        message = "The listing changed. Review it again before adding.";
                    Refresh();
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                using (EnterState())
                    if (CurrentReview())
                    {
                        cache = null;
                        message = error is MusicRateLimit ? "TorBox rate limit reached. Wait before checking again." :
                            confirm ? "Could not confirm the result. Check status before trying again." :
                            "Cache status unknown. Check your account and connection.";
                    }
            }
        });
    }

    private IEnumerable<Row> DiscoveryRows(Page page)
    {
        if (page == Page.Results)
            foreach (var item in results.Albums)
                yield return new(Library.Id(item.Id),Kind.Archive,item.Id,item.Name,item.Artist,"View files");
        foreach (var file in page == Page.Files ? tracks : results.Files)
        {
            var t = file.Tags;
            yield return new(file.Id,Kind.Proposal,file.Id,t.Title,
                WidgetPlayerTimeline.Label(t.Artist.Length > 0 ? $"{t.Artist} · {t.Edition}" : t.Edition),
                SourceFileDetails(file));
        }
    }

    private void AcceptSource()
    {
        if (!writable || proposal is not { } file || !library.CanPlay(file)) return;
        if (linkTarget != null && Detail?.Id != linkTarget) return;
        library.Import([file]);
        if (library.Owner(file.Id) is not { } owner) { message = "Library full. No file was added."; return; }
        if (linkTarget != null)
        {
            library.SelectSource(linkTarget,file.Id);
            if (library.Current?.Id == linkTarget && (loaded != null || pendingFile != null) &&
                file.Id != (pendingFile ?? loaded?.File)?.Id)
                Play(library.Queue[library.Index], confirmed ? playing : loaded?.AutoPlay ?? true, EstimatedPosition());
        }
        while (navigation.Value.Route is Page.SourceReview or Page.Files or Page.Results or Page.Find)
            navigation.Back();
        if (linkTarget != null && navigation.Value.Route == Page.Sources) navigation.Back();
        Confirm(linkTarget != null ? "Preferred source saved" : "Added to your library", file.Tags.Title);
        if (linkTarget == null)
        {
            detail = owner;
            navigation.Push(Page.Details, "find");
        }
        proposal = null;
        Save();
    }

    private WidgetElement DiscoveryForm(Page page)
    {
        var busy = Operations.IsBusy("find") || Operations.IsBusy("cache");
        List<WidgetElement> form = [];
        void Hint(string value,string id) => form.Add(UI.Text(value,id).Classes("hint"));
        void Label(string value,string id) => form.Add(UI.Text(value,id).Classes("label"));
        void Button(string label,string key,bool primary = false) =>
            form.Add(UI.Button(label,key,key).Disabled(busy).Classes(primary ? "primary" : "secondary"));
        if (page == Page.Find)
        {
            WidgetElement Field(string value,string label,string id) =>
                UI.Stack(id+".field", UI.Text(label,id+".label").Classes("label"),
                    UI.TextEntry(value,"Enter "+label.ToLowerInvariant(),id,id,160).Classes("entry")).Classes("field");
            Hint("Only the source you choose receives this search.", "find.hint");
            form.Add(Field(lookup.Title,"Title","find.title"));
            form.Add(Field(lookup.Artist,"Artist","find.artist"));
            var qualifiers = string.Join(" · ", new[] {lookup.Album,lookup.Edition}.Where(s=>s.Length>0));
            var summary = !showEdition && qualifiers.Length>0 ? "Album and version · "+qualifiers : "Album and version";
            form.Add(UI.Disclosure("find.details",WidgetPlayerTimeline.Label(summary),showEdition,
                "find.expand","find.collapse",()=>[
                    Field(lookup.Album,"Album","find.album"),
                    Field(lookup.Edition,"Edition or version","find.edition")
                ]));
            if (torBox is ITorBoxSearch)
                Button("Search my TorBox downloads","find.torbox");
            Button("Search Internet Archive · CC0","find.archive");
        }
        else if (page == Page.Cache)
        {
            Hint("For an authorized torrent you already know. Checking never adds a download.","cache.help");
            form.Add(UI.TextEntry(hash,"Torrent info hash","cache.hash","cache.hash",40).Classes("entry"));
            if (cache is { } review && review.Account == library.Account)
            {
                Label(review.Status switch
                {
                    CacheStatus.Pending => "Submitted or awaiting confirmation",
                    CacheStatus.Owned => "Already in your TorBox",
                    CacheStatus.Missing => "Not cached. No download will be started.",
                    _ => "Cached on TorBox"
                }, "cache.state");
                if (review.Status == CacheStatus.Cached)
                {
                    Label(review.Name,"cache.name");
                    Hint($"{review.Files} files · {review.Bytes / 1048576d:N1} MB · {review.Hash}", "cache.details");
                    if (review.Example != null)
                    {
                        Hint("Audio file · " + review.Example, "cache.example");
                        Hint("This adds the entire cached torrent to your TorBox account. Only add files you have the right to use.", "cache.confirm");
                        Button("Add cached torrent to my account","cache.submit",true);
                    }
                    else Hint("No supported audio file was found.","cache.noaudio");
                }
                if (review.Status == CacheStatus.Owned)
                    Hint("Return to search and choose the exact file from your TorBox downloads.", "cache.owned");
            }
            Button(cache == null ? "Check availability" : "Check status","cache.check");
        }
        else if (proposal is { } file)
        {
            form.AddRange(SourceReview(file, linkTarget == null ? null : Detail));
            if (file.Archive != null)
            {
                Hint(library.Preferences.OfflineMiB == 0
                    ? "CC0 · Playback rechecks the file and streams it without saving an offline copy."
                    : file.Archive.Bytes > OfflineAudio.MaximumFile
                        ? "CC0 · Playback rechecks this file. It exceeds the 96 MiB offline limit and will stream only."
                        : "CC0 · Playback rechecks the file. Your offline setting allows an eligible copy to be saved as it plays.",
                    "stream.help");
                if (!library.Streaming) Button("Enable Internet Archive playback","streaming");
            }
            if (library.CanPlay(file)) Button(linkTarget == null ? "Add to library" : "Use this file","source.accept",true);
        }
        if (busy) form.Add(UI.LoadingIndicator("finding"));
        return UI.VerticalScroll("discovery",form.ToArray()).Classes("form","list");
    }
}
