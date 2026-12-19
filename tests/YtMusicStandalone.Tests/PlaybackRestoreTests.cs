using System.Text.Json.Nodes;
using System.Text.Json;
using WidgetRail.Samples.YtMusicWidget.Standalone;

internal static class PlaybackRestoreTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static MusicService Create(Process process) => new(AppContext.BaseDirectory, .4,
        (_, _) => process, _ => { process.Opens++; return Task.FromResult<IMusicProcess>(process); });

    internal static async Task RoundTrip()
    {
        var process = new Process();
        var a = new MusicItem("AAAAAAAAAAA", "song", "Same", "Artist", "https://i.ytimg.com/cover", Liked: true);
        var b = a with { Id = "BBBBBBBBBBB", Title = "Other" };
        string[] order;
        await using (var service = Create(process))
        {
            await service.InitializeAsync(default);
            await service.PlayAsync([a, b, a, b, a], 2, default);
            await service.CommandAsync("shuffle", null, default);
            await service.CommandAsync("repeat", null, default);
            await service.PlayNextAsync(b with { Id = "CCCCCCCCCCC" }, default);
            order = service.State.Queue.Select(i => i.Id).ToArray();
            for (var i = 1; i <= 42; i++) process.Tick(i);
        }
        Check(process.Writes == 1, "Rapid progress and queue changes coalesce");
        Check(!process.Saved.ToString().Contains("127.0.0.1") && !process.Saved.ToString().Contains("liked"), "No stream handles or ratings in playback state");
        var restarted = new Process { Saved = process.Saved };
        await using (var service = Create(restarted))
        {
            await service.InitializeAsync(default);
            var state = service.State;
            Check(state.Index == 2 && state.Current?.Id == a.Id && state.Player is { Position: 42, Duration: 200, Playing: false, Buffering: false, Volume: .4 }, "Paused exact occurrence");
            Check(service.GetPlayer(state) == null, "A restored queue cannot publish a player before resume");
            Check(state.Shuffle && state.Repeat == "all" && state.Queue.Select(i => i.Id).SequenceEqual(order), "Same playback order");
            Check(!ReferenceEquals(state.Queue[0], state.Queue[2]) && restarted.Opens == 0 && restarted.Resolves == 0, "No eager audio");
            var offer = service.GetTrayOffer(state, "play-pause") ?? throw new Exception("Missing tray resume");
            await service.CommandAsync("shuffle", null, default);
            Check(service.State.Index == 2 && service.State.Queue.Select(i => i.Id[0]).SequenceEqual("ABACBA"), "Unshuffle retains inserted occurrence");
            await service.RemoveQueueItemAsync(service.State.Queue, 0, default);
            Check(service.State.Index == 1 && !await service.InvokeTrayAsync(offer, default), "Stale tray offer rejected");
            await service.CommandAsync("seek", 55, default);
            var play = service.GetTrayOffer(service.State, "play-pause")!;
            Check(await service.InvokeTrayAsync(play, default), "Play from tray");
            Check(restarted.Opens == 1 && restarted.Resolves == 1 && restarted.StartAt == 55 && !restarted.Refresh, "Resume uses cached resolver path and exact seek");
            await service.CommandAsync("next", null, default);
            Check(restarted.StartAt == 0 && service.State.Current?.Id == "CCCCCCCCCCC", "Position never leaks to Next");
        }
        var again = new Process { Saved = process.Saved };
        await using (var service = Create(again))
        {
            await service.InitializeAsync(default);
            await service.CommandAsync("toggle", null, default);
            Check(again.StartAt == 42 && again.Opens == 1, "Main Play resumes without selecting the song");
            await service.DisconnectAsync(default);
            Check(service.State.Queue.Count == 0, "Disconnect retires the restored queue");
        }
        Check(again.Saved.ValueKind == JsonValueKind.Null, "Shutdown cannot resurrect the disconnected queue");
    }

    internal static async Task Damaged()
    {
        var process = new Process { FailWrite = true, Saved = JsonSerializer.SerializeToElement(new
        {
            songs = new[] {
                new { id = "bad", title = "Removed", artwork = "" },
                new { id = "AAAAAAAAAAA", title = "Bad\nTitle", artwork = "https://user:pass@i.ytimg.com/expired" }
            }, index = 0, originalOrder = new[]{1,1}, repeat = "invalid", position = 99, duration = 12
        }) };
        await using (var service = Create(process))
        {
            await service.InitializeAsync(default);
            Check(service.State.Current is { Title: "Unknown song", Artwork: "" } && !service.State.Shuffle &&
                service.State.Repeat == "off" && service.State.Player.Position == 0, "Bad metadata repaired independently");
            await service.CommandAsync("play", null, default);
            Check(process.Opens == 1 && process.StartAt == 0, "Restored song can still start");
        }
        foreach (var invalid in new[] { "null", "[]", """{"songs":["invalid"]}""", """{"songs":[null]}""" })
        {
            await using var service = Create(new Process { Saved = JsonSerializer.Deserialize<JsonElement>(invalid) });
            await service.InitializeAsync(default);
            Check(service.State.Current is null && service.State.Connected, "Invalid checkpoint leaves an operational empty player");
        }
    }

    internal static async Task Packaged(string root)
    {
        var directory = Directory.CreateTempSubdirectory("yt-resume-");
        try
        {
            var payload = Path.GetFullPath(Path.Combine(root, "payload"));
            IMusicProcess Backend(string exe, IEnumerable<string> _) => new JsonProcess(exe,
                ["-I", "-B", "-u", "-c", "import os,runpy,sys;os.environ['LOCALAPPDATA']=sys.argv[1];runpy.run_path(sys.argv[2],run_name='__main__')",
                    directory.FullName, Path.Combine(payload, "service", "service.py")]);
            MusicService Start() => new(payload, .5, Backend, _ => throw new Exception("Unexpected audio on restart"));
            var songs = Enumerable.Range(0, MusicQueue.MaximumItems).Select(i => new
            {
                id = i.ToString("D11", System.Globalization.CultureInfo.InvariantCulture),
                title = "歌 " + i, subtitle = "Artist", artwork = "https://i.ytimg.com/cover"
            }).ToArray();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using (var helper = Backend(Path.Combine(payload, "python", "python.exe"), []))
                await helper.CallAsync("save_playback", JsonSerializer.SerializeToNode(new { revision = 1, accountGeneration = 0,
                    playback = new { songs, index = 450, position = 50, duration = 100, repeat = "all" } })!.AsObject(), timeout.Token);
            await using (var service = Start())
            {
                await service.InitializeAsync(timeout.Token);
                Check(service.State.Queue.Count == 500 && service.State.Current?.Title == "歌 450", "First cold start");
                await service.RemoveQueueItemAsync(service.State.Queue, 10, timeout.Token);
                await service.CommandAsync("seek", 73.5, timeout.Token);
            }
            await using (var service = Start())
            {
                await service.InitializeAsync(timeout.Token);
                Check(service.State is { Index: 449, Queue.Count: 499, Player.Position: 73.5, Current.Title: "歌 450" }, "Second cold start");
                await service.DisconnectAsync(timeout.Token);
            }
            await using (var service = Start())
            {
                await service.InitializeAsync(timeout.Token);
                Check(service.State.Queue.Count == 0, "Disconnected account remained cleared");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class Process : IMusicProcess
    {
        public event Action<JsonElement>? Event;
        public int Writes, Opens, Resolves;
        public double StartAt;
        public bool Refresh, FailWrite;
        public JsonElement Saved = JsonSerializer.SerializeToElement<object?>(null);
        private long generation;
        private string track = "";
        public void Tick(double position) => Event?.Invoke(JsonSerializer.SerializeToElement(new
        {
            @event = "state", generation, state = new PlayerState(track, Playing: true, Position: position, Duration: 200)
        }, JsonProcess.Json));

        public Task<JsonElement> CallAsync(string method, JsonObject? args, CancellationToken token)
        {
            var data = JsonSerializer.SerializeToElement(args, JsonProcess.Json);
            if (method == "save_playback")
            {
                if (FailWrite) throw new IOException("Full disk");
                Writes++;
                Saved = data.GetProperty("playback");
            }
            if (method == "disconnect") Saved = JsonSerializer.SerializeToElement<object?>(null);
            if (method == "resolve") { Resolves++; Refresh = data.GetProperty("refresh").GetBoolean(); }
            if (method == "load")
            {
                generation = data.GetProperty("generation").GetInt64();
                track = data.GetProperty("trackId").GetString()!;
                StartAt = data.GetProperty("position").GetDouble();
                Tick(StartAt);
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(method switch
            {
                "status" => (object)new { connected = true, playback = Saved },
                "resolve" => new { url = "http://127.0.0.1/transient" },
                _ => new { }
            }));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
