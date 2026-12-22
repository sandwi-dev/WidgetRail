using System.Collections.Concurrent;
using System.Text;
using WidgetRail.Samples.MusicLibrary;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class PanelRecovery
{
    internal static async Task RunAsync(string directory)
    {
        foreach (var replace in new[] { false, true })
            await ExerciseAsync(Directory.CreateDirectory(Path.Combine(directory, replace ? "replace" : "retry")).FullName, replace);
    }

    private static async Task ExerciseAsync(string directory, bool replace)
    {
        var addon = new MusicAddon(Guid.NewGuid().ToString("N"), "demo", "Local fixture",
            "https://fixture.invalid", [], ["stream"], []);
        new MusicSourceStore(directory).Save([..MusicAddon.Defaults(false), addon]);
        var data = new Library { Preferences = new(ArtworkMiB: 0, Disabled: ["musicbrainz"], PrepareNext: false) };
        var order = new List<Occurrence>();
        foreach (var title in new[] { "A", "B", "C" })
        {
            var tags = new Tags(title, "Artist", "Album", DurationMs: 180000);
            var song = new Recording(Guid.NewGuid().ToString("N"), tags, [])
                { Link = TrackLink.From(new AddonTrack(addon, title, tags, null, null), true) };
            data.Add(song);
            order.Add(Occurrence.Create(song.Id));
        }
        data.ReplaceQueue(order, 0);
        var store = new LibraryStore(directory);
        await store.SaveAsync(LibraryData.Snapshot(data), default);

        // Hold B on both sides of the failed request. The real provider code
        // sees only the synthetic transport below, with no network or account.
        var calls = new ConcurrentQueue<string>();
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int grants = 0, attempts = 0;
        var provider = new EclipseMusic { Get = async (uri, cancellation) =>
        {
            var id = uri.AbsolutePath.Split('/').Last();
            calls.Enqueue(id);
            if (id == "B")
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    await fail.Task.WaitAsync(cancellation);
                    throw new IOException("Do not show fixture internals");
                }
                // A remote reply can arrive even after cancellation. Keep it
                // pending until the newer song has a decoder.
                await retry.Task.WaitAsync(TimeSpan.FromSeconds(8));
                late.TrySetResult();
            }
            return Encoding.UTF8.GetBytes("{\"url\":\"https://audio.invalid/" + id + ".wav\"}");
        }};
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(directory)
        {
            Eclipse = provider,
            PrepareStream = (_, _) =>
            {
                Interlocked.Increment(ref grants);
                return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")));
            }
        }, new WidgetTestHostServicesBuilder().Build());
        long sequence = 0;
        string? layout = null;
        ViewSnapshot Read() => widget.RenderSnapshot("panel.recovery", ++sequence);
        static IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
        static ViewNode? Find(ViewNode root, string id) => Nodes(root).SingleOrDefault(n => n.Id == id);
        static MediaPlayerDefinition? Player(ViewSnapshot view) => Find(view.Root, "music.main")?.MediaPlayer;
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        async Task Wait(Func<ViewSnapshot,bool> predicate, string phase)
        {
            var deadline = Environment.TickCount64 + 5000;
            while (!predicate(Read()))
            {
                Check(Environment.TickCount64 < deadline, $"{phase} timed out. Calls: {string.Join(",", calls)}");
                await Task.Delay(15);
            }
        }
        async Task Select(string id, bool dock = false)
        {
            async Task Set(bool selected) => Check(await widget.OnControllerInputAsync(new(ControllerButton.View,
                ControllerEventPhase.Pressed, ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: Read().Sequence)
                { IsPinnedLayoutSelected = selected, PinnedLayoutId = layout, IsDockPanel = selected && dock }), "Selection " + id);
            if (layout != null) await Set(false);
            layout = id;
            await Set(true);
            Check((Read().PinnedLayouts.Single(p => p.Id == id).Dock?.Active == true) == dock, "Wrong projection " + id);
        }
        ControllerInputEvent Button(string id)
        {
            var view = Read();
            var selected = view.PinnedLayouts.Single(p => p.Id == layout);
            return new(ControllerButton.A, ControllerEventPhase.Pressed, ControllerInputContext.PinnedSurface,
                id, ActiveInputScopeId: selected.ActiveInputScopeId, SnapshotSequence: view.Sequence) { PinnedLayoutId = layout };
        }
        async Task Hit(string id) => Check(await widget.OnControllerInputAsync(Button(id)), "Did not activate " + id);
        bool Starred(ViewSnapshot view) => Find(view.Root, "heart")?.IsSelected == true &&
            Find(view.PinnedLayouts.Single(p => p.Id == "music.cover").Root!, "music.cover.star")?.IsSelected == true;
        void CheckTransition(bool pending)
        {
            var view = Read();
            Check(view.PinnedLayouts.Count == 4 && Player(view) == null, "Lost pins or retained an old viewport");
            var errors = WidgetTestHost.ValidateWinUiPresentation(view);
            Check(errors.Count == 0, string.Join(", ", errors.Select(e => e.Message)));
            foreach (var p in view.PinnedLayouts)
            {
                var control = p.Id + ".play";
                var target = Find(p.Root!, control);
                Check(p.InitialFocusId == control && target != null &&
                    (pending ? target.ActionId == "play.current" : target.ActionId?.StartsWith("pin.retry.") == true && target.Glyph == WidgetGlyph.Refresh) &&
                    (target.IsBusy == true) == pending && target.IsDisabled != true, "Wrong transport or focus on " + p.Id);
                Check(Find(p.Root!, p.Id + ".title")?.Text == "B" &&
                    Nodes(p.Root!).All(n => n.MediaPlayer == null && n.PlaybackBinding == null && n.ActionId != "stop"),
                    "Displayed the wrong recording or retained stale playback authority");
                if (!pending)
                    Check(Find(p.Root!, p.Id + ".unavailable")?.Text is { Length: > 0 } text &&
                        !text.Contains("fixture internals"), "Missing or unsafe panel recovery text");
            }
        }
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Wait(v => Find(v.Root,"opening") == null, "open");
            await widget.OnActionAsync(new("play.current", "continue"));
            await Wait(v => Player(v) != null, "play A");
            var first = Player(Read())!;
            await widget.OnNativePlaybackAsync(new("music.main", first.Revision, NativePlaybackState.Paused, 4000, 180000));
            await Select("music.upcoming", true);
            await Hit("upcoming." + order[1].Id);
            await Wait(v => attempts == 1 && Find(v.Root, "song.name")?.Text == "B", "direct selection of B");
            await Select("music.compact", true);
            CheckTransition(true);
            _ = await widget.OnControllerInputAsync(Button("music.compact.play"));
            await Hit("music.compact.star");
            await Wait(Starred, "star while preparing");
            await Select("music.cover");
            CheckTransition(true);
            fail.SetResult();
            await Wait(v => v.PinnedLayouts.Any(p => Find(p.Root!, p.Id + ".play")?.Glyph == WidgetGlyph.Refresh), "retry B");
            CheckTransition(false);
            Check(attempts == 1 && grants == 1 && Starred(Read()), "Pending press started a second attempt or dropped the star");
            await Select("music.lyrics");
            CheckTransition(false);
            await Select("music.upcoming", true);
            var stale = Button("music.upcoming.play");
            await Hit("music.upcoming.play");
            await Wait(_ => attempts == 2, "retry issued");
            await Select("music.compact", true);
            CheckTransition(true);
            await widget.OnNativePlaybackAsync(new("music.main", first.Revision, NativePlaybackState.Failed, 0, 180000));
            if (replace)
            {
                await Select("music.upcoming", true);
                await Hit("upcoming." + order[2].Id);
                await Wait(v => Player(v)?.Revision > first.Revision &&
                    Find(v.Root, "song.name")?.Text == "C", "replace pending retry");
            }
            retry.SetResult();
            await late.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Wait(v => Player(v)?.Revision > first.Revision, "recover playback");
            var recovered = Player(Read())!;
            await widget.OnNativePlaybackAsync(new("music.main", recovered.Revision, NativePlaybackState.Paused, 500, 180000));
            Check(!await widget.OnControllerInputAsync(stale), "Retired retry accepted");
            Check(calls.SequenceEqual(replace ? ["A","B","B","C"] : ["A","B","B"]) &&
                grants == 2 && Starred(Read()) == !replace &&
                Find(Read().Root, "song.name")?.Text == (replace ? "C" : "B") &&
                Read().PinnedLayouts.All(p => p.InitialFocusId == p.Id + ".play" &&
                    Nodes(p.Root!).Single(n => n.MediaPlayer != null).MediaPlayer == recovered),
                "Retry replaced the selected song, duplicated delivery, or bound a stale player");
            // Verify the normal debounced save before shutdown has a chance to
            // mask a missing Save call. Read through a separate store instance.
            var saveDeadline = Environment.TickCount64 + 5000;
            var probe = new LibraryStore(directory);
            while (true)
            {
                var live = await probe.ReadAsync(null, default);
                if (live.CurrentId == order[replace ? 2 : 1].Id && live.Favorites.SetEquals([order[1].RecordingId])) break;
                Check(Environment.TickCount64 < saveDeadline, "Current selection and favorite did not reach disk before shutdown");
                await Task.Delay(100);
            }
            Check(Player(Read()) == recovered && grants == 2, "Late reply took playback from the active song");
        }
        finally
        {
            fail.TrySetResult();
            retry.TrySetResult();
            await WidgetTestHost.DestroyAsync(widget);
        }
        var saved = await new LibraryStore(directory).ReadAsync(null, default);
        Check(saved.CurrentId == order[replace ? 2 : 1].Id && saved.Queue.Select(x => x.Id).SequenceEqual(order.Select(x => x.Id)) &&
            saved.Favorites.SetEquals([order[1].RecordingId]) && saved.Songs[order[1].RecordingId].Link == data.Songs[order[1].RecordingId].Link,
            "Restart lost the star, source choice or queue after retry");
        int before = calls.Count;
        widget = WidgetTestHost.Attach(new MusicLibraryWidget(directory) { Eclipse = provider },
            new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Wait(v => Find(v.Root, "song.name") != null, "restart");
            var restored = Read();
            Check(Find(restored.Root, "song.name")?.Text == (replace ? "C" : "B") &&
                (Find(restored.Root, "heart")?.IsSelected == true) == !replace && calls.Count == before &&
                Player(restored) == null, "Restart changed current track, favorite or delivery state");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        Console.WriteLine("PASS panel handoff, busy input, failure, " +
            (replace ? "late retry after replacement" : "retry") + ", stale rejection and durable favorite/queue on restart");
    }
}
