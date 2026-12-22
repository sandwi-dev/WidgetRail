using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

/// <summary>Native declarative presentation; credentials and stream URLs remain in the application.</summary>
public sealed partial class StandaloneMusicWidget : Widget
{
    private readonly object _gate = new();
    private readonly IMusicService _service;
    private BrowseState _browse;
    private readonly Dictionary<string, BrowseState> _sections = new(StringComparer.Ordinal);
    private string _libraryFilter = "playlists";
    private MusicPage Page { get => _browse.Page; set => _browse.Page = value; }
    private string _tab = "home", _kind = "home", _value = "", _query = "";
    private string _status = "Loading YouTube Music…";
    private long _collectionGeneration;
    private sealed record BrowseEntry(int Index, MusicItem Item, WidgetCollectionItemKey Key);
    // Fixed section slots plus one reusable detail slot own frozen query data.
    private sealed class BrowseState(string id)
    {
        public string ScrollId { get; } = "music.scroll." + id;
        public string GroupId { get; } = "music.content." + id;
        public WidgetLoadedCollection<BrowseQuery, BrowseEntry> Collection { get; set; } = null!;
        public BrowseQuery Query { get; set; } = new([], false, false, -1, false, null, MusicState.Empty);
        public MusicPage Page { get; set; } = new("Home", []);
        public IReadOnlyList<MusicItem> Source { get; set; } = [];
        public BrowseEntry[] Items { get; set; } = [];
        public string Kind { get; set; } = "";
        public string Value { get; set; } = "";
        public bool Loaded { get; set; }
        public string QueryIdentity => Kind + "\u001f" + Value;
    }
    private bool _loading, _signingIn, _initialized;
    private long _pageGeneration;
    private FocusGroupEntryRequest? _focusRequest;
    private readonly PinnedLayoutHandle _playerPin;
    private IReadOnlyList<MusicItem>? _dockQueue;
    private long _dockGeneration;
    private CancellationToken _dockSelection;
    private string? _panel;
    private sealed record BrowseReturn(WidgetCollectionItemKey Key, string Kind, string Id);
    private BrowseReturn? _panelReturnItem;
    private readonly Stack<(string Kind, string Value, BrowseReturn Item)> _history = new();
    private static readonly string[] Tabs = ["home", "search", "library", "queue"];

    public StandaloneMusicWidget(IMusicService service)
    {
        trackNotifications = CreateNotificationPublisher("music.track-notification", "now-playing", "song-changes");
        _playerPin = CreatePinnedLayoutHandle("music.compact", "Compact now playing",
            new() { Appearance = WidgetSurfaceAppearance.DesktopAcrylic, Mode = WidgetSurfaceMode.Compact,
                PreferredWidth = 360, PreferredHeight = 440, MinimumWidth = 320, MinimumHeight = 300 },
            "player.pinned.toggle", "music.pinned");
        _service = service;
        _browse = GetBrowseState("home", "");
        _service.Changed += ServiceChanged;
    }

    private BrowseState GetBrowseState(string kind, string value)
    {
        var id = kind == "library" ? "library." + value : kind is "home" or "search" or "queue" ? kind : "detail";
        if (_sections.TryGetValue(id, out var existing)) return existing;
        var state = new BrowseState(id);
        state.Collection = CreateLoadedCollection<BrowseQuery, BrowseEntry>("music.collection." + id, state.QueryIdentity, state.Query, state.Items, new()
        {
            PreserveOccurrences = id == "queue",
            ItemKey = entry => entry.Key,
            RenderItem = (query, entry, _) => RenderBrowseRow(new(entry, query.Home,
                query.Queue && entry.Index == query.PlayingIndex, entry.Index == 0 ? query.FocusUp : null, query.HasPlayer, query.Queue, query.RatingState)),
            OnAction = (query, entry, action, token) => HandleBrowseActionAsync(state, query, entry, action, token),
        });
        _sections.Add(id, state);
        return state;
    }

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        if (!_initialized)
            Operations.RunSingleFlight("music.initialize", async context =>
            {
                try
                {
                    await LoadNotificationSettingsAsync(context.CancellationToken);
                    await _service.InitializeAsync(context.CancellationToken);
                    lock (_gate)
                    {
                        _initialized = true; _status = "";
                        if (!notificationSettings.SetupSeen || (!_service.State.Connected && _service.State.Current is null))
                            _panel = "setup";
                    }
                    LoadPage();
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                { if (context.IsCurrent) SetStatus("YouTube Music could not start. Open Setup or retry."); }
            }, WidgetOperationLifetime.Active);
        else if (_loading) LoadPage();
        else
        {
            lock (_gate)
                if (_tab == "queue" && !ReferenceEquals(_browse.Source, _service.State.Queue))
                    ReplaceCollection(_service.State.Queue);
                else UpdateBrowseContent();
        }
        ObserveSongLike();
        return ValueTask.CompletedTask;
    }

    protected override async ValueTask OnDestroyingAsync(CancellationToken shutdownToken)
    {
        _service.Changed -= ServiceChanged;
        await _service.DisposeAsync().AsTask().WaitAsync(shutdownToken);
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        _musicExport?.Close();
        lock (_gate) _observedLike = null;
        return ValueTask.CompletedTask;
    }

    private void ServiceChanged()
    {
        lock (_gate)
        {
            if (IsActive && _tab == "queue" && !ReferenceEquals(_browse.Source, _service.State.Queue))
                ReplaceCollection(_service.State.Queue);
            UpdateBrowseContent();
        }
        ObserveTrackNotification();
        ObservePlaybackActivity();
        ObserveSongLike();
        if (IsActive) Invalidate();
    }

    private void ReplaceCollection(IReadOnlyList<MusicItem> items)
    {
        _browse.Source = items;
        var generation = ++_collectionGeneration;
        // Keep only the current bounded snapshot's identities. Reference identity
        // distinguishes duplicate songs, while shuffle/insertion retain occurrences.
        var previous = new Dictionary<MusicItem, Queue<WidgetCollectionItemKey>>(ReferenceEqualityComparer.Instance);
        if (_browse.Kind == "queue")
            foreach (var entry in _browse.Items)
            {
                if (!previous.TryGetValue(entry.Item, out var keys)) previous.Add(entry.Item, keys = new());
                keys.Enqueue(entry.Key);
            }
        _browse.Items = items.Select((item, index) =>
            new BrowseEntry(index, item, previous.TryGetValue(item, out var keys) && keys.TryDequeue(out var key)
                ? key : new($"music.item.{generation}.{index}"))).ToArray();
        _browse.Query = CaptureBrowseQuery(_browse);
        _browse.Collection.Publish(_browse.QueryIdentity, _browse.Query, _browse.Items);
    }

    private sealed record BrowseQuery(IReadOnlyList<BrowseEntry> Entries, bool Home, bool Queue,
        int PlayingIndex, bool HasPlayer, string? FocusUp, MusicState RatingState);

    private BrowseQuery CaptureBrowseQuery(BrowseState browse)
    {
        var player = _service.State;
        return new(Array.AsReadOnly(browse.Items), browse.Kind == "home", browse.Kind == "queue",
            player.Index, player.Current is not null, browse.Kind == "search" ? "search" : browse.Kind == "library"
                ? "library." + browse.Value : WidgetIds.Scope("music.nav").KeyedId("compact", _tab), player);
    }

    private void UpdateBrowseContent()
    {
        var player = _service.State;
        foreach (var browse in _sections.Values)
        {
            var next = browse.Query with { PlayingIndex = player.Index, HasPlayer = player.Current is not null, RatingState = player };
            if (next.HasPlayer == browse.Query.HasPlayer && (!next.Queue || next.PlayingIndex == browse.Query.PlayingIndex) &&
                player.Connected == browse.Query.RatingState.Connected &&
                ReferenceEquals(player.SongLikes, browse.Query.RatingState.SongLikes) &&
                ReferenceEquals(player.PendingLikes, browse.Query.RatingState.PendingLikes)) continue;
            browse.Query = next;
            browse.Collection.Publish(browse.QueryIdentity, next, browse.Items);
        }
    }
    private void SetStatus(string value) { lock (_gate) _status = value; Invalidate(); }
    private string ContentGroupId => _panel == "setup" ? "music.content.setup"
        : _kind == "library" && _service.State.Connected ? _browse.ScrollId : _browse.GroupId;
    private void EnterContent(bool enterPlaying = false)
    {
        var request = CreateFocusRequest();
        if (_panel is null && _browse.Items.Length > 0 && !(_tab == "library" && !_service.State.Connected))
        {
            if (enterPlaying && _browse.Query.Queue && _browse.Query.PlayingIndex is var playing &&
                (uint)playing < (uint)_browse.Items.Length && ReferenceEquals(_browse.Source, _browse.Query.RatingState.Queue))
            {
                _focusRequest = request.EnterCollection(_browse.Collection, _browse.ScrollId,
                    _browse.Collection.FocusTarget(_browse.ScrollId, _browse.Items[playing].Key, playing));
                return;
            }
            var index = ReturnIndex(_panelReturnItem);
            _focusRequest = index < 0 ? request.EnterCollection(_browse.Collection, _browse.ScrollId) :
                request.ReturnToCollection(_browse.Collection, _browse.ScrollId,
                    _browse.Collection.FocusTarget(_browse.ScrollId, _browse.Items[index].Key, index));
            _panelReturnItem = null;
            return;
        }
        _focusRequest = request.EnterGroup(ContentGroupId);
    }

    private int ReturnIndex(BrowseReturn? target)
    {
        if (target is null) return -1;
        var exact = Array.FindIndex(_browse.Items, entry => entry.Key == target.Key);
        if (exact >= 0) return exact;
        // Nested provider pages share one bounded detail slot. After refetch the
        // occurrence key is retired; remap only an unambiguous domain identity.
        // An old row index (or display title) is not a return identity.
        var matches = _browse.Items.Where(entry => entry.Item.Kind == target.Kind && entry.Item.Id == target.Id).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Index : -1;
    }

    private static BrowseReturn CaptureReturn(BrowseEntry entry) => new(entry.Key, entry.Item.Kind, entry.Item.Id);

    private void LoadPage(BrowseReturn? returnItem = null, bool refresh = true, bool enterPlaying = false)
    {
        string kind, value;
        long generation;
        lock (_gate)
        {
            kind = _kind; value = _value; generation = ++_pageGeneration;
            _browse = GetBrowseState(kind, value);
            _focusRequest = null;
            _panelReturnItem = returnItem;
            if (!refresh && _browse.Loaded && _browse.Kind == kind && _browse.Value == value)
            {
                _loading = false; _status = "";
                if (kind == "queue" && !ReferenceEquals(_browse.Source, _service.State.Queue))
                    ReplaceCollection(_service.State.Queue);
                else UpdateBrowseContent();
                EnterContent(enterPlaying); Invalidate(); return;
            }
            _browse.Kind = kind; _browse.Value = value; _browse.Loaded = false;
            ReplaceCollection([]);
            Page = new(kind == "search" ? "Search" : kind == "library" ? "Library" : "Home", []);
            _loading = kind is not ("queue" or "setup") && !(kind == "search" && value.Length == 0);
            if (!_loading) { _status = ""; ReplaceCollection(kind == "queue" ? _service.State.Queue : []); _browse.Loaded = true; EnterContent(enterPlaying); Invalidate(); return; }
            _status = "Loading…";
        }
        Invalidate();
        var operation = Operations.RunLatest("music.page", async context =>
        {
            try
            {
                // Keep the search tab's collection and return position even when opening a shared playlist.
                var page = kind == "search" && PlaylistId(value) is { } playlist
                    ? await _service.BrowseAsync("playlist", playlist, context.CancellationToken)
                    : await _service.BrowseAsync(kind, value, context.CancellationToken);
                lock (_gate)
                {
                    if (!context.IsCurrent || generation != _pageGeneration) return;
                    Page = page; _status = "";
                    ReplaceCollection(page.Items);
                    RefreshSuggestions();
                    _loading = false;
                    _browse.Loaded = true;
                    EnterContent();
                }
                Invalidate();
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                lock (_gate)
                {
                    if (!context.IsCurrent || generation != _pageGeneration) return;
                    _loading = false;
                    _status = "This page could not load. Retry, or reconnect in Setup.";
                }
                Invalidate();
            }
        }, WidgetOperationLifetime.Active);
        if (!operation.IsAccepted)
        {
            lock (_gate)
            {
                if (generation != _pageGeneration) return;
                _loading = false;
                _status = "This page could not load. Retry, or reconnect in Setup.";
            }
            Invalidate();
        }
    }

    private void SelectTab(string tab)
    {
        bool enteringQueue;
        lock (_gate)
        {
            enteringQueue = tab == "queue" && _tab != "queue";
            _panel = null;
            _panelReturnItem = null;
            _tab = _kind = tab; _value = tab == "library" ? _libraryFilter : tab == "search" ? _query : "";
            _history.Clear();
        }
        LoadPage(refresh: false, enterPlaying: enteringQueue);
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (!IsActive || action.Phase is not (ControllerEventPhase.Pressed or ControllerEventPhase.Repeated)) return ValueTask.CompletedTask;
        var id = action.ActionId;
        if (_musicExport?.Action(action) == true) return ValueTask.CompletedTask;
        if (action.Phase == ControllerEventPhase.Repeated && id is not ("player.seek" or "player.volume")) return ValueTask.CompletedTask;
        if (Operations.IsBusy("music.disconnect") &&
            (id is "signin" or "signin.cancel" or "disconnect" || id.StartsWith("player.", StringComparison.Ordinal) ||
             id.StartsWith("dock.play.", StringComparison.Ordinal))) return ValueTask.CompletedTask;
        if (id.StartsWith("dock.play.", StringComparison.Ordinal))
        {
            lock (_gate)
            {
                var state = _service.State;
                if (!_dockSelection.IsCancellationRequested && _dockSelection == _playerPin.SelectionCancellationToken &&
                    _dockQueue is { } queue && ReferenceEquals(state.Queue, queue) &&
                    id.Split('.') is [_, _, var generation, var position] && long.TryParse(generation, out var revision) &&
                    revision == _dockGeneration && int.TryParse(position, out var index) && Upcoming(state).Contains(index))
                    RunPlayback(token => _service.SelectQueueItemAsync(queue, index, token));
            }
            return ValueTask.CompletedTask;
        }
        if (id == "setup.waveform")
            return _panel == "setup" ? SaveMusicPreferencesAsync(toggleWaveform: true, cancellationToken) : ValueTask.CompletedTask;
        if (id.StartsWith("notifications.", StringComparison.Ordinal)) { NotificationSettingAction(action); return ValueTask.CompletedTask; }
        var saveSetup = _panel == "setup" && (id == "panel.back" || id.StartsWith("tab.", StringComparison.Ordinal) && id != "tab.setup");
        if (id == "tab.setup")
        {
            lock (_gate)
            {
                var entry = action.FocusedCollectionItem is { } item
                    ? _browse.Items.FirstOrDefault(entry => entry.Key.Value == item.ItemKey) : null;
                _panelReturnItem = entry is null ? null : CaptureReturn(entry);
                _panel = "setup"; EnterContent();
            }
            Invalidate();
        }
        else if (id == "panel.back")
        {
            lock (_gate) { _panel = null; EnterContent(); }
            Invalidate();
        }
        else if (id.StartsWith("tab.", StringComparison.Ordinal) && Tabs.Contains(id[4..])) SelectTab(id[4..]);
        else if (id is "tab.previous" or "tab.next")
        {
            var index = Array.IndexOf(Tabs, _tab);
            SelectTab(Tabs[(index + (id == "tab.next" ? 1 : Tabs.Length - 1)) % Tabs.Length]);
        }
        else if (id == "search")
        {
            var input = (action.CommittedText ?? "").Trim();
            var playlist = PlaylistId(input);
            if (playlist is null && IsLink(input))
            {
                SetStatus("Paste a YouTube playlist link or search by name.");
                return ValueTask.CompletedTask;
            }
            if (playlist is null && input.Length > MaximumSearchLength)
            {
                SetStatus($"Use {MaximumSearchLength} characters or fewer for a music search.");
                return ValueTask.CompletedTask;
            }
            lock (_gate)
            {
                _history.Clear();
                _query = playlist is null ? input : "https://music.youtube.com/playlist?list=" + playlist;
                _kind = "search";
                _value = _query;
                if (playlist is null && _query.Length > 0)
                {
                    _recentSearches.RemoveAll(value => string.Equals(value, _query, StringComparison.OrdinalIgnoreCase));
                    _recentSearches.Insert(0, _query);
                    if (_recentSearches.Count > 20) _recentSearches.RemoveAt(20);
                }
                RefreshSuggestions();
            }
            LoadPage();
        }
        else if (id.StartsWith("library.", StringComparison.Ordinal) && id[8..] is "playlists" or "songs" or "albums" or "artists")
        {
            lock (_gate) { _kind = "library"; _value = _libraryFilter = id[8..]; _history.Clear(); }
            LoadPage(refresh: false);
        }
        else if (id == "back")
        {
            (string Kind, string Value, BrowseReturn Item) previous;
            lock (_gate)
            {
                if (!_history.TryPop(out previous)) return ValueTask.CompletedTask;
                _kind = previous.Kind; _value = previous.Value;
            }
            LoadPage(previous.Item, refresh: false);
        }
        else if (id == "refresh") LoadPage();
        else if (id == "song.like" && _service.State.Current is { } current) ChangeSongLike(current, _service.State.LikeFor(current) != true);
        else if (id == "signin")
        {
            Operations.RunSingleFlight("music.auth", async context =>
            {
                lock (_gate) { _signingIn = true; _status = "Complete sign-in in the browser, then return here."; }
                Invalidate();
                try
                {
                    var status = await _service.SignInAsync(context.CancellationToken);
                    if (context.IsCurrent) { ResetAccountPages(); SetStatus(status); }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                { if (context.IsCurrent) SetStatus("Sign-in did not complete. Select Sign in to try again."); }
                finally { lock (_gate) _signingIn = false; ObserveSongLike(); Invalidate(); }
            }, WidgetOperationLifetime.Widget);
        }
        else if (id == "signin.cancel")
        {
            Operations.RunSingleFlight("music.cancel-auth", async context =>
            {
                try
                {
                    await _service.CancelSignInAsync(context.CancellationToken);
                    Operations.Cancel("music.auth");
                    SetStatus("Sign-in canceled. You can browse public music or try again.");
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                { if (context.IsCurrent) SetStatus("Could not cancel sign-in. Close the browser window to finish."); }
            }, WidgetOperationLifetime.Widget);
        }
        else if (id == "disconnect" && !Operations.IsBusy("music.auth"))
        {
            // A track selection can supersede another selection, never an
            // account change. Retire commands admitted for the outgoing queue.
            Operations.RunSingleFlight("music.disconnect", async context =>
            {
                Operations.Cancel("music.selection");
                Operations.Cancel("music.transport");
                Operations.Cancel("music.queue");
                try
                {
                    await _service.DisconnectAsync(context.CancellationToken);
                    if (context.IsCurrent) { ResetAccountPages(); SetStatus(""); }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                { if (context.IsCurrent) SetStatus("Could not disconnect. Try again in Setup."); }
            }, WidgetOperationLifetime.Widget);
        }
        else if (id.StartsWith("player.", StringComparison.Ordinal))
        {
            var command = id[7..];
            if (command is "previous" or "next") RunPlayback(token => _service.CommandAsync(command, null, token));
            else if (command is "toggle" or "shuffle" or "repeat" or "seek" or "volume")
            {
                // Transport remains responsive while catalogue requests and stream resolution are pending.
                Operations.RunSerial("music.transport", async context =>
                {
                    try { await _service.CommandAsync(command, command == "seek" ? action.RequestedValue / 1000 : action.RequestedValue, context.CancellationToken); }
                    catch (Exception error) when (error is IOException or OperationCanceledException) { SetStatus("Playback command failed. Try again."); }
                }, WidgetOperationLifetime.Widget);
            }
        }
        return saveSetup && HostServices.Capabilities.IsAvailable
            ? SaveMusicPreferencesAsync(toggleWaveform: false, cancellationToken) : ValueTask.CompletedTask;
    }

    private ValueTask HandleBrowseActionAsync(BrowseState owner, BrowseQuery query, BrowseEntry entry,
        WidgetActionEvent action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!IsActive || Operations.IsBusy("music.disconnect") || !ReferenceEquals(_browse, owner) || !ReferenceEquals(owner.Query.Entries, query.Entries) ||
                action.Phase != ControllerEventPhase.Pressed) return ValueTask.CompletedTask;
            var id = action.ActionId;
            var index = entry.Index;
            if (id != "item." + index && id != "radio." + index && id != "next." + index && id != "remove." + index && id != "like." + index) return ValueTask.CompletedTask;
            var item = entry.Item;
            var items = query.Entries.Select(value => value.Item).ToArray();
            if (id.StartsWith("like.", StringComparison.Ordinal))
            {
                if (item.Kind == "song" && query.RatingState.Connected) ChangeSongLike(item, query.RatingState.LikeFor(item) != true);
            }
            else if (id.StartsWith("remove.", StringComparison.Ordinal))
            {
                if (!query.Queue) return ValueTask.CompletedTask;
                var queue = owner.Source;
                Operations.RunSingleFlight("music.remove", async context =>
                {
                    try { await _service.RemoveQueueItemAsync(queue, index, context.CancellationToken); }
                    catch (Exception error) when (error is IOException or OperationCanceledException)
                    { if (context.IsCurrent) SetStatus("Could not remove the song. Try again."); }
                }, WidgetOperationLifetime.Widget);
            }
            else if (id.StartsWith("next.", StringComparison.Ordinal) && item.Kind is "song" or "playlist" or "album")
            {
                Operations.RunSerial("music.queue", async context =>
                {
                    try
                    {
                        if (item.Kind != "song") SetStatus($"Loading {item.Kind} to play next…");
                        var result = await _service.PlayNextAsync(item, context.CancellationToken);
                        SetStatus(item.Kind == "song" ? "Added to play next" :
                            $"Added {result.AddedCount} song{(result.AddedCount == 1 ? "" : "s")} to play next" +
                            (result.QueueLimitReached ? " (500-song queue limit)" : ""));
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException or ArgumentException)
                    { SetStatus(item.Kind != "song" ? $"Could not add this {item.Kind}. It may be empty or unavailable. Try again."
                        : "Could not add the song to the queue. Try again."); }
                }, WidgetOperationLifetime.Widget);
            }
            else if (id.StartsWith("radio.", StringComparison.Ordinal) && item.Kind == "song")
                RunPlayback(token => _service.RadioAsync(item, token));
            else if (query.Queue)
            {
                var queue = owner.Source;
                RunPlayback(token => _service.SelectQueueItemAsync(queue, index, token));
            }
            else if (item.Kind == "song")
            {
                var tracks = items.Where(i => i.Kind == "song").ToArray();
                var selected = items.Take(index).Count(i => i.Kind == "song");
                RunPlayback(token => _service.PlayAsync(tracks, selected, token));
            }
            else
            {
                lock (_gate) { _history.Push((_kind, _value, CaptureReturn(entry))); _kind = item.Kind; _value = item.Id; }
                LoadPage();
            }
        }
        return ValueTask.CompletedTask;
    }

    private void ResetAccountPages()
    {
        lock (_gate)
        {
            ++_pageGeneration;
            foreach (var state in _sections.Values)
            {
                state.Loaded = false;
                state.Source = []; state.Items = []; state.Page = new("", []);
                state.Query = CaptureBrowseQuery(state);
                state.Collection.Publish(state.QueryIdentity, state.Query, state.Items, forceReset: true);
            }
            _history.Clear();
            _kind = _tab; _value = _tab == "library" ? _libraryFilter : _tab == "search" ? _query : "";
            _recentSearches.Clear();
            RefreshSuggestions();
        }
        LoadPage();
    }

    private void RunPlayback(Func<CancellationToken, Task> run) => Operations.RunLatest("music.selection", async context =>
    {
        SetStatus("Preparing playback…");
        try { await run(context.CancellationToken); if (context.IsCurrent) SetStatus(""); }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        { if (context.IsCurrent) SetStatus("Playback could not start. Try again, or reconnect in Setup."); }
    }, WidgetOperationLifetime.Widget);

}
