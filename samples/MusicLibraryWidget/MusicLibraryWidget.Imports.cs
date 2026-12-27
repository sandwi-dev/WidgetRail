using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private readonly Dictionary<string, ServiceExport> exports = [];

    private void ChooseExports()
    {
        var origin = navigation.Value;
        Operations.RunSingleFlight("import", async context =>
        {
            var token = context.CancellationToken;
            IReadOnlyList<WidgetFileReference> selected = [];
            try
            {
                selected = await HostServices.Files.ChooseAsync(new("Choose Spotify JSON or Google Takeout CSV")
                    { CommitLabel = "Review" }, token).ConfigureAwait(false);
                if (selected.Count == 0) return;
                if (selected.Sum(f => f.ByteLength) > ServiceExport.MaximumBytes) throw new InvalidDataException();
                var data = new List<(string, byte[])>();
                foreach (var file in selected)
                {
                    if (Path.GetExtension(file.Name).ToLowerInvariant() is not (".json" or ".csv"))
                        throw new InvalidDataException();
                    await using var input = await HostServices.Files.OpenReadAsync(file, token).ConfigureAwait(false);
                    var bytes = new byte[file.ByteLength];
                    await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    data.Add((file.Name, bytes));
                }
                var parsed = await Task.Run(() => ServiceExport.Parse(data,token), token).ConfigureAwait(false);
                using (EnterState())
                {
                    if (!context.IsCurrent || origin.Revision != navigation.Value.Revision || !CheckAccount()) return;
                    if (parsed.Length == 1) ShowReview(parsed[0].Provider, parsed[0].Collection, "exports");
                    else
                    {
                        exports.Clear();
                        foreach (var item in parsed)
                            exports[Library.Id(item.Provider, item.Collection.Account, item.Collection.Collection)] = item;
                        navigation.Push(Page.Exports, "exports");
                        Refresh();
                    }
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                or System.Text.Json.JsonException or WidgetCapabilityException or WidgetCapabilityUnavailableException)
            {
                using (EnterState())
                    if (context.IsCurrent && origin.Revision == navigation.Value.Revision)
                        message = "Select Spotify library or playlist JSON, or Takeout song or playlist CSV. Limit 16 MB total and 20,000 entries per list.";
            }
            finally
            {
                foreach (var file in selected) await ReleaseGrantAsync(file, CancellationToken.None).ConfigureAwait(false);
            }
        });
    }

    private bool advancedSources;
    private string FirstImportAction => FeaturedList()?.Link?.Service switch
    {
        "YouTube Music" => "connect.youtube",
        "Spotify" => "connect.spotify",
        _ => library.SavedCount == 0 ? "connect.spotify" : "pick"
    };

    private static WidgetElement ImportButton(string provider, string name, string id) =>
        UI.Button(name,id,id).Classes("secondary","stretch")
            .OpenIntent(MusicTransfer.Choose(provider), MusicTransfer.Blank, WidgetIntentPresentation.OpenWidget)
            .WithIntentFeedback();

    public override ValueTask<bool> OnIntentCompletedAsync(WidgetIntentFeedback feedback, CancellationToken cancellationToken = default)
    {
        if (feedback.Request.ContractId is not ("music.spotify.choose" or "music.ytmusic.choose"))
            return base.OnIntentCompletedAsync(feedback,cancellationToken);
        using (EnterState())
        {
            if (feedback.Status is not (WidgetIntentStatus.Accepted or WidgetIntentStatus.Cancelled))
            {
                var name = feedback.Request.ContractId == "music.spotify.choose" ? "Spotify" : "YouTube Music";
                message = $"Install or update the {name} widget and enable it to connect. You can also import a downloaded export.";
                Invalidate();
            }
        }
        return ValueTask.FromResult(true);
    }

    public override async ValueTask<WidgetIntentResult> OnIntentAsync(WidgetIntentRequest request, CancellationToken cancellationToken = default)
    {
        if (!MusicTransfer.Accepts(request, WidgetIntentContracts.AddressedFiles) ||
            request.Payload.GetProperty("packageId").GetString() != MusicTransfer.Library ||
            request.Payload.GetProperty("sourcePackageId").GetString() is not { } provider ||
            provider is not (MusicTransfer.Spotify or MusicTransfer.YouTube)) return WidgetIntentResult.Rejected;
        var origin = navigation.Value;
        using (EnterState())
            if (!initialized || !writable || pendingUnlink != null || origin.Route is not (Page.Add or Page.Home or Page.List) ||
                origin.Route == Page.List && SelectedList?.Link == null || Operations.IsBusy("import"))
                return WidgetIntentResult.Rejected;
        try
        {
            var data = await MusicTransfer.ReceiveAsync(HostServices.Files,request.Payload.GetProperty("offerId").GetString()!,
                cancellationToken).ConfigureAwait(false);
            using (EnterState())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (origin.Revision != navigation.Value.Revision || !CheckAccount()) return WidgetIntentResult.Rejected;
                if (origin.Route == Page.List && SelectedList?.Id != Library.Id("service-list",provider,data.Account,data.Collection))
                {
                    message = "That account or collection differs from the saved playlist. Use Add music to import a different list.";
                    Invalidate();
                }
                else ShowReview(provider,data,origin.Route == Page.List ? "refresh.link" :
                    provider == MusicTransfer.Spotify ? "connect.spotify" : "connect.youtube");
            }
            return WidgetIntentResult.InteractionRequired;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or WidgetCapabilityException
            or WidgetCapabilityUnavailableException or System.Text.Json.JsonException)
        {
            using (EnterState())
            {
                if (origin.Revision == navigation.Value.Revision && !cancellationToken.IsCancellationRequested)
                {
                    message = "Transfer incomplete. Your saved playlists are unchanged. Try again.";
                    Invalidate();
                }
            }
            return WidgetIntentResult.Rejected;
        }
    }

    private void ShowReview(string provider, MusicTransfer data, string returnId)
    {
        preview = PlaylistImport.FromService(provider,data,library,Visible);
        message = null;
        navigation.Push(Page.Review,returnId);
        Refresh();
    }

    private void SaveImport(PlaylistImport import)
    {
        if (!writable) { message = "The library could not be loaded. Restore it before saving a playlist."; return; }
        if (import.ExistingCopy is { } existing)
        {
            if (library.Playlists.Any(p => p.Id == existing && import.SameCopy(p)))
                OpenImportedList(existing);
            else message = "The saved copy changed. Choose the collection again.";
            return;
        }
        var prior = library.Playlists.FindIndex(p => p.Id == import.PlaylistId);
        var added = import.Tracks.Where(song => !library.Songs.ContainsKey(song.Id)).DistinctBy(song => song.Id).ToArray();
        if (prior < 0 && library.Playlists.Count >= 100 || library.SavedCount + import.Tracks.Where(s=>!library.SavedSong(s.Id)).DistinctBy(s=>s.Id).Count() > Library.Capacity ||
            import.Tracks.Length > Library.PlaylistLimit || library.Playlists.Sum(p => p.Entries.Length) -
            (prior >= 0 ? library.Playlists[prior].Entries.Length : 0) + import.Tracks.Length > Library.MaxPlaylistPositions)
        { message = "Library or playlist limit reached. No entries were saved."; return; }
        library.Keep(import.Tracks.Select(s=>s.Id));
        var changed = added.Select(s => s.Id).ToList();
        // Import previews can outlive playback and manual changes. Merge into the current row.
        if (import.Link != null)
            foreach (var incoming in import.Tracks.DistinctBy(s => s.Id))
                if (library.Songs.TryGetValue(incoming.Id, out var current) && current.Tags != incoming.Tags &&
                    RecordingDetails.MergeImport(current, incoming.Tags) is { } merged && merged != current)
                {
                    library.Songs[current.Id] = merged;
                    changed.Add(current.Id);
                }
        foreach (var song in added) library.Add(song);
        var list = new Playlist(import.PlaylistId ?? Guid.NewGuid().ToString("N"), import.Name,
            import.Tracks.Select(song => song.Id).ToArray(), import.Link) { PartialSource = import.PartialSource };
        if (prior >= 0) library.Playlists[prior] = list;
        else library.Playlists.Add(list);
        EnrichImported(changed);
        OpenImportedList(list.Id);
        Confirm(prior >= 0 ? "Playlist updated" : "Playlist saved",
            prior >= 0 ? "Your playing queue is unchanged." : HasPlayers ?
            "Play a song to check your connected sources." : "Choose a missing song to find its source.");
        Save();
    }

    private void OpenImportedList(string id)
    {
        playlist = id;
        filter = "Playlists";
        navigation.RestoreRoot(Page.Library);
        navigation.Push(Page.List, "filter.Playlists");
    }
}
