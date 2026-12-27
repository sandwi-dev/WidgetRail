using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;
internal static class ActivityServiceTests
{
    internal static async Task Contract()
    {
        await CoordinatedReports();
        await PlayerReports();
        var iconClient = new Client();
        var services = new WidgetHostServices(iconClient);
        iconClient.Release.SetResult();
        WidgetElement Sample() => UI.Grid("tile", [GridTrack.Star()], [GridTrack.Star()],
            UI.Text("72%", "reading").Classes("value"),
            UI.LineGraph("GPU", new([new(-1, 26), new(0, 72)], -1, 0, 0, 100), "history"));
        await services.Rail.SetIconAsync(Sample(), "GPU");
        await services.Rail.SetIconAsync(Sample(), "GPU");
        Require(iconClient.Values.Count == 1, "Duplicate live icon published");
        await services.Activity.SetAsync("player", new(LocalAudio: true));
        Require(iconClient.Values.Last() is { LocalAudio: true, Icon.Root.Children.Count: 2 }, "Activity erased icon");
        await services.Rail.ClearIconAsync();
        Require(iconClient.Values.Last() == new WidgetActivity(LocalAudio: true), "Clearing icon erased other activity");
        var art = UI.Grid("playing", [GridTrack.Star(), GridTrack.Pixel(6)],
            [GridTrack.Pixel(5), GridTrack.Star(), GridTrack.Pixel(5)],
            UI.Image("https://example.org/cover.png", "cover", "Cover").InGrid(rowSpan: 2, columnSpan: 3),
            UI.Progress(17, 42, "elapsed", "Elapsed").Classes("playback-rail-progress").InGrid(1, 1));
        await services.Rail.SetIconAsync(art, "Now playing", advanceProgressInSeconds: true);
        Require(iconClient.Values.Last().Icon is { ProgressTimestamp: >= 0, Root.Children.Count: 2 }, "Playback lost monotonic clock");
        await services.Rail.SetIconAsync(art, "Paused");
        Require(iconClient.Values.Last().Icon is { ProgressTimestamp: null }, "Paused icon retained clock");
        await services.Rail.SetIconAsync(UI.PublicImage("https://example.org/next.png", "cover", "Cover"), "Next");
        Require(iconClient.Values.Last().Icon?.Root.ImageIsPublicMedia == true, "Public artwork opt-in was lost");
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lK3Q7wAAAABJRU5ErkJggg==";
        await services.Rail.SetIconAsync(UI.InlinePngImage(png, "local", "Local"), "Local cover");
        Require(iconClient.Values.Last().Icon?.ImageNode()?.ImageSource == "data:image/png;base64," + png, "Inline PNG lost");
        await services.Rail.SetIconAsync(Sample(), "GPU",
            layout: new(UI.Text("Latest sample", "wide"), 152));
        Require(iconClient.Values.Last().Icon is { Root.Id: "tile", WideRoot.Text: "Latest sample", WideWidth: 152 }, "Wide fragment lost");
        await services.Rail.SetIconAsync(Sample(), "GPU",
            layout: new(UI.Text("Latest sample", "wide"), 172));
        Require(iconClient.Values.Last().Icon?.WideWidth == 172, "Updated width lost");
        var previous = iconClient.Values.Count;
        foreach (var hint in new[] { "GPU details", "GPU details", "Updated details" })
            await services.Rail.SetIconAsync(Sample(), "GPU",
                layout: new(UI.Text("Latest sample", "wide"), 172) { ToolTip = hint });
        Require(iconClient.Values.Count == previous + 2 && iconClient.Values.Last().Icon is
            { AccessibleName: "GPU", ToolTip: "Updated details" }, "Independent tooltip update lost or repeated");
        foreach (var invalid in new[] { " ", "bad\nlabel", new string('a', RailIcon.MaximumDescriptionLength + 1) })
        {
            try { await services.Rail.SetIconAsync(Sample(), "GPU",
                layout: new(UI.Text("Label", "wide")) { ToolTip = invalid });
                throw new Exception("Invalid tooltip accepted"); }
            catch (ArgumentException) { }
        }
        foreach (var bad in new WidgetElement[] { UI.Button("Play", "play", "play"), UI.Text("Duplicate", "reading"),
            UI.InlinePngImage(png, "more", "Second image") })
        {
            try { await services.Rail.SetIconAsync(Sample(), "Invalid",
                layout: new(bad)); throw new Exception("Unsafe wide content accepted"); }
            catch (ArgumentException) { }
        }
        try
        {
            WidgetElement GridOf(int count, string prefix) => UI.Stack(prefix,
                Enumerable.Range(0, count).Select(i => UI.Spacer(prefix + i)).ToArray());
            await services.Rail.SetIconAsync(GridOf(7, "small"), "Oversized",
                layout: new(GridOf(6, "large")));
            throw new Exception("Combined icon node limit missing");
        }
        catch (ArgumentException) { }
        var probe = WidgetTestHost.Attach(new ArtworkProbe(), services);
        var handle = new WidgetArtworkHandle("cover.handle");
        await services.Rail.SetIconAsync(UI.Artwork(handle, "art", "Art"), "Widget artwork");
        Require(await probe.ResolveArtworkSourceAsync(handle.Value, true, default) is WidgetEncodedArtwork, "Missing background-only handle");
        await services.Rail.ClearIconAsync();
        Require(await probe.ResolveArtworkSourceAsync(handle.Value, true, default) == null, "Cleared handle still resolved");
        await services.Rail.SetIconAsync(UI.Icon(WidgetIcon.PackageSvg("symbol", WidgetPackageIconColorMode.OriginalColor,
            WidgetGlyph.Music), "brand", "Brand"), "Brand");
        Require(iconClient.Values.Last().Icon?.Root.PackageIcon?.AssetId == "symbol", "Lost package icon");
        await services.Rail.SetIconAsync(Sample(), "GPU",
            layout: new(UI.Text("Wide", "wide"), 152) { Tall = UI.Text("Tall", "tall"), MinimumHeight = 72, PreferredHeight = 116 });
        var card = iconClient.Values.Last().Icon!;
        Require(card.TallRoot?.Text == "Tall" && card.IsValid(), "Missing desktop card");
        Require(!(card with { MinimumHeight = 120 }).IsValid() && !(card with { PreferredHeight = 133 }).IsValid() &&
            !(card with { TallRoot = card.TallRoot! with { ActionId = "play" } }).IsValid(), "Unsafe desktop presentation");
        Require(!(card with { TallArtworkBackground = true }).IsValid(), "A shaded cover needs an image");
        await services.Rail.SetIconAsync(UI.Artwork(handle, "art", "Art"), "Game",
            layout: new(UI.Text("Wide", "wide"), 182) { UseArtworkBackground = true, Tall = UI.Text("Tall", "tall"), MinimumHeight = 92, PreferredHeight = 112 });
        var background = iconClient.Values.Last().Icon!;
        Require(background.TallArtworkBackground && background.IsValid() &&
            background.ImageNode()?.ArtworkHandle == handle.Value && !(background with
                { TallRoot = null, MinimumHeight = 0, PreferredHeight = 0 }).IsValid(), "Cover lost its compact authority");
        var beforeBackgroundChange = iconClient.Values.Count;
        await services.Rail.SetIconAsync(UI.Artwork(handle, "art", "Art"), "Game",
            layout: new(UI.Text("Wide", "wide"), 182) { UseArtworkBackground = false, Tall = UI.Text("Tall", "tall"), MinimumHeight = 92, PreferredHeight = 112 });
        Require(iconClient.Values.Count == beforeBackgroundChange + 1 &&
            iconClient.Values.Last().Icon is { TallArtworkBackground: false, TallRoot.Text: "Tall" },
            "Changing only the tall artwork placement must publish");
        var prior = new Client { RejectTall = true };
        prior.Release.SetResult();
        var previousHost = new WidgetHostServices(prior);
        foreach (var title in new[] { "First", "Second" })
            await previousHost.Rail.SetIconAsync(UI.Artwork(handle, "art", "Art"), title,
                layout: new(UI.Text(title, "wide"), 152) { UseArtworkBackground = true, Tall = UI.Text(title, "tall"), MinimumHeight = 72, PreferredHeight = 116 });
        Require(prior.Values.Count(a => a.Icon?.TallRoot != null) == 1 &&
            prior.Values.Last().Icon is { WideRoot.Text: "Second", TallRoot: null, TallArtworkBackground: false, MinimumHeight: 0, PreferredHeight: 0 }, "Wide fallback lost");
        var squares = new Client { RejectWide = true };
        squares.Release.SetResult();
        var compact = new WidgetHostServices(squares);
        await compact.Rail.SetIconAsync(art, "Playing",
            layout: new(UI.Text("Title", "wide")) { ToolTip = "Track" });
        await compact.Rail.SetIconAsync(art, new string('a', 94) + "🎵 Next",
            layout: new(UI.Text("Next", "wide")) { ToolTip = "Next track" });
        Require(squares.Values.Count(a => a.Icon?.WideRoot != null) == 1 &&
            squares.Values.Last().Icon is { WideRoot: null, WideWidth: 0, ToolTip: null, AccessibleName.Length: 95 }, "Compact-only host lost artwork");
        var old = new Client { RejectIcons = true };
        old.Release.SetResult();
        var legacy = new WidgetHostServices(old);
        await legacy.Rail.SetIconAsync(art, "Playing");
        await legacy.Activity.SetAsync("player", new(LocalAudio: true));
        await legacy.Rail.ClearIconAsync();
        Require(old.Values.Count(a => a.Icon != null) == 1 && old.Values.Last() == new WidgetActivity(LocalAudio: true),
            "Legacy host lost badges or retried rejected presentation");
        foreach (var invalid in new WidgetElement[] { UI.Button("Test", "test", "button"), UI.Image("file:///C:/test", "file", "test"),
            UI.Stack("many", Enumerable.Range(0, 10).Select(i => UI.Text("a", "id" + i)).ToArray()) })
        {
            try { await services.Rail.SetIconAsync(invalid, "Test"); throw new Exception("Invalid icon accepted"); }
            catch (ArgumentException) { }
        }
        // Reverting a pending update to the in-flight state must not emit the obsolete state.
        var revertClient = new Client(); var revert = new WidgetHostServices(revertClient).Activity;
        var original = revert.SetAsync("player", new(LocalAudio: true)).AsTask();
        await revertClient.Started.Task;
        var stopped = revert.ClearAsync("player").AsTask();
        var playingAgain = revert.SetAsync("player", new(LocalAudio: true)).AsTask();
        Require((await stopped).Superseded, "Pending stop must be replaced when playback resumes");
        revertClient.Release.SetResult(); await original; await playingAgain;
        Require(revertClient.Values.Count == 1 && revertClient.Values[0].LocalAudio, "Rapid resume must not briefly clear audio or resend unchanged state");
        var burstClient = new Client(); var burstService = new WidgetHostServices(burstClient).Activity;
        var burstFirst = burstService.SetAsync("player", new(LocalAudio: true)).AsTask(); await burstClient.Started.Task;
        var burst = Enumerable.Range(0, 500).Select(i => burstService.SetAsync("player", new(LocalAudio: i % 2 == 0)).AsTask()).ToArray();
        Require(burst.Distinct().Count(task => !task.IsCompleted) <= 2 && burstClient.Values.Count == 1, "Burst queued unbounded live publications");
        burstClient.Release.SetResult(); await burstFirst; await Task.WhenAll(burst);
        Require(burstClient.Values.Count == 2 && !burstClient.Values[^1].LocalAudio, "Burst did not converge directly on the latest state");
        var client = new Client();
        var service = new WidgetHostServices(client).Activity;
        var first = service.SetAsync("player", new(LocalAudio: true)).AsTask();
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var intermediate = service.SetAsync("recorder", new(Recording: true)).AsTask();
        var latest = service.ClearAsync("player").AsTask();
        var superseded = await intermediate;
        Require(!superseded.Accepted && superseded.Superseded, "Replaced state must complete explicitly as superseded");
        client.Release.SetResult();
        Require((await first).Accepted && (await latest).Accepted, "Latest state must eventually reach host");
        Require(client.Values.Count == 2 && client.Values[^1] == new WidgetActivity(Recording: true), "Independent sources must aggregate without stale audio");
        var calls = client.Values.Count;
        await service.SetAsync("second-recorder", new(Recording: true));
        await service.ClearAsync("recorder");
        Require(client.Values.Count == calls, "One of two identical activities stopping must not clear shared badge or send duplicates");
        await service.ClearAsync("second-recorder");
        Require(client.Values[^1] == new WidgetActivity(), "Last source clearing must clear aggregate");
        for (var i = 0; i < 16; i++) await service.SetAsync("source" + i, new(RemotePlayback: true));
        try { await service.SetAsync("overflow", new(LocalAudio: true)); throw new Exception("Unbounded sources accepted"); }
        catch (InvalidOperationException) { }
        try { await service.SetAsync("invalid source", new()); throw new Exception("Invalid source accepted"); }
        catch (ArgumentException) { }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await service.ClearAsync("source0", cancelled.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Require(client.Values[^1].RemotePlayback, "Cancelled operation before submission changes no state");
    }
    private static async Task CoordinatedReports()
    {
        var client = new Client();
        var host = new WidgetHostServices(client);
        var player = host.Rail.WithActivity("playback", new(LocalAudio: true));
        Require(client.Values.Count == 0, "Creating a publisher sent activity");
        var first = player.SetIconAsync(UI.Text("A", "tile"), "Alpha",
            layout: new(UI.Text("Wide", "w")) { Tall = UI.Text("Tall", "t"), MinimumHeight = 60, PreferredHeight = 90, ToolTip = "Full name" }).AsTask();
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Require(client.Values.Single() is { LocalAudio: true, Icon: { Root.Text: "A", WideRoot.Text: "Wide", TallRoot.Text: "Tall" } },
            "The first delivery split status and layouts");
        var stale = player.SetIconAsync(UI.Text("B", "tile"), "Beta").AsTask();
        var final = host.Rail.WithActivity("playback", new(RemotePlayback: true))
            .SetIconAsync(UI.Text("C", "tile"), "Gamma",
                layout: new(UI.Text("Gamma", "wide"))).AsTask();
        Require((await stale).Superseded, "A superseded pair was not retired");
        client.Release.SetResult();
        await Task.WhenAll(first, final);
        Require(client.Values.Count == 2 && client.Values.Last() is
            { LocalAudio: false, RemotePlayback: true, Icon.WideRoot.Text: "Gamma" }, "Split coalesced pair");

        await host.Activity.SetAsync("rail", new(Recording: true));
        await host.Rail.WithActivity("playback", new()).ClearIconAsync();
        Require(client.Values.Last() == new WidgetActivity(Recording: true), "Clearing a pair cleared another source");
        await host.Rail.SetIconAsync(UI.Text("1", "count"), "Jobs");
        Require(client.Values.Last() is { Recording: true, Icon.Root.Text: "1" }, "Standalone icon changed activity");
        try { await player.SetIconAsync(UI.Button("X", "x", "x"), "Invalid"); throw new Exception("Unsafe icon"); }
        catch (ArgumentException) { }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { await player.ClearIconAsync(canceled.Token); throw new Exception("Canceled pair"); }
        catch (OperationCanceledException) { }
        for (var i = 1; i < 16; ++i) await host.Activity.SetAsync("task" + i, new(Recording: true));
        try { await player.ClearIconAsync(); throw new Exception("Capacity bypass"); }
        catch (InvalidOperationException) { }
        await host.Activity.SetAsync("rail", new(RemotePlayback: true));
        Require(client.Values.Last() is { Recording: true, LocalAudio: false, RemotePlayback: true, Icon.Root.Text: "1" },
            "Rejected pair changed aggregate state");

        var old = new Client { RejectIcons = true };
        old.Release.SetResult();
        await new WidgetHostServices(old).Rail.WithActivity("job", new(Recording: true))
            .SetIconAsync(UI.Text("42%", "progress"), "Recording");
        Require(old.Values.Count == 2 && old.Values.All(a => a.Recording) && old.Values.Last().Icon == null,
            "Legacy fallback lost coordinated activity");
    }

    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class ArtworkProbe : Widget
    {
        public override WidgetView Render() => new(UI.Text("Test", "test"));
        public override ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(WidgetArtworkHandle handle, CancellationToken token = default) =>
            ValueTask.FromResult<WidgetEncodedArtwork?>(new WidgetEncodedArtwork(WidgetArtworkContentType.Png,
                Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jq1sAAAAASUVORK5CYII=")));
    }
    private static async Task PlayerReports()
    {
        var client = new Client();
        client.Release.SetResult();
        var services = new WidgetHostServices(client);
        var player = new WidgetPlayer("first", "Song", "", true)
            { Volume = 0.5, CanPause = true, PositionMilliseconds = 1000, DurationMilliseconds = 100000 };
        var activity = new WidgetActivity { Player = player };
        await services.Activity.SetAsync("music", activity);
        for (var i = 0; i < 100; i++)
            await services.Activity.SetAsync("music", activity with { Player = player with { PositionMilliseconds = 1000 + i } });
        Require(client.Values.Count == 1, "Progress samples must not cause a report per frame");
        await services.Activity.SetAsync("capture", new(Recording: true));
        Require(client.Values.Last() is { Recording: true, Player.Key: "first" }, "Other activity lost player");
        Require(services.Activity.Allows(new("first", WidgetPlayerOperation.Pause)) &&
            !services.Activity.Allows(new("first", WidgetPlayerOperation.Play)) &&
            !services.Activity.Allows(new("first", WidgetPlayerOperation.SetVolume, double.NaN)) &&
            !services.Activity.Allows(new("first", WidgetPlayerOperation.SetMuted, .5)), "Invalid player command admitted");
        try { await services.Activity.SetAsync("other", activity); throw new Exception("Conflicting publisher accepted"); }
        catch (InvalidOperationException) { }
        await services.Activity.SetAsync("music", activity with { Player = player with { Key = "second" } });
        Require(!services.Activity.Allows(new("first", WidgetPlayerOperation.Pause)), "Prior item retained authority");
        await services.Activity.ClearAsync("music");
        Require(client.Values.Last() == new WidgetActivity(Recording: true), "Clearing a player lost recording state");
        var legacy = new Client { RejectPlayers = true };
        legacy.Release.SetResult();
        var fallback = new WidgetHostServices(legacy);
        await fallback.Activity.SetAsync("music", activity with { LocalAudio = true });
        await fallback.Activity.SetAsync("music", activity with { LocalAudio = false });
        Require(legacy.Values.Count == 3 && legacy.Values[1] == new WidgetActivity(LocalAudio: true) &&
            legacy.Values[2] == new WidgetActivity(), "Older host must keep ordinary status and avoid repeat probes");
    }

    private sealed class Client : IWidgetCapabilityClient
    {
        public bool IsAvailable => true;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool RejectIcons, RejectWide, RejectTall, RejectPlayers;
        internal readonly List<WidgetActivity> Values = [];
        public async ValueTask<TResponse> InvokeAsync<TRequest, TResponse>(WidgetCapabilityOperation<TRequest, TResponse> operation, TRequest request, CancellationToken cancellationToken = default)
        {
            Require(operation.CapabilityId == WidgetActivityCapabilities.Service, "Incorrect capability");
            Values.Add((WidgetActivity)(object)request!);
            if (RejectPlayers && Values[^1].Player != null) throw new WidgetCapabilityException("invalid_payload", "No support");
            if (RejectTall && Values[^1].Icon?.TallRoot != null) throw new WidgetCapabilityException("invalid_payload", "Unknown desktop property");
            if (RejectWide && Values[^1].Icon?.WideRoot != null) throw new WidgetCapabilityException("invalid_payload", "Unknown wide property");
            if (RejectIcons && Values[^1].Icon != null) throw new WidgetCapabilityException("invalid_payload", "Unknown property");
            if (Values.Count == 1) { Started.TrySetResult(); await Release.Task.WaitAsync(cancellationToken); }
            return (TResponse)(object)new WidgetActivityReceipt(true);
        }
        public ValueTask<IWidgetCapabilitySubscription<TPayload>> OpenSubscriptionAsync<TPayload>(WidgetCapabilityEvent<TPayload> platformEvent, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
