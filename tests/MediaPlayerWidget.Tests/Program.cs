using WidgetRail.Samples.MediaPlayer;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

var styles = Path.Combine(AppContext.BaseDirectory, "styles");
var theme = WrssThemeCompiler.Compile(WrssPackageLoader.LoadFile(Path.Combine(styles, "default.wrss"), styles));
Check(theme.IsValid, string.Join("; ", theme.Diagnostics));
var releases = new System.Collections.Concurrent.ConcurrentQueue<string>();
var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var pick = Task.FromResult(new WidgetFileSelection([]));
var requested = new System.Collections.Concurrent.ConcurrentQueue<WidgetFileChoiceRequest>();
static byte[] Frame(string id, byte[] value) =>
    [.. System.Text.Encoding.ASCII.GetBytes(id), 0, 0, 0, (byte)value.Length, 0, 0, .. value];
byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9ZkAAAAASUVORK5CYII=");
byte[] frames = [.. Frame("TIT2", [3, .. "Test song"u8]), .. Frame("TPE1", [3, .. "Test artist"u8]),
    .. Frame("APIC", [0, .. "image/png"u8, 0, 3, 0, .. png])];
byte[] tagged = [.. "ID3"u8, 3, 0, 0, 0, 0, (byte)(frames.Length >> 7), (byte)(frames.Length & 127), .. frames];
var tagFile = new WidgetFileReference(new string('9', 32), "private.mp3", "audio/mpeg", tagged.Length, long.MaxValue);
var grantExpired = false;
var grantReads = 0;
var services = new WidgetTestHostServicesBuilder()
    .WithHandler(WidgetFileCapabilities.Get, (_,_) =>
    {
        Interlocked.Increment(ref grantReads);
        if (grantExpired) throw new IOException("Expired test selection");
        return ValueTask.FromResult(tagFile);
    })
    .WithHandler(WidgetFileCapabilities.Read, (request, _) =>
    {
        Check(request.Id == tagFile.Id && request.Count <= WidgetFileContract.ChunkBytes, "Unexpected metadata read");
        return ValueTask.FromResult(new WidgetFileReadChunk(request.Offset,
            tagged.AsSpan((int)request.Offset,request.Count).ToArray(),request.Offset + request.Count == tagged.Length));
    })
    .WithHandler(WidgetFileCapabilities.Choose, (request, _) =>
    {
        requested.Enqueue(request);
        return new ValueTask<WidgetFileSelection>(pick);
    })
    .WithHandler(WidgetFileCapabilities.Release, (request, _) =>
    {
        releases.Enqueue(request.Id);
        return request.Id == 1.ToString("x32") ? WaitForRelease() : ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
    });
var widget = WidgetTestHost.Attach(new PlayerWidget(), services.Build());
await WidgetTestHost.InitializeAsync(widget);
await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
var inputFolder = Directory.CreateTempSubdirectory("player-open-");
var sample = Path.Combine(inputFolder.FullName,"sample.mp3");
var wrongType = Path.Combine(inputFolder.FullName,"sample.txt");
var peaks = Path.Combine(AppContext.BaseDirectory, "demo.peaks");
var ownsPeaks = false;
try
{
    if (!File.Exists(peaks))
    {
        using var output = new FileStream(peaks, FileMode.CreateNew, FileAccess.Write);
        ownsPeaks = true;
        output.Write(Enumerable.Range(0, 173).Select(i => (byte)(i % 3 == 0 ? 255 : 72)).ToArray());
    }
    var stock = UI.PersistentMediaPlayer(MediaPlayerSource.PackageAsset("payload/demo.mp4"), "test.player");
    var legacy = new WidgetView(stock).CreateSnapshot("sample", 1);
    Check(legacy.ProtocolVersion == 157 && legacy.Root.MediaPlayer!.SystemTitle == null, "Legacy viewport stays private");
    var transport = stock.WithSystemControls("Demo").WithControls(new(MediaControlLayout.None));
    var custom = new WidgetView(UI.Stack("root", transport, transport.PlayPause("toggle", WidgetGlyph.Music, WidgetGlyph.Pause),
        transport.Timeline("time")), "toggle").CreateSnapshot("sample", 2);
    var roundtrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(custom));
    Check(roundtrip.ProtocolVersion == 158 && roundtrip.Root.Children[1].PlaybackBinding?.PlayerId == stock.Id &&
        roundtrip.Root.Children[1].Glyph == WidgetGlyph.Music && !roundtrip.Root.Children[0].IsFocusable,
        "Typed native controls survive serialization");
    Check(roundtrip.Root.Children[0].MediaPlayer != legacy.Root.MediaPlayer, "Publication changes session identity");
    var svg = transport.PlayPause("custom",
        WidgetIcon.PackageSvg("player.play", WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Play),
        WidgetIcon.PackageSvg("player.pause", WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Pause));
    var themed = new WidgetView(UI.Stack("root", transport, svg), "custom").CreateSnapshot("sample", 3);
    var iconNode = SnapshotJson.Deserialize(SnapshotJson.Serialize(themed)).Root.Children[1];
    Check(iconNode.PackageIcon?.AssetId == "player.play" &&
        iconNode.PlaybackBinding?.AlternateIcon?.AssetId == "player.pause", "Both transport icons round-trip");
    var forged = iconNode with { PlaybackBinding = iconNode.PlaybackBinding! with
        { AlternateIcon = iconNode.PlaybackBinding!.AlternateIcon! with { AssetId = "../escape" } } };
    Check(ViewSnapshotValidator.Validate(themed with { Root = themed.Root with
        { Children = [themed.Root.Children[0], forged] } }).Any(e => e.Code == "invalid_icon_asset_id"),
        "Bad alternate icon accepted");
    void Reject(WidgetView view, string detail)
    {
        try { view.CreateSnapshot("sample", 1); }
        catch (ProtocolValidationException) { return; }
        throw new InvalidOperationException(detail);
    }
    Reject(new WidgetView(transport.Volume("orphan")), "Missing player");
    Reject(new WidgetView(UI.Stack("root", stock,
        UI.Stack("nested", stock.PlayPause("foreign")).InputScope("other"))),
        "Transport in a different input scope was accepted");
    _ = new WidgetView(UI.Stack("root",
        UI.Stack("nested", stock, stock.PlayPause("local")).InputScope("shared")))
        .CreateSnapshot("sample", 4);
    Reject(new WidgetView(UI.Stack("root", stock, transport.Timeline("bad") with { Maximum = 200 })), "Unsafe slider range");
    Reject(new WidgetView(UI.MediaPlayer(stock.Media.Source, "preview").WithSystemControls("Preview")), "Preview opted into system controls");
    Reject(new WidgetView(stock.WithSystemControls("bad\nname")), "Invalid public title");
    Reject(new WidgetView(stock.WithControls(new((MediaControlLayout)99))), "Unknown layout");
    Reject(new WidgetView(stock) { PinnedLayouts = [WidgetView.PinnedLayout("pin", "Mini", new(), transport.Mute("bad"))] },
        "Cross-surface binding");
    Reject(new WidgetView(stock) { PinnedLayouts = [WidgetView.PinnedLayout("pin", "Mini", new(), stock.WithSystemControls("Different"))] },
        "Mismatched pin publication");
    var motion = UI.Drawing(new(20, 20, [
        new("dot", DrawingShape.Ellipse, DrawingPaint.Focus, Width: 12, Height: 12)]), "vinyl").WhilePlaying(transport);
    var gate = new WidgetView(UI.Stack("root", transport, motion)).CreateSnapshot("sample", 5);
    Check(gate.ProtocolVersion == 159 && SnapshotJson.Deserialize(SnapshotJson.Serialize(gate))
        .Root.Children.Last().PlaybackBinding == new NativeMediaBinding("test.player", NativeMediaRole.DrawingMotion),
        "Drawing motion requires a scoped native binding");
    Check(ViewSnapshotValidator.Validate(gate with { ProtocolVersion = 158 }).Any(e => e.Code == "feature_requires_version"),
        "A legacy host admitted playback-controlled motion");
    Reject(new WidgetView(motion), "Orphan drawing binding");
    Reject(new WidgetView(UI.Stack("root", transport, UI.Stack("nested", motion).InputScope("foreign"))),
        "Drawing bound across scopes");
    Reject(new WidgetView(transport) { PinnedLayouts = [WidgetView.PinnedLayout("pin", "Mini", new(), motion)] },
        "Cross-presentation drawing binding");
    var textGate = new ViewNode { Id = "fake", Kind = ViewNodeKind.Text, Text = "Title",
        PlaybackBinding = gate.Root.Children.Last().PlaybackBinding };
    Check(ViewSnapshotValidator.Validate(gate with { Root = gate.Root with { Children = [gate.Root.Children[0], textGate] } })
        .Any(e => e.Code == "invalid_media_binding"), "Motion attached to a non-drawing");
    try { motion.WhilePlaying(UI.MediaPlayer(stock.Media.Source, "preview")); throw new Exception("Preview controlled motion"); }
    catch (ArgumentException) { }

    var home = Snapshot();
    Check(home.InitialFocusId == "file" && home.PinnedLayouts.Count == 0 &&
        Nodes(home.Root).All(n => n.MediaPlayer == null && n.Id is not ("stop" or "help")) &&
        Nodes(home.Root).Any(n => n.Id == "samples") && Nodes(home.Root).Any(n => n.Id == "location"), "Empty start");
    await Press("samples");
    Check(Snapshot().InitialFocusId == "audio" && !Nodes(Snapshot().Root).Any(n => n.Id == "stop"),
        "Sample picker leaked playback commands");
    await Act("dismiss", "examples");
    Check(Snapshot().InitialFocusId == "file", "Back from samples lost the initial focus");
    await Press("samples");
    await Press("video");
    var first = Inspect();
    var film = Snapshot();
    Check(first.Source.Kind == MediaPlayerSourceKind.PackageAsset && !first.Options.AutoPlay && first.Options.Loop,
        "Sample does not start playback without consent");
    Check(film.InitialFocusId == "main.player" && Nodes(film.Root).Single(n => n.MediaPlayer != null)
        .MediaChrome is { Layout: MediaControlLayout.Overlay, Fit: MediaVideoFit.Uniform, ShowSkipButtons: true } &&
        film.PinnedLayouts.Single().Root is { MediaChrome.Layout: MediaControlLayout.Compact, MediaChrome.ShowSkipButtons: true, Children.Count: 0 },
        "Overlay video and compact pin");
    foreach (var size in new[] { film.Surface!, film.PinnedLayouts.Single().Surface! })
        Check((size.PreferredWidth - 12) * 9 == (size.PreferredHeight - 12) * 16,
            "Default video viewport must remain 16:9 inside its frame");

    await Sources();
    await Press("audio");
    var audio = Inspect();
    var demo = Snapshot();
    Check(audio.Source.Location!.EndsWith("demo.wav") && audio.Revision > first.Revision &&
        audio.SystemTitle == "Morning light", "Audio sample identity");
    foreach (var root in new[] { demo.Root, demo.PinnedLayouts.Single().Root! })
    {
        var tree = Nodes(root).ToArray();
        var local = tree.Single(n => n.MediaPlayer != null);
        Check(local.MediaChrome?.Layout == MediaControlLayout.None, "Stock controls beneath custom audio");
        foreach (var role in new[] { NativeMediaRole.PlayPause, NativeMediaRole.Timeline, NativeMediaRole.Mute,
            NativeMediaRole.Volume, NativeMediaRole.Position, NativeMediaRole.Duration })
            Check(tree.Single(n => n.PlaybackBinding?.Role == role).PlaybackBinding?.PlayerId == local.Id,
                "Missing scoped control " + role);
        var toggle = tree.Single(n => n.PlaybackBinding?.Role == NativeMediaRole.PlayPause);
        Check(toggle.PackageIcon?.AssetId == "player.play" && toggle.PlaybackBinding?.AlternateIcon?.AssetId == "player.pause",
            "Custom transport icons");
        Check(tree.Single(n => n.Id.EndsWith("seek.band", StringComparison.Ordinal)).GridLayout!.Rows.Single().Sizing ==
            GridTrackSizing.Auto, "A fixed waveform row clips the native slider hit target");
        var bands = tree.Where(n => n.Drawing?.SliderTrack != null).Select(n => n.Drawing!).ToArray();
        Check(bands.Length == 2 && bands.All(b => b.Layers[0].Commands is {Count: 347} path &&
            path.Count(p => p.Verb == DrawingVerb.Cubic) == 344 && path[^1].Verb == DrawingVerb.Close) &&
            bands.Select(b => b.SliderTrack!.Remaining).Distinct().Count() == 2 &&
            bands.All(b => b.SliderTrack!.SliderId == tree.Single(n => n.PlaybackBinding?.Role == NativeMediaRole.Timeline).Id),
            "Measured waveform and seek position must share the native slider");
    }
    Check(demo.InitialFocusId == "play" && demo.PinnedLayouts.Single().InitialFocusId == "mini.play" &&
        Nodes(demo.Root).Single(n => n.Id == "disc").PlaybackBinding?.Role == NativeMediaRole.DrawingMotion,
        "Audio primary focus or record binding");
    await Sources();
    Check(Inspect() == audio && Snapshot().InitialFocusId == "file", "Menu changed playback state");
    foreach (var bad in new[] { "http://example.test/song", "file:///c:/x", "https://localhost/test", "https://host:8000/song",
        "https://name:secret@example.test/x.mp4", "https://example.test/test.mp4?private=value",
        "https://example.test/page.html", "https://example.test/audio.mp3#private", @"\\server\share\song" })
    {
        await Act("open", "location", bad);
        Check(Inspect() == audio && !System.Text.Encoding.UTF8.GetString(SnapshotJson.Serialize(Snapshot())).Contains(bad),
            "An invalid input leaked or replaced the source.");
    }
    await File.WriteAllBytesAsync(sample, []);
    await File.WriteAllTextAsync(wrongType, "This file is not media.");
    foreach (var invalidPath in new[] { sample, wrongType, Path.Combine(inputFolder.FullName,"gone.mp4") })
    {
        await TryLocal(invalidPath);
        Check(Inspect()==audio && Nodes(Snapshot().Root).Any(n=>n.Id=="error") &&
            Nodes(Snapshot().Root).All(n=>n.Text?.Contains(inputFolder.Name)!=true),
            "A bad typed local path replaced the active session or exposed the folder");
    }
    await File.WriteAllBytesAsync(sample, tagged);
    using (File.Open(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await TryLocal(sample);
        Check(Inspect() == audio && Nodes(Snapshot().Root).Any(n => n.Id == "error") &&
            Nodes(Snapshot().Root).All(n => n.Text?.Contains(inputFolder.Name) != true),
            "A locked replacement displaced the active player or exposed its path");
    }
    await TryLocal('"' + sample + '"');
    Check(Inspect().Source == MediaPlayerSource.LocalFile(sample) && Inspect().SystemTitle == "Media Player", "Quoted local path");
    void CheckLocalWaveform()
    {
        var snapshot = Snapshot();
        foreach (var root in new[] { snapshot.Root, snapshot.PinnedLayouts.Single().Root! })
        {
            var nodes = Nodes(root).ToArray();
            var seek = nodes.Single(n=>n.PlaybackBinding?.Role==NativeMediaRole.Timeline);
            var ink = nodes.Where(n=>n.PlaybackBinding?.Role==NativeMediaRole.AudioEnvelope).ToArray();
            Check(ink.Length==2 && ink.All(n=>n.PlaybackBinding?.PlayerId==seek.PlaybackBinding?.PlayerId &&
                n.Drawing?.SliderTrack?.SliderId==seek.Id && n.Drawing.Layers.Single().Shape==DrawingShape.Rectangle),
                "A local player needs two scoped measurement requests with a plain fallback");
        }
    }
    CheckLocalWaveform();
    const string file = "https://example.org/music/song.mp3";
    await Sources();
    await Act("open", "location", file);
    var stream = Inspect();
    Check(stream.Source == MediaPlayerSource.PublicFile(file) && Nodes(Snapshot().Root).All(n => n.Drawing?.SliderTrack == null),
        "Public media lost the checked transport or gained a synthetic waveform");
    await Sources();
    await Act("open", "location", file);
    Check(Inspect().Revision > stream.Revision, "Reopening an occurrence issues a new revision");
    const string dash = "https://example.org/test.mpd";
    await Sources();
    await Act("open", "location", dash);
    var adaptive = Inspect();
    Check(adaptive.Source == MediaPlayerSource.PublicDash(dash), "DASH source");

    await Sources();
    await Press("file");
    Check(requested.TryPeek(out var request) && request is { Filter: WidgetFileFilter.Media, Multiple: false, CommitLabel: "Open" }
        && Inspect() == adaptive, "Canceled picker replaced the active source or lost filtering");
    var invalid = new WidgetFileReference(new string('a', 32), "private.txt", "text/plain", 20, long.MaxValue);
    pick = Task.FromResult(new WidgetFileSelection([invalid]));
    await Press("file");
    await Until(() => releases.Contains(invalid.Id));
    Check(Inspect() == adaptive && Nodes(Snapshot().Root).All(n => n.Text?.Contains(invalid.Name) != true),
        "An unsupported selection replaced the source or leaked metadata");
    var expired = invalid with { Id = new string('b', 32), Name = "Old.mp4", ContentType = "video/mp4", ExpiresAtUnixMilliseconds = 1 };
    pick = Task.FromResult(new WidgetFileSelection([expired]));
    await Press("file");
    await Until(() => releases.Contains(expired.Id));
    Check(Inspect() == adaptive, "Expired grant replaced the active track");
    pick = Task.FromException<WidgetFileSelection>(new WidgetCapabilityException("unavailable", "PRIVATE_PROVIDER_DATA"));
    await Press("file");
    await Until(() => Nodes(Snapshot().Root).Any(n => n.Id == "error" && n.Text?.StartsWith("Couldn’t open") == true));
    Check(Inspect() == adaptive && !System.Text.Encoding.UTF8.GetString(SnapshotJson.Serialize(Snapshot())).Contains("PRIVATE_PROVIDER_DATA"),
        "Provider error leaked private data or replaced the active track");
    var chosen = invalid with { Id = new string('c', 32), Name = "Private take.wav", ContentType = "audio/wav" };
    pick = Task.FromResult(new WidgetFileSelection([chosen]));
    await Press("file");
    await Until(() => Inspect().Source == MediaPlayerSource.PickedFile(chosen));
    CheckLocalWaveform();
    var selected = Inspect();
    Check(selected.SystemTitle == "Media Player" && Snapshot().InitialFocusId == "play" &&
        !releases.Contains(chosen.Id), "Private title or premature grant release");
    await Sources();
    using (File.Open(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await TryLocal(sample);
        Check(Inspect() == selected && !releases.Contains(chosen.Id) &&
            Nodes(Snapshot().Root).Any(n => n.Id == "error" && n.Text?.Contains("Check access") == true),
            "Denied reads must leave the picked track and its grant intact");
    }
    // A delayed picker can keep a replacement queued. Dismissing the dialog
    // must prevent both completions from displacing the playing file.
    var pending = new TaskCompletionSource<WidgetFileSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
    pick = pending.Task;
    await Press("file");
    await Act("open", "location", sample);
    await Act("dismiss", "sources.menu.close");
    var abandoned = chosen with { Id = new string('8', 32) };
    pending.SetResult(new([abandoned]));
    await Until(() => releases.Contains(abandoned.Id));
    Check(Inspect() == selected && !releases.Contains(chosen.Id) && Snapshot().Root.Kind != ViewNodeKind.ModalLayer,
        "A queued local path or late file picker replaced the selected file after dismissal");
    await Sources();
    var delayed = new TaskCompletionSource<WidgetFileSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
    pick = delayed.Task;
    await Press("file");
    Check(Nodes(Snapshot().Root).Single(n => n.Id == "file").IsBusy == true, "Pending picker is not busy");
    await Press("video");
    var replacement = Inspect();
    var late = chosen with { Id = new string('d', 32) };
    delayed.SetResult(new([late]));
    await Until(() => releases.Contains(late.Id) && releases.Contains(chosen.Id));
    Check(Inspect() == replacement && replacement.Source == first.Source &&
        releases.Distinct().Count() == releases.Count, "Late file won or a grant was released twice");
    await Sources();
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await Press("stop");
    Check(Inspect() == replacement, "Retired input cannot stop playback");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    await Press("stop");
    Check(Snapshot().PinnedLayouts.Count == 0 && Nodes(Snapshot().Root).All(n => n.MediaPlayer == null &&
        n.Id is not ("stop" or "help")) && Snapshot().InitialFocusId == "file", "Stop retires all playback declarations");
    await Press("samples");
    await Press("video");
    Check(Inspect().Revision > replacement.Revision, "New session after stop");
    await Sources();
    var leaving = new TaskCompletionSource<WidgetFileSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
    var retired = chosen with { Id = new string('e', 32) };
    pick = leaving.Task;
    await Press("file");
    var hidden = WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    leaving.SetResult(new([retired]));
    await hidden;
    Check(releases.Contains(retired.Id) && Inspect().Source == first.Source, "Late picker changed a hidden session");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    var videoFile = chosen with { Id = new string('f', 32), Name = "Film.MKV", ContentType = "application/octet-stream" };
    pick = Task.FromResult(new WidgetFileSelection([videoFile]));
    await Press("file");
    await Until(() => Inspect().Source == MediaPlayerSource.PickedFile(videoFile));
    Check(Snapshot().InitialFocusId == "main.player", "Picked video did not use the video player");
    await Sources();
    await Press("stop");
    await Until(() => releases.Contains(videoFile.Id));
    Check(releases.Count(id => id == videoFile.Id) == 1, "Stop did not release the current selection exactly once");
    pick = Task.FromResult(new WidgetFileSelection([tagFile]));
    await Press("file");
    await Until(() => Snapshot().InitialFocusId == "play");
    var album = Snapshot();
    var art = Nodes(album.Root).Single(n => n.Id == "cover").ArtworkHandle;
    Check(Nodes(album.Root).Any(n => n.Text == "Test artist") &&
        Nodes(album.PinnedLayouts.Single().Root!).Any(n => n.Text == "Test song") &&
        art != null && Nodes(album.PinnedLayouts.Single().Root!).Any(n => n.ArtworkHandle == art) &&
        Inspect().SystemTitle == "Media Player",
        "Selected-file tags or shared cover were lost, or metadata escaped to system controls");
    // A damaged picture in an otherwise readable tag must not reach the worker
    // bridge as malformed encoded artwork or retire the selected track.
    var beforeDamagedCover = Inspect();
    var imageAt = tagged.Length - png.Length;
    tagged[imageAt] = 255;
    tagged[imageAt + 1] = 216;
    tagged[imageAt + 2] = 255;
    Check(await widget.OnResolveArtworkAsync(new(art!)) == null && Inspect() == beforeDamagedCover,
        "Truncated JPEG passed through the file cover resolver or changed playback");
    png.CopyTo(tagged, imageAt);
    var beforeCoverRead = grantReads;
    var originalCover = await widget.OnResolveArtworkAsync(new(art!));
    Check(originalCover != null, "Valid replacement image did not recover");
    grantExpired = true;
    var miniCover = await widget.OnResolveArtworkAsync(new(art!));
    Check(miniCover != null && miniCover.Bytes.Span.SequenceEqual(png) && grantReads == beforeCoverRead + 1,
        "Opening Mini after expiry lost the cover or reread the file");
    grantExpired = false;
    await Sources();
    await Press("stop");
    Check(await widget.OnResolveArtworkAsync(new(art!)) == null, "Stale cover survived Stop");
    // Opening a different track with a broken embedded picture should use
    // the same fallback as a file without a picture, including on Mini.
    tagged[imageAt] = 255;
    tagged[imageAt + 1] = 216;
    tagged[imageAt + 2] = 255;
    pick = Task.FromResult(new WidgetFileSelection([tagFile]));
    await Press("file");
    await Until(() => Snapshot().InitialFocusId == "play");
    var damaged = Snapshot();
    Check(Nodes(damaged.Root).Single(n=>n.Id=="cover").Drawing != null &&
        Nodes(damaged.PinnedLayouts.Single().Root!).Single(n=>n.Id=="mini.cover").Drawing != null &&
        Nodes(damaged.Root).Any(n=>n.Text=="Test artist"), "Broken cover suppressed the album fallback or metadata");
    await Sources();
    await Press("stop");
    // Hold the first cleanup so the bounded serial lane cannot admit the last grant.
    int count = WidgetOperations.MaximumSerialPendingPerKey + 3;
    try
    {
        for (int i = 1; i <= count; i++)
        {
            var grant = chosen with { Id = i.ToString("x32"), Name = "fixture.mp4", ContentType = "video/mp4" };
            if (i != 1) await Sources();
            pick = Task.FromResult(new WidgetFileSelection([grant]));
            await Press("file");
            await Until(() => Snapshot().Root.Kind != ViewNodeKind.ModalLayer &&
                Snapshot().Root.Children.Count > 0 && Nodes(Snapshot().Root).Any(n => n.MediaPlayer?.Source == MediaPlayerSource.PickedFile(grant)));
        }
        Check(releases.Contains((count-1).ToString("x32")), "Full release lane lost the previous file grant");
    }
    finally { firstRelease.TrySetResult(); }
    await Until(() => releases.Contains((count-2).ToString("x32")));
    Check(Enumerable.Range(1,count-1).All(i => releases.Count(id => id == i.ToString("x32")) == 1) &&
        !releases.Contains(count.ToString("x32")), "Releasing stale grants affected the current file");
    Console.WriteLine("PASS bounded cleanup saturation and current ownership");
    Console.WriteLine("PASS empty state, scoped transport and drawing motion, waveform, menu, video, audio, file grants, cancellation, stale completion, privacy, pins and stop.");
}
finally
{
    if (ownsPeaks) File.Delete(peaks);
    File.Delete(sample);
    File.Delete(wrongType);
    inputFolder.Delete();
    await WidgetTestHost.DestroyAsync(widget);
}

async ValueTask<WidgetCapabilityAcknowledgement> WaitForRelease()
{
    await firstRelease.Task;
    return new(true);
}

static IEnumerable<ViewNode> Nodes(ViewNode node) => node.Children.SelectMany(Nodes).Prepend(node);

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

static async Task Until(Func<bool> test)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    while (!test()) await Task.Delay(10, timeout.Token);
}

async Task Press(string id)
{
    var view = widget.RenderSnapshot("player.test", widget.Revision + 1);
    var accepted = await widget.OnControllerInputAsync(new(ControllerButton.A, ControllerEventPhase.Pressed,
        ControllerInputContext.OpenWidget, id, SnapshotSequence: view.Sequence, ActiveInputScopeId: view.ActiveInputScopeId));
    if (widget.IsActive) Check(accepted, "Input not admitted for " + id);
    await WidgetTestHost.WaitForActionsAsync(widget);
}

async ValueTask Act(string action, string source, string? value = null)
{
    if (source != "location")
    {
        await widget.OnActionAsync(new WidgetActionEvent(action, source) { CommittedText = value });
        return;
    }
    var view = widget.RenderSnapshot("player.test", widget.Revision + 1);
    WidgetTestHost.EnterText(widget, view, source, value!);
    await WidgetTestHost.WaitForActionsAsync(widget);
}

async ValueTask TryLocal(string path)
{
    await Act("open", "location", path);
    await Until(() => !Nodes(Snapshot().Root).Any(n => n.Id == "file" && n.IsBusy == true));
}

async ValueTask Sources()
{
    await Press("open");
    Check(Snapshot().Root.Kind == ViewNodeKind.ModalLayer, "Expected host-owned source modal");
}

ViewSnapshot Snapshot()
{
    ViewSnapshot snapshot;
    try { snapshot = widget.Render().CreateSnapshot("player.test", 1); }
    catch (ProtocolValidationException ex) { throw new InvalidOperationException(string.Join(", ", ex.Errors), ex); }
    var errors = WinUiPresentationContract.Validate(snapshot);
    Check(errors.Count == 0, string.Join(", ", errors.Select(e => e.Message)));
    return SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
}

MediaPlayerDefinition Inspect()
{
    var snapshot = Snapshot();
    var primary = Nodes(snapshot.Root).Single(n => n.MediaPlayer != null).MediaPlayer!;
    var expectedVersion = Nodes(snapshot.Root).Any(n=>n.PlaybackBinding?.Role == NativeMediaRole.AudioEnvelope)
        ? ProtocolConstants.AudioEnvelopeVersion : ProtocolConstants.MediaLibraryVersion;
    Check(primary.Presentation == MediaPlayerPresentation.Persistent && snapshot.ProtocolVersion == expectedVersion, "Persistent player");
    Check(Nodes(snapshot.PinnedLayouts.Single().Root!).Single(n => n.MediaPlayer != null).MediaPlayer == primary,
        "The pin shares the same declaration");
    return primary;
}
