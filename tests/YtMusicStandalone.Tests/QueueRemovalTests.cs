using System.Text.Json.Nodes;
using System.Text.Json;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;
using WidgetRail.Samples.YtMusicWidget.Standalone;

internal static partial class QueueRemovalTests
{
    internal static async Task Run()
    {
        var backend = new Process();
        var player = new Process { IsPlayer = true };
        await using var service = new MusicService(AppContext.BaseDirectory, .5, (_, _) => backend,
            _ => Task.FromResult<IMusicProcess>(player));
        var duplicate = new MusicItem("duplicate", "song", "Repeated song");
        await service.PlayAsync([duplicate, duplicate, new("last", "song", "Last")], 1, default);
        var initial = service.State.Queue;
        Check(!ReferenceEquals(initial[0], initial[1]), "Repeated input object has distinct queue occurrences");
        var current = service.State.Current;
        var loads = player.Loads;
        await service.RemoveQueueItemAsync(initial, 0, default);
        Check(ReferenceEquals(service.State.Current, current) && service.State.Index == 0 && player.Loads == loads,
            "Removing before current preserves exact duplicate and playback");
        await service.RemoveQueueItemAsync(initial, 1, default);
        Check(service.State.Queue.Count == 2, "Stale removal does not remove shifted occurrence");
        await service.RemoveQueueItemAsync(service.State.Queue, 1, default);
        Check(service.State.Queue.Count == 1 && player.Loads == loads, "Removing after current does not restart playback");
        await service.RemoveQueueItemAsync(service.State.Queue, 0, default);
        Check(service.State.Current is null && service.State.Index == -1 && !service.State.Player.Playing && player.Stops == 1,
            "Removing only current stops and clears queue");

        foreach (var repeat in new[] { "off", "all", "one" })
        {
            while (service.State.Repeat != repeat) await service.CommandAsync("repeat", null, default);
            await service.PlayAsync([duplicate, new("last", "song", "Last")], 1, default);
            loads = player.Loads;
            await service.RemoveQueueItemAsync(service.State.Queue, 1, default);
            Check(repeat == "all" ? service.State.Index == 0 && player.Loads == loads + 1
                : service.State.Current is null && player.Loads == loads,
                "Last removal wraps only for Repeat All: " + repeat);
        }
        await service.PlayAsync([duplicate, new("next", "song", "Next")], 0, default);
        await service.RemoveQueueItemAsync(service.State.Queue, 0, default);
        Check(service.State.Current?.Id == "next" && service.State.Player.Playing, "Current removal advances while playing even under Repeat One");
        await service.PlayAsync([duplicate, new("next", "song", "Next")], 0, default);
        player.EmitState(false);
        loads = player.Loads;
        await service.RemoveQueueItemAsync(service.State.Queue, 0, default);
        Check(service.State.Current?.Id == "next" && !service.State.Player.Playing && !service.State.Player.Buffering && player.Loads == loads,
            "Paused removal selects successor without starting it");
        await service.CommandAsync("play", null, default);
        Check(service.State.Player.Playing && player.Loads == loads + 1, "Play resolves selected paused successor");

        await service.PlayAsync([duplicate, new("next", "song", "Next")], 0, default);
        player.PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var removing = service.RemoveQueueItemAsync(service.State.Queue, 0, default);
        loads = player.Loads;
        await service.CommandAsync("pause", null, default);
        player.PendingStop.SetResult(JsonSerializer.SerializeToElement(new { }));
        await removing;
        player.PendingStop = null;
        Check(player.Loads == loads && !service.State.Player.Playing, "Pause while removal awaits player stop cancels automatic successor playback");

        var tracks = Enumerable.Range(0, MusicQueue.MaximumItems).Select(i => new MusicItem("song" + i, "song", "Song " + i)).ToArray();
        await service.PlayAsync(tracks, 10, default);
        var original = service.State.Queue.ToArray();
        current = service.State.Current;
        await service.CommandAsync("shuffle", null, default);
        var removed = service.State.Queue[20];
        await service.RemoveQueueItemAsync(service.State.Queue, 20, default);
        await service.CommandAsync("shuffle", null, default);
        Check(service.State.Queue.SequenceEqual(original.Where(item => !ReferenceEquals(item, removed))) && ReferenceEquals(current, service.State.Current),
            "Removal preserves original order and current identity through shuffle at maximum capacity");
        var beforeCancel = service.State.Queue;
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try { await service.RemoveQueueItemAsync(beforeCancel, 0, canceled.Token); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
        }
        Check(ReferenceEquals(beforeCancel, service.State.Queue), "Canceled removal leaves queue untouched");
        await service.DisconnectAsync(default);
        await service.RemoveQueueItemAsync(beforeCancel, 0, default);
        Check(service.State.Queue.Count == 0 && !service.State.Connected, "Old account occurrence cannot affect disconnected queue");
    }

    internal static async Task BackgroundNextAfterRemoval()
    {
        var backend = new Process();
        var player = new Process { IsPlayer = true };
        var service = new MusicService(AppContext.BaseDirectory, .5, (_, _) => backend,
            _ => Task.FromResult<IMusicProcess>(player));
        var widget = new StandaloneMusicWidget(service);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            while (widget.Render().FocusGroupEntryRequest is null) await Task.Delay(10, token);
            await service.PlayAsync([new("first", "song", "First"), new("removed", "song", "Removed"),
                new("third", "song", "Third")], 0, token);
            await widget.OnActionAsync(new("tab.queue", "test"));
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "music.removal");
            var initial = host.CurrentSnapshot;
            var next = initial.QuickActions.Single(action => action.TrayOffer?.Id == "next");
            var collection = Walk(initial.Root).Single(node => node.IndexedCollection is not null);
            using (var lease = await host.AcquireAsync(collection.Id, 1, 1))
            {
                var row = lease.Range.Items.Single();
                Check(lease.RouteAction(row.Key, ControllerButton.A, contextActionOwnerId: row.Root.Id,
                    contextActionId: "remove.1") == WidgetOperationAdmission.Enqueued, "Queue removal was rejected");
            }
            while (service.State.Queue.Count != 2) await Task.Delay(10, token);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            Check(!(await WidgetTestHost.InvokeTrayActionAsync(widget, initial, next, token)).Handled, "Stale next press was accepted");
            var updated = host.PublishSnapshot();
            Check(ViewSnapshotValidator.Validate(updated).Count == 0, "Invalid background queue");
            var fresh = updated.QuickActions.Single(action => action.TrayOffer?.Id == "next");
            Check((await WidgetTestHost.InvokeTrayActionAsync(widget, updated, fresh, token)).Handled, "Current next press failed");
            Check(player.Loads == 2 && service.State.Current?.Id == "third" && service.State.Player.Playing,
                "Wrong track or interrupted playback after removing next");
            Check(backend.Prefetches.SequenceEqual(["removed", "third"]), "Replacement song was not prefetched");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }

        static IEnumerable<ViewNode> Walk(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Walk));
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class Process : IMusicProcess
    {
        public bool IsPlayer;
        public int Loads, Stops;
        public CancellationToken StopToken;
        public List<string> Prefetches { get; } = [];
        public TaskCompletionSource<JsonElement>? PendingStop;
        private long generation;
        private string track = "";
        private bool playing;
        private double position;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();
        public event Action<JsonElement>? Event;
        public void EmitState(bool active, double seconds = 0, bool muted = false)
        {
            playing = active;
            position = seconds;
            Event?.Invoke(JsonSerializer.SerializeToElement(new
                { @event = "state", generation, state = new PlayerState(track, active, Position: seconds, Duration: 200, Muted: muted) }));
        }
        public void End() => Event?.Invoke(JsonSerializer.SerializeToElement(new { @event = "ended", generation }));
        public Task<JsonElement> CallAsync(string method, JsonObject? parameters, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls.Enqueue(method);
            if (IsPlayer && method == "seek") EmitState(playing, parameters!["value"]!.GetValue<double>());
            if (IsPlayer && method is "toggle" or "pause" or "play")
                EmitState(method == "play" || (method == "toggle" && !playing), position);
            if (method == "prefetch") Prefetches.Add(JsonSerializer.SerializeToElement(parameters).GetProperty("videoId").GetString()!);
            if (IsPlayer && method == "load")
            {
                var data = JsonSerializer.SerializeToElement(parameters);
                generation = data.GetProperty("generation").GetInt64(); track = data.GetProperty("trackId").GetString()!;
                Loads++; EmitState(true);
            }
            if (method == "stop")
            {
                StopToken = token;
                Stops++;
                // Real player publishes a stopped state before acknowledging stop.
                if (parameters is not null)
                {
                    generation = JsonSerializer.SerializeToElement(parameters).GetProperty("generation").GetInt64();
                    EmitState(false);
                }
                if (PendingStop is not null) return PendingStop.Task;
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(method switch
            {
                "status" => (object)new { connected = true },
                "song_like" => new { liked = false },
                "browse" => new MusicPage("Home", [new("first", "song", "First")]),
                "resolve" => new { url = "http://127.0.0.1/fixture" },
                _ => new { }
            }));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
