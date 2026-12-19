using WidgetRail.Samples.MediaPlayer;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

var styles = Path.Combine(AppContext.BaseDirectory, "styles");
var theme = WrssThemeCompiler.Compile(WrssPackageLoader.LoadFile(Path.Combine(styles, "default.wrss"), styles));
Check(theme.IsValid, string.Join("; ", theme.Diagnostics));
var widget = WidgetTestHost.Attach(new PlayerWidget(), new WidgetTestHostServicesBuilder().Build());
await WidgetTestHost.InitializeAsync(widget);
await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
var sample = Path.GetTempFileName();
try
{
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
    var first = Inspect();
    Check(first.Source.Kind == MediaPlayerSourceKind.PackageAsset && !first.Options.AutoPlay, "No autoplay");
    await Act("demo.audio", "audio");
    var audio = Inspect();
    var demo = Snapshot();
    Check(demo.Root.Children.Single(n => n.MediaPlayer != null).MediaChrome?.Layout == MediaControlLayout.None &&
        demo.PinnedLayouts.Single().Root!.Children.Single(n => n.MediaPlayer != null).MediaChrome?.Layout == MediaControlLayout.Compact,
        "Custom audio and compact pin");
    Check(audio.SystemTitle == "Morning light" && demo.Root.Children.SelectMany(n => n.Children).Count(n => n.PlaybackBinding != null) == 6,
        "Native audio controls");
    Check(audio.Source.Location!.EndsWith("demo.wav") && audio.Revision > first.Revision, "Music sample");
    foreach (var bad in new[] { "http://example.test/song", "file:///c:/x", "https://localhost/test", "https://host:8000/song",
        "https://name:secret@example.test/x", "https://example.test/test?private=value", @"\\server\share\song" })
    {
        await Act("open", "location", bad);
        Check(Inspect() == audio && !System.Text.Encoding.UTF8.GetString(SnapshotJson.Serialize(Snapshot())).Contains(bad),
            "An invalid input leaked or replaced the source.");
    }
    await Act("open", "location", '"' + sample + '"');
    Check(Inspect().Source == MediaPlayerSource.LocalFile(sample), "Quoted local path");
    const string file = "https://example.org/music/song.mp3";
    await Act("open", "location", file);
    var stream = Inspect();
    Check(stream.Source == MediaPlayerSource.PublicFile(file), "Remote source stays on checked transport");
    await Act("open", "location", file);
    Check(Inspect().Revision > stream.Revision, "Reopening an occurrence issues a new revision");
    const string dash = "https://example.org/test.mpd";
    await Act("open", "location", dash);
    var adaptive = Inspect();
    Check(adaptive.Source == MediaPlayerSource.PublicDash(dash), "DASH source");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await Act("stop", "stop");
    Check(Inspect() == adaptive, "Retired input cannot stop playback");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    await Act("stop", "stop");
    Check(Snapshot().PinnedLayouts.Count == 0 && Snapshot().Root.Children.All(n => n.MediaPlayer == null),
        "Stop retires all playback declarations");
    await Act("demo.video", "video");
    Check(Inspect().Revision > adaptive.Revision, "New session after stop");
    Console.WriteLine("PASS theme, demo audio and video, local paths, public files, DASH, privacy, occurrence, pin, lifecycle and stop.");
}
finally
{
    File.Delete(sample);
    await WidgetTestHost.DestroyAsync(widget);
}

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}
ValueTask Act(string action, string source, string? value = null) =>
    widget.OnActionAsync(new WidgetActionEvent(action, source) { CommittedText = value });
ViewSnapshot Snapshot()
{
    ViewSnapshot snapshot;
    try { snapshot = widget.Render().CreateSnapshot("player.test", 1); }
    catch (ProtocolValidationException ex) { throw new InvalidOperationException(string.Join(", ", ex.Errors), ex); }
    var errors = ViewSnapshotValidator.Validate(snapshot);
    Check(errors.Count == 0, string.Join(", ", errors.Select(e => e.Message)));
    return snapshot;
}
MediaPlayerDefinition Inspect()
{
    var snapshot = Snapshot();
    var primary = snapshot.Root.Children.Single(n => n.MediaPlayer != null).MediaPlayer!;
    Check(primary.Presentation == MediaPlayerPresentation.Persistent && snapshot.ProtocolVersion == 158, "Persistent player");
    Check(snapshot.PinnedLayouts.Single().Root!.Children.Single(n => n.MediaPlayer != null).MediaPlayer == primary,
        "The pin shares the same declaration");
    return primary;
}
