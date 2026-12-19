using System.Diagnostics;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

internal static class PlayerExchangeScenarios
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    // Matched broker microbenchmark. Keep two real operating-system rows in
    // both arms and vary just the widget publications. No user data or devices.
    public static async Task MeasureAsync(bool enabled)
    {
        var sim = new SimulatedPlatformBrokerBackend();
        sim.SetAudioSessions([new("physical", "WidgetRail WebView", .9, false, true), new("external", "Other", .3, false, false)]);
        sim.SetMediaSessions([new("browser", "Browser", "Song", "Artist", MediaPlaybackStatus.Playing,
            10, 1000, 0, 1, true, true, true, false, false, false)]);
        await using var backend = new CompositePlatformBrokerBackend(sim, sim, media: sim);
        long notices = 0;
        backend.EventPublished += (_, _) => ++notices;
        using var process = Process.GetCurrentProcess();
        var first = new WidgetPlayer("first", "Music", "Artist", true)
            { Volume = .8, CanPlay = true, CanPause = true, DurationMilliseconds = 200000 };
        using var a = Attach("A");
        using var b = Attach("B");
        var watch = Stopwatch.StartNew();
        var prior = process.TotalProcessorTime;
        var baseline = GC.GetTotalAllocatedBytes();
        long iterations = 0;
        for (int block = 0; block <= 6; block++)
        {
            for (int i = 0; i < 1000; i++)
            {
                var item = first with { Key = (i / 10).ToString(), Playing = (i & 1) == 0 };
                if (enabled)
                {
                    a.Report(item);
                    b.Report(item);
                }
                var audio = await backend.GetAudioSessionsAsync(default);
                var media = await backend.GetMediaSessionsAsync(default);
                if (audio.Count != (enabled ? 4 : 2) || media.Count != (enabled ? 3 : 1))
                    throw new InvalidOperationException("Registry grew during churn.");
                if (enabled && i % 10 == 9) { a.Report(null); b.Report(null); }
                iterations++;
            }
            Record(block.ToString());
        }
        a.Dispose(); b.Dispose();
        await Task.Delay(500);
        Record("idle");
        WidgetPlayerDirectory.Player Attach(string name) => backend.Players.Attach(name, (_, _) => Task.FromResult(true));
        void Record(string phase)
        {
            var live = GC.GetTotalMemory(true);
            process.Refresh();
            Console.WriteLine($"mode={enabled} phase={phase} iterations={iterations} events={notices} elapsedMs={watch.Elapsed.TotalMilliseconds:F1} cpuMs={(process.TotalProcessorTime-prior).TotalMilliseconds:F1} private={process.PrivateMemorySize64} ws={process.WorkingSet64} heap={live} alloc={GC.GetTotalAllocatedBytes()-baseline} handles={process.HandleCount}");
        }
    }

    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        var sim = new SimulatedPlatformBrokerBackend();
        sim.SetAudioSessions([new("physical", "WidgetRail WebView", .9, false, true) { IsSharedWebView = true }]);
        sim.SetMediaSessions([new("browser", "Browser", "Song", "Artist", MediaPlaybackStatus.Playing,
            10, 1000, 0, 1, true, true, true, false, false, false)]);
        await using var backend = new CompositePlatformBrokerBackend(sim, sim, media: sim);
        var pipe = "published-media-" + Guid.NewGuid().ToString("N");
        var dir = Directory.CreateTempSubdirectory("player-publication-");
        var consent = new ConsentStore(dir.FullName);
        var catalog = new BridgeCatalog([Entry("p50-player-a", 'a'), Entry("p50-player-b", 'b')]);
        await using var server = new WidgetBridgeServer(pipe, catalog, consentStore: consent, platformBackend: backend);
        var serving = server.RunAsync(TimeSpan.FromSeconds(5), token);
        await using var session = await WidgetPresentationSession.ConnectAsync(pipe, cancellationToken: token);
        _ = await session.ListWidgetsAsync(token);
        foreach (var widget in catalog.Widgets)
        {
            var target = session.GetTarget(widget.Id);
            await session.EstablishPresentationAsync(target, WidgetLifecycleState.Visible, token);
            await session.SetLifecycleAsync(target, WidgetLifecycleState.Background, token);
        }
        async Task<AudioSessionSummary[]> Rows() => (await backend.GetAudioSessionsAsync(token)).ToArray();
        for (int i = 0; i < 120 && (await Rows()).Length < 3; i++) await Task.Delay(50,token);
        var rows = await Rows();
        var players = await backend.GetMediaSessionsAsync(token);
        Check(rows.Length == 3 && players.Count == 3 && players.Select(p => p.SessionId).Distinct().Count() == 3,
            "Two worker players and an unrelated browser with identical metadata keep distinct targets");
        var id = rows.Single(r => r.DisplayName.StartsWith("Player a",StringComparison.Ordinal)).SessionId;
        var other = rows.Single(r => r.DisplayName.StartsWith("Player b",StringComparison.Ordinal)).SessionId;
        var latency = Stopwatch.StartNew();
        await backend.SetAudioSessionVolumeAsync(id, .33, token);
        var ms = latency.Elapsed.TotalMilliseconds;
        await backend.SetAudioSessionMutedAsync(other, true, token);
        await backend.ControlMediaSessionAsync(id, MediaSessionCommand.Pause, token);
        for (int i = 0; i < 50 && (await Rows()).Single(s => s.SessionId == id).IsActive; ++i) await Task.Delay(30, token);
        rows = await Rows();
        Check(rows.Single(row => row.SessionId == id) is { Volume: .33, IsActive: false, IsMuted: false } &&
              rows.Single(row => row.SessionId == other) is { Volume: .8, IsMuted: true, IsActive: true } &&
              rows.Single(row => row.SessionId == "physical") is { Volume: .9, IsSharedWebView: true } &&
              sim.MediaControlCalls == 0 && sim.AudioControlCalls == 0, "Commands affect the exact resident worker and preserve shared gain");
        Console.WriteLine($"METRIC player initial volume delivery {ms:F2} ms");
        await backend.ControlMediaSessionAsync(id, MediaSessionCommand.Next, token);
        for (int i = 0; i < 50 && (await Rows()).Any(s => s.SessionId == id); ++i) await Task.Delay(30, token);
        try { await backend.SetAudioSessionVolumeAsync(id, .1, token); throw new Exception("Old target accepted"); }
        catch (BrokerException error) when (error.Code == "resource_not_found") { }
        Check((await Rows()).Length == 3 && sim.AudioControlCalls == 0, "A replacement retires the old command identity without a duplicate");
        var replaced = (await Rows()).Single(row => row.DisplayName.StartsWith("Player a", StringComparison.Ordinal)).SessionId;
        // The fixture's Previous handler exits immediately, before replying.
        // Existing clients must never fall back to Windows or the surviving player.
        try
        {
            await backend.ControlMediaSessionAsync(replaced, MediaSessionCommand.Previous, token);
            throw new InvalidOperationException("The dying player acknowledged a command.");
        }
        catch (BrokerException error) when (error.Code is "platform_unavailable" or "not_supported") { }
        for (int i = 0; i < 100 && (await Rows()).Any(s => s.SessionId == replaced); ++i) await Task.Delay(30, token);
        rows = await Rows();
        Check(rows.Length == 2 && rows.Single(row => row.SessionId == other).IsMuted &&
            !(await backend.GetMediaSessionsAsync(token)).Any(r => r.SessionId == replaced),
            "Unexpected exit removes just the failed player from both directories");
        var oldOwner = session.GetTarget("p50-player-a");
        await session.RestartAsync(oldOwner, token);
        var freshOwner = session.GetTarget("p50-player-a");
        await session.EstablishPresentationAsync(freshOwner, WidgetLifecycleState.Visible, token);
        for (int i = 0; i < 120 && (await Rows()).Length < 3; ++i) await Task.Delay(50,token);
        var reconnected = (await Rows()).Single(row => row.DisplayName.StartsWith("Player a", StringComparison.Ordinal)).SessionId;
        try
        {
            await backend.SetAudioSessionMutedAsync(replaced, true, token);
            throw new InvalidOperationException("A restarted worker inherited an old command.");
        }
        catch (BrokerException error) when (error.Code == "resource_not_found") { }
        await backend.SetAudioSessionVolumeAsync(reconnected, .66, token);
        rows = await Rows();
        Check(rows.Length == 3 && reconnected != id && reconnected != replaced &&
            rows.Single(r => r.SessionId == reconnected) is { Volume: .66, IsMuted: false } &&
            rows.Single(r => r.SessionId == other) is { Volume: .8, IsMuted: true } &&
            sim.MediaControlCalls == 0 && sim.AudioControlCalls == 0,
            "Restart uses a new identity and stale controls cannot affect either live player or Windows");
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(6));
        Check((await Rows()).Length == 1 && (await backend.GetMediaSessionsAsync(token)).Count == 1,
            "Worker retirement releases both projections");
    }

    private static ConfiguredWidget Entry(string id, char suffix) => new()
    {
        Id = id, PackageId = "example." + id, PublisherId = "example.publisher", Name = "Player " + suffix,
        InstanceId = id + ".instance", WorkerExecutable = Environment.ProcessPath!,
        WorkerFingerprint = new string(suffix, 64), CatalogFingerprint = new string(suffix, 64)
    };

    internal sealed class Publisher : Widget
    {
        private WidgetPlayer player = new("item", "Song", "Artist", true)
            { CanPlay = true, CanPause = true, CanNext = true, CanPrevious = true, Volume = .8 };
        public override WidgetView Render() => new(UI.Text("Player", "player"));
        protected override ValueTask OnActivatedAsync(CancellationToken token)
        {
            _ = PublishAsync();
            return ValueTask.CompletedTask;
        }

        private async Task PublishAsync()
        {
            await HostServices.Activity.SetAsync("player", new() { Player = player });
        }

        protected override async ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token)
        {
            if (!player.Allows(request)) return false;
            if (request.Operation == WidgetPlayerOperation.Previous)
                Environment.Exit(31); // Only the disposable child worker exercises abrupt retirement.
            player = request.Operation switch
            {
                WidgetPlayerOperation.SetVolume => player with { Volume = request.Value },
                WidgetPlayerOperation.SetMuted => player with { Muted = request.Value == 1 },
                WidgetPlayerOperation.Pause => player with { Playing = false },
                WidgetPlayerOperation.Next => player with { Key = "new-item" },
                _ => throw new InvalidOperationException()
            };
            await PublishAsync();
            return true;
        }
    }
}
