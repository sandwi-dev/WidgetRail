using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget : Widget
{
    private readonly LibraryStore store;
    internal OfflineAudio Audio { get; }
    internal ShelfCache Shelves { get; }
    private readonly string receipts;
    internal ArchiveMusic Archive { get; init; } = ArchiveMusic.Default;
    private readonly ITorBoxLibrary? torBox;
    private Library library = new();
    private bool initialized, writable;
    private readonly WidgetToastSlot notice, settingsNotice;
    private string? message;

    // Confirmations float in the active input scope. Keep recovery instructions
    // and library integrity warnings in the view until the user acts.
    private void Confirm(string title, string detail, ToastTone tone = ToastTone.Success)
    {
        if (IsActive && !settingsOpen)
            notice.Show(UI.Toast(title, WidgetPlayerTimeline.Label(detail, "Music Library"), tone, "music.notice", TimeSpan.FromSeconds(3)));
    }

    private void ConfirmSetting(string title, string detail)
    {
        if (IsActive && settingsOpen)
            settingsNotice.Show(UI.Toast(title, detail, ToastTone.Success, "settings.notice", TimeSpan.FromSeconds(3)));
    }

    private string? saveWarning;
    private readonly WidgetNavigator<Page> navigation;
    private PlaylistImport? preview;

    public MusicLibraryWidget(string? stateDirectory = null, ITorBoxLibrary? torBox = null)
    {
        var root = Environment.GetEnvironmentVariable("WIDGETRAIL_MUSIC_LIBRARY_ROOT");
        var directory = stateDirectory ?? (Path.IsPathFullyQualified(root ?? "") ? root! :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WidgetRail", "applications", "widgetrail.samples.music-library"));
        compactLayout = CreatePinnedLayoutHandle("music.compact", "Compact player", PinHints(432,224));
        upNextLayout = CreatePinnedLayoutHandle("music.upcoming", "Up next", PinHints(408,356));
        upcomingRows = new(t => new(t.Entry.Id), UpcomingRow, upNextLayout,
            requirePosition: true, eligible: CanUseUpcoming);
        openingFeedback = CreateTimedMutation(WidgetOperationLifetime.Widget);
        retryFeedback = CreateTimedMutation(WidgetOperationLifetime.Widget);
        skipNotifications = CreateNotificationPublisher("queue.notice","queue-skip","playback-errors");
        queueNotice = CreateToastSlot();
        notice = CreateToastSlot();
        settingsNotice = CreateToastSlot();
        store = new(directory);
        artwork = new(directory);
        Audio = new(directory);
        Shelves = new(directory);
        connections = new(directory);
        receipts = Path.Combine(directory, "pending");
        this.torBox = torBox;
        // The tab strip and player persist across top-level pages. Give only
        // drill-down routes a new focus scope and a Back destination.
        navigation = CreateNavigator("music", Page.Home,
            new WidgetNavigatorOptions<Page> { SharedRootScopeId = "music.root", RootRoutes = Tabs });
        InitializeLists();
    }

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        using (EnterState())
        {
            if (initialized)
            {
                if (CheckAccount()) Refresh();
                return ValueTask.CompletedTask;
            }
            Operations.RunSingleFlight("open", async context =>
            {
                Library data;
                string? warning = null;
                try
                {
                    data = await Task.Run(() => store.ReadAsync(torBox?.AccountId, context.CancellationToken),
                        context.CancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                    ArgumentException or InvalidDataException)
                {
                    data = new() { Account = torBox?.AccountId };
                    warning = "Could not open the saved library. Changes will stay in memory to protect the original.";
                }
                var (saved, installed) = await Task.Run(() =>
                {
                    Eclipse.Cooldowns.Load(Path.GetDirectoryName(receipts)!);
                    var sources = ReadSources();
                    // A committed registry can outlive an interrupted removal. Missing
                    // or unreadable state is never evidence that a source was removed.
                    // A read failure gives us temporary defaults, not permission to
                    // evict files according to a zero or reduced storage budget.
                    if (warning != null) return (sources, null);
                    var scopes = sources is { Length: > 0 } ? InstalledSources(sources) : null;
                    if (sources != null) Shelves.Open(data.Preferences.MemoryMiB,sources);
                    artwork.Open(data.Preferences.ArtworkMiB, scopes);
                    Audio.Open(data.Preferences.OfflineMiB, scopes == null ? null : RemovedAudioSources(data, scopes));
                    return (sources, scopes);
                }, context.CancellationToken).ConfigureAwait(false);
                using (EnterState())
                {
                    if (!context.IsCurrent) return;
                    locked = saved == null;
                    providers = saved is { Length: > 0 } ? saved : MusicAddon.Defaults(data.Streaming);
                    data.Streaming = providers.Single(a => a.Key == "archive").Enabled;
                    library = data;
                    saveWarning = warning;
                    writable = warning == null;
                    initialized = true;
                    Eclipse.SetMemoryBudget(data.Preferences.MemoryMiB * 1048576);
                    if (torBox is TorBoxProvider tor) tor.ConfigureLinks(data.Preferences.ReuseLinks);
                    RestoreMetadata(installed);
                    if (library.Job is { Paused:false } && writable && !locked) RunMetadata();
                    Refresh();
                }
            }, WidgetOperationLifetime.Widget);
        }
        return ValueTask.CompletedTask;
    }

    protected override async ValueTask OnDestroyingAsync(CancellationToken shutdownToken)
    {
        Eclipse.Forget();
        Audio.Dispose();
        LibraryData? snapshot;
        using (EnterState())
        {
            if (playing) library.RememberPosition(EstimatedPosition());
            snapshot = writable ? LibraryData.Snapshot(library) : null;
        }
        if (snapshot != null)
        {
            try { await store.SaveAsync(snapshot, shutdownToken).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        foreach (var file in library.Songs.Values.SelectMany(s => s.Files).Select(f => f.Picked).OfType<WidgetFileReference>())
            await ReleaseGrantAsync(file, shutdownToken).ConfigureAwait(false);
        if (torBox is IAsyncDisposable asyncProvider) await asyncProvider.DisposeAsync().ConfigureAwait(false);
        else if (torBox is IDisposable disposable) disposable.Dispose();
    }

    private void Save()
    {
        if (!writable) return;
        Operations.RunLatest("save", async context =>
        {
            await Task.Delay(400, context.CancellationToken).ConfigureAwait(false);
            LibraryData data;
            using (EnterState()) data = LibraryData.Snapshot(library);
            string? warning = null;
            try { await store.SaveAsync(data, context.CancellationToken).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                warning = "Could not save changes. Check available disk space.";
            }
            using (EnterState())
            {
                if (!context.IsCurrent || warning == saveWarning) return;
                saveWarning = warning;
                Invalidate();
            }
        }, WidgetOperationLifetime.Widget, invalidateOnBusy: false);
    }

    private bool CheckAccount()
    {
        if (library.Account == torBox?.AccountId) return true;
        CancelUpcoming();
        CancelOfflineCopies();
        PauseMetadata();
        if (library.Account is { } oldAccount)
            Audio.Configure(library.Preferences.OfflineMiB,removeScope:Library.Id("torbox",oldAccount));
        library.Account = torBox?.AccountId;
        preview = null;
        if (pendingFile?.Cloud != null || loaded?.File.Cloud != null) Stop();
        foreach (var song in library.Songs.Values.ToArray())
            if (song.Files.Any(file => file.Cloud != null))
                library.Songs[song.Id] = song with
                {
                    Files = song.Files.Select(f => f.Cloud == null ? f : f with { Available = false }).ToArray()
                };
        message = "TorBox account changed. Refresh its library to see available recordings.";
        Refresh();
        return false;
    }

    private void Import(string? input, bool choose)
    {
        var origin = navigation.Value;
        bool playlistExport = !choose && PlaylistImport.Supports(input!);
        var known = choose ? [] : library.Songs.Values.Where(Visible).ToArray();
        Operations.RunSingleFlight("import", async context =>
        {
            var token = context.CancellationToken;
            var release = new Dictionary<string, WidgetFileReference>(StringComparer.Ordinal);
            try
            {
                if (playlistExport)
                {
                    var parsed = await Task.Run(() => PlaylistImport.ReadAsync(input!, known, token), token).ConfigureAwait(false);
                    using (EnterState())
                    {
                        if (!context.IsCurrent || navigation.Value.Revision != origin.Revision || !CheckAccount()) return;
                        preview = parsed;
                        navigation.Push(Page.Review, "path");
                        Refresh();
                    }
                    return;
                }
                Scan scan = choose ? await ChooseAsync(release, token).ConfigureAwait(false) :
                    await Task.Run(() => LocalMusic.ScanAsync(input!, token, known), token).ConfigureAwait(false);
                using (EnterState())
                {
                    if (!context.IsCurrent || navigation.Value.Revision != origin.Revision) return;
                    if (choose && scan.Files.Count == 0 && scan.Skipped == 0) return;
                    if (choose)
                        foreach (var file in scan.Files)
                            if (library.File(file.Id)?.Picked is { } previous) release[previous.Id] = previous;
                    var changed = library.Preferences.AfterImport
                        ? scan.Files.Where(f => library.File(f.Id) == null).Select(f => f.Id).ToArray() : [];
                    var added = library.Import(scan.Files, choose || scan.Partial ? null :
                        f => f.Folder == scan.Root || f.Path == scan.Root);
                    if (choose)
                        foreach (var file in scan.Files)
                            if (library.File(file.Id)?.Picked is { } kept) release.Remove(kept.Id);
                    var current = loaded?.File ?? pendingFile;
                    if (current?.Path != null && !LocalMusic.Unchanged(current)) Stop();
                    if (current?.Picked is { } activeGrant && release.ContainsKey(activeGrant.Id) && library.Index >= 0)
                        _ = Play(library.Queue[library.Index], confirmed ? playing : loaded?.AutoPlay ?? true, EstimatedPosition());
                    EnrichImported(changed.Select(library.Owner).OfType<string>());
                    var summary = $"Added {added} files · {scan.Files.Count} checked";
                    if (scan.Partial || scan.Skipped != 0)
                        message = summary + (scan.Skipped == 0 ? "" : $" · {scan.Skipped} unavailable") +
                            (scan.Partial ? " · Scan limit reached" : "");
                    else Confirm("Scan complete", summary);
                    navigation.RestoreRoot(Page.Library);
                    Refresh();
                    Save();
                }
            }
            catch (Exception e) when (LocalMusic.InvalidFile(e) || e is InvalidDataException or WidgetCapabilityException or WidgetCapabilityUnavailableException)
            {
                using (EnterState())
                    if (context.IsCurrent && navigation.Value.Revision == origin.Revision)
                        message = playlistExport ? "Choose a local UTF-8 playlist with up to 1,000 entries and 512 KB." :
                        choose ? "Could not open the file picker. Try a local path." :
                        "Choose an accessible local folder or audio file. Network paths and links are excluded.";
            }
            finally
            {
                foreach (var file in release.Values) await ReleaseGrantAsync(file, CancellationToken.None).ConfigureAwait(false);
            }
        });
    }

    private async ValueTask ReleaseGrantAsync(WidgetFileReference file, CancellationToken token)
    {
        try { await HostServices.Files.ReleaseAsync(file, token).ConfigureAwait(false); }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or
            IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task<Scan> ChooseAsync(Dictionary<string, WidgetFileReference> release, CancellationToken token)
    {
        var selected = await HostServices.Files.ChooseAsync(new("Choose music files")
            { Filter = WidgetFileFilter.Audio, CommitLabel = "Add music" }, token).ConfigureAwait(false);
        List<MusicFile> files = [];
        int skipped = 0;
        foreach (var file in selected) release.Add(file.Id, file);
        foreach (var file in selected)
        {
            try
            {
                if (!LocalMusic.Supported(file.Name) || file.ByteLength == 0 ||
                    file.ExpiresAtUnixMilliseconds <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) throw new IOException();
                await using var stream = await HostServices.Files.OpenReadAsync(file, token).ConfigureAwait(false);
                var (tags, _) = await AudioTags.ReadAsync(stream, file.Name, false, token).ConfigureAwait(false);
                var key = Library.Id("selection", file.ContentIdentity ?? file.Id);
                files.Add(new(key, key, file.Name, tags) { Picked = file });
            }
            catch (Exception e) when (LocalMusic.InvalidFile(e) || e is WidgetCapabilityException or WidgetCapabilityUnavailableException)
            {
                skipped++;
            }
        }
        return new("", files, skipped, false);
    }

    private void Sync()
    {
        if (torBox == null)
        {
            message = "TorBox is not connected. Local playback is still available.";
            return;
        }
        var provider = torBox;
        Operations.RunSingleFlight("import", async context =>
        {
            var token = context.CancellationToken;
            var account = provider.AccountId;
            List<MusicFile> found = [];
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = null;
            bool partial = false;
            try
            {
                do
                {
                    var page = await provider.ListAsync(cursor, token).ConfigureAwait(false);
                    account ??= provider.AccountId;
                    if (account == null || provider.AccountId != account) throw new InvalidDataException();
                    foreach (var item in page.Files)
                    {
                        if (item.AccountId != account || item.Id.Length is 0 or > 256 || item.Revision.Length is 0 or > 256 ||
                            !WidgetFileContract.Name(item.Name) || !LocalMusic.Supported(item.Name) || item.Size <= 0) continue;
                        if (found.Count >= Library.Capacity) { partial = true; break; }
                        found.Add(MusicFile.Remote(item));
                    }
                    cursor = page.NextCursor;
                    if (cursor != null && (!cursors.Add(cursor) || cursors.Count >= 300)) partial = true;
                } while (!partial && cursor != null && context.IsCurrent);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            { partial = true; }
            using (EnterState())
            {
                if (!context.IsCurrent) return;
                CheckAccount();
                if (account == null || provider.AccountId != account || partial && found.Count == 0)
                {
                    message = "TorBox could not refresh. Check the connection or account and try again.";
                    return;
                }
                var changed = library.Preferences.AfterImport ? found.Where(f => library.File(f.Id)==null).Select(f=>f.Id).ToArray() : [];
                var added = library.Import(found, partial ? null : f => f.Cloud?.AccountId == account);
                if ((pendingFile ?? loaded?.File) is { Cloud: not null } active &&
                    library.File(active.Id)?.Eligible(account) != true) Stop();
                EnrichImported(changed.Select(library.Owner).OfType<string>());
                if (partial) message = $"Partial TorBox results · {added} added. Refresh to retry.";
                else Confirm("TorBox updated", $"{added} added · {found.Count} files checked");
                Refresh();
                Save();
            }
        });
    }
}
