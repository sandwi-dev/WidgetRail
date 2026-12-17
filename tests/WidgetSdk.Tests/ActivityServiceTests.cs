using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;
internal static class ActivityServiceTests
{
    internal static async Task Contract()
    {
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
        await services.Rail.SetAdaptiveIconAsync(Sample(), UI.Text("Latest sample", "wide"), "GPU", 152);
        Require(iconClient.Values.Last().Icon is { Root.Id: "tile", WideRoot.Text: "Latest sample", WideWidth: 152 }, "Wide fragment lost");
        await services.Rail.SetAdaptiveIconAsync(Sample(), UI.Text("Latest sample", "wide"), "GPU", 172);
        Require(iconClient.Values.Last().Icon?.WideWidth == 172, "Updated width lost");
        var previous = iconClient.Values.Count;
        foreach (var hint in new[] { "GPU details", "GPU details", "Updated details" })
            await services.Rail.SetAdaptiveIconAsync(Sample(), UI.Text("Latest sample", "wide"), "GPU", hint, 172);
        Require(iconClient.Values.Count == previous + 2 && iconClient.Values.Last().Icon is
            { AccessibleName: "GPU", ToolTip: "Updated details" }, "Independent tooltip update lost or repeated");
        foreach (var invalid in new[] { " ", "bad\nlabel", new string('a', RailIcon.MaximumDescriptionLength + 1) })
        {
            try { await services.Rail.SetAdaptiveIconAsync(Sample(), UI.Text("Label", "wide"), "GPU", invalid);
                throw new Exception("Invalid tooltip accepted"); }
            catch (ArgumentException) { }
        }
        foreach (var bad in new WidgetElement[] { UI.Button("Play", "play", "play"), UI.Text("Duplicate", "reading"),
            UI.InlinePngImage(png, "more", "Second image") })
        {
            try { await services.Rail.SetAdaptiveIconAsync(Sample(), bad, "Invalid"); throw new Exception("Unsafe wide content accepted"); }
            catch (ArgumentException) { }
        }
        try
        {
            WidgetElement GridOf(int count, string prefix) => UI.Stack(prefix,
                Enumerable.Range(0, count).Select(i => UI.Spacer(prefix + i)).ToArray());
            await services.Rail.SetAdaptiveIconAsync(GridOf(7, "small"), GridOf(6, "large"), "Oversized");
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
        var squares = new Client { RejectWide = true };
        squares.Release.SetResult();
        var compact = new WidgetHostServices(squares);
        await compact.Rail.SetAdaptiveIconAsync(art, UI.Text("Title", "wide"), "Playing", "Track");
        await compact.Rail.SetAdaptiveIconAsync(art, UI.Text("Next", "wide"), new string('a', 94) + "🎵 Next", "Next track");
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
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class ArtworkProbe : Widget
    {
        public override WidgetView Render() => new(UI.Text("Test", "test"));
        public override ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(WidgetArtworkHandle handle, CancellationToken token = default) =>
            ValueTask.FromResult<WidgetEncodedArtwork?>(new WidgetEncodedArtwork(WidgetArtworkContentType.Png,
                Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jq1sAAAAASUVORK5CYII=")));
    }
    private sealed class Client : IWidgetCapabilityClient
    {
        public bool IsAvailable => true;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool RejectIcons, RejectWide;
        internal readonly List<WidgetActivity> Values = [];
        public async ValueTask<TResponse> InvokeAsync<TRequest, TResponse>(WidgetCapabilityOperation<TRequest, TResponse> operation, TRequest request, CancellationToken cancellationToken = default)
        {
            Require(operation.CapabilityId == WidgetActivityCapabilities.Service, "Incorrect capability");
            Values.Add((WidgetActivity)(object)request!);
            if (RejectWide && Values[^1].Icon?.WideRoot != null) throw new WidgetCapabilityException("invalid_payload", "Unknown wide property");
            if (RejectIcons && Values[^1].Icon != null) throw new WidgetCapabilityException("invalid_payload", "Unknown property");
            if (Values.Count == 1) { Started.TrySetResult(); await Release.Task.WaitAsync(cancellationToken); }
            return (TResponse)(object)new WidgetActivityReceipt(true);
        }
        public ValueTask<IWidgetCapabilitySubscription<TPayload>> OpenSubscriptionAsync<TPayload>(WidgetCapabilityEvent<TPayload> platformEvent, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
