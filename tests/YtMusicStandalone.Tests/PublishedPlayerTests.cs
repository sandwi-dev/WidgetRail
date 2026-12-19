using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using WidgetRail.Samples.YtMusicWidget.Standalone;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class PublishedPlayerTests
{
    internal static async Task Run()
    {
        await Commands();
        await DelayedGain();
    }

    private static async Task DelayedGain()
    {
        var player = new Process();
        var service = new MusicService(AppContext.BaseDirectory, .5, (_, _) => new Process(),
            _ => Task.FromResult<IMusicProcess>(player));
        ValueTask<bool> retiring;
        await using (service)
        {
            await service.InitializeAsync(default);
            await service.PlayAsync([new("same-song", "song", "Fixture")], 0, default);
            player.Observe(player.Generation, true);
            var published = service.GetPlayer(service.State)!;
            player.DelayVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = service.InvokePlayerAsync(new(published.Key, WidgetPlayerOperation.SetVolume, .1), default);
            Check(!late.IsCompleted, "Expected deferred mixer gain response");
            await service.CommandAsync("volume", .9, default);
            player.DelayVolume.SetResult(JsonSerializer.SerializeToElement(new { applied = true }));
            Check(!await late, "Superseded write was acknowledged");
            Check(service.State.Player.Volume == .9, "Older mixer reply replaced the more recent in-widget gain");
            player.DelayVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            retiring = service.InvokePlayerAsync(new(published.Key, WidgetPlayerOperation.SetVolume, .25), default);
            Check(!retiring.IsCompleted, "Expected pending command at teardown");
        }
        Check(service.GetPlayer(service.State) == null, "Closed service exposed a retired player");
        player.DelayVolume.SetResult(JsonSerializer.SerializeToElement(new { applied = true }));
        Check(!await retiring && service.State.Player.Volume == .9, "Disposal accepted a late volume reply");
    }

    private static async Task Commands()
    {
        var player = new Process();
        var service = new MusicService(AppContext.BaseDirectory, .5, (_, _) => new Process(),
            _ => Task.FromResult<IMusicProcess>(player));
        var reports = new ConcurrentQueue<WidgetActivity>();
        var widget = WidgetTestHost.Attach(new StandaloneMusicWidget(service), new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
            { reports.Enqueue(value); return ValueTask.FromResult(new WidgetActivityReceipt(true)); }).Build());
        async Task WaitFor(Func<WidgetActivity, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (reports.LastOrDefault() is not { } latest || !predicate(latest))
                await Task.Delay(10, timeout.Token);
        }
        ValueTask<bool> Send(string key, WidgetPlayerOperation op, double? value = null) =>
            WidgetTestHost.InvokePlayerCommandAsync(widget, new(key, op, value));

        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await service.InitializeAsync(default);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            MusicItem song = new("same-song", "song", "Same title", "Artist");
            await service.PlayAsync([song, song with { }], 0, default);
            var generation = player.Generation;
            player.Observe(generation, true);
            await WaitFor(a => a.LocalAudio && a.Player is { Playing: true, CanPause: true });
            var first = reports.Last().Player!;
            Check(first is { Volume: .5, CanPrevious: false, CanNext: true, DurationMilliseconds: 120000,
                PositionMilliseconds: 7000, Title: "Same title", Artist: "Artist" }, "First publication");
            Check(!await Send(first.Key, WidgetPlayerOperation.Previous), "Disabled previous");
            Check(await Send(first.Key, WidgetPlayerOperation.Pause), "Pause");
            Check(player.LastMethod == "pause" && player.ExpectedGeneration == generation, "Directional pause");
            player.Observe(generation, false);
            await WaitFor(a => !a.LocalAudio && a.Player is { Playing: false, CanPlay: true });
            Check(!await Send(first.Key, WidgetPlayerOperation.Pause), "Stale pause");
            Check(await Send(first.Key, WidgetPlayerOperation.SetMuted, 1), "Mute");
            Check(player.Last?["muted"]?.GetValue<bool>() == true && player.ExpectedGeneration == generation, "Targeted mute");
            player.Observe(generation, false, muted: true);
            await WaitFor(a => a.Player is { Muted: true, Volume: .5 });
            Check(await Send(first.Key, WidgetPlayerOperation.SetVolume, .32), "Volume");
            Check(player.Last?["value"]?.GetValue<double>() == .32 && player.ExpectedGeneration == generation, "Targeted volume");
            await WaitFor(a => a.Player is { Muted: true, Volume: .32 });
            var old = service.State;
            Check(await Send(first.Key, WidgetPlayerOperation.Next), "Next duplicate occurrence");
            Check(player.Generation != generation && service.GetPlayer(old) == null, "New generation");
            player.Observe(player.Generation, true);
            player.Observe(generation, false, muted: true);
            await WaitFor(a => a.Player is { Playing: true, CanPrevious: true } next && next.Key != first.Key);
            var second = reports.Last().Player!;
            Check(second.Title == first.Title && second.Volume == .32 && !second.Muted, "Duplicate identity and stale observation");
            Check(!await service.InvokePlayerAsync(new(first.Key, WidgetPlayerOperation.SetMuted, 1), default), "Retired command");

            player.DelayVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var delayed = Send(second.Key, WidgetPlayerOperation.SetVolume, .91);
            Check(!delayed.IsCompleted && player.ExpectedGeneration == player.Generation, "Delayed command");
            await service.DisconnectAsync(default);
            await WaitFor(a => a.Player == null);
            await service.SignInAsync(default);
            await service.PlayAsync([song], 0, default);
            player.Observe(player.Generation, true);
            player.DelayVolume.SetResult(JsonSerializer.SerializeToElement(new { applied = true }));
            Check(!await delayed, "Previous account acknowledged a new preference");
            await WaitFor(a => a.Player is { Playing: true, Volume: .32 } current && current.Key != second.Key);
            Check(!await Send(second.Key, WidgetPlayerOperation.Pause), "Previous account command");
            Check(player.PlayerCommands == 4, "Duplicate or redirected player command");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private sealed class Process : IMusicProcess
    {
        public event Action<JsonElement>? Event;
        internal long Generation;
        internal int PlayerCommands;
        internal string? LastMethod;
        internal JsonObject? Last;
        internal long? ExpectedGeneration => Last?["expectedGeneration"]?.GetValue<long>();
        internal TaskCompletionSource<JsonElement>? DelayVolume;

        internal void Observe(long generation, bool playing, bool muted = false) =>
            Event?.Invoke(JsonSerializer.SerializeToElement(new { @event = "state", generation,
                state = new PlayerState("same-song", playing, Position: 7, Duration: 120, Muted: muted) }, JsonProcess.Json));

        public Task<JsonElement> CallAsync(string method, JsonObject? args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (method == "browse")
                return Task.FromResult(JsonSerializer.SerializeToElement(new MusicPage("Home", []), JsonProcess.Json));
            if (method == "load") Generation = args!["generation"]!.GetValue<long>();
            if (method is "play" or "pause" or "volume")
            {
                PlayerCommands++;
                LastMethod = method;
                Last = args;
                if (method == "volume" && ExpectedGeneration != null && DelayVolume != null) return DelayVolume.Task;
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(new
            {
                connected = method != "disconnect", accountGeneration = method == "signin" ? 2 : 1,
                url = "http://127.0.0.1/fixture", applied = true
            }));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
