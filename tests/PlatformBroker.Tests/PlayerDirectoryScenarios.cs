using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;

internal static class PlayerDirectoryScenarios
{
    private static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Player directory invariant failed.");
    }

    private static async Task Refused(string reason, Func<Task> action)
    {
        try { await action(); }
        catch (BrokerException e) when (e.Code == reason) { return; }
        throw new InvalidOperationException($"Expected {reason}.");
    }

    public static async Task Authority()
    {
        var directory = new WidgetPlayerDirectory(_ => { });
        var delay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var owner = directory.Attach("Local application", (request, _) =>
        {
            Check(request == new WidgetPlayerRequest("first", WidgetPlayerOperation.Pause));
            ++calls;
            return delay.Task;
        });
        var playing = new WidgetPlayer("first", "Song", "", true) { CanPause = true, Volume = .75 };
        owner.Report(playing);
        var first = directory.Media([], directory.BeginRead()).Single();
        Check(first.WidgetPlayerId != null && first.SessionId == directory.Audio([], directory.BeginRead()).Single().SessionId);
        Task Control(MediaSessionCommand command) => directory.ControlAsync(first.SessionId, command, default);
        await Refused("not_supported", () => Control(MediaSessionCommand.Play));
        await Refused("not_supported", () => Control(MediaSessionCommand.TogglePlayPause));
        await Refused("not_supported", () => directory.SendAsync(first.SessionId, WidgetPlayerOperation.SetVolume, double.NaN, default));
        var sent = Control(MediaSessionCommand.Pause);
        await Refused("player_busy", () => Control(MediaSessionCommand.Pause));
        owner.Report(playing with { Key = "second", Title = "Song" });
        var second = directory.Media([], directory.BeginRead()).Single();
        Check(second.SessionId != first.SessionId && second.WidgetPlayerId == first.WidgetPlayerId);
        delay.SetResult(true);
        await sent;
        await Refused("resource_not_found", () => Control(MediaSessionCommand.Pause));
        Check(calls == 1 && directory.Media([], directory.BeginRead()).Single() == second);
        foreach (var invalid in new[] { playing with { Volume = 1.2 }, playing with { DurationMilliseconds = -1 },
            playing with { Title = "a\nb" }, playing with { Artist = new string('a',161) },
            playing with { Key = "" }, playing with { PositionMilliseconds = 10 } })
            await Refused("invalid_payload", () => { owner.Report(invalid); return Task.CompletedTask; });
        Check(directory.Media([], directory.BeginRead()).Single() == second);
        owner.Report(null);
        Check(directory.Audio([], directory.BeginRead()).Count == 0 && directory.Media([], directory.BeginRead()).Count == 0);
        owner.Report(playing);
        Check(directory.Media([], directory.BeginRead()).Single().WidgetPlayerId != second.WidgetPlayerId);
        owner.Dispose();
        owner.Report(playing);
        Check(directory.Media([], directory.BeginRead()).Count == 0);
    }

    public static async Task DelayedRead()
    {
        var system = new SimulatedPlatformBrokerBackend();
        await using var backend = new CompositePlatformBrokerBackend(system, system, media: system);
        var stale = new TaskCompletionSource<IReadOnlyList<MediaSessionSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        system.MediaSessionsHandler = _ => stale.Task;
        var read = backend.GetMediaSessionsAsync(default);
        var old = new MediaSessionSummary("old", "Browser", "Music", "", MediaPlaybackStatus.Playing,
            10, 1000, 0, 1, true, true, true, false, false, false);
        var newest = old with { SessionId = "current" };
        MediaSessionsChangedEvent? last = null;
        backend.EventPublished += (_, ev) => last = ev.Payload as MediaSessionsChangedEvent;
        system.Publish(new(PlatformCapabilities.MediaSessionsReadV1, PlatformCapabilities.MediaSessionsChanged,
            new MediaSessionsChangedEvent([newest])));
        stale.SetResult([old]);
        Check((await read).Single() == newest);
        using var player = backend.Players.Attach("Local", (_, _) => Task.FromResult(false));
        player.Report(new("one", "Music", "", true));
        Check(last?.Sessions.Count == 2 && last.Sessions[0] == newest);
    }

    public static async Task EventOrdering()
    {
        var system = new SimulatedPlatformBrokerBackend();
        await using var backend = new CompositePlatformBrokerBackend(system, system, media: system);
        var row = new AudioSessionSummary("native", "WebView", .4, false, true);
        system.SetAudioSessions([row]);
        _ = await backend.GetAudioSessionsAsync(default);
        var changes = new List<AudioSessionsChangedEvent>();
        void Emit(AudioSessionsChangedEvent next) => system.Publish(new(
            PlatformCapabilities.AudioSessionsReadV1, PlatformCapabilities.AudioSessionsChanged, next));
        bool changed = false;
        backend.EventPublished += (_, ev) =>
        {
            if (!changed && ev.Payload is AudioSessionsChangedEvent)
            {
                changed = true;
                Emit(new([row with { Volume = .9 }]));
            }
        };
        backend.EventPublished += (_, ev) =>
        {
            if (ev.Payload is AudioSessionsChangedEvent audio) changes.Add(audio);
        };
        using var player = backend.Players.Attach("Local", (_, _) => Task.FromResult(false));
        player.Report(new("one", "Track", "", true) { Volume = .1 });
        Check(changes.Count == 2 && changes[0].Sessions[0].Volume == .4 && changes[1].Sessions[0].Volume == .9);
        var outstanding = backend.Players.BeginRead();
        Emit(new([], false));
        await Refused("platform_unavailable", () =>
        {
            _ = backend.Players.Audio([row], outstanding);
            return Task.CompletedTask;
        });
        player.Report(new("one", "Track", "", false) { Volume = .1 });
        Check(changes.Count == 3 && !changes[^1].IsAvailable && changes[^1].Sessions.Count == 0);
        Emit(new([row]));
        Check(changes.Count == 4 && changes[^1].Sessions.Count == 2 && !changes[^1].Sessions[1].IsActive);
    }

    public static async Task Lifecycle()
    {
        var system = new SimulatedPlatformBrokerBackend();
        await using var backend = new CompositePlatformBrokerBackend(system, system, media: system);
        var events = new List<BrokerPlatformEvent>();
        backend.EventPublished += (_, item) => events.Add(item);
        var native = new AudioSessionSummary("native", "Music", .9, false, true);
        system.SetAudioSessions([native]);
        _ = await backend.GetAudioSessionsAsync(default);
        _ = await backend.GetMediaSessionsAsync(default);
        var item = new WidgetPlayer("current", "Song", "", true) { Volume = .1, CanPause = true };
        var owners = Enumerable.Range(0, 20).Select(i => backend.Players.Attach("App" + i, (_, _) => Task.FromResult(false))).ToArray();
        foreach (var owner in owners) owner.Report(item);
        Check((await backend.GetMediaSessionsAsync(default)).Count == 16);
        Check((await backend.GetAudioSessionsAsync(default)).Count == 17);
        var count = events.Count;
        owners[0].Report(item);
        Check(events.Count == count);
        var original = (await backend.GetMediaSessionsAsync(default)).First();
        owners[0].Report(item with { Volume = .5, Muted = true });
        Check(events.Count == count + 1 && events.Last().Payload is AudioSessionsChangedEvent);
        Check(ReferenceEquals(original, (await backend.GetMediaSessionsAsync(default)).First()));
        // A subscriber can retire the player during dispatch. No stale media
        // snapshot may follow that retirement, even if both changed together.
        bool inCallback = false;
        backend.EventPublished += (_, e) =>
        {
            Check(!inCallback);
            if (e.Payload is AudioSessionsChangedEvent && !inCallback)
            {
                inCallback = true;
                owners[0].Dispose();
                inCallback = false;
            }
        };
        owners[0].Report(item with { Playing = false });
        Check(events.Last().Payload is MediaSessionsChangedEvent final && final.Sessions.Count == 15);
        owners[^1].Report(item);
        system.Publish(new(PlatformCapabilities.AudioSessionsReadV1, PlatformCapabilities.AudioSessionsChanged,
            new AudioSessionsChangedEvent([native with { Volume = .2 }])));
        Check(events.Last().Payload is AudioSessionsChangedEvent changed && changed.Sessions.Count == 17 && changed.Sessions[0].Volume == .2);
        foreach (var owner in owners) owner.Dispose();
        Check((await backend.GetMediaSessionsAsync(default)).Count == 0);
        Check((await backend.GetAudioSessionsAsync(default)).Single() == native);
    }
}
