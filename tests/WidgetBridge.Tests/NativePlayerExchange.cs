using System.Diagnostics;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

// Opt-in test for the locally built Native AOT fixture. Use the community application launch
// policy and the actual broker and worker pipes, with only simulated Windows session providers.
internal static class NativePlayerExchange
{
    internal static async Task RunAsync(string executable, string directory)
    {
        if (Path.GetFileName(executable) != "FullTrustBetaFixture.exe")
            throw new ArgumentException("Supply the local published FullTrustBetaFixture.exe.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var sim = new SimulatedPlatformBrokerBackend();
        sim.SetAudioSessions([new("physical", "Synthetic shared volume", .9, false, true) { IsSharedWebView = true }]);
        sim.SetMediaSessions([]);
        await using var backend = new CompositePlatformBrokerBackend(sim, sim, media: sim);
        var consent = new ConsentStore(directory);
        const string instance = "native.player.fixture";
        var reports = 0;
        await using var client = new WidgetProcessClient(new()
        {
            ExecutablePath = Path.GetFullPath(executable),
            Arguments = ["--native-player"],
            WidgetInstanceId = instance,
            MaximumRestartAttempts = 1, // One deliberate reopen after StopAsync.
            IsolationPolicy = WidgetWorkerIsolationPolicy.FullTrustCommunity,
            CompanionSessionFactory = context => new BrokerWidgetProcessCompanion(
                "example.player", "example.publisher", instance, [], consent, backend, context,
                playerName: "Native fixture", activity: (activity, _) =>
                {
                    Require(activity.Player == null, "Player key leaked into rail activity.");
                    Interlocked.Increment(ref reports);
                    return ValueTask.FromResult(new WidgetRail.WidgetProtocol.WidgetActivityReceipt(true));
                })
        });

        async Task<MediaSessionSummary> Published() => (await backend.GetMediaSessionsAsync(token)).Single();
        async Task RejectAsync(string id, MediaSessionCommand command, string code)
        {
            try { await backend.ControlMediaSessionAsync(id, command, token); }
            catch (BrokerException error) when (error.Code == code) { return; }
            throw new InvalidOperationException("Unexpected command admission.");
        }

        string? retired = null;
        string? priorSource = null;
        for (var round = 1; round <= 2; round++)
        {
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible, token);
            using var process = Process.GetProcessById(client.WorkerProcessId!.Value);
            _ = process.Handle;
            var accounting = client.AppliedJobAccounting;
            var clr = process.Modules.Cast<ProcessModule>().Any(module =>
                module.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase));
            Console.WriteLine($"Worker {round} job={accounting} coreclr={clr}");
            // Job accounting also counts support processes. Check the actual worker image and starts.
            Require(accounting?.ActiveProcesses >= 1 && !clr && client.Starts == round &&
                string.Equals(process.MainModule?.FileName, Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase),
                "Expected the contained Native AOT fixture.");
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Background, token);
            var initial = await Published();
            Require(initial is { AppName: "Native fixture", Title: "First", Artist: "Fixture",
                PlaybackStatus: MediaPlaybackStatus.Playing, DurationMilliseconds: 90000, PositionMilliseconds: 3000,
                WidgetPlayerId: not null, CanPause: true, CanNext: true, CanPrevious: false }, "Initial metadata mismatch.");
            var id = initial.SessionId;
            Require(id != retired && id != "occurrence-0" && initial.WidgetPlayerId != priorSource,
                "Process reused a command or selection identity.");
            priorSource = initial.WidgetPlayerId;
            if (retired != null) await RejectAsync(retired, MediaSessionCommand.Pause, "resource_not_found");
            await RejectAsync(id, MediaSessionCommand.Previous, "not_supported");
            await backend.SetAudioSessionVolumeAsync(id, .33, token);
            await backend.SetAudioSessionMutedAsync(id, true, token);
            await backend.ControlMediaSessionAsync(id, MediaSessionCommand.Pause, token);
            var audio = await backend.GetAudioSessionsAsync(token);
            Require(audio.Count == 2 && audio.Single(s => s.SessionId == id) is { Volume: .33, IsMuted: true, IsActive: false } &&
                audio.Single(s => s.SessionId == "physical") is { Volume: .9, IsMuted: false, IsSharedWebView: true } &&
                await Published() is { CanPlay: true, CanPause: false, PlaybackStatus: MediaPlaybackStatus.Paused },
                "Unexpected gain, mute or paused state.");
            await RejectAsync(id, MediaSessionCommand.Pause, "not_supported");
            await backend.ControlMediaSessionAsync(id, MediaSessionCommand.Play, token);
            Require((await Published()).PlaybackStatus == MediaPlaybackStatus.Playing, "Play was not confirmed.");
            await backend.ControlMediaSessionAsync(id, MediaSessionCommand.Next, token);
            var second = await Published();
            Require(second.SessionId != id && second.WidgetPlayerId == initial.WidgetPlayerId &&
                second is { Title: "Second", CanPrevious: true, CanNext: false }, "Next lost occurrence or player identity.");
            await RejectAsync(id, MediaSessionCommand.Pause, "resource_not_found");
            await backend.ControlMediaSessionAsync(second.SessionId, MediaSessionCommand.Previous, token);
            var repeat = await Published();
            Require(repeat.Title == "First" && repeat.WidgetPlayerId == initial.WidgetPlayerId &&
                repeat.SessionId != id && repeat.SessionId != second.SessionId, "Repeated item reused a stale target.");
            retired = repeat.SessionId;
            Require((await client.GetSnapshotAsync(token)).Root.Text == "Callbacks 6" && reports == 7 * round,
                "Expected one initial publication and six distinct callback updates.");
            await client.StopAsync();
            Require(process.WaitForExit(3000) && process.ExitCode == 0 && client.Starts == round,
                "Unexpected worker exit or retry.");
            Require((await backend.GetMediaSessionsAsync(token)).Count == 0 &&
                (await backend.GetAudioSessionsAsync(token)).Single().SessionId == "physical" &&
                sim.AudioControlCalls == 0 && sim.MediaControlCalls == 0, "Leaked player or native control fallback.");
            await RejectAsync(retired, MediaSessionCommand.Play, "resource_not_found");
            Console.WriteLine($"PASS native publisher {round}: six background commands, stale IDs rejected, clean exit");
        }
    }

    private static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }
}
