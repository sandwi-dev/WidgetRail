using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class SpotifyNotificationTests
{
    internal static Task Run()
    {
        var playback = new SpotifyPlaybackSummary(true, true, 0, 180000, 0, SpotifyRepeatState.Off, false,
            new(SpotifyPlaybackItemType.Track, "First", "Artist", null, "https://example.com/art.png", "spotify:track:first"),
            new(false, false, false, false, false, false, false, false), "Spotify");
        var policy = new SpotifyNotificationPolicy();
        Check(policy.Observe(playback) is null);
        Check(policy.Observe(playback with { ProgressMilliseconds = 1000 }) is null);
        Check(policy.Observe(playback with { IsPlaying = false }) is null);
        Check(policy.Observe(playback) is null);
        playback = playback with { Item = playback.Item! with { Uri = "spotify:track:second", Title = "Second" } };
        var notice = policy.Observe(playback)!.Value;
        Check(!notice.UpdateOnly && notice.Content.CategoryId == "song-changes" && notice.Content.Metadata == "3:00" && !notice.Content.ShowWidgetIcon);
        Check(notice.Content.Visibility == WidgetNotificationVisibility.Always && notice.Content.Retention == WidgetNotificationRetention.BannerOnly);
        Check(policy.Observe(playback with { DurationMilliseconds = 181000 }) is { UpdateOnly: true });
        var local = new SpotifyLocalPlaybackSummary(SpotifyLocalPlaybackState.Active, "This PC", 50, null);
        Check(SpotifyNotificationPolicy.Activity(playback, playback, local) == new WidgetActivity(LocalAudio: true));
        Check(SpotifyNotificationPolicy.Activity(playback, playback, local with { VolumePercent = 0 }) == new WidgetActivity());
        Check(SpotifyNotificationPolicy.Activity(playback, null, local) == new WidgetActivity());
        Check(SpotifyNotificationPolicy.Activity(playback, null, local with { State = SpotifyLocalPlaybackState.Ready }) == new WidgetActivity(RemotePlayback: true));
        Check(SpotifyNotificationPolicy.Activity(playback with { IsPlaying = false }, null, null) == new WidgetActivity());
        return Task.CompletedTask;
    }
    internal static async Task PublishedPlayer()
    {
        var harness = SpotifyHarness.Ready();
        harness.AccountPartition = Guid.NewGuid().ToString("N");
        harness.Playback = harness.Playback with { DeviceId = "remote", LocalVolume = false, IsPlaying = true };
        harness.LocalPlayback = new(SpotifyLocalPlaybackState.Ready, "This PC", 60, null);
        var activity = new System.Collections.Concurrent.ConcurrentQueue<WidgetActivity>();
        var widget = WidgetTestHost.Attach(new SpotifyWidget(harness), new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
            { activity.Enqueue(value); return ValueTask.FromResult(new WidgetActivityReceipt(true)); }).Build());
        async Task WaitFor(Func<WidgetActivity, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (activity.LastOrDefault() is not { } latest || !predicate(latest))
                await Task.Delay(10, timeout.Token);
        }
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WaitFor(a => a.RemotePlayback && a.Player == null);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            var remote = new SpotifyLocalTransportObservation(harness.Playback);
            Check(!await WidgetTestHost.InvokePlayerCommandAsync(widget, new(remote.PlayerKey, WidgetPlayerOperation.Pause)));
            harness.LocalPlayback = new(SpotifyLocalPlaybackState.Active, "This PC", 60, null);
            var local = new SpotifyLocalTransportObservation(harness.Playback with
            {
                DeviceId = "fixture-local", LocalVolume = true, VolumePercent = 60,
                Item = harness.Playback.Item! with { Title = "Fixture", Subtitle = "Artist", ArtworkUrl = null },
                DisallowedActions = new(false, false, false, true, false, false, false, false)
            });
            harness.PublishTransport(local);
            await WaitFor(a => a.Player?.Key == local.PlayerKey);
            var published = activity.Last().Player!;
            Check(published is { Playing: true, Title: "Fixture", Artist: "Artist", CanPause: true,
                CanPlay: false, CanNext: false, Volume: .6, Muted: false });
            Check(!await WidgetTestHost.InvokePlayerCommandAsync(widget, new(published.Key, WidgetPlayerOperation.Next)));
            var mute = new WidgetPlayerRequest(published.Key, WidgetPlayerOperation.SetMuted, 1);
            Check(await WidgetTestHost.InvokePlayerCommandAsync(widget, mute));
            harness.PublishTransport(local with { Muted = true });
            await WaitFor(a => !a.LocalAudio && a.Player is { Muted: true, Volume: .6 });
            harness.PublishTransport(local with { Playback = local.Playback with { IsPlaying = false } });
            await WaitFor(a => a.Player is { Playing: false, CanPlay: true } && a.Player.Key == published.Key);
            harness.PublishTransport(null);
            await WaitFor(a => a.Player == null);
            Check(!await WidgetTestHost.InvokePlayerCommandAsync(widget, new(published.Key, WidgetPlayerOperation.Play)));
            Check(harness.PlayerRequests.SequenceEqual([mute]));
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    internal static async Task BackgroundConnect()
    {
        var harness = SpotifyHarness.Ready();
        harness.AccountPartition = Guid.NewGuid().ToString("N");
        harness.Playback = harness.Playback with { DeviceId = "remote", IsPlaying = true,
            Item = harness.Playback.Item! with { ArtworkUrl = "https://example.org/remote.png" } };
        var observed = new List<WidgetActivity>();
        var widget = WidgetTestHost.Attach(new SpotifyWidget(harness), new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
            { lock(observed) observed.Add(value); return ValueTask.FromResult(new WidgetActivityReceipt(true)); }).Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WaitFor(true);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            var reads = harness.PlaybackCalls;
            for (int i = 0; i < 4; i++)
            {
                var frame = widget.RenderSnapshot("spotify.tray", i+1);
                var toggle = frame.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause");
                Check((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle)).Handled);
                await WaitFor(i % 2 == 1);
                Check(harness.PlaybackCalls == reads + i + 1);
            }
            lock (observed)
            {
                Check(observed.All(a => a.RemotePlayback == (a.Icon != null)));
                Check(observed.Count(a => a.RemotePlayback) == 3);
            }
            async Task WaitFor(bool playing)
            {
                for (int i = 0; i < 200; i++)
                {
                    lock (observed)
                        if (observed.LastOrDefault() is { LocalAudio: false } state && state.RemotePlayback == playing &&
                            (playing ? state.Icon?.WideRoot?.Children.SelectMany(n => n.Children).Count(n => n.Graph != null) == 2 &&
                                state.Icon.Root.Children.Any(n => n.ImageSource == "https://example.org/remote.png") : state.Icon == null)) return;
                    await Task.Delay(20);
                }
                throw new TimeoutException($"Missing remote activity, playing={playing}");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    internal static async Task BackgroundPlayback()
    {
        var harness = SpotifyHarness.Ready();
        harness.LocalPlayback = new(SpotifyLocalPlaybackState.Active, "This PC", 60, null);
        harness.Transport = new(harness.Playback);
        var commands = new List<WidgetNotificationCommand>();
        var activity = new List<WidgetActivity>();
        var widget = WidgetTestHost.Attach(new SpotifyWidget(harness), new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetNotificationCapabilities.Publish, (command, _) => { lock(commands) commands.Add(command); return ValueTask.FromResult(new WidgetNotificationReceipt(true)); })
            .WithHandler(WidgetActivityCapabilities.Report, (value, _) => { lock(activity) activity.Add(value); return ValueTask.FromResult(new WidgetActivityReceipt(true)); }).Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Until(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            var reads = harness.PlaybackCalls;
            var next = harness.Playback with { Item = harness.Playback.Item! with { Uri = "spotify:track:background", Title = "Background track", Subtitle = "Artist", ArtworkUrl = "https://example.org/background.png" } };
            harness.PublishTransport(new(next));
            await Until(() => { lock(commands) return commands.Any(c => c.Notification?.Title == "Background track" && !c.UpdateOnly); });
            await Until(() => { lock (activity) return activity.Any(a => a.Icon is { } icon &&
                icon.IsValid() && icon.ProgressTimestamp == null &&
                icon.Root.Children.SelectMany(n => n.Children).Count(n => n.Graph != null) == 2 &&
                icon.WideRoot?.Children.SelectMany(n => n.Children).Count(n => n.Graph != null) == 2 &&
                icon.ToolTip == "Background track — Artist" && icon.AccessibleName == "Background track by Artist" &&
                icon.WideWidth == 172 && icon.WideRoot?.Children.Any(n => n.Text == "Background track") == true &&
                icon.Root.Children.Prepend(icon.Root).Any(n => n.ImageIsPublicMedia && n.ImageSource == "https://example.org/background.png")); });
            Check(harness.PlaybackCalls == reads);
            if (Environment.GetEnvironmentVariable("WRAIL_MUSIC_ICON_OUTPUT") is { Length: > 0 } output)
            {
                RailIcon cover;
                lock (activity) cover = activity.First(a => a.Icon?.ToolTip == "Background track — Artist").Icon!;
                var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss");
                WidgetRail.Tests.RendererFixtureExporter.Write(output, cover.ToSnapshot(), theme);
            }
            harness.PublishTransport(new(next with { IsPlaying = false }));
            await Until(() => { lock(activity) return activity.Count > 0 && activity[^1] == new WidgetActivity(); });
            lock (activity)
            {
                Check(activity.Any(a => a.LocalAudio && a.Icon?.TallRoot != null));
                Check(activity.All(a => a.Icon == null || a.LocalAudio));
            }
            await WidgetTestHost.DestroyAsync(widget);
            int before; lock(commands) before=commands.Count;
            harness.PublishTransport(new(next with { Item = next.Item! with { Uri = "spotify:track:retired" } }));
            await Task.Delay(300);
            lock(commands) Check(commands.Count == before);
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        static async Task Until(Func<bool> ready)
        { var end=Environment.TickCount64+5000; while(!ready()) { if(Environment.TickCount64>end) throw new TimeoutException("Background playback effect"); await Task.Delay(20); } }
    }
    private static void Check(bool condition) { if (!condition) throw new Exception("Spotify notification/activity policy failed"); }
}
