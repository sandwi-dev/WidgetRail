using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetProtocol;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task VerifyRailVariantsAsync(string id, string path, NativePlaybackOwner.Track first,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        var entry = catalogItems.Single(item => item.Id == id);
        var original = dock;
        WidgetCatalogItemContent? Tile() => statusTiles.FirstOrDefault(tile => tile.IsLoaded && tile.Descriptor?.Id == id);
        string Name() => Tray.ContainerFromItem(entry) is { } item
            ? Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item) : "";
        NativePlaybackOwner.Track? Current() => nativePlayback?.ValidationTrack(id);
        async Task Motion(string stage, bool wide, string title, bool cover)
        {
            bool Bound() => activeWidget == "settings" && !switching && visible &&
                Current() is { Analyzing: true, VisiblePeakBands: 0 } track && Tile() is { } tile &&
                (tile.ActualWidth > 100) == wide && tile.RailSignalTrack == track &&
                Validation.WidgetStylesValidationPage.PanelChildren(tile).OfType<WidgetDrawing>()
                    .Any(view => view.IsLoaded && view.ObservesForTest(track));
            try
            {
                await wait(stage + "-binding", Bound);
                await wait(stage + "-identity", () => Name().Contains(title) &&
                    Tile() is { } tile && (wide ? tile.CoverForValidation != null : tile.LivePresenter?.HasCoverForValidation) == cover);
            }
            finally
            {
                var t = Tile();
                log($"{stage} widget={activeWidget} switching={switching} width={t?.ActualWidth} " +
                    $"track={t?.RailSignalTrack?.Definition.Revision} analyzing={Current()?.Analyzing} peaks={Current()?.VisiblePeakBands} " +
                    $"cover={t?.CoverForValidation != null} spoken={Name()}");
                if (t != null) await CaptureSettingsListAsync(t, path + "." + stage + ".png");
            }
            var observed = Current()!;
            var frames = observed.SignalFrames;
            long change = await ObserveMotionAsync(Tile()!, Stopwatch.StartNew());
            if (change < 0) throw new InvalidOperationException("No visible motion in " + stage);
            await wait(stage + "-frames", () => Current() == observed && observed.SignalFrames >= frames + 6);
            log($"{stage} motion={change}ms samples={observed.SignalFrames-frames}");
        }
        async Task Skip(string direction)
        {
            var prior = Current()!;
            var run = owner!.Session.GetState(id)?.LastGood?.Authority;
            bool SameRun() => visible && run != null && owner.Session.GetState(id)?.LastGood?.Authority is { } now &&
                now.WorkerRun == run.WorkerRun && now.SessionGeneration == run.SessionGeneration;
            var action = DesktopCommands(entry, SameRun).Single(command => command.Id == direction).Invoke!;
            var result = await action();
            if (!result.Handled) throw new InvalidOperationException(direction + ": " + result.Reason);
            await wait(direction, () => Current() is { Ready:true } current && current != prior &&
                current.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
            Current()!.Player!.IsMuted = true;
        }
        first.Player!.Play();
        await SelectAsync("settings", true);
        await wait("settings", () => activeWidget == "settings" && !switching);
        try
        {
            foreach (string width in new[] { "Compact", "Wide" })
            {
                bool wide = width == "Wide";
                await ChangeDockAsync(original.WithIconWidth(id, width), id);
                await Motion(width, wide, "After the Rain", true);
                var track = Current()!;
                if (Environment.GetCommandLineArgs().Contains("--native-rail-buffer"))
                    await VerifyBufferingAsync(track, width, wait, log);
                track.Player!.Pause();
                await wait(width + "-paused", () => !track.UpdatingSignals && Name().Contains("Paused"));
                track.Player.Play();
                await wait(width + "-resumed", () => track.UpdatingSignals && Name().Contains("After the Rain"));
                await Skip("next");
                await Motion(width + "-next", wide, "Where the River", false);
                await Skip("previous");
                await Motion(width + "-previous", wide, "After the Rain", true);
                ImmediateHideRequested?.Invoke();
                await wait(width + "-hidden", () => !visible && Current() is { UpdatingSignals: false, Analyzing: false });
                ((MainWindow)App.Window!).ShowOverlay();
                await Motion(width + "-return", wide, "After the Rain", true);
            }
        }
        finally
        {
            await ChangeDockAsync(original, id);
        }
        await SelectAsync(id, true);
        await wait("back-to-player", () => !switching && Current()?.Mounted == surface?.PlayerControlForValidation("music.main"));
    }

    // Hold PCM samples after actual playback starts. Observe Windows' state
    // and the existing rail subscription without faking a worker state change.
    private static async Task VerifyBufferingAsync(NativePlaybackOwner.Track track, string width,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        var player = track.Player!;
        player.IsMuted = true;
        var pcm = AudioEncodingProperties.CreatePcm(48000, 1, 16);
        var stream = new MediaStreamSource(new AudioStreamDescriptor(pcm))
        {
            BufferTime = TimeSpan.FromMilliseconds(500), CanSeek = false
        };
        var block = new byte[4800];
        for (int i = 0; i < block.Length; i += 2)
            BitConverter.TryWriteBytes(block.AsSpan(i), (short)(4096 * Math.Sin(Math.PI * i / 100)));
        int count = 0;
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = player.PlaybackSession;
        var began = Stopwatch.StartNew();
        var transitions = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Observe(MediaPlaybackSession sender, object args) =>
            transitions.Enqueue($"{began.ElapsedMilliseconds}:{sender.PlaybackState}");
        stream.SampleRequested += async (_, args) =>
        {
            var request = args.Request;
            var deferral = request.GetDeferral();
            try
            {
                int index = Interlocked.Increment(ref count) - 1;
                if (index >= 60 && !resume.Task.IsCompleted)
                    await resume.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var sample = MediaStreamSample.CreateFromBuffer(block.AsBuffer(), TimeSpan.FromMilliseconds(index * 50d));
                sample.Duration = TimeSpan.FromMilliseconds(50);
                request.Sample = sample;
            }
            catch (Exception e) { transitions.Enqueue(e.GetType().Name); }
            finally { deferral.Complete(); }
        };
        session.PlaybackStateChanged += Observe;
        try
        {
            player.Source = MediaSource.CreateFromMediaStreamSource(stream);
            player.Play();
            await wait(width + "-pcm-playing", () => session.PlaybackState == MediaPlaybackState.Playing &&
                session.Position.TotalMilliseconds > 250 && track.UpdatingSignals);
            await wait(width + "-buffering", () => session.PlaybackState == MediaPlaybackState.Buffering &&
                !track.UpdatingSignals && Volatile.Read(ref count) > 60);
            var frames = track.SignalFrames;
            await Task.Delay(750);
            if (session.PlaybackState != MediaPlaybackState.Buffering || track.UpdatingSignals || track.SignalFrames != frames)
                throw new InvalidOperationException("Audio signals advanced during a sustained underrun");
            resume.TrySetResult();
            await wait(width + "-pcm-resumed", () => session.PlaybackState == MediaPlaybackState.Playing &&
                track.UpdatingSignals && track.SignalFrames >= frames + 4);
        }
        finally
        {
            resume.TrySetResult();
            session.PlaybackStateChanged -= Observe;
            log($"{width} samples={count} states={string.Join(",", transitions)}");
        }
    }

    private async Task VerifyScrubberAsync(string id, string path, NativePlaybackOwner.Track track,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        var decoder = track.Player!;
        var session = decoder.PlaybackSession;
        decoder.Pause();
        bool local = track.Definition.Source.Kind == MediaPlayerSourceKind.LocalFile;
        if (local == Environment.GetCommandLineArgs().Contains("--expect-stream"))
            throw new InvalidOperationException("Expected the other playback path");
        WidgetSlider? Seek() => surface?.PlayerControlForValidation("main.seek") as WidgetSlider;
        WidgetDrawing? Side(string name) => surface?.PlayerControlForValidation("main." + name) as WidgetDrawing;
        bool Joined() => Seek()?.TrackRange() is { } range && Side("played") is { } left && Side("rest") is { } right &&
            left.Bounds.Width > 0 && right.Bounds.Width > 0 &&
            Math.Abs(left.Bounds.Right - range.Position) < .01 && Math.Abs(right.Bounds.Left - range.Position) < .01;
        await wait("seekable", () => MainFocusEnabled && Seek() is { IsEnabled: true } && session.CanSeek &&
            session.PlaybackState == MediaPlaybackState.Paused && (!local || track.Contours != null));
        await wait("duration", () => session.NaturalDuration > TimeSpan.Zero);
        session.Position = session.NaturalDuration / 4;
        await wait("position", () => Seek() is { Value: > 20 and < 30 } && Joined());
        var seek = Seek()!;
        var analyses = track.AnalysisAttempts;
        var contours = track.Contours;
        if (local != (contours != null) || local && !(Side("played")!.ShowsEnvelope(contours) && Side("rest")!.ShowsEnvelope(contours)))
            throw new InvalidOperationException("Wrong contour source");
        await SaveGalleryImageAsync(path + ".paused");
        if (surface?.PlayerControlForValidation("player.panel") is not ScrollViewer panel)
            throw new InvalidOperationException("Missing player column");
        log($"column viewport={panel.ViewportHeight:F1} content={panel.ExtentHeight:F1} scroll={panel.ScrollableHeight:F1}");
        if (panel.ScrollableHeight > 1 && Appearance.TextScale == 1 &&
            surface is { ActualHeight: >= 696, ActualWidth: >= 920 })
            throw new InvalidOperationException("Default player size clips the last action row");
        double held = -1;
        await Validation.NativeContextProbeInput.HoldSliderDragAsync(seek, async () =>
        {
            await Task.Delay(300);
            held = seek.Value;
            if (held is < 54 or > 90 || !Joined())
                throw new InvalidOperationException($"Drag did not move both clips: {held}");
        }, async () =>
        {
            await wait("release", () => Math.Abs(session.Position.TotalSeconds / session.NaturalDuration.TotalSeconds * 100 - held) < 1);
            if (Math.Abs(seek.Value-held) > 1 || !Joined()) throw new InvalidOperationException("Seek snapped back");
        });
        log($"dragged={held:F1}% position={session.Position.TotalSeconds:F2} source={track.Definition.Source.Kind}");
        var saved = savedAppearance;
        try
        {
            foreach (string mode in new[] { "reduced", "contrast", "restored" })
            {
                savedAppearance = mode switch
                {
                    "reduced" => saved with { Motion = WidgetRail.PlatformSettings.MotionPreference.Reduced },
                    "contrast" => saved with { Contrast = WidgetRail.PlatformSettings.ContrastPreference.High },
                    _ => saved
                };
                ApplyEffectiveAppearance();
                await wait("appearance-" + mode, () => Seek() is { IsEnabled:true } slider &&
                    (mode == "restored" ? Joined() : slider.TrackRange() == null));
                await SaveGalleryImageAsync(path + "." + mode);
                if (session.PlaybackState != MediaPlaybackState.Paused || track.Player != decoder ||
                    nativePlayback?.ValidationTrack(id) != track || track.Contours != contours ||
                    track.AnalysisAttempts != analyses || Math.Abs(Seek()!.Value - held) > 1)
                    throw new InvalidOperationException($"Lost paused playback or reanalyzed on {mode}");
            }
        }
        finally { savedAppearance = saved; ApplyEffectiveAppearance(); }
        log($"analyses={analyses} transfer={track.TransferredForValidation}");
    }

    // Compare initial and repeated reveals with and without a second signal
    // consumer. Sampling the actual drawing must not create demand itself.
    private async Task VerifySignalRevealsAsync(string path, string id, NativePlaybackOwner.Track track,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        var decoder = track.Player!;
        var session = decoder.PlaybackSession;
        var streaming = track.Definition.Source.Kind is MediaPlayerSourceKind.WebUrl or MediaPlayerSourceKind.StreamReference;
        var requireStream = Environment.GetCommandLineArgs().Contains("--expect-stream");
        if (requireStream != streaming) throw new InvalidOperationException("Unexpected media source type");
        log($"source={track.Definition.Source.Kind} streaming={streaming}");
        decoder.Play();
        await wait("analysis-running", () => track.SignalFrames >= 5 && session.PlaybackState == MediaPlaybackState.Playing);
        if (!streaming)
            await wait("local-analysis", () => track.Contours != null && track.VisiblePeakBands > 0);
        else if (track.AnalysisAttempts != 0) throw new InvalidOperationException("Stream requested whole-file analysis");
        if (session.CanSeek && session.NaturalDuration.TotalSeconds > 45)
        {
            session.Position = TimeSpan.FromSeconds(24);
            await wait("mid-song", () => session.Position.TotalSeconds >= 23);
        }
        else throw new InvalidOperationException("Need seekable test media");
        await Task.Delay(350);
        await SaveGalleryImageAsync(path + ".player");

        foreach (bool withPin in new[] { false, true })
        {
            if (withPin)
            {
                await PinAsync(id,"music.compact");
                await wait("pin-playing", () => pinned?.LayoutId == "music.compact" && pinned.IsCurrent &&
                    track.ViewCount == 2 && track.UpdatingSignals);
            }
            ImmediateHideRequested?.Invoke();
            await wait("initial-demand-" + withPin, () => !visible && track.Analyzing == withPin &&
                track.UpdatingSignals == withPin && track.VisiblePeakBands == (withPin ? 2 : 0) &&
                (!withPin || track.Mounted?.PinViewport == true));
            using var strip = CreateDesktopStrip(1520, _ => { }, availableHeight:920);
            using var peer = new PinnedWidgetWindow("Audio delivery validation");
            peer.Place(new(64,120,1900,240));
            peer.SetContent(strip.Panel);
            peer.Show();
            for (int pass = 1; pass <= 3; ++pass)
            {
                var before = track.SignalFrames;
                var gaps = track.SignalGaps;
                long qpc = Stopwatch.GetTimestamp();
                var started = Stopwatch.StartNew();
                long mounted = -1, bound = -1, demand = -1;
                var first = -1L;
                var firstHeight = double.NaN;
                var firstOpacity = double.NaN;
                double? fallbackHeight = null;
                double? fallbackOpacity = null;
                int observed = 0;
                var last = 0L;
                double min = 2, max = 0;
                WidgetDrawing? drawing = null;
                void Measure(object? sender, object args)
                {
                    if (demand < 0 && track.Analyzing) demand = started.ElapsedMilliseconds;
                    if (drawing == null || !drawing.IsLoaded)
                        drawing = Validation.WidgetStylesValidationPage.PanelChildren(strip.Panel)
                            .OfType<WidgetDrawing>().FirstOrDefault(w => w.IsLoaded && w.IsBassDrawing);
                    if (drawing == null) return;
                    if (mounted < 0) mounted = started.ElapsedMilliseconds;
                    if (!drawing.ObservesForTest(track)) return;
                    if (bound < 0) bound = started.ElapsedMilliseconds;
                    var sample = drawing.BassForTest();
                    if (sample.Tick == 0)
                    {
                        fallbackHeight ??= sample.Height;
                        fallbackOpacity ??= sample.Opacity;
                        return;
                    }
                    if (last == sample.Tick) return;
                    last = sample.Tick;
                    ++observed;
                    if (first < 0)
                    {
                        first = started.ElapsedMilliseconds;
                        firstHeight = sample.Height;
                        firstOpacity = sample.Opacity;
                    }
                    min = Math.Min(min, sample.Height);
                    max = Math.Max(max, sample.Height);
                }
                CompositionTarget.Rendering += Measure;
                strip.SetShown(true);
                try
                {
                    var moving = ObserveMotionAsync(strip.Panel, started);
                    await wait("strip-samples", () => observed >= 10 || started.ElapsedMilliseconds > 4500);
                    long motion = await moving;
                    log($"clock={qpc} frequency={Stopwatch.Frequency} mounted={mounted}ms bound={bound}ms demand={demand}ms");
                    log($"pin={withPin} pass={pass} motion={motion}ms first={first}ms " +
                        $"scale={fallbackHeight:F3}->{firstHeight:F3} opacity={fallbackOpacity:F3}->{firstOpacity:F3} " +
                        $"range={min:F3}-{max:F3} samples={observed} frames={track.SignalFrames-before} gaps={track.SignalGaps-gaps}");
                    if (motion is < 0 or > 750 || observed < 10 || first < 0 || session.PlaybackState != MediaPlaybackState.Playing ||
                        track.Player != decoder || MediaPlayerView.ResidentPlayers != 1)
                        throw new InvalidOperationException("Late or absent dock motion, missing signals or interrupted playback");
                    if (fallbackHeight is { } scale && fallbackOpacity is { } opacity &&
                        (Math.Abs(firstHeight - scale) > .02 || Math.Abs(firstOpacity - opacity) > .02))
                        throw new InvalidOperationException("First audio sample jumped away from the visible fallback");
                    if (max - min < .001) throw new InvalidOperationException("Signal never affected the drawing");
                    if (pass == 1) await CaptureSettingsListAsync(strip.Panel, path + ".strip-" + withPin + ".png");
                }
                finally
                {
                    CompositionTarget.Rendering -= Measure;
                    strip.SetShown(false);
                }
                await wait("release-strip", () => track.Analyzing == withPin && track.UpdatingSignals == withPin &&
                    (drawing == null || !drawing.ObservesForTest(track)));
                await Task.Delay(160);
            }
            ((MainWindow)App.Window!).ShowOverlay();
            await wait("return-to-overlay", () => visible && foreground && !switching);
            if (withPin) await UnpinAsync(save:false);
            await wait("single-player", () => MainFocusEnabled && track.ViewCount == 1 && track.Player == decoder);
        }
        decoder.Pause();
        await wait("paused", () => session.PlaybackState == MediaPlaybackState.Paused && !track.UpdatingSignals);
        log($"analysis attempts={track.AnalysisAttempts} transfer={track.TransferredForValidation} duration={session.NaturalDuration.TotalSeconds:F2}");
    }
}
