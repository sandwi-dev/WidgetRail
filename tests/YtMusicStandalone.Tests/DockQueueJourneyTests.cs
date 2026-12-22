using WidgetRail.Samples.YtMusicWidget.Standalone;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static partial class QueueRemovalTests
{
    // Use the real service, selection generation and SDK input resolver.
    // Only the provider and audio-player transports are synthetic.
    internal static async Task DockJourney()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var provider = new Process();
        var player = new Process { IsPlayer = true };
        var opened = 0;
        var service = new MusicService(AppContext.BaseDirectory, .5, (_, _) => provider,
            _ => { ++opened; return Task.FromResult<IMusicProcess>(player); });
        var widget = new StandaloneMusicWidget(service);
        long sequence = 0;
        const string layout = "music.compact";
        ViewSnapshot Publish()
        {
            var view = widget.RenderSnapshot("dock.journey", ++sequence);
            foreach (var error in ViewSnapshotValidator.Validate(view)) throw new Exception(error.ToString());
            return view;
        }
        static IEnumerable<ViewNode> Walk(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Walk));
        static ViewNode[] Rows(ViewSnapshot view) => Walk(view.PinnedLayouts.Single().Root!)
            .Where(n => n.ActionId?.StartsWith("dock.play.", StringComparison.Ordinal) == true).ToArray();
        async Task Until(Func<bool> ready, string operation)
        {
            while (!ready())
            {
                if (token.IsCancellationRequested) throw new Exception("Timed out during " + operation);
                await Task.Delay(5);
            }
        }
        async Task Notify(ViewSnapshot view, bool selected, bool dock = true)
        {
            Check(await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: view.Sequence)
                { PinnedLayoutId = selected ? layout : null, IsPinnedLayoutSelected = selected, IsDockPanel = selected && dock }),
                "Layout notification rejected");
        }
        async Task<ViewSnapshot> Select(bool selected, bool dock = true)
        {
            await Notify(Publish(), selected, dock);
            var next = Publish();
            Check(next.PinnedLayouts.Single().Dock?.Active == (selected && dock), "Selected wrong player surface");
            return next;
        }
        ValueTask<bool> Input(ViewSnapshot view, string id, double? value = null) =>
            widget.OnControllerInputAsync(new(value.HasValue ? ControllerButton.DPadRight : ControllerButton.A,
                ControllerEventPhase.Pressed, ControllerInputContext.PinnedSurface,
                id, ActiveInputScopeId: "music.pinned", SnapshotSequence: view.Sequence, RequestedValue: value) { PinnedLayoutId = layout });
        async Task Press(string control, Func<bool> applied, double? value = null)
        {
            Check(await Input(Publish(), "player.pinned." + control, value), control + " rejected");
            await Until(applied, control);
        }
        async Task Tab(string tab)
        {
            await widget.OnActionAsync(new("tab." + tab, "fixture"));
            if (tab == "search") await widget.OnActionAsync(new("search", "search") { CommittedText = "song" });
            await Until(() => widget.Render().FocusGroupEntryRequest != null, tab);
        }
        static ViewNode List(ViewSnapshot view) => Walk(view.Root).Single(n => n.IndexedCollection != null);

        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
            await Until(() => widget.Render().FocusGroupEntryRequest != null, "startup");
            var duplicate = new MusicItem("same", "song", "Same recording", "Artist");
            var tracks = Enumerable.Range(0, 20).Select(i => i is 2 or 8 ? duplicate :
                new MusicItem("song" + i, "song", "Song " + i, "Artist " + i)).ToArray();
            await service.PlayAsync(tracks, 0, token);
            await service.CommandAsync("pause", null, token);
            await Until(() => service.State.SongLikes.ContainsKey("song0"), "initial rating");
            var queue = service.State.Queue;
            foreach (var docked in new[] { false, true })
            {
                await Select(true, docked);
                foreach (var muted in new[] { true, false })
                {
                    player.EmitState(false, muted: muted);
                    var snapshot = Publish();
                    foreach (var root in new[] { snapshot.Root, snapshot.PinnedLayouts.Single().Root! })
                    {
                        var speaker = Walk(root).Single(n => n.Id.EndsWith(".volume.icon", StringComparison.Ordinal));
                        Check(speaker.Glyph == (muted ? WidgetGlyph.Muted : WidgetGlyph.Volume) &&
                            speaker.AccessibilityLabel == (muted ? "Muted" : "Volume"),
                            $"Mute state disagreed with the player on {speaker.Id}, docked={docked}, muted={muted}");
                    }
                }
                await Select(false);
            }
            foreach (var tab in new[] { "home", "search", "library" })
            {
                await Tab(tab);
                var main = Publish();
                var list = List(main);
                Check(list.Id.StartsWith("music.scroll." + tab, StringComparison.Ordinal), "Unexpected main tab");
                var before = (provider.Calls.Count, player.Calls.Count);
                await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
                await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
                var dock = await Select(true);
                var rows = Rows(dock);
                Check(rows.Length == 10 && !service.State.Player.Playing, "Opening changed paused queue");
                for (var tick = 1; tick <= 3; ++tick)
                {
                    player.EmitState(false, tick);
                    var progress = Publish();
                    Check(Rows(progress).Select(n => n.Id).SequenceEqual(rows.Select(n => n.Id)), "Progress reset dock identities");
                    Check(List(progress).IndexedCollection == list.IndexedCollection &&
                        progress.FocusGroupEntryRequest == main.FocusGroupEntryRequest, "Progress reset " + tab);
                }
                await Select(false);
                var pin = await Select(true, dock: false);
                Check(Rows(pin).Length == 0 && pin.PinnedLayouts.Single().InitialFocusId == "player.pinned.toggle",
                    "Compact pin inherited dock rows");
                await Select(false);
                var reopened = await Select(true);
                Check(before == (provider.Calls.Count, player.Calls.Count), "Listing called a service on " + tab);
                Check(!await Input(dock, rows[7].Id), "Old snapshot accepted after reopening");
                Check(!await Input(reopened, rows[7].Id), "Reopened dock reused old occurrence action");
                Check(List(reopened).IndexedCollection == list.IndexedCollection &&
                    reopened.FocusGroupEntryRequest == main.FocusGroupEntryRequest, "Dock changed " + tab);
                if (tab != "library") await Select(false);
            }
            // A dismissal and a new selection can share the last published
            // snapshot. No unselected render is guaranteed between notices.
            var prior = Publish();
            var retired = Rows(prior)[1];
            await Notify(prior, false);
            await Notify(prior, true);
            var library = Publish();
            Check(!Rows(library).Any(row => row.ActionId == retired.ActionId),
                "Reopening without an intermediate render revived a retired dock action");
            Check(!await Input(library, retired.Id), "Retired row stayed actionable after a rapid reopen");
            var later = Rows(library)[7];
            Check(await Input(library, later.Id), "Later duplicate rejected");
            await Until(() => player.Loads == 2 && service.State.Player.Playing, "later duplicate");
            Check(ReferenceEquals(queue, service.State.Queue) && ReferenceEquals(queue[8], service.State.Current) &&
                !ReferenceEquals(queue[2], service.State.Current), "Wrong occurrence or replaced queue");
            Check(List(Publish()).Id == List(library).Id && Publish().FocusGroupEntryRequest == library.FocusGroupEntryRequest,
                "Playing a dock row moved the main page");
            await Press("seek.slider", () => service.State.Player.Position == 45, 45000);
            await Press("toggle", () => !service.State.Player.Playing);
            await Select(false);
            var resumed = await Select(true);
            Check(!service.State.Player.Playing && service.State.Player.Position == 45, "Reopening reset paused position");
            await Press("toggle", () => service.State.Player.Playing);
            var beforeShuffle = Rows(resumed)[1];
            await Press("shuffle", () => service.State.Shuffle);
            var shuffled = Publish();
            Check(!await Input(shuffled, beforeShuffle.Id), "Old row survived shuffle");
            Check(Rows(shuffled).Select(r => Walk(r).Single(n => n.Id == r.Id + ".title").Text)
                .SequenceEqual(service.State.Queue.Skip(9).Take(10).Select(i => i.Title)), "Wrong shuffled preview");
            await Press("shuffle", () => !service.State.Shuffle);
            await Press("repeat", () => service.State.Repeat == "all");
            await service.SelectQueueItemAsync(service.State.Queue, 19, token);
            var wrap = Rows(Publish());
            Check(wrap.Length == 10 && wrap[0].Id.EndsWith(".0", StringComparison.Ordinal), "Missing repeat-all wrap");
            player.End();
            await Until(() => service.State.Index == 0 && service.State.Player.Playing, "automatic advance");
            var advanced = Publish();
            Check(Rows(advanced)[0].Id == wrap[1].Id, "Automatic advance replaced surviving occurrence");
            Check(!await Input(advanced, wrap[0].Id), "Current queue item still actionable after advance");
            await Press("repeat", () => service.State.Repeat == "one");
            var loads = player.Loads;
            player.End();
            await Until(() => player.Loads == loads + 1, "repeat one");
            Check(service.State.Index == 0 && Rows(Publish()).FirstOrDefault()?.Id == wrap[1].Id, "Repeat one changed manual Next order");
            Check(opened == 1 && List(Publish()).Id == List(library).Id, "Player reopened or tab changed");
            await Tab("queue");
            var entry = Publish().FocusGroupEntryRequest;
            Check(entry?.IndexedItem?.Index == 0, "Main Queue entry lost current occurrence");
            await Press("next", () => service.State.Index == 1 && service.State.Player.Playing);
            Check(Publish().FocusGroupEntryRequest == entry, "Manual next stole main focus");
            var previous = Publish();
            var oldOrder = service.State.Queue;
            var calls = provider.Calls.Count(method => method == "resolve");
            player.PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var disconnect = service.DisconnectAsync(token);
            try
            {
                Check(!disconnect.IsCompleted, "Stop did not block the disconnect");
                await service.SelectQueueItemAsync(oldOrder, 2, token);
                Check(service.State.Index == 1 && calls == provider.Calls.Count(method => method == "resolve"),
                    "A queued selection started another stream during account withdrawal");
                var before = player.Calls.Count;
                await service.CommandAsync("next", null, token);
                await service.CommandAsync("previous", null, token);
                await service.CommandAsync("toggle", null, token);
                Check(service.State.Index == 1 && calls == provider.Calls.Count(method => method == "resolve") &&
                    player.Calls.Count == before, "Transport reached the old player during account withdrawal");
            }
            finally
            {
                player.PendingStop.SetResult(System.Text.Json.JsonSerializer.SerializeToElement(new { }));
                await disconnect;
                player.PendingStop = null;
            }
            Check(Publish().PinnedLayouts.Count == 0 && !await Input(previous, Rows(previous)[0].Id),
                "Retired account still owns a dock action");
            await service.SignInAsync(token);
            await service.PlayAsync(tracks, 0, token);
            var replacement = await Select(true);
            await service.SelectQueueItemAsync(oldOrder, 8, token);
            Check(service.State.Index == 0 && !await Input(replacement, Rows(previous)[0].Id),
                "Replacing an account with the same recordings revived stale actions");

            player.PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var failed = service.DisconnectAsync(token);
            player.PendingStop.SetException(new IOException("Player stop failed"));
            try { await failed; throw new Exception("Expected the failed disconnect"); }
            catch (IOException) { }
            finally { player.PendingStop = null; }
            Check(await Input(Publish(), Rows(replacement)[1].Id), "Failed disconnect retired current queue");
            await Until(() => service.State.Index == 2 && service.State.Player.Playing, "restore after failed disconnect");
            await widget.OnActionAsync(new("tab.setup", "tab.setup"));
            var setup = Publish();
            Check(Walk(setup.Root).Any(n => n.ActionId == "disconnect"), "Setup did not offer Disconnect");
            var stops = player.Stops;
            var disconnects = provider.Calls.Count(method => method == "disconnect");
            player.PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await widget.OnActionAsync(new("disconnect", "disconnect"));
            try
            {
                await Until(() => player.Stops > stops, "disconnect from Setup");
                Check(player.StopToken.CanBeCanceled, "The widget must own the Disconnect cancellation token");
                Check(await Input(Publish(), "player.pinned.next"), "Dock Next was not routed");
                await WidgetTestHost.WaitForActionsAsync(widget, token);
                Check(!player.StopToken.IsCancellationRequested, "Dock Next canceled Disconnect");
                await widget.OnActionAsync(new("player.previous", "player.pinned.previous"));
                Check(!player.StopToken.IsCancellationRequested, "Direct Previous canceled Disconnect");
            }
            finally
            {
                player.PendingStop.SetResult(System.Text.Json.JsonSerializer.SerializeToElement(new { }));
            }
            await Until(() => !service.State.Connected, "disconnect survived Next");
            Check(service.State.Queue.Count == 0 && provider.Calls.Count(method => method == "disconnect") == disconnects + 1,
                "Disconnect did not clear the account exactly once");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
}
