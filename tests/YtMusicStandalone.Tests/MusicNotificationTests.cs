using WidgetRail.Samples.YtMusicWidget.Standalone;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class MusicNotificationTests
{
    internal static async Task Run()
    {
        var song = new MusicItem("one", "song", "Song", "Artist", "https://fixture.invalid/art.png");
        var state = new MusicState(true, [song], 0, false, "off", new("one", true, Duration: 180));
        var policy = new MusicNotificationPolicy();
        Check(policy.Observe(state, false) is null, "Disabled is quiet");
        Check(policy.Observe(state, true) is { UpdateOnly: true }, "Enabling mid-track cannot replay a banner");
        var next = song with { Id = "two", Title = "Next" };
        state = state with { Queue = [next], Player = new("two", false, true) };
        Check(policy.Observe(state, true) is null, "Buffering is quiet");
        state = state with { Player = new("two", true, Duration: 191) };
        var notice = policy.Observe(state, true)!.Value;
        Check(!notice.UpdateOnly && notice.Content.Metadata == "3:11" && notice.Content.Retention == WidgetNotificationRetention.BannerOnly &&
            notice.Content.Visibility == WidgetNotificationVisibility.Always && !notice.Content.ShowWidgetIcon, "Now-playing contract");
        Check(policy.Observe(state with { Player = state.Player with { Position = 50 } }, true) is null, "Playback ticks do not publish");
        Check(policy.Observe(state with { Player = state.Player with { Playing = false } }, true) is null, "Pause is quiet");
        Check(policy.Observe(state, true) is null, "Resume is quiet");
        Check(policy.Observe(state with { Player = state.Player with { Duration = 192 } }, true) is { UpdateOnly: true }, "Duration only updates existing content");

        Check(policy.Observe(state with { Queue = [next with { Title = "Updated title" }] }, true) is { UpdateOnly: true }, "Recreated metadata for the same song stays quiet");
        static async Task ToggleWaveform(StandaloneMusicWidget player)
        {
            var frame = player.RenderSnapshot("settings", 1);
            WidgetTestHost.AdmitAction(player, new("setup.waveform", "setup.waveform", InputScopeId: frame.ActiveInputScopeId));
            await WidgetTestHost.WaitForActionsAsync(player);
        }

        var service = new FakeService();
        var store = new WidgetTestPrivateState();
        var published = new List<WidgetNotificationCommand>();
        WidgetHostServices Services() => new WidgetTestHostServicesBuilder().WithPrivateState(store)
            .WithHandler(WidgetNotificationCapabilities.Publish, (command, _) =>
            {
                lock (published) published.Add(command);
                return ValueTask.FromResult(new WidgetNotificationReceipt(true));
            }).Build();
        var widget = WidgetTestHost.Attach(new StandaloneMusicWidget(service), Services());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Until(() => Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Id == "notifications.configure"));
            Check(Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Text == "Manage song notifications"), "Setup exposes shared preferences");
            Check(!Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Id is "notifications.toggle" or "notifications.opacity"), "No competing local preferences");
            await widget.OnActionAsync(new("notifications.configure", "notifications.configure"));
            await Until(() => { lock (published) return published.Any(n => n.ConfigureCategoryId == "song-changes"); });
            lock (published) Check(published.Any(n => n.ConfigureCategoryId == "song-changes"), "Setup opens host category settings");
            service.SetPlayback(true);
            await Until(() => { lock (published) return published.Any(n => n.Notification?.CategoryId == "song-changes" && !n.UpdateOnly); });
            lock (published) Check(published.Any(n => n.Notification?.CategoryId == "song-changes" && !n.UpdateOnly), "Track uses declared category");
            Check(Nodes(widget.Render().CreateSnapshot("test", 2).Root).Single(n => n.Id == "setup.waveform").IsSelected == true,
                "Waveforms default on");
            await ToggleWaveform(widget);
            var plain = widget.Render().CreateSnapshot("test", 3).PinnedLayouts.Single().Root!;
            Check(Nodes(plain).All(n => n.Drawing?.SliderTrack == null) &&
                Nodes(plain).Single(n => n.Id == "player.pinned.seek.slider").ValueChangedActionId == "player.seek",
                "Disabling waveform preserves native pinned seek");
            await widget.OnActionAsync(new("panel.back", "panel.back"));
            Check(Nodes(widget.Render().CreateSnapshot("test", 4).Root).Any(n => n.Drawing?.SliderTrack != null),
                "Main player still has its waveform");
            Check(store.Json is { } json &&
                System.Text.Json.JsonSerializer.Deserialize<StandaloneMusicWidget.NotificationSettings>(json)
                    is { SetupSeen: true, WaveformInPins: false }, "Back preserves the acknowledged waveform value");
            int before; lock (published) before = published.Count;
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            service.SetPlayback(true, "background-next");
            await Until(() => { lock (published) return published.Count > before && published[^1].Notification?.CategoryId == "song-changes"; });
            lock (published) Check(published.Count > before && published[^1].Notification?.CategoryId == "song-changes", "Background track changes use the shared host policy");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var restored = WidgetTestHost.Attach(new StandaloneMusicWidget(new FakeService()), Services());
        try
        {
            await WidgetTestHost.InitializeAsync(restored);
            await WidgetTestHost.SetLifecycleStateAsync(restored, WidgetLifecycleState.Visible);
            // LoadPage publishes an entry request after initialization completes.
            await Until(() => restored.Render().FocusGroupEntryRequest is not null);
            Check(!Nodes(restored.Render().CreateSnapshot("restored", 1).Root).Any(n => n.Id == "notifications.configure"), "Completed setup is not reopened on restart");
            await restored.OnActionAsync(new("tab.setup", "setup"));
            Check(Nodes(restored.Render().CreateSnapshot("restored", 2).Root).Any(n => n.Text == "Manage song notifications"), "Preferences remain discoverable");
            Check(Nodes(restored.Render().CreateSnapshot("restored", 3).Root).Single(n => n.Id == "setup.waveform").IsSelected != true,
                "Waveform choice survives restart alongside setup completion");
            await ToggleWaveform(restored);
            Check(store.Json is { } json &&
                System.Text.Json.JsonSerializer.Deserialize<StandaloneMusicWidget.NotificationSettings>(json)
                    is { SetupSeen: true, WaveformInPins: true }, "Returning from setup does not race the switch");
            var saved = store.Revision;
            await restored.OnActionAsync(new("panel.back", "panel.back"));
            Check(store.Revision == saved, "Closing an acknowledged setup caused an extra write");
        }
        finally { await WidgetTestHost.DestroyAsync(restored); }

        var full = new WidgetTestPrivateState("{\"SetupSeen\":false}", long.MaxValue);
        var failed = WidgetTestHost.Attach(new StandaloneMusicWidget(new FakeService()),
            new WidgetTestHostServicesBuilder().WithPrivateState(full).Build());
        try
        {
            await WidgetTestHost.InitializeAsync(failed);
            await WidgetTestHost.SetLifecycleStateAsync(failed, WidgetLifecycleState.Interactive);
            await Until(() => Nodes(failed.Render().CreateSnapshot("failed", 1).Root).Any(n => n.Id == "setup.waveform"));
            Check(Nodes(failed.Render().CreateSnapshot("failed", 1).Root).Single(n => n.Id == "setup.waveform").IsSelected == true,
                "Older setup-only records should use the enabled default");
            await ToggleWaveform(failed);
            var settings = Nodes(failed.Render().CreateSnapshot("failed", 2).Root).ToArray();
            var toggle = settings.Single(n => n.Id == "setup.waveform");
            var status = settings.Single(n => n.Id == "music.status");
            Check(toggle.IsSelected == true, $"Failed save changed the previous setting to {toggle.Text}");
            Check(status.Text?.Contains("could not be saved") == true, $"Failed save did not explain why ({status.Text})");
        }
        finally { await WidgetTestHost.DestroyAsync(failed); }
    }
    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(20, timeout.Token);
    }
    private static IEnumerable<ViewNode> Nodes(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
