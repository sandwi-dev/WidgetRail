using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using Windows.Media.Playback;
using Windows.Media.Control;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private static async Task<long> ObserveMotionAsync(DependencyObject root, Stopwatch reveal)
    {
        static Presentation.WidgetDrawing? Drawing(DependencyObject parent)
        {
            if (parent is Presentation.WidgetDrawing { IsLoaded:true, ActualWidth:>0, ActualHeight:>0 } item)
                return item;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
                if (Drawing(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
            return null;
        }
        byte[]? baseline = null;
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        while (reveal.ElapsedMilliseconds < 4000)
        {
            if (Drawing(root) is { } wave)
            {
                await bitmap.RenderAsync(wave);
                var frame = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions
                    .ToArray(await bitmap.GetPixelsAsync());
                if (baseline != null && frame.Length == baseline.Length && !frame.SequenceEqual(baseline))
                    return reveal.ElapsedMilliseconds;
                if (frame.Any(pixel => pixel != 0)) baseline = frame;
            }
            await Task.Delay(20);
        }
        return -1;
    }

    private async Task PrepareNativeReadableValidationAsync(string path)
    {
        if (!Environment.GetCommandLineArgs().Contains("--native-readable")) return;
        var store = new PlatformSettingsStore(new(ControllerTestProfile(path)));
        if (startup != null) await startup;
        var displays = Microsoft.UI.Windowing.DisplayArea.FindAll();
        var target = displays[0];
        for (int i = 1; i < displays.Count; i++)
            if (displays[i].OuterBounds.Width < target.OuterBounds.Width) target = displays[i];
        App.Window!.AppWindow.MoveAndResize(target.OuterBounds);
        await store.UpdateAsync(doc => doc with { Appearance = AppearanceSettings.Default with
        {
            Contrast = ContrastPreference.High, Motion = MotionPreference.Reduced,
            TextScale = 1.5, BoldText = true, RailAtTop = true
        } });
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(50);
            if (Appearance is { Contrast: ContrastPreference.High, Motion: MotionPreference.Reduced,
                TextScale: 1.5, RailAtTop: true } && App.Window.AppWindow.Position.X == target.OuterBounds.X)
            {
                File.AppendAllText(path, $"Readable {ActualWidth}x{ActualHeight} scale={XamlRoot.RasterizationScale} text=1.5 high reduced top\n");
                return;
            }
        }
        throw new TimeoutException("Readable appearance or target display");
    }

    private static async Task CheckFixtureCoverAsync(string stage, FrameworkElement region, string path, Action<string> log)
    {
        // The offline fixture uses a single, solid #17D79D image for both tracks.
        // Check rendered pixels, not just handles or the presence of an Image.
        for (int attempt = 0; attempt < 25; ++attempt)
        {
            await Task.Delay(100);
            if (!region.IsLoaded || region.ActualWidth == 0 || region.ActualHeight == 0) continue;
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(region);
            var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions
                .ToArray(await bitmap.GetPixelsAsync());
            int matching = 0;
            for (int i=0; i<pixels.Length; i+=4)
                if (Math.Abs(pixels[i]-157)<4 && Math.Abs(pixels[i+1]-215)<4 &&
                    Math.Abs(pixels[i+2]-23)<4 && pixels[i+3]==255) ++matching;
            if (matching < 256) continue;
            log($"cover-{stage}-{matching}");
            return;
        }
        await CaptureSettingsListAsync(region,path+"."+stage+".png");
        throw new InvalidOperationException("No decoded cover on " + stage);
    }

    // Only for a synthetic isolated queue. Exercise actual native controls and
    // confirm each worker acknowledgement in both the panel and main snapshot.
    private async Task CheckMusicDockActionsAsync(Presentation.WidgetViewPresenter view, MediaPlayer decoder,
        Func<string, Func<bool>, Task> wait)
    {
        const string prefix = "music.compact.";
        var clock = decoder.PlaybackSession;
        bool CurrentPanel() => !visible && desktopPanel?.Presenter == view && view.CurrentBinding?.IsCurrent == true &&
            nativePlayback?.ValidationTrack("widgetrail.samples.music-library")?.Player == decoder &&
            MediaPlayerView.ResidentPlayers == 1;
        static ViewNode? Find(ViewNode node, string id)
        {
            if (node.Id == id) return node;
            foreach (var child in node.Children)
                if (Find(child, id) is { } found) return found;
            return null;
        }
        Control? Part(string id) => view.PlayerControlForValidation(prefix + id);
        async Task Hit(string id)
        {
            await wait("panel-ready-" + id, () => CurrentPanel() && Part(id) is Button { IsEnabled:true, IsLoaded:true });
            ((IInvokeProvider)new ButtonAutomationPeer((Button)Part(id)!).GetPattern(PatternInterface.Invoke)).Invoke();
        }
        async Task Toggle(string id, string main, bool selected, WidgetGlyph? glyph = null)
        {
            bool Matches(ViewNode? node) => node != null && (node.IsSelected == true) == selected &&
                (glyph == null || node.Glyph == glyph);
            await Hit(id);
            await wait($"panel-{id}-{selected}-{glyph}", () =>
                CurrentPanel() && view.CurrentBinding is { } current &&
                Matches(Find(current.View.Root, prefix + id)) && Matches(Find(current.Frame.Snapshot.Root, main)));
        }
        async Task SetValue(string id, double target)
        {
            await wait("panel-slider-" + id, () => CurrentPanel() && Part(id) is Slider { IsEnabled:true });
            var slider = (Slider)Part(id)!;
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(slider);
            ((IRangeValueProvider)peer.GetPattern(PatternInterface.RangeValue)).SetValue(target);
            await wait($"panel-{id}-{target}", () => CurrentPanel() &&
                Part(id) is Slider current && Math.Abs(current.Value - target) < .6 &&
                Math.Abs((id == "gain" ? decoder.Volume : clock.Position.TotalSeconds / clock.NaturalDuration.TotalSeconds) * 100 - target) < .6);
        }
        if (clock.PlaybackState != MediaPlaybackState.Paused || !decoder.IsMuted)
            throw new InvalidOperationException("Dock actions require a paused, muted fixture.");
        var starred = Find(view.CurrentBinding!.View.Root, prefix + "star")?.IsSelected == true;
        await Toggle("star", "heart", !starred);
        await Toggle("star", "heart", starred);
        await Toggle("shuffle", "main.shuffle", true);
        await Toggle("shuffle", "main.shuffle", false);
        await Toggle("repeat", "main.repeat", true, WidgetGlyph.Repeat);
        await Toggle("repeat", "main.repeat", true, WidgetGlyph.RepeatOne);
        await Toggle("repeat", "main.repeat", false, WidgetGlyph.Repeat);
        await Hit("play");
        await wait("panel-play", () => CurrentPanel() && decoder.IsMuted && clock.PlaybackState == MediaPlaybackState.Playing);
        await Hit("play");
        await wait("panel-pause", () => CurrentPanel() && decoder.IsMuted && clock.PlaybackState == MediaPlaybackState.Paused);
        await SetValue("seek", 40);
        // Changing the player's gain clears mute by design. Only do this while
        // paused and restore mute before any further playback, even on failure.
        try
        {
            await SetValue("gain", 20);
            if (!decoder.IsMuted) await Hit("mute");
            await wait("panel-muted", () => CurrentPanel() && decoder.IsMuted && clock.PlaybackState == MediaPlaybackState.Paused);
        }
        finally { decoder.IsMuted = true; }
    }

    // Dedicated isolated fixture with three short local recordings. Exercise
    // the worker, hidden bridge refresh and native owner without a UI poller.
    internal void EnableNativeQueueValidation(string path)
    {
        Loaded += async (_, _) =>
        {
            const string id = "widgetrail.samples.music-library";
            var timer = Stopwatch.StartNew();
            NativePlaybackOwner.Track? Current() => nativePlayback?.ValidationTrack(id);
            void Log(string state)
            {
                using var process = Process.GetCurrentProcess();
                File.AppendAllText(path, $"{timer.ElapsedMilliseconds} {state} visible={visible} resident={MediaPlayerView.ResidentPlayers} " +
                    $"revision={Current()?.Definition.Revision} state={Current()?.Player?.PlaybackSession.PlaybackState} private={process.PrivateMemorySize64}\n");
            }
            async Task Wait(string stage, Func<bool> ready)
            {
                var until = timer.Elapsed + TimeSpan.FromSeconds(stage == "playing" &&
                    Environment.GetCommandLineArgs().Contains("--native-demand-stream") ? 85 : 18);
                while (!ready())
                {
                    if (timer.Elapsed > until) throw new TimeoutException(stage);
                    await Task.Delay(50);
                }
                Log(stage);
            }
            async Task HideOnPeer(PinnedWidgetWindow peer)
            {
                // Transfer focus while the fixture is still foreground. Hiding
                // first can return it to an unrelated application.
                peer.Activate();
                await Wait("desktop-peer", () => PinnedNativeForeground() == peer.Handle);
                if (visible) ((MainWindow)App.Window!).HideOnDesktopPeerForValidation();
                await Wait("hidden-pin", () => !visible && !App.Window!.AppWindow.IsVisible &&
                    PinnedNativeForeground() == peer.Handle);
            }
            var verifyCovers = Environment.GetCommandLineArgs().Contains("--native-cover-pixels");
            Task CheckCover(string stage, FrameworkElement region) => CheckFixtureCoverAsync(stage, region, path, Log);
            async Task Stable(string name, Func<FrameworkElement?> find, Func<Task> exercise)
            {
                var control=find() ?? throw new InvalidOperationException("Missing "+name);
                var anchor=control.TransformToVisual(null).TransformPoint(default);
                double dx=0, dy=0;
                int frames=0, missing=0;
                void Measure(object? sender, object args)
                {
                    if (find() is not { IsLoaded:true, ActualWidth:>0 } button) { missing++; return; }
                    var point=button.TransformToVisual(null).TransformPoint(default);
                    dx=Math.Max(dx,Math.Abs(point.X-anchor.X));
                    dy=Math.Max(dy,Math.Abs(point.Y-anchor.Y));
                    frames++;
                }
                CompositionTarget.Rendering += Measure;
                try { await exercise(); await Task.Delay(160); }
                finally { CompositionTarget.Rendering -= Measure; }
                Log($"{name} frames={frames} missing={missing} shift={dx:F2},{dy:F2}");
                if (frames==0 || missing!=0 || dx>1 || dy>1)
                    throw new InvalidOperationException("Unstable transport "+name);
            }

            async Task CurrentSongMenu(string option)
            {
                await Click("current.more");
                string Focused() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject item
                    ? AutomationProperties.GetAutomationId(item) : "";
                const string prefix = "Widget.current.more.Option.";
                await Wait("menu-open",()=>surface!.HasTransientControl && Focused().StartsWith(prefix,StringComparison.Ordinal));
                if (option != "dismiss")
                {
                    var first = Focused();
                    while (!Focused().StartsWith(prefix+option+".",StringComparison.Ordinal))
                    {
                        var before = Focused();
                        surface!.MoveFocus(FocusNavigationDirection.Down, false);
                        await Wait("menu-down",()=>Focused()!=before);
                        if (Focused()==first || !Focused().StartsWith(prefix,StringComparison.Ordinal))
                            throw new InvalidOperationException("Missing player option " + option);
                    }
                }
                var button = option == "dismiss" ? ControllerButton.B : ControllerButton.A;
                await RouteButtonAsync(button,ControllerEventPhase.Pressed);
                await RouteButtonAsync(button,ControllerEventPhase.Released);
                await Wait("menu-"+option,()=>!surface!.HasTransientControl);
            }

            async Task Click(string element)
            {
                await Wait("focus-" + element, () => activeWidget == id && MainFocusEnabled &&
                    surface?.PlayerControlForValidation(element) is { IsEnabled: true, IsLoaded: true });
                var target = surface!.PlayerControlForValidation(element)!;
                if (!target.Focus(FocusState.Keyboard)) throw new InvalidOperationException(element);
                await Wait("ready-" + element, () => ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot),target));
                if (element == "tab.Library")
                    Log($"library-press startup={startupPresentationPending} interactive={MainFocusEnabled} current={surface.CurrentBinding?.IsCurrent} " +
                        $"entry={surface.CurrentBinding?.Frame.Authority.SnapshotSequence} focus={target.FocusState}");
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
            }

            try
            {
                if (Environment.GetCommandLineArgs().Contains("--native-signal-frames"))
                {
                    ControllerTestProfile(path);
                    await Click("continue");
                    await Wait("analyzing",()=>Current() is { Ready:true, UpdatingSignals:true, MaximumEnergy:>.001f });
                    var observed = Current()!;
                    var decoder = observed.Player!;
                    if (!decoder.IsMuted) throw new InvalidOperationException("Use the muted signal fixture");
                    async Task Sample(bool on)
                    {
                        await Wait(on?"visual-on":"visual-off",()=>observed.Analyzing==on &&
                            observed.UpdatingSignals==on && surface!.HasClosingModal==false);
                        await Task.Delay(800);
                        var intervals=new double[4000];
                        int frames=0;
                        long previous=0;
                        void Measure(object? sender,object args)
                        {
                            var current=Stopwatch.GetTimestamp();
                            if (previous!=0 && frames<intervals.Length)
                                intervals[frames++]=Stopwatch.GetElapsedTime(previous,current).TotalMilliseconds;
                            previous=current;
                        }
                        var start=observed.SignalFrames;
                        var memory=GC.GetAllocatedBytesForCurrentThread();
                        var position=decoder.PlaybackSession.Position;
                        CompositionTarget.Rendering+=Measure;
                        try { await Task.Delay(8000); }
                        finally { CompositionTarget.Rendering-=Measure; }
                        var bytes=GC.GetAllocatedBytesForCurrentThread()-memory;
                        int signals=observed.SignalFrames-start;
                        if (Current()!=observed || observed.Player!=decoder || frames<80 ||
                            decoder.PlaybackSession.Position-position < TimeSpan.FromSeconds(7) ||
                            (on ? signals<100 : signals!=0))
                            throw new InvalidOperationException($"Continuity: frames={frames}, signals={signals}");
                        Array.Sort(intervals,0,frames);
                        Log($"visual={on} frames={frames} medianMs={intervals[frames/2]:F2} p95Ms={intervals[frames*95/100]:F2} maxMs={intervals[frames-1]:F2} bytes={bytes} signals={signals} gaps={observed.SignalGaps}");
                    }
                    async Task Toggle()
                    {
                        await Click("settings");
                        await Click("source.visualize");
                        await Click("prefs.close");
                    }
                    await Sample(true);
                    await Toggle();
                    await Sample(false);
                    await Toggle();
                    await Sample(true);
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                // Untagged imports intentionally publish a generic system title.
                // Verify the widget's own title and actual local transport instead.
                static string? RecordingName(ViewNode parent)
                {
                    if (parent.Id=="song.name") return parent.Text;
                    foreach (var child in parent.Children)
                        if (RecordingName(child) is { } label) return label;
                    return null;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-saved-queue"))
                {
                    // Continue the 253-song --listening-fixture from its saved
                    // duplicate. Only the first three recordings have audio.
                    ControllerTestProfile(path);
                    await Click("continue");
                    bool Local(string title) => Current() is { Ready:true, Player:{ } decoder } t &&
                        t.Definition.Source.Kind == MediaPlayerSourceKind.LocalFile &&
                        owner!.Session.GetState(id)?.LastGood?.Snapshot.Root is { } snapshot && RecordingName(snapshot)==title &&
                        decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                        MediaPlayerView.ResidentPlayers == 1;
                    await Wait("offline-first",()=>Local("Song 0"));
                    await Click("tab.Now");
                    await Wait("queue-current",()=>surface?.PlayerControlForValidation("save.queue")!=null);
                    ImmediateHideRequested?.Invoke();
                    await Wait("hidden",()=>!visible && !App.Window!.AppWindow.IsVisible);
                    var entry=catalogItems.Single(item=>item.Id==id);
                    async Task Command(string action, string? label=null)
                    {
                        Func<Task<TrayActionResult>>? Resolve() => DesktopCommands(entry)
                            .FirstOrDefault(c=>c.Id==action && (label==null || c.Name==label))?.Invoke;
                        await Wait("offer-"+(label??action),()=>Resolve()!=null);
                        var invoke=Resolve()!;
                        if (!(await invoke()).Handled) throw new InvalidOperationException("Dock rejected "+action);
                    }
                    await Command("$native-playback","Pause");
                    await Wait("offline-paused",()=>Current()?.Player?.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                    await Command("$native-playback","Play");
                    await Wait("offline-resumed",()=>Local("Song 0"));
                    await Command("next");
                    await Wait("offline-next",()=>Local("Song 2"));
                    await Command("previous");
                    await Wait("offline-previous",()=>Local("Song 0"));
                    ((MainWindow)App.Window!).ShowOverlay();
                    await Wait("offline-restored",()=>MainFocusEnabled && Local("Song 0") && Current()?.Mounted==surface?.PlayerControlForValidation("music.main"));
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-envelope"))
                {
                    ControllerTestProfile(path);
                    // Observe this player's whole lifetime, like WindowsMediaNativeAdapter.
                    // A new manager acquired during Pause can retain the previous state.
                    var reopenObserver = Environment.GetCommandLineArgs().Contains("--native-pin-reopen") &&
                        Environment.GetCommandLineArgs().Contains("--native-player-system")
                        ? await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                        : null;
                    await Wait("resume",()=>surface?.PlayerControlForValidation("continue") is { IsLoaded:true });
                    await Click("continue");
                    await Wait("native-ready",()=>Current()?.Player is { } playback && Current()!.Ready);
                    var retainedTrack = Current()!;
                    var decoder = retainedTrack.Player!;
                    decoder.IsMuted = true;
                    if (Environment.GetCommandLineArgs().Contains("--mixed-cache-replay"))
                    {
                        await Wait("cached-archive", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                            decoder.PlaybackSession.Position > TimeSpan.FromMilliseconds(500));
                        if (retainedTrack.Definition.Source.Kind != MediaPlayerSourceKind.LocalFile ||
                            retainedTrack.Definition.Source.Location?.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) != true ||
                            RecordingName(owner!.Session.GetState(id)!.LastGood!.Snapshot.Root) != "DS_20216")
                            throw new InvalidOperationException("Online selection did not survive a cold offline restart");
                        decoder.Pause();
                        await Click("main.prev");
                        await Wait("cached-edition", () => Current() is { Ready:true } previous && previous != retainedTrack &&
                            previous.Definition.Source.Kind == MediaPlayerSourceKind.LocalFile &&
                            RecordingName(owner!.Session.GetState(id)!.LastGood!.Snapshot.Root) == "Silver (Live)" &&
                            MediaPlayerView.ResidentPlayers == 1);
                        await CurrentSongMenu("stop");
                        await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-mixed-import"))
                    {
                        // The imported WAV is followed by two positions for one
                        // cached song, then the live edition. Advance via MediaEnded.
                        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                        NativePlaybackOwner.Track? prior = null;
                        string? studio = null;
                        var shortFlac = Environment.GetCommandLineArgs().Contains("--native-subsecond-flac");
                        foreach (var (slot, name) in new[] { "First Light", "Silver", "Silver", "Silver (Live)" }.Index())
                        {
                            await Wait("mixed-" + slot, () => Current() is { Ready:true } next && next != prior &&
                                next.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                            var playing = Current()!;
                            var source = playing.Definition.Source;
                            var title = playing.Definition.SystemTitle;
                            if (title != (slot == 0 ? name : "Music Library") ||
                                owner!.Session.GetState(id)?.LastGood?.Snapshot.Root is not { } snapshot || RecordingName(snapshot) != name ||
                                source.Kind != MediaPlayerSourceKind.LocalFile || source.Location == null ||
                                !source.Location.EndsWith(slot == 0 ? ".wav" : ".flac", StringComparison.OrdinalIgnoreCase) ||
                                MediaPlayerView.ResidentPlayers != 1 || prior != null && playing.Definition.Revision <= prior.Definition.Revision)
                                throw new InvalidOperationException("Wrong recording, source or decoder at position " + slot);
                            if (slot == 1) studio = source.Location;
                            if (slot == 2 && source.Location != studio || slot == 3 && source.Location == studio)
                                throw new InvalidOperationException("Cached occurrence crossed editions");
                            playing.Player!.Volume = 0;
                            playing.Player.IsMuted = false;
                            var clock = playing.Player.PlaybackSession;
                            Log($"mixed-publication {slot} duration={clock.NaturalDuration.TotalSeconds} offset={clock.Position.TotalSeconds}");
                            // Windows reports zero duration for a valid subsecond FLAC.
                            // Check actual playback and explicitly require an empty timeline in that case.
                            var unreported = shortFlac && slot > 0 && clock.NaturalDuration == TimeSpan.Zero;
                            await PublishedPlayerAsync(manager, "mixed " + slot, title, expectUnknownDuration: unreported);
                            if (playing != Current()) throw new InvalidOperationException("Session publication missed playback");
                            prior = playing;
                            if (slot < 3 && clock.CanSeek && clock.NaturalDuration > TimeSpan.FromSeconds(3))
                                clock.Position = clock.NaturalDuration - TimeSpan.FromSeconds(1);
                        }
                        prior!.Player!.Pause();
                        await PublishedPlayerAsync(manager, "mixed pause", prior.Definition.SystemTitle, false,
                            expectUnknownDuration: shortFlac && prior.Player.PlaybackSession.NaturalDuration == TimeSpan.Zero);
                        if (Environment.GetCommandLineArgs().Contains("--mixed-archive"))
                        {
                            await Click("main.next");
                            await Wait("playing", () => Current() is { Ready: true } current && current != prior &&
                                current.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                            var remote = Current()!;
                            remote.Player!.Volume = 0;
                            remote.Player.IsMuted = false;
                            if (remote.Definition.Source is not { IsPublicMedia:true, Kind:MediaPlayerSourceKind.WebUrl } ||
                                owner!.Session.GetState(id)?.LastGood?.Snapshot.Root is not { } view ||
                                RecordingName(view) != "DS_20216" || MediaPlayerView.ResidentPlayers != 1)
                                throw new InvalidOperationException("Missing selected public stream on imported occurrence");
                            await PublishedPlayerAsync(manager, "remote", remote.Definition.SystemTitle!);
                            await Wait("remote-audio", () => remote.Player.PlaybackSession.Position.TotalSeconds > 1);
                            remote.Player.Pause();
                            await PublishedPlayerAsync(manager, "remote pause", remote.Definition.SystemTitle!, false);
                            await Click("main.prev");
                            await Wait("return-to-cache", () => Current() is { Ready:true } back &&
                                back.Definition.Source == prior.Definition.Source && MediaPlayerView.ResidentPlayers == 1);
                        }
                        await CurrentSongMenu("stop");
                        await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        await PublishedPlayerAsync(manager, "mixed stop", null);
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-rapid-pause"))
                    {
                        if (!Environment.GetCommandLineArgs().Contains("--native-player-system"))
                            throw new InvalidOperationException("Missing isolated Windows session marker");
                        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                        var failures = 0;
                        foreach (var delay in new[] { 0, 10, 25, 100, 0, 10, 25, 100, 0, 10, 25, 100 })
                        {
                            if (Current() == null)
                            {
                                await Click("continue");
                                await Wait("restarted", () => Current() is { Ready: true, Player: not null });
                            }
                            var active = Current()!;
                            var native = active.Player!;
                            native.Volume = 0;
                            native.IsMuted = false;
                            native.Play();
                            var title = active.Definition.SystemTitle ?? throw new InvalidOperationException("Missing session title");
                            await PublishedPlayerAsync(manager, "initial play", title);
                            if (delay > 0) await Task.Delay(delay);
                            native.Pause();
                            await Wait("pause-request", () => native.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                            try
                            {
                                await PublishedPlayerAsync(manager, "initial pause", title, false);
                                Log($"pause-ok delay={delay} local={native.SystemMediaTransportControls.PlaybackStatus}");
                            }
                            catch (InvalidOperationException e) when (e.Message.StartsWith("Expected Windows session"))
                            {
                                failures++;
                                Log($"pause-error delay={delay} local={native.SystemMediaTransportControls.PlaybackStatus} {e.Message}");
                            }
                            await CurrentSongMenu("stop");
                            await Wait("released", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                            await PublishedPlayerAsync(manager, "stopped", null);
                        }
                        if (failures > 0) throw new InvalidOperationException($"Windows missed {failures} pauses");
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-pin-recovery") ||
                        Environment.GetCommandLineArgs().Contains("--native-rail-variants") ||
                        Environment.GetCommandLineArgs().Contains("--native-scrubber") ||
                        Environment.GetCommandLineArgs().Contains("--native-signal-reveals") ||
                        Environment.GetCommandLineArgs().Contains("--native-pin-order") ||
                        Environment.GetCommandLineArgs().Contains("--native-pin-skip") ||
                        Environment.GetCommandLineArgs().Contains("--native-panel-pointer"))
                    {
                        if (Environment.GetCommandLineArgs().Contains("--native-pin-recovery"))
                            await VerifyPinRecoveryAsync(id, path, retainedTrack, Wait, Log);
                        else if (Environment.GetCommandLineArgs().Contains("--native-rail-variants"))
                            await VerifyRailVariantsAsync(id, path, retainedTrack, Wait, Log);
                        else if (Environment.GetCommandLineArgs().Contains("--native-scrubber"))
                            await VerifyScrubberAsync(id, path, retainedTrack, Wait, Log);
                        else if (Environment.GetCommandLineArgs().Contains("--native-signal-reveals"))
                            await VerifySignalRevealsAsync(path, id, retainedTrack, Wait, Log);
                        else if (Environment.GetCommandLineArgs().Contains("--native-panel-pointer"))
                            await VerifyMusicDockPointerAsync(id, retainedTrack, Wait, Log);
                        else if (Environment.GetCommandLineArgs().Contains("--native-pin-skip"))
                            await VerifyFullPlayerChangesAsync(id, path, retainedTrack, Wait, Log);
                        else
                            await VerifyQueuePinAsync(id, path, retainedTrack, Wait, Log);
                        await CurrentSongMenu("stop");
                        await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-pin-reopen"))
                    {
                        await VerifyReopenedPlayerAsync(id, path, retainedTrack, reopenObserver, Wait, Log);
                        await CurrentSongMenu("stop");
                        await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        await PublishedPlayerAsync(reopenObserver, "disposed", null, false);
                        Log("PASS");
                        return;
                    }
                    bool Measured(Presentation.WidgetViewPresenter presenter, string prefix="main") =>
                        presenter.PlayerControlForValidation(prefix+".played") is Presentation.WidgetDrawing played &&
                        presenter.PlayerControlForValidation(prefix+".rest") is Presentation.WidgetDrawing remaining &&
                        played.ShowsEnvelope(retainedTrack.Contours) && remaining.ShowsEnvelope(retainedTrack.Contours);
                    if (Environment.GetCommandLineArgs().Contains("--native-short-envelope")) decoder.Pause();
                    await Wait("measured-main",()=>
                    {
                        if (timer.Elapsed.TotalSeconds>8 && !Measured(surface!))
                            throw new InvalidOperationException($"Analysis {retainedTrack.AnalysisAttempts} bands={retainedTrack.VisiblePeakBands} " +
                                $"flat={retainedTrack.FlatAudio} duration={decoder.PlaybackSession.NaturalDuration.TotalSeconds} " +
                                $"ext={Path.GetExtension(retainedTrack.Definition.Source.Location)} hr={NativeAudioPeaks.LastReadResult:X} " +
                                $"error={retainedTrack.AnalysisFailure} same={retainedTrack==Current()}");
                        return Measured(surface!);
                    });
                    if (Environment.GetCommandLineArgs().Contains("--gallery-image"))
                    {
                        await Click("tab.Now");
                        await Wait("queue", () => surface?.PlayerControlForValidation("save.queue") != null);
                        await SaveGalleryImageAsync(path);
                        await Click("tab.Home");
                    }
                    bool checkSignals = Environment.GetCommandLineArgs().Contains("--native-signals");
                    if (checkSignals)
                    {
                        await Wait("active-spectrum",()=>retainedTrack.SignalFrames>=20 && retainedTrack.MaximumEnergy > .001f);
                        Log($"levels frames={retainedTrack.SignalFrames} gaps={retainedTrack.SignalGaps}");
                    }
                    decoder.Pause();
                    await Wait("stationary",()=>decoder.PlaybackSession.PlaybackState==MediaPlaybackState.Paused &&
                        (!checkSignals || !retainedTrack.UpdatingSignals));
                    async Task CheckPanel(Presentation.WidgetViewPresenter panel, string layout, bool flyout)
                    {
                        var file = path + "." + layout + (flyout ? ".dock" : "");
                        if (!Environment.GetCommandLineArgs().Contains("--native-panel-sizes"))
                        {
                            await CaptureSettingsListAsync(panel, file + ".png");
                            return;
                        }
                        var background = (Panel)panel.Content;
                        var previous = background.Background;
                        var width = panel.Width;
                        var alignment = panel.HorizontalAlignment;
                        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
                        background.Background = ShellChromePalette.Brush(palette.Surface with { A = 255 });
                        try
                        {
                            var preferred = (layout, flyout) switch
                            {
                                ("music.compact", true) => 360, ("music.compact", false) => 432,
                                ("music.cover", _) => 368, ("music.upcoming", false) => 408, _ => 400
                            };
                            foreach (var (variant, size, scale) in new[] { ("preferred", preferred, 1d),
                                ("minimum", 320, 1d), ("larger", preferred, 1.25) })
                            {
                                panel.HorizontalAlignment = HorizontalAlignment.Left;
                                panel.Width = size;
                                Presentation.NativeTextScaleScope.Set(panel, scale);
                                await Task.Delay(240);
                                if (!Measured(panel, layout) || panel.ActualWidth < size - 1 || panel.ActualHeight < 80)
                                    throw new InvalidOperationException("Lost player in " + layout + " " + variant);
                                await CaptureSettingsListAsync(panel, file + "." + variant + ".png");
                                Log($"panel {layout} dock={flyout} {variant} {panel.ActualWidth:F1} x {panel.ActualHeight:F1}");
                                if (layout != "music.upcoming") continue;
                                var list = Validation.WidgetStylesValidationPage.PanelChildren(panel).OfType<ScrollViewer>().MaxBy(s => s.ScrollableHeight);
                                if (list == null || list.ScrollableHeight < 1) throw new InvalidOperationException("No scrolling queue");
                                list.ChangeView(null, list.ScrollableHeight, null, true);
                                await Wait("queue-end-" + variant, () => Math.Abs(list.VerticalOffset - list.ScrollableHeight) < 2);
                                list.ChangeView(null, 0, null, true);
                            }
                        }
                        finally
                        {
                            panel.HorizontalAlignment = alignment;
                            panel.Width = width;
                            Presentation.NativeTextScaleScope.Set(panel, Appearance.TextScale);
                            background.Background = previous;
                        }
                    }
                    foreach (var layout in new[] { "music.compact","music.cover","music.upcoming","music.lyrics" })
                    {
                        await PinAsync(id,layout);
                        await Wait("measured-"+layout,()=>pinned?.Presenter is { IsLoaded:true } view && Measured(view,layout) &&
                            (!checkSignals || retainedTrack.Analyzing && view.PlayerControlForValidation(layout+".levels") != null));
                        await CheckPanel(pinned!.Presenter!, layout, false);
                        if (Environment.GetCommandLineArgs().Contains("--native-cue-buttons") && layout == "music.lyrics")
                        {
                            var original = new NativeMediaBinding("a", NativeMediaRole.NextCue)
                            {
                                Cues = (NativeTextCue[])[new(0, "Opening"), new(5000, "Second")]
                            };
                            var copy = original with { Cues = (NativeTextCue[])[new(0, "Opening"), new(5000, "Second")] };
                            if (!Presentation.WidgetViewPresenter.SameNativeCommand(original, copy) ||
                                Presentation.WidgetViewPresenter.SameNativeCommand(original, copy with { PlayerId = "b" }) ||
                                Presentation.WidgetViewPresenter.SameNativeCommand(original, copy with { Role = NativeMediaRole.PreviousCue }) ||
                                Presentation.WidgetViewPresenter.SameNativeCommand(original, copy with { Cues = (NativeTextCue[])[new(1, "Opening"), new(5000, "Second")] }) ||
                                Presentation.WidgetViewPresenter.SameNativeCommand(original, copy with { Cues = (NativeTextCue[])[new(0, "Changed"), new(5000, "Second")] }))
                                throw new InvalidOperationException("Cue identity changed during command admission");
                            await EnterPinnedAsync();
                            await Wait("lyrics-focused", () => PinnedInputActive && retainedTrack.Mounted?.PinViewport == true);
                            var view = pinned!.Presenter!;
                            // Resume can restore a saved position from an earlier fixture run.
                            // Start inside cue one so the next timestamp is deterministic.
                            var session = decoder.PlaybackSession;
                            view.FocusTracePhasesOnly = true;
                            view.FocusTrace = phase =>
                            {
                                if (phase.StartsWith("native-", StringComparison.Ordinal))
                                    Log($"{phase} snapshot={view.CurrentBinding?.Frame.Authority.SnapshotSequence} position={session.Position.TotalSeconds:F4}");
                            };
                            Log($"lyrics restored={session.Position.TotalSeconds:F3}s");
                            session.Position = TimeSpan.FromSeconds(1);
                            await Wait("lyrics-first-cue", () => session.PlaybackState == MediaPlaybackState.Paused &&
                                Math.Abs(session.Position.TotalSeconds - 1) < .15 &&
                                view.PlayerControlForValidation(layout + ".earlier")?.IsEnabled == false);
                            async Task SeekLine(string name, double seconds)
                            {
                                await Wait(name + "-ready", () => view.PlayerControlForValidation(layout + "." + name)
                                    is { IsEnabled:true, IsLoaded:true });
                                var button = view.PlayerControlForValidation(layout + "." + name)!;
                                if (!button.Focus(FocusState.Keyboard)) throw new InvalidOperationException(name + " unavailable");
                                await Wait(name + "-focused", () => ReferenceEquals(FocusManager.GetFocusedElement(button.XamlRoot), button) &&
                                    view.CurrentBinding?.IsCurrent == true && retainedTrack.Mounted?.AcceptsPlaybackInput == true);
                                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                                Log($"cue {name} position={session.Position.TotalSeconds:F3}s focus={button.FocusState}");
                                try
                                {
                                    await Wait(name + "-seek", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused &&
                                        Math.Abs(decoder.PlaybackSession.Position.TotalSeconds - seconds) < .15);
                                }
                                finally
                                {
                                    Log($"cue {name} settled={session.Position.TotalSeconds:F4} current={view.CurrentBinding?.IsCurrent} " +
                                        $"snapshot={view.CurrentBinding?.Frame.Authority.SnapshotSequence} focus={button.FocusState}");
                                }
                            }
                            for (var pass = 0; pass < 3; ++pass)
                            {
                                await SeekLine("later", 5);
                                await SeekLine("earlier", 0);
                            }
                            view.FocusTrace = null;
                            await Wait("lyrics-start", () => view.PlayerControlForValidation(layout + ".earlier")?.IsEnabled == false);
                            if (Current() != retainedTrack || decoder != retainedTrack.Player)
                                throw new InvalidOperationException("Seeking replaced the player");
                            ((MainWindow)App.Window!).ShowOverlay();
                            await Wait("lyrics-restored", () => visible && foreground && retainedTrack.Mounted?.PinViewport == false);
                        }
                        await UnpinAsync(save:false);
                        await Wait("released-"+layout,()=>retainedTrack.VisiblePeakBands==2 && Measured(surface!));
                    }
                    ImmediateHideRequested?.Invoke();
                    await Wait("no-hidden-demand",()=>!visible && retainedTrack.VisiblePeakBands==0 &&
                        (!checkSignals || !retainedTrack.Analyzing && !retainedTrack.UpdatingSignals));
                    if (checkSignals && Environment.GetCommandLineArgs().Contains("--native-signal-strip"))
                    {
                        using var dock = CreateDesktopStrip(1520, _ => { }, availableHeight: 920);
                        using var peer = new PinnedWidgetWindow("Signal validation");
                        peer.Place(new(64,120,1900,240));
                        peer.SetContent(dock.Panel);
                        peer.Show();
                        int before = retainedTrack.SignalFrames;
                        decoder.Play();
                        await Wait("dock-playing",()=>decoder.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                        var reveal = Stopwatch.StartNew();
                        dock.SetShown(true);
                        try
                        {
                            await Wait("dock-demand",()=>retainedTrack.Analyzing);
                            long demandMs = reveal.ElapsedMilliseconds;
                            var firstMotion = ObserveMotionAsync(dock.Panel, reveal);
                            await Wait("dock-first-sample",()=>retainedTrack.SignalFrames > before);
                            var firstSignalMs = reveal.ElapsedMilliseconds;
                            var movement = await firstMotion;
                            Log($"dock demand={demandMs}ms first clock-valid sample={firstSignalMs}ms first changed waveform={movement}ms");
                            if (movement < 0) throw new InvalidOperationException("Dock waveform remained static");
                            await Wait("dock-signal",()=>!visible && retainedTrack.VisiblePeakBands==0 &&
                                retainedTrack.SignalFrames > before + 10 && retainedTrack.UpdatingSignals);
                            Log($"dock frames={retainedTrack.SignalFrames-before} gaps={retainedTrack.SignalGaps}");
                            await CaptureSettingsListAsync(dock.Panel, path + ".strip.png");
                        }
                        finally { dock.SetShown(false); }
                        await Wait("dock-signal-hidden",()=>!retainedTrack.Analyzing && !retainedTrack.UpdatingSignals);
                        decoder.Pause();
                        await Wait("after-dock-pause",()=>decoder.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-dock-panels"))
                    {
                        var entry = catalogItems.Single(w=>w.Id==id);
                        foreach (var layout in new[] {"music.compact","music.upcoming"})
                        {
                            using var peer = new PinnedWidgetWindow("Waveform validation");
                            var region = new DesktopPanelBody { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                            peer.Place(new(64,120,600,560));
                            peer.SetContent(region);
                            peer.SetInteraction(true);
                            peer.Show();
                            var dismiss = PresentDesktopPanel(entry, entry.DockPanels!.Single(p=>p.LayoutId==layout),
                                region, ()=>!visible);
                            try
                            {
                                await Wait("flyout-"+layout,()=>desktopPanel?.Presenter is { IsLoaded:true } panel &&
                                    Measured(panel,layout) && retainedTrack.VisiblePeakBands==2 &&
                                    (!checkSignals || retainedTrack.Analyzing && panel.PlayerControlForValidation(layout+".levels") != null));
                                if (decoder.PlaybackSession.PlaybackState!=MediaPlaybackState.Paused ||
                                    retainedTrack.Mounted?.PinViewport!=true)
                                    throw new InvalidOperationException("Playback changed on opening "+layout);
                                await CheckPanel(desktopPanel!.Presenter!, layout, true);
                                if (layout == "music.compact" && Environment.GetCommandLineArgs().Contains("--native-dock-actions"))
                                    await CheckMusicDockActionsAsync(desktopPanel.Presenter!, decoder, Wait);
                            }
                            finally { dismiss(); }
                            await Wait("flyout-hidden-"+layout,()=>desktopPanel==null && retainedTrack.VisiblePeakBands==0);
                        }
                    }
                    ((MainWindow)App.Window!).ShowOverlay();
                    await Wait("restored",()=>visible && Measured(surface!));
                    // Check the exact paused seek position before the rail test resumes playback.
                    if (Environment.GetCommandLineArgs().Contains("--native-dock-actions"))
                        await Wait("panel-main-consistent", () => surface!.PlayerControlForValidation("main.gain") is Slider gain &&
                            Math.Abs(gain.Value - 20) < .6 && surface.PlayerControlForValidation("main.seek") is Slider seek &&
                            Math.Abs(seek.Value - 40) < .6 && decoder.IsMuted && decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    if (Environment.GetCommandLineArgs().Contains("--native-rail-motion"))
                    {
                        decoder.Play();
                        await Wait("rail-playing", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        await SelectAsync("settings", true);
                        WidgetCatalogItemContent? Tile() => statusTiles.FirstOrDefault(tile =>
                            tile.IsLoaded && tile.Descriptor?.Id == id && tile.RailSignalTrack == retainedTrack);
                        await Wait("rail-only", () => activeWidget == "settings" && !switching && visible &&
                            Tile() != null && retainedTrack.VisiblePeakBands == 0 && retainedTrack.Analyzing);
                        var sample = retainedTrack.SignalFrames;
                        var changed = await ObserveMotionAsync(Tile()!, Stopwatch.StartNew());
                        if (changed < 0) throw new InvalidOperationException("Overlay rail waveform remained static");
                        await Wait("rail-samples", () => retainedTrack.SignalFrames > sample + 10);
                        Log($"overlay rail changed={changed}ms, frames={retainedTrack.SignalFrames - sample}");
                        var appearance = savedAppearance;
                        var rail = dock;
                        try
                        {
                            foreach (var mode in new[] { "reduced", "contrast", "static" })
                            {
                                savedAppearance = mode switch
                                {
                                    "reduced" => appearance with { Motion = MotionPreference.Reduced },
                                    "contrast" => appearance with { Contrast = ContrastPreference.High },
                                    _ => appearance
                                };
                                dock = rail with { LiveIcons = mode != "static" };
                                ApplyEffectiveAppearance();
                                QueueWidgetStatusRefresh();
                                await Wait(mode + "-retired", () => !statusRefreshQueued &&
                                    !retainedTrack.Analyzing && !retainedTrack.UpdatingSignals);
                                int start = retainedTrack.SignalFrames;
                                await Task.Delay(250);
                                if (retainedTrack.SignalFrames != start ||
                                    decoder.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
                                    throw new InvalidOperationException(mode + " signal suppression interrupted playback or leaked work");
                                dock = rail;
                                savedAppearance = appearance;
                                ApplyEffectiveAppearance();
                                QueueWidgetStatusRefresh();
                                await Wait(mode + "-restored", () => retainedTrack.SignalFrames > start + 3);
                            }
                        }
                        finally
                        {
                            dock = rail;
                            savedAppearance = appearance;
                            ApplyEffectiveAppearance();
                            QueueWidgetStatusRefresh();
                        }
                        decoder.Pause();
                        await Wait("rail-paused", () => !retainedTrack.UpdatingSignals);
                        await SelectAsync(id, true);
                        await Wait("return-to-player", () => !switching && Measured(surface!) && Current() == retainedTrack);
                    }
                    if (checkSignals)
                    {
                        int before = retainedTrack.SignalFrames;
                        decoder.Play();
                        await Wait("signals-resumed",()=>retainedTrack.SignalFrames >= before+5);
                        decoder.Pause();
                        await Wait("signals-paused",()=>!retainedTrack.UpdatingSignals && decoder.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                    }
                    if (Current()!=retainedTrack || retainedTrack.Player!=decoder || retainedTrack.AnalysisAttempts!=1 ||
                        MediaPlayerView.ResidentPlayers!=1 || decoder.PlaybackSession.PlaybackState!=MediaPlaybackState.Paused)
                        throw new InvalidOperationException("Waveform lifecycle replaced a decoder, lost Pause or repeated analysis");
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-cold-library"))
                {
                    // No input, resize or lifecycle change may rescue a missed first update.
                    await Wait("home", () => activeWidget == id && MainFocusEnabled && surface?.CurrentBinding != null);
                    string Status()
                    {
                        var state = owner?.Session.GetState(id);
                        return $"publication={state?.PublicationRevision} invalidation={state?.InvalidationRevision} " +
                            $"snapshot={state?.LastGood?.Authority.SnapshotSequence} displayed={surface?.CurrentBinding?.Frame.Authority.SnapshotSequence} " +
                            $"failure={state?.Failure?.Code}";
                    }
                    Log(Status());
                    try
                    {
                        await Wait("loaded-without-input", () =>
                            surface?.PlayerControlForValidation("settings") is { IsLoaded: true, IsEnabled: true } &&
                            surface.PlayerControlForValidation("opening") == null);
                    }
                    finally { Log(Status()); }
                    Log("PASS");
                    return;
                }
                await PrepareNativeReadableValidationAsync(path);
                if (Environment.GetCommandLineArgs().Contains("--native-empty-discover"))
                {
                    // Start on an empty profile, with or without one search-only
                    // catalogue. Route the same A/B and D-pad paths as the user.
                    bool searchable = Environment.GetCommandLineArgs().Contains("--native-search-only");
                    bool Focused(string key) => surface?.PlayerControlForValidation(key) is { } target &&
                        ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot),target);
                    async Task Press(ControllerButton button)
                    {
                        await RouteButtonAsync(button,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(button,ControllerEventPhase.Released);
                    }
                    await Click("tab.Discover");
                    await Wait("first-steps",()=>MainFocusEnabled && surface!.PlayerControlForValidation("start.add")!=null);
                    if ((surface!.PlayerControlForValidation("explore")!=null)!=searchable)
                        throw new InvalidOperationException("Discover search does not match connected sources");
                    var first=searchable ? "explore" : "start.settings";
                    if (Focused("tab.Discover")) surface.MoveFocus(FocusNavigationDirection.Down,false);
                    await Wait("first-action",()=>Focused(first));
                    await Press(ControllerButton.A);
                    if (searchable)
                        await Wait("search",()=>MainFocusEnabled && surface.PlayerControlForValidation("search")!=null);
                    else
                    {
                        await Wait("settings",()=>surface.PlayerControlForValidation("connect")!=null);
                        await Press(ControllerButton.B);
                        await Wait("returned-from-settings",()=>MainFocusEnabled && Focused(first));
                        surface.MoveFocus(FocusNavigationDirection.Right,false);
                        await Wait("add",()=>Focused("start.add"));
                        await Press(ControllerButton.A);
                        await Wait("import",()=>surface.PlayerControlForValidation("pick")!=null);
                        await Press(ControllerButton.B);
                        await Wait("returned-from-import",()=>MainFocusEnabled && Focused("start.add"));
                    }
                    if (Current()!=null || MediaPlayerView.ResidentPlayers!=0)
                        throw new InvalidOperationException("Empty navigation created a player");
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-minimum-search"))
                {
                    await Click("tab.Search");
                    var view = surface!;
                    view.MaxWidth = 710;
                    view.MaxHeight = 500;
                    await Wait("minimum-search", () => view is { ActualWidth: > 0 and <= 711, ActualHeight: > 0 and <= 501 } &&
                        view.PlayerControlForValidation("type.All") is { IsLoaded:true, IsEnabled:true });
                    string[] filters = ["All","Songs","Albums","Artists","Playlists"];
                    if (!view.PlayerControlForValidation("type.All")!.Focus(FocusState.Keyboard))
                        throw new InvalidOperationException("Cannot focus first search filter");
                    foreach (var filter in filters)
                    {
                        var key = "type." + filter;
                        if (filter != filters[0]) view.MoveFocus(FocusNavigationDirection.Right,false);
                        await Wait("focus-"+filter, () => view.PlayerControlForValidation(key) is { } button &&
                            ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), button));
                        await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                        await Task.Delay(420);
                        var control = view.PlayerControlForValidation(key)!;
                        await CaptureSettingsListAsync(view, path+"."+filter+".png");
                        if (!ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), control))
                            throw new InvalidOperationException("Lost search filter focus on " + filter);
                        DependencyObject? parent = control;
                        while (parent != null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
                        if (parent is not ScrollViewer viewport) throw new InvalidOperationException("Missing filter viewport");
                        var bounds = control.TransformToVisual(viewport).TransformBounds(new(0,0,control.ActualWidth,control.ActualHeight));
                        Log($"minimum-{filter} view={view.ActualWidth}x{view.ActualHeight} {bounds} in {viewport.ActualWidth}x{viewport.ActualHeight}");
                        if (bounds.Left < -1 || bounds.Right > viewport.ActualWidth + 1 || bounds.Top < -1 || bounds.Bottom > viewport.ActualHeight + 1)
                            throw new InvalidOperationException("Focused filter clipped: " + filter);
                    }
                    // The saved queue is paused without a decoder. Its player
                    // column scrolls independently of the search filters.
                    async Task JumpTo(string key)
                    {
                        await RouteButtonAsync(ControllerButton.RightStick, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.RightStick, ControllerEventPhase.Released);
                        await Wait("jump-"+key, () => view.PlayerControlForValidation(key) is { } target &&
                            ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), target));
                        await Task.Delay(350);
                        var button = view.PlayerControlForValidation(key)!;
                        var rect = button.TransformToVisual(view).TransformBounds(new(0,0,button.ActualWidth,button.ActualHeight));
                        Log($"jump-{key}-bounds {rect}");
                        await CaptureSettingsListAsync(view, path+"."+key+".png");
                        if (rect.Left < -1 || rect.Top < -1 || rect.Right > view.ActualWidth+1 || rect.Bottom > view.ActualHeight+1 ||
                            Current()!=null || MediaPlayerView.ResidentPlayers!=0)
                            throw new InvalidOperationException("Jump lost control or started playback");
                    }
                    await JumpTo("continue");
                    await JumpTo("type.Playlists");
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-album-return"))
                {
                    await Click("tab.Search");
                    await Click("type.Albums");
                    const string search = "music.list.Search", album = "music.list.Album";
                    bool HasRows(string name) => surface?.PlayerRowsForValidation(name) is
                        { IsLoaded:true, HasCurrentPresentedRowsForValidation:true, HasPendingNativeNavigation:false };
                    await Wait("albums", () => MainFocusEnabled && HasRows(search));
                    if (!surface!.PlayerRowsForValidation(search)!.EnterRowForValidation(1))
                        throw new InvalidOperationException("No second album");
                    await Wait("second-album",()=>HasRows(search) && surface!.PlayerRowsForValidation(search)!.FocusIndexForValidation == 1);
                    foreach (bool pointer in new[] {false, true})
                    {
                        await Task.Delay(450);
                        var selected = surface!.PlayerRowsForValidation(search)!.FocusedRow()!.Item.Key;
                        if (pointer)
                        {
                            var target=(FrameworkElement)FocusManager.GetFocusedElement(XamlRoot);
                            await Validation.NativeContextProbeInput.LeftClickAsync(target, new(target.ActualWidth/2,target.ActualHeight/2));
                        }
                        else Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Enter);
                        await Wait("album-enter",()=>MainFocusEnabled && HasRows(album) &&
                            surface?.PlayerRowsForValidation(album)?.FocusIndexForValidation == 0);
                        if (!pointer)
                        {
                            Validation.NativeContextProbeInput.Keyboard(shiftF10:true);
                            await Wait("song-menu",()=>surface!.HasTransientControl);
                            Validation.NativeContextProbeInput.Escape();
                            await Wait("dismissed-menu-only",()=>!surface!.HasTransientControl && HasRows(album) &&
                                surface.PlayerRowsForValidation(album)?.FocusIndexForValidation == 0);
                        }
                        else
                        {
                            await Click("settings");
                            await Wait("album-modal",()=>surface?.CurrentBinding?.View.Root.Kind == ViewNodeKind.ModalLayer);
                            await Task.Delay(300);
                            Validation.NativeContextProbeInput.Escape();
                            await Wait("dismissed-modal-only",()=>surface is {HasClosingModal:false} &&
                                surface.CurrentBinding?.View.Root.Kind != ViewNodeKind.ModalLayer && HasRows(album));
                            // Non-indexed focus routes through the ordinary worker binding.
                            if (!surface!.PlayerControlForValidation("back")!.Focus(FocusState.Keyboard))
                                throw new InvalidOperationException("Cannot focus Back");
                        }
                        await Task.Delay(240);
                        Log($"album-focus={FocusManager.GetFocusedElement(XamlRoot)?.GetType().Name} pointer={pointer} row={surface!.PlayerRowsForValidation(album)!.FocusIndexForValidation}");
                        Validation.NativeContextProbeInput.Escape();
                        await Wait("album-back",()=>MainFocusEnabled && HasRows(search) &&
                            surface!.PlayerRowsForValidation(search) is { FocusIndexForValidation:1 } rows &&
                            rows.FocusedRow()?.Item.Key == selected);
                    }
                    Validation.NativeContextProbeInput.Escape();
                    await Task.Delay(350);
                    if (!MainFocusEnabled || !HasRows(search) || Current()!=null)
                        throw new InvalidOperationException("An unbound root Escape changed the page or player");
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-shelf-return"))
                {
                    // Use an isolated catalogue with two shelf groups. The last
                    // group starts with artists, with an album after the top track.
                    async Task PressShelf(ControllerButton button)
                    {
                        await RouteButtonAsync(button, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(button, ControllerEventPhase.Released);
                    }
                    async Task SelectSecond(string name)
                    {
                        await Wait("mounted-"+name,()=>surface?.PlayerRowsForValidation(name) is { IsLoaded:true,ActualWidth:>0 });
                        var rows = surface!.PlayerRowsForValidation(name)!;
                        if (rows.FocusIndexForValidation == null && !rows.EnterRowForValidation(0))
                            throw new InvalidOperationException("Cannot enter "+name);
                        // Loaded and focused can both precede completion of the
                        // entry transition. Wait for the row to own navigation.
                        await Wait("entered-"+name,()=>MainFocusEnabled && !rows.HasPendingNativeNavigation &&
                            rows.FocusIndexForValidation==0 && rows.FocusedRow()!=null);
                        // ReceiveCore maps D-pad navigation to MoveFocus; only
                        // discrete controls such as A/B use RouteButtonAsync.
                        surface.MoveFocus(name=="shelf.0" ? FocusNavigationDirection.Right : FocusNavigationDirection.Down, false);
                        await Wait("selected-"+name,()=>MainFocusEnabled && !rows.HasPendingNativeNavigation &&
                            rows.FocusIndexForValidation==1 && rows.FocusedRow()!=null);
                        await PressShelf(ControllerButton.A);
                    }
                    async Task BackToSecond(string name)
                    {
                        await PressShelf(ControllerButton.B);
                        await Wait("restored-"+name,()=>MainFocusEnabled && surface?.PlayerRowsForValidation(name) is
                            { FocusIndexForValidation:1, HasPendingNativeNavigation:false });
                    }
                    await Click("tab.Discover");
                    await Click("shelves.next");
                    await Wait("second-group",()=>surface?.PlayerControlForValidation("shelves.back")?.IsEnabled==true);
                    await SelectSecond("shelf.0");
                    await SelectSecond("music.list.Collection");
                    await Wait("album",()=>surface?.PlayerRowsForValidation("music.list.ProviderAlbum")?.IsLoaded==true);
                    await BackToSecond("music.list.Collection");
                    await BackToSecond("shelf.0");
                    if (surface?.PlayerControlForValidation("shelves.back")?.IsEnabled != true || Current()!=null)
                        throw new InvalidOperationException("Page reset or player started");
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-playlist-return"))
                {
                    await Click("home.list");
                    const string collection = "music.list.List";
                    await Wait("playlist-mounted", () => surface?.PlayerRowsForValidation(collection) is { IsLoaded: true });
                    var rows = surface!.PlayerRowsForValidation(collection)!;
                    await Wait("playlist-ready", () => rows.FocusIndexForValidation == 0 &&
                        rows.FocusedRow() != null && !rows.HasPendingNativeNavigation);
                    surface.MoveFocus(FocusNavigationDirection.Down, false);
                    await Wait("playlist-focused", () => MainFocusEnabled && rows.FocusIndexForValidation == 1 &&
                        rows.FocusedRow() != null && !rows.HasPendingNativeNavigation);
                    await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                    await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                    await Wait("second-playing", () => Current() is { Player: { } active } playing &&
                        playing.Definition.Source.Location?.EndsWith("Studio.wav", StringComparison.OrdinalIgnoreCase) == true &&
                        active.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                    var ownerBeforeBack = Current()!;
                    ownerBeforeBack.Player!.IsMuted = true;
                    static bool PlayingRow(ViewNode item) =>
                        item.Text == "Playing" || item.Children.Any(PlayingRow);
                    if (Environment.GetCommandLineArgs().Contains("--native-wait-for-row"))
                        await Wait("active-row", () => rows.FocusedRow() is { Lease.IsCurrent: true } focused &&
                            PlayingRow(focused.Item.Root) && surface.CurrentBinding?.IsCurrent == true &&
                            !rows.HasPendingNativeNavigation);
                    Log($"playlist-back confirmed={rows.FocusedRow() is { } row && PlayingRow(row.Item.Root)} live={rows.FocusedRow()?.Lease.IsCurrent} current={surface.CurrentBinding?.IsCurrent} " +
                        $"index={rows.FocusIndexForValidation} pending={rows.HasPendingNativeNavigation} " +
                        $"focus={MainFocusEnabled} frame={surface.CurrentBinding?.Frame.Authority.SnapshotSequence}");
                    await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Pressed);
                    await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Released);
                    if (Environment.GetCommandLineArgs().Contains("--native-cancel-back"))
                    {
                        surface.MoveFocus(FocusNavigationDirection.Up, false);
                        await Wait("different-focus", () => rows.FocusIndexForValidation == 0 && !rows.HasPendingNativeNavigation);
                        await Task.Delay(650);
                        if (!MainFocusEnabled || rows.FocusIndexForValidation != 0 ||
                            surface.PlayerRowsForValidation(collection) != rows || Current() != ownerBeforeBack)
                            throw new InvalidOperationException("Back escaped after a focus change");
                        Log("back-cancelled");
                        await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Released);
                    }
                    await Wait("playlist-home", () => MainFocusEnabled &&
                        surface?.PlayerControlForValidation("home.list") is { FocusState: not FocusState.Unfocused });
                    if (Current() != ownerBeforeBack || MediaPlayerView.ResidentPlayers != 1)
                        throw new InvalidOperationException("Playlist Back replaced playback");
                    await CurrentSongMenu("stop");
                    await Wait("released", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-imported-library"))
                {
                    await Wait("home",()=>surface?.PlayerControlForValidation("intro.play") is { IsEnabled:true });
                    await Task.Delay(2500);
                    await CaptureSettingsListAsync(surface!,path+".home.png");
                    await Click("intro.play");
                    await Wait("first-song",()=>Current()?.Player?.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                    var first = Current()!;
                    first.Player!.IsMuted = true;
                    await Task.Delay(1800);
                    if (first.Player.PlaybackSession.Position.TotalMilliseconds < 500 || MediaPlayerView.ResidentPlayers != 1)
                        throw new InvalidOperationException("No playback progress or duplicate decoder");
                    await CaptureSettingsListAsync(surface!,path+".playing.png");
                    await Click("settings");
                    await Wait("settings",()=>surface?.CurrentBinding?.View.Root.Kind==ViewNodeKind.ModalLayer);
                    await Task.Delay(500);
                    await CaptureSettingsListAsync(surface!,path+".settings.png");
                    await RouteButtonAsync(ControllerButton.B,ControllerEventPhase.Pressed);
                    await RouteButtonAsync(ControllerButton.B,ControllerEventPhase.Released);
                    await Wait("restored",()=>surface is {HasClosingModal:false} && surface.CurrentBinding?.View.Root.Kind!=ViewNodeKind.ModalLayer);
                    await Click("main.play");
                    await Wait("paused",()=>first.Player.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                    await Click("main.next");
                    await Wait("advanced",()=>Current() is { Player: { } next } active && active!=first &&
                        next.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                    if(first.Player!=null || MediaPlayerView.ResidentPlayers!=1) throw new InvalidOperationException("Decoder overlap");
                    await CurrentSongMenu("stop");
                    await Wait("released",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (verifyCovers)
                {
                    await Click("tab.Home");
                    await CheckCover("home",surface!);
                }
                await Click("tab.Library");
                if (verifyCovers)
                {
                    await Wait("library-mounted", () => surface?.PlayerRowsForValidation("music.list.Library")?.IsLoaded == true);
                    await CheckCover("library",surface!);
                }
                if (Environment.GetCommandLineArgs().Contains("--native-check-tabs"))
                {
                    static IEnumerable<ViewNode> Tabs(ViewNode node)
                    {
                        if (node.Id.StartsWith("tab.", StringComparison.Ordinal)) yield return node;
                        foreach (var child in node.Children)
                            foreach (var tab in Tabs(child)) yield return tab;
                    }
                    bool Selected(string id) => surface?.CurrentBinding is { } binding &&
                        Tabs(binding.View.Root).Where(tab => tab.IsSelected == true).Select(tab => tab.Id).SequenceEqual(new[] { id });
                    await Wait("library-page", () => Selected("tab.Library"));
                    var header = surface!.PlayerControlForValidation("tab.Library")!;
                    foreach (var (trigger, page) in new[] {
                        (ControllerButton.RightTrigger, "Now"),
                        (ControllerButton.RightTrigger, "Home"), (ControllerButton.LeftTrigger, "Now"),
                        (ControllerButton.LeftTrigger, "Library"), (ControllerButton.LeftTrigger, "Search"),
                        (ControllerButton.LeftTrigger, "Discover"), (ControllerButton.RightTrigger, "Search"),
                        (ControllerButton.RightTrigger, "Library") })
                    {
                        await RouteButtonAsync(trigger, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(trigger, ControllerEventPhase.Released);
                        await Wait("trigger-" + page, () => Selected("tab." + page));
                        if (!ReferenceEquals(header, surface.PlayerControlForValidation("tab.Library")))
                            throw new InvalidOperationException("Root tab replaced during trigger navigation");
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-tab-pointer"))
                    {
                        // Exercise real pointer and keyboard routes with the original tabs.
                        var tabs = Tabs(surface.CurrentBinding!.View.Root).ToDictionary(t => t.Id,
                            t => surface.PlayerControlForValidation(t.Id)!);
                        var hovered = new HashSet<string>();
                        var trace = new List<string>();
                        void Trace(string stage)
                        {
                            var binding = surface?.CurrentBinding;
                            var active = binding == null ? "none" : string.Join(",",
                                Tabs(binding.View.Root).Where(t => t.IsSelected == true).Select(t => t.Id));
                            var focused = FocusManager.GetFocusedElement(header.XamlRoot) as Control;
                            var focus = focused == null ? "none" : AutomationProperties.GetAutomationId(focused);
                            trace.Add($"{timer.ElapsedMilliseconds} {stage} snapshot={binding?.Frame.Authority.SnapshotSequence} " +
                                $"route={active} focus={focus} input={focused?.FocusState} hover={string.Join(",", hovered)}");
                        }
                        void Observe(string key, Control control)
                        {
                            control.PointerEntered += (_, _) => { hovered.Add(key); Trace("enter-" + key); };
                            control.PointerExited += (_, _) => { hovered.Remove(key); Trace("leave-" + key); };
                            control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Trace("press-" + key)), true);
                            control.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Trace("release-" + key)), true);
                        }
                        async Task Point(string key)
                        {
                            // A Loaded button can still be outside the viewport during
                            // a section transition. Wait for two settled positions.
                            Windows.Foundation.Point? previous = null;
                            await Wait("enabled-" + key, () =>
                            {
                                if (surface!.PlayerControlForValidation(key) is not { IsEnabled: true, XamlRoot: { } root } candidate)
                                    return false;
                                var center = candidate.TransformToVisual(root.Content)
                                    .TransformPoint(new(candidate.ActualWidth / 2, candidate.ActualHeight / 2));
                                var stable = previous is { } last && Math.Abs(last.X - center.X) < 0.5 && Math.Abs(last.Y - center.Y) < 0.5;
                                previous = center;
                                return stable && center.X >= 0 && center.Y >= 0 && center.X < root.Size.Width && center.Y < root.Size.Height;
                            });
                            var item = surface!.PlayerControlForValidation(key)!;
                            if (!tabs.ContainsKey(key)) Observe(key, item);
                            await Validation.NativeContextProbeInput.ClickWindowElementAsync((nint)hostWindow, item);
                            await Wait("selected-" + key, () => key.StartsWith("tab.", StringComparison.Ordinal) ?
                                Selected(key) : surface.PlayerControlForValidation(key) is { FocusState: not FocusState.Unfocused });
                            Trace("after-" + key + (item == surface.PlayerControlForValidation(key) ? "-retained" : "-replaced"));
                        }
                        try
                        {
                            foreach (var (key, control) in tabs) Observe(key, control);
                            await Point("filter.Playlists");
                            await Validation.NativeContextProbeInput.HoverAsync(tabs["tab.Search"], () =>
                            {
                                Trace("search-hover");
                                if (!Selected("tab.Library") || !hovered.SetEquals(new[] { "tab.Search" }) ||
                                    surface.PlayerControlForValidation("filter.Playlists")?.FocusState is null or FocusState.Unfocused)
                                    throw new InvalidOperationException("Hover changed the active section or playlist focus");
                                return Task.CompletedTask;
                            });
                            await Point("tab.Now");
                            await Wait("hover-cleared", () => !hovered.Contains("tab.Search"));
                            await Point("tab.Search");
                            await Point("tab.Library");
                            Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Left);
                            await Wait("first-left", () => tabs["tab.Search"].FocusState == FocusState.Keyboard);
                            Trace("left");
                            Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Enter);
                            await Wait("first-enter", () => Selected("tab.Search"));
                            Trace("enter");
                            ImmediateHideRequested?.Invoke();
                            await Wait("tab-hidden", () => !visible && !App.Window!.AppWindow.IsVisible);
                            ((MainWindow)App.Window!).ShowOverlay();
                            await Wait("tab-reopened", () => MainFocusEnabled && Selected("tab.Search"));
                            Trace("reopened");
                            await Point("tab.Library");
                            await Point("filter.Songs");
                            if (tabs.Any(p => surface.PlayerControlForValidation(p.Key) != p.Value))
                                throw new InvalidOperationException("Native tab identity changed");
                            Log("PASS");
                            return;
                        }
                        finally { File.WriteAllLines(path + ".tabs", trace); }
                    }
                }
                if (Environment.GetCommandLineArgs().Contains("--native-library-filters"))
                {
                    foreach (var name in new[]{"Albums","Artists","Playlists","History","Songs"})
                    {
                        await Click("filter."+name);
                        await Wait("filter-"+name,()=>surface?.PlayerControlForValidation("filter."+name) is { IsLoaded:true } button &&
                            button.FocusState!=FocusState.Unfocused);
                        await Task.Delay(400);
                        if (name is "Songs" or "History") await CaptureSettingsListAsync(surface!,path+"."+name+".png");
                    }
                }
                await Wait("library-rows",()=>MainFocusEnabled && surface?.PlayerRowsForValidation("music.list.Library") is { IsLoaded:true });
                var libraryRows=surface!.PlayerRowsForValidation("music.list.Library")!;
                if (libraryRows.FocusIndexForValidation!=0 && !libraryRows.EnterRowForValidation(0))
                    throw new InvalidOperationException("Cannot focus first song");
                await Wait("first-song-focused",()=>MainFocusEnabled && !libraryRows.HasPendingNativeNavigation &&
                    libraryRows.FocusIndexForValidation==0 && libraryRows.FocusedRow()!=null);
                if (Environment.GetCommandLineArgs().Contains("--native-play-next"))
                {
                    async Task QueueFocused(string stage)
                    {
                        await RouteButtonAsync(ControllerButton.Menu,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.Menu,ControllerEventPhase.Released);
                        await Wait(stage+"-menu",()=>FocusManager.GetFocusedElement(libraryRows.XamlRoot) is FrameworkElement element &&
                            AutomationProperties.GetAutomationId(element).EndsWith(".Context.play.next",StringComparison.Ordinal));
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Released);
                        await Wait(stage+"-selected",()=>MainFocusEnabled && !surface!.HasTransientControl);
                    }
                    await QueueFocused("idle");
                    await Wait("idle-ready",()=>surface!.PlayerControlForValidation("continue") is { IsEnabled:true });
                    if (Current()!=null) throw new InvalidOperationException("Play next started idle playback");
                    await Click("continue");
                    await Wait("original-playing",()=>Current()?.Player?.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                    var original=Current()!;
                    original.Player!.IsMuted=true;
                    await Wait("playing-binding",()=>surface!.PlayerControlForValidation("main.play") is { } p &&
                        AutomationProperties.GetName(p)=="Pause");
                    // The first decoder observation republishes the Library marks.
                    // Let that publication finish before moving focus to a new row.
                    await Task.Delay(450);
                    libraryRows=surface!.PlayerRowsForValidation("music.list.Library")!;
                    if (!libraryRows.EnterRowForValidation(1)) throw new InvalidOperationException("Cannot focus second song");
                    await Wait("second-row",()=>libraryRows.FocusIndexForValidation==1 && libraryRows.FocusedRow()!=null);
                    if (Environment.GetCommandLineArgs().Contains("--native-feedback"))
                    {
                        await Stable("queue-feedback",()=>surface!.PlayerControlForValidation("main.play"),async () =>
                        {
                            await QueueFocused("playing");
                            await Wait("floating-next",()=>surface!.TestToast is { IsLoaded:true, IsHitTestVisible:false } notice &&
                                AutomationProperties.GetName(notice).Contains("Playing next"));
                            await Task.Delay(250);
                            await CaptureSettingsListAsync(surface!,path+".next.png");
                            await Wait("expired",()=>surface!.TestToast == null);
                            if (libraryRows.FocusIndexForValidation != 1 || libraryRows.FocusedRow()==null)
                                throw new InvalidOperationException("Queue notice lost the originating row");
                        });
                        await Click("main.repeat");
                        await Wait("repeat-toast",()=>surface!.TestToast != null);
                        await Click("settings");
                        await Wait("notice-hidden",()=>surface!.TestToast==null);
                        await Click("prefs.storage");
                        await Click("cache.clear");
                        await Wait("cache-toast",()=>surface!.TestToast is { IsLoaded:true, IsHitTestVisible:false } notice &&
                            AutomationProperties.GetName(notice).Contains("Cache cleared"));
                        await Click("prefs.close");
                        await Wait("closed-dialog",()=>surface!.TestToast == null && !surface.HasClosingModal);
                        await Click("tab.Search");
                        await Wait("search-visible",()=>surface!.PlayerControlForValidation("type.All")!=null);
                        await Task.Delay(400);
                        var sourcePicker=surface!.PlayerControlForValidation("source");
                        await Stable("filter-bar",()=>surface!.PlayerControlForValidation("type.All"),async () =>
                        {
                            foreach (var type in new[]{"Songs","Albums","Artists","Playlists","All"})
                            {
                                string key = "type." + type;
                                await Click(key);
                                static bool Selected(ViewNode node, string target) =>
                                    node.Id == target ? node.IsSelected == true : node.Children.Any(child=>Selected(child,target));
                                await Wait(key+"-selected",()=>Selected(surface!.CurrentBinding!.View.Root,key));
                                if (sourcePicker == null || sourcePicker != surface.PlayerControlForValidation("source") ||
                                    surface.PlayerControlForValidation(key)?.FocusState == FocusState.Unfocused)
                                    throw new InvalidOperationException("Search source or filter focus replaced");
                            }
                        });
                        await Click("tab.Library");
                    }
                    else await QueueFocused("playing");
                    await Wait("next-enabled",()=>surface!.PlayerControlForValidation("main.next") is { IsEnabled:true });
                    if (Current()!=original || original.Player.PlaybackSession.PlaybackState!=MediaPlaybackState.Playing)
                        throw new InvalidOperationException("Play next interrupted current playback");
                    await Click("main.next");
                    await Wait("next-playing",()=>Current() is {Player:{ } selected} next && next!=original &&
                        selected.PlaybackSession.PlaybackState==MediaPlaybackState.Playing &&
                        next.Definition.Source.Location?.EndsWith("Studio.wav",StringComparison.OrdinalIgnoreCase)==true);
                    Current()!.Player!.IsMuted=true;
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                var deepSearch = Environment.GetCommandLineArgs().Contains("--native-search-jumps");
                var earlyInput = Environment.GetCommandLineArgs().Contains("--native-first-press");
                if (deepSearch)
                {
                    if (!earlyInput)
                        await Wait("confirmed-library",()=>MainFocusEnabled && libraryRows.FocusedRow()?.Lease.IsCurrent == true &&
                            surface!.IsGuidePresentationReady(requireFocus:true));
                    libraryRows.PrimaryInputForValidation = "not-routed";
                }
                // Avoid file writes before the earliest press. A slow trace can
                // change the timing of the publication we are trying to observe.
                var firstFrame = surface!.CurrentBinding?.Frame.Authority.SnapshotSequence;
                var firstLease = libraryRows.FocusedRow()?.Lease.IsCurrent;
                var owned = shellGestures.Owns(ControllerButton.A);
                await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Released);
                if (Environment.GetCommandLineArgs().Contains("--native-catalog-during-play"))
                {
                    // A complete catalogue can arrive while the worker replaces
                    // the preparing frame with a playable track. Never press twice.
                    var session = owner!.Session;
                    var descriptor = session.GetTarget(id).Descriptor;
                    var before = session.GetState(id)?.LastGood?.Authority.SnapshotSequence;
                    var catalog = await session.ListWidgetsAsync(lifetime.Token);
                    if (!ReferenceEquals(descriptor, catalog.Widgets.Single(item => item.Id == id)))
                        throw new InvalidOperationException("Unchanged playback descriptor retired during activation");
                    Log($"catalog-during-play before={before} after={session.GetState(id)?.LastGood?.Authority.SnapshotSequence} decoder={Current() != null}");
                }
                if (deepSearch)
                    Log($"first-A frame={firstFrame} lease={firstLease} owned={owned} admission={libraryRows.PrimaryInputForValidation} {libraryRows.GuideRowStateForValidation()}");
                if (Environment.GetCommandLineArgs().Contains("--native-single-track"))
                {
                    // One deliberately selected fixture song. No auto-advance or
                    // retry, since resolving a source can have external effects.
                    for (int n=0; n<800; ++n)
                    {
                        if (Current()?.Player is { } single)
                        {
                            single.IsMuted = true;
                            if (single.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                                single.PlaybackSession.Position > TimeSpan.FromMilliseconds(900))
                            {
                                Log("single-advanced");
                                if (Environment.GetCommandLineArgs().Contains("--native-offline-save"))
                                {
                                    if (Current()!.Definition.Source.Kind != MediaPlayerSourceKind.StreamReference)
                                        throw new InvalidOperationException("Expected a cold stream");
                                    // Observe the disposable fixture only. Never enumerate a user's cache.
                                    var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "music", "audio-cache");
                                    bool Complete() => System.IO.Directory.Exists(folder) &&
                                        System.IO.Directory.EnumerateFiles(folder).Any(f=>!f.EndsWith(".part", StringComparison.OrdinalIgnoreCase));
                                    Log(Complete() ? "save-already-complete" : "playing-before-save");
                                    await Wait("audio-saved",Complete);
                                    if (Current()?.Player!=single || single.PlaybackSession.PlaybackState!=MediaPlaybackState.Playing)
                                        throw new InvalidOperationException("Saved audio replaced the current player");
                                }
                                await CurrentSongMenu("stop");
                                await Wait("stopped",()=>MediaPlayerView.ResidentPlayers==0 && Current()==null);
                                Log("PASS");
                                return;
                            }
                        }
                        if (n>10 && surface?.PlayerControlForValidation("continue") is { IsLoaded:true } again)
                        {
                            var action = AutomationProperties.GetName(again);
                            throw new InvalidOperationException(action == "Review matches" ? "No match" : "Playback unavailable");
                        }
                        await Task.Delay(100);
                    }
                    throw new TimeoutException("Single song did not begin");
                }
                try { await Wait("playing", () => Current()?.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing); }
                catch (TimeoutException) when (deepSearch)
                {
                    Log($"first-A-timeout admission={libraryRows.PrimaryInputForValidation} frame={surface?.CurrentBinding?.Frame.Authority.SnapshotSequence} {libraryRows.GuideRowStateForValidation()}");
                    throw;
                }
                if (deepSearch) Log($"playing-A admission={libraryRows.PrimaryInputForValidation}");
                if (Environment.GetCommandLineArgs().Contains("--native-catalog-during-play") &&
                    (MediaPlayerView.ResidentPlayers != 1 || Current()?.Definition.Revision != 1 ||
                     owner!.Session.Diagnostics.Any(d => d.WidgetId == id && d.Code == "stale_refresh_failure")))
                    throw new InvalidOperationException("Stale refresh or duplicate initial activation");
                var track = Current()!;
                GlobalSystemMediaTransportControlsSessionManager? systemManager = null;
                if (Environment.GetCommandLineArgs().Contains("--native-player-system"))
                {
                    track.Player!.Volume = 0;
                    systemManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    await PublishedPlayerAsync(systemManager, "started", track.Definition.SystemTitle);
                    Log("system-visible");
                }
                else track.Player!.IsMuted = true;
                if (FrontendArguments.Value(Environment.GetCommandLineArgs(),"--native-lyric-follow") is { } lyricsFile)
                {
                    // The test's indexed duration is one second, but the native
                    // player knows the actual file lasts 90. Use the latter.
                    var decoder = track.Player!;
                    decoder.Pause();
                    await Wait("lyrics-paused",()=>decoder.PlaybackSession.PlaybackState==MediaPlaybackState.Paused &&
                        decoder.PlaybackSession.CanSeek && decoder.PlaybackSession.NaturalDuration.TotalSeconds > 80);
                    decoder.PlaybackSession.Position = TimeSpan.FromSeconds(11);
                    await Wait("lyrics-seek",()=>Math.Abs(decoder.PlaybackSession.Position.TotalSeconds-11)<.3);
                    await Click("tab.Now");
                    await Click("lyrics");
                    await Click("lyrics.file");
                    await Wait("lyrics-picker",()=>fileBrowser is { IsLoaded:true });
                    await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(lyricsFile));
                    await Wait("lyrics-loaded",()=>MainFocusEnabled && surface?.PlayerControlForValidation("lyrics.follow") is { IsEnabled:true });
                    var idle = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                    idle.Connected=1;
                    Receive(idle);
                    await Click("lyrics.follow");
                    await Wait("lyrics-row",()=>surface?.PlayerRowsForValidation("music.list.Lyrics")?.FocusIndexForValidation==2);
                    if (Current()?.Player != decoder || decoder.PlaybackSession.PlaybackState!=MediaPlaybackState.Paused)
                        throw new InvalidOperationException("Changing lyric focus disturbed playback");
                    await Click("main.next");
                    await Wait("lyrics-cleared",()=>Current() is { Ready:true, Player: { } next } && next!=decoder &&
                        surface?.PlayerControlForValidation("lyrics.follow")==null &&
                        surface?.PlayerRowsForValidation("music.list.Lyrics")==null);
                    Current()!.Player!.IsMuted=true;
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-pin-skip"))
                {
                    // Isolated A / missing B / C queue. Exercise the actual desktop
                    // pointer path after the interactive pin has taken ownership.
                    const string layout = "music.compact";
                    await PinAsync(id, layout);
                    var pin = pinned!;
                    await Wait("pin-ready", () => pin.IsCurrent && pin.Window.IsVisible && foreground &&
                        !switching && !savingPinnedAdjustment && !PinnedAdjustmentActive);
                    await BeginPinnedAdjustmentAsync();
                    await Wait("pin-adjust", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                    pinAdjustmentToolbar!.ClickThrough.IsOn = false;
                    await FinishPinnedAdjustmentAsync(save: true);
                    await Wait("pin-saved", () => !PinnedAdjustmentActive && foreground);
                    using var peer = CreateDesktopPeer();
                    await HideOnPeer(peer);
                    foreach (var (direction, fileName) in new[] { ("next", "Studio.wav"), ("prev", "Clock.wav") })
                    {
                        var key = layout + "." + direction;
                        await Wait(key + "-ready", () => pin.Window.DesktopInput && pin.Window.NativeInputEnabled &&
                            pin.Presenter?.PlayerControlForValidation(key) is { IsEnabled: true, IsLoaded: true, ActualWidth: > 0 });
                        var before = Current()!;
                        var button = pin.Presenter!.PlayerControlForValidation(key)!;
                        await WidgetRail.OverlayFrontend.WinUI.Validation.NativeContextProbeInput.ClickWindowElementAsync(
                            pin.Window.Handle, button, pin.Window.AutomationRoot);
                        await Wait(key + "-played", () => Current() is { Ready: true, Player: { } player } after &&
                            after != before && after.Definition.Source.Location?.EndsWith(fileName, StringComparison.OrdinalIgnoreCase) == true &&
                            player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        Current()!.Player!.IsMuted = true;
                        if (before.Player != null || visible || !pin.IsCurrent || MediaPlayerView.ResidentPlayers != 1)
                            throw new InvalidOperationException("Pin skip lost its window or kept a stale player");
                    }
                    ((MainWindow)App.Window!).ShowOverlay();
                    await Wait("pin-return", () => MainFocusEnabled && activeWidget == id && Current()?.Mounted?.PinViewport == false);
                    await UnpinAsync(save: false);
                    await CurrentSongMenu("stop");
                    await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-continuity"))
                {
                    await Wait("ready",()=>surface!.PlayerControlForValidation("main.seek") is {IsEnabled:true} &&
                        surface.ArtworkForValidation("main.art")!=null);
                    int frames=0, empty=0, reset=0, lost=0, wrongToggle=0, replaced=0, listBlank=0;
                    var priorArt=surface!.ArtworkForValidation("main.art");
                    bool checkArtwork=true, checkList=false;
                    void Measure(object? sender,object args)
                    {
                        frames++;
                        var cover=surface.ArtworkForValidation("main.art");
                        if (cover==null) empty++;
                        else if(checkArtwork && !ReferenceEquals(priorArt,cover)) replaced++;
                        // A modal makes the backdrop deliberately ineligible for
                        // input. Inspect its paint without asking it to take focus.
                        if (surface.CurrentBinding?.View.Root.Kind==ViewNodeKind.ModalLayer) return;
                        if (surface.PlayerControlForValidation("main.gain") is not Slider {Value:>0}) reset++;
                        if (surface.PlayerControlForValidation("main.seek")==null) lost++;
                        if (surface.PlayerControlForValidation("main.play") is not { } toggle ||
                            AutomationProperties.GetName(toggle)=="Play") wrongToggle++;
                        if(checkList && surface.PlayerRowsForValidation("music.list.Now")?.VisibleCoversForValidation is not >= 2)
                            listBlank++;
                    }
                    CompositionTarget.Rendering+=Measure;
                    try
                    {
                        await Click("tab.Search");
                        await Click("find");
                        await Wait("entered-options",()=>surface.PlayerControlForValidation("find.title")!=null);
                        await Click("back");
                        await Wait("options-return",()=>surface.PlayerControlForValidation("find")!=null);
                        await CurrentSongMenu("info");
                        await Wait("entered-info",()=>surface.PlayerControlForValidation("detail.sources")!=null);
                        await Click("back");
                        await Wait("info-return",()=>surface.PlayerControlForValidation("find")!=null);
                        await Click("settings");
                        await Click("prefs.close");
                        await Wait("closed",()=>!surface.HasClosingModal && MainFocusEnabled);
                        await Task.Delay(250);
                        Log($"navigation frames={frames} blank={empty} changed={replaced} gain={reset} seek={lost} play={wrongToggle}");
                        checkArtwork=false;
                        foreach(var key in new[]{"main.next","main.prev","main.next","main.prev"})
                        {
                            var before=Current();
                            await Click(key);
                            await Wait("skip",()=>Current() is {Ready:true,Player:{ } p} t && t!=before &&
                                p.PlaybackSession.PlaybackState==MediaPlaybackState.Playing && surface.PlayerControlForValidation("main.seek") is { IsEnabled:true });
                            Current()!.Player!.IsMuted=true;
                            await Task.Delay(160);
                        }
                        Log($"transport frames={frames} blank={empty} gain={reset} seek={lost} play={wrongToggle}");
                        await Click("tab.Now");
                        await Wait("queue-ready",()=>surface.PlayerRowsForValidation("music.list.Now") is {VisibleCoversForValidation:>=3});
                        var queue=surface.PlayerRowsForValidation("music.list.Now")!;
                        await Task.Delay(300);
                        var source=queue.ItemsForValidation;
                        var prior=queue.PresentedQueryForValidation;
                        var chosen=queue.PresentedOccurrenceKeysForValidation?[2];
                        if(!queue.EnterRowForValidation(2)) throw new InvalidOperationException("Row entry failed");
                        await Wait("third",()=>queue.FocusIndexForValidation==2 && queue.FocusedRow()!=null);
                        await RouteButtonAsync(ControllerButton.Menu,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.Menu,ControllerEventPhase.Released);
                        await Wait("next-menu",()=>FocusManager.GetFocusedElement(queue.XamlRoot) is FrameworkElement element &&
                            AutomationProperties.GetAutomationId(element).EndsWith(".Context.play.next",StringComparison.Ordinal));
                        checkList=true;
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Released);
                        await Wait("moved",()=>queue.PresentedQueryForValidation!=prior && queue.HasCurrentPresentedRowsForValidation);
                        await Task.Delay(450);
                        checkList=false;
                        Log($"queue blank={listBlank} sameSource={ReferenceEquals(source,queue.ItemsForValidation)} focus={queue.FocusIndexForValidation}");
                        if (!ReferenceEquals(source,queue.ItemsForValidation) || chosen!=null && queue.PresentedOccurrenceKeysForValidation?[1]!=chosen ||
                            queue.FocusIndexForValidation!=1 || listBlank+empty+replaced+reset+lost+wrongToggle!=0)
                            throw new InvalidOperationException("Frame continuity failure");
                    }
                    finally { CompositionTarget.Rendering-=Measure; }
                    await CurrentSongMenu("stop");
                    await Wait("released",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-player-menu"))
                {
                    await Wait("menu-player",()=>surface!.PlayerControlForValidation("main.play") is {IsEnabled:true});
                    bool Returned() => surface!.PlayerControlForValidation("current.more") is { } more &&
                        ReferenceEquals(FocusManager.GetFocusedElement(more.XamlRoot),more);
                    await Task.Delay(250);
                    await CaptureSettingsListAsync(surface!,path+".player.png");
                    await CurrentSongMenu("dismiss");
                    await Wait("menu-dismissed",Returned);
                    foreach (var option in new[]{"info","add","album","artist"})
                    {
                        await CurrentSongMenu(option);
                        await Wait("visited-"+option,()=>surface!.PlayerControlForValidation("back") is {IsLoaded:true} &&
                            (option switch {
                                "info" => surface.PlayerControlForValidation("detail.sources")!=null,
                                "add" => surface.PlayerControlForValidation("playlist.name")!=null,
                                "album" => surface.PlayerRowsForValidation("music.list.Album")!=null,
                                _ => surface.PlayerRowsForValidation("music.list.Artist")!=null
                            }));
                        if(Current()!=track || track.Player!.PlaybackSession.PlaybackState!=MediaPlaybackState.Playing)
                            throw new InvalidOperationException("Menu interrupted playback");
                        await Click("back");
                        await Wait("return-"+option, Returned);
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-stale-menu"))
                    {
                        var previous = track;
                        await Click("current.more");
                        await Wait("menu-before-advance",()=>surface!.HasTransientControl);
                        previous.Player!.PlaybackSession.Position = previous.Player.PlaybackSession.NaturalDuration - TimeSpan.FromSeconds(1.5);
                        await Wait("menu-retired",()=>!surface!.HasTransientControl && Current() is {Ready:true,Player:{ } p} fresh &&
                            fresh!=previous && p.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                        track=Current()!;
                        track.Player!.IsMuted=true;
                    }
                    await Click("main.play");
                    await Wait("menu-paused",()=>track.Player!.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                    await CurrentSongMenu("stop");
                    await Wait("menu-stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-track-info"))
                {
                    static IEnumerable<ViewNode> Inspect(ViewNode node)
                    {
                        yield return node;
                        foreach (var child in node.Children)
                            foreach (var part in Inspect(child)) yield return part;
                    }
                    ViewNode? Field(string key) => surface?.CurrentBinding is { } binding
                        ? Inspect(binding.View.Root).FirstOrDefault(n => n.Id == key) : null;
                    await Wait("info-playing",()=>Field("main.seek")!=null);
                    await CurrentSongMenu("info");
                    await Wait("info-details",()=>Field("details.channels")!=null && Field("details.size")!=null);
                    await Task.Delay(450);
                    await CaptureSettingsListAsync(surface!,path+".info.png");
                    if (Field("play.detail")!=null || Field("resume.detail")!=null ||
                        Field("details.rate")==null || Current()!=track)
                        throw new InvalidOperationException("Incorrect current track information");
                    await Click("back");
                    await Wait("left-info",()=>Field("details.title")==null);
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>MediaPlayerView.ResidentPlayers==0 && Current()==null);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-switch-geometry"))
                {
                    await Wait("ready",()=>surface?.PlayerControlForValidation("main.seek")!=null);
                    foreach (var key in new[]{"main.next","main.prev"})
                    {
                        var prior=Current();
                        await Stable(key,()=>surface?.PlayerControlForValidation(key),async ()=>
                        {
                            await Click(key);
                            await Wait("advanced",()=>Current() is { Ready:true, Player:{ } current } t && prior!=t &&
                                current.PlaybackSession.PlaybackState==MediaPlaybackState.Playing &&
                                surface?.PlayerControlForValidation("main.seek")!=null);
                            Current()!.Player!.IsMuted=true;
                        });
                    }
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>MediaPlayerView.ResidentPlayers==0 && Current()==null);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-prepared-queue"))
                {
                    // This profile starts with one local WAV followed by one linked song.
                    var root = Path.Combine(Path.GetDirectoryName(path)!, "music");
                    var folder = Path.Combine(root, "audio-cache");
                    if (!root.Contains("WidgetRail-Validation") || !root.Contains("aheadNative"))
                        throw new InvalidOperationException("Expected disposable queue fixture");
                    ImmediateHideRequested?.Invoke();
                    await Wait("hidden",()=>!visible && !App.Window!.AppWindow.IsVisible);
                    await Wait("prepared-next",()=>Directory.Exists(folder) &&
                        Directory.EnumerateFiles(folder).Any(f=>!f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)));
                    if (Current()!=track || MediaPlayerView.ResidentPlayers!=1 ||
                        track.Player.PlaybackSession.PlaybackState!=MediaPlaybackState.Playing)
                        throw new InvalidOperationException("Preloading disturbed current player");
                    track.Player.PlaybackSession.Position=track.Player.PlaybackSession.NaturalDuration-TimeSpan.FromMilliseconds(1250);
                    Log("approaching-end");
                    await Wait("playing-saved-next",()=>Current() is { Ready:true,Player:{ } next } item && item!=track &&
                        item.Definition.Source.Kind==MediaPlayerSourceKind.LocalFile &&
                        next.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                    if (visible || track.Player!=null || MediaPlayerView.ResidentPlayers!=1)
                        throw new InvalidOperationException("Hidden queue ownership");
                    track=Current()!;
                    track.Player!.IsMuted=true;
                    ((MainWindow)App.Window!).ShowOverlay();
                    await Wait("reattached",()=>MainFocusEnabled && track.Mounted!=null && track==Current());
                    await CurrentSongMenu("stop");
                    await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-pending-track"))
                {
                    // An isolated provider delays the second recording. Route real
                    // tab input through the bridge while the worker is waiting.
                    var root=Environment.GetEnvironmentVariable("WIDGETRAIL_MUSIC_LIBRARY_ROOT")!;
                    if (!root.Contains("WidgetRail-Validation") || !root.Contains("waitSong"))
                        throw new InvalidOperationException("Requires a delayed-track fixture");
                    if (Environment.GetCommandLineArgs().Contains("--native-manual-next"))
                        await Click("main.next");
                    else
                    {
                        await Wait("duration",()=>track.Player!.PlaybackSession.NaturalDuration.TotalSeconds>3);
                        track.Player.PlaybackSession.Position=track.Player.PlaybackSession.NaturalDuration-TimeSpan.FromSeconds(1.2);
                    }
                    await Wait("resolving",()=>File.Exists(Path.Combine(root,"waiting")));
                    await Task.Delay(200);
                    async Task ChangeTab(string name)
                    {
                        var start=timer.ElapsedMilliseconds;
                        await Click("tab."+name);
                        await Wait("selected-"+name,()=>surface?.CurrentBinding?.View.Root.Children
                            .SingleOrDefault(n=>n.Id=="tabs")?.Children.Any(n=>n.Id=="tab."+name && n.IsSelected==true)==true);
                        Log("tab-response-"+(timer.ElapsedMilliseconds-start));
                        if (File.Exists(Path.Combine(root,"finished")))
                            throw new InvalidOperationException("Tab waited for the provider");
                    }
                    await ChangeTab("Search");
                    await ChangeTab("Now");
                    if (Environment.GetCommandLineArgs().Contains("--native-cancel-pending"))
                    {
                        await CurrentSongMenu("stop");
                        await Wait("canceled",()=>File.Exists(Path.Combine(root,"finished")) && Current()==null);
                    }
                    else
                    {
                        await Wait("successor",()=>Current() is {Player:{} next} && next!=track.Player &&
                            next.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                        Current()!.Player!.IsMuted=true;
                        await CurrentSongMenu("stop");
                    }
                    await Wait("released",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (verifyCovers)
                {
                    await Click("tab.Now");
                    await CheckCover("now",surface!);
                }
                if (Environment.GetCommandLineArgs().Contains("--native-jumps"))
                {
                    async Task Press(ControllerButton button)
                    {
                        await RouteButtonAsync(button, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(button, ControllerEventPhase.Released);
                    }
                    bool Focused(string name) => surface?.PlayerControlForValidation(name) is { } element &&
                        ReferenceEquals(element,FocusManager.GetFocusedElement(element.XamlRoot));
                    await Wait("transport", () => surface?.PlayerControlForValidation("main.play")?.IsEnabled == true);
                    if (deepSearch)
                    {
                        bool HasX() => surface!.CaptureControllerGuide().Any(h=>h.Button==ControllerButton.X);
                        if (!earlyInput)
                            await Wait("player-guide",()=>MainFocusEnabled && surface!.IsGuidePresentationReady(true) && HasX());
                        Log($"first-X ready={surface!.IsGuidePresentationReady(true)} offered={HasX()} frame={surface.CurrentBinding?.Frame.Authority.SnapshotSequence} {libraryRows.GuideRowStateForValidation()}");
                    }
                    await Press(ControllerButton.X);
                    bool cancelPlayback = Environment.GetCommandLineArgs().Contains("--native-cancel-play");
                    bool externalPause = Environment.GetCommandLineArgs().Contains("--native-external-pause");
                    if (deepSearch) Log($"X-pending={libraryRows.PendingPlaybackForValidation}");
                    if (cancelPlayback || externalPause)
                    {
                        if (!libraryRows.PendingPlaybackForValidation)
                            throw new InvalidOperationException("Test requires an in-flight row replacement");
                        if (cancelPlayback) surface!.MoveFocus(FocusNavigationDirection.Down, false);
                        else track.Player.Pause();
                        await Task.Delay(750);
                        var expected = cancelPlayback ? MediaPlaybackState.Playing : MediaPlaybackState.Paused;
                        if (libraryRows.PendingPlaybackForValidation || track.Player.PlaybackSession.PlaybackState != expected ||
                            cancelPlayback && libraryRows.FocusIndexForValidation != 1)
                            throw new InvalidOperationException("An obsolete shortcut affected the new target");
                        Log("obsolete-X-rejected");
                        await CurrentSongMenu("stop");
                        await Wait("stopped", () => Current()==null && MediaPlayerView.ResidentPlayers==0);
                        Log("PASS");
                        return;
                    }
                    await Wait("paused-with-X", () => track.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    // Start from the stable paused publication. The preceding playback
                    // event can retire the old row lease while it is scrolling.
                    await Wait("paused-binding",()=>surface!.PlayerControlForValidation("main.play") is { } play &&
                        AutomationProperties.GetName(play)=="Play");
                    await Task.Delay(450);
                    bool searchJumps = deepSearch;
                    if (searchJumps)
                    {
                        await Click("tab.Search");
                        await Click("type.Songs");
                        await Wait("search-mounted",()=>surface?.PlayerRowsForValidation("music.list.Search") is
                            { HasCurrentPresentedRowsForValidation:true, IsLoaded:true });
                    }
                    var group = searchJumps ? "music.list.Search" : "music.list.Library";
                    var rows = surface!.PlayerRowsForValidation(group)!;
                    foreach (var index in new[] { 199, searchJumps ? 19999 : 252 })
                    {
                        if (rows == null || !rows.EnterRowForValidation(index)) throw new InvalidOperationException($"Cannot enter {group} at {index}");
                        await Wait("row-"+index, () => rows.FocusIndexForValidation==index && rows.FocusedRow()!=null);
                        await Task.Delay(350);
                        await CheckPlayerGuideAsync("row-" + index, Log);
                        double RowY() => ((FrameworkElement)FocusManager.GetFocusedElement(XamlRoot))
                            .TransformToVisual(rows.NativeViewport!).TransformPoint(default).Y;
                        double before=rows.NativeViewport!.VerticalOffset;
                        double startY = RowY();
                        var origin = rows.FocusedRow()!.Item.Key;
                        var initialRows = rows.VisibleRowsForValidation();
                        void CheckViewport()
                        {
                            // Across a recreated virtualized ListView the absolute
                            // extent is an estimate. Compare the visible content
                            // and position of every row, including clipped neighbors.
                            var returned = rows.VisibleRowsForValidation();
                            if (!initialRows.Any(r => r.Index == index && r.Key == origin) ||
                                initialRows.Length != returned.Length || Math.Abs(startY - RowY()) > 1 ||
                                initialRows.Zip(returned).Any(pair => pair.First.Index != pair.Second.Index ||
                                    pair.First.Key != pair.Second.Key || Math.Abs(pair.First.Y - pair.Second.Y) > 1 ||
                                    Math.Abs(pair.First.Height - pair.Second.Height) > 1))
                                throw new InvalidOperationException("Visible search rows changed: " +
                                    string.Join(", ",initialRows.Select(r=>$"{r.Index}@{r.Y:F1}")) + " to " +
                                    string.Join(", ",returned.Select(r=>$"{r.Index}@{r.Y:F1}")));
                        }
                        foreach (var (button,name) in new[] { (ControllerButton.LeftStick,searchJumps ? "search" : "filter.Songs"), (ControllerButton.RightStick,"main.play") })
                        {
                            await Press(button);
                            await Wait("jump-"+name,()=>Focused(name));
                            await CheckPlayerGuideAsync(name, Log);
                            await Press(button);
                            await Wait("return-"+index, () => rows.FocusIndexForValidation==index && rows.FocusedRow()!=null);
                            await Task.Delay(250);
                            if (Math.Abs(before-rows.NativeViewport!.VerticalOffset)>1 || Current()!=track ||
                                track.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Paused)
                                throw new InvalidOperationException($"Jump changed playback or the list offset {before} to {rows.NativeViewport.VerticalOffset}");
                            if (searchJumps) CheckViewport();
                        }
                        if (searchJumps)
                        {
                            if (Environment.GetCommandLineArgs().Contains("--native-search-trace"))
                            {
                                surface!.FocusTracePhasesOnly=true;
                                surface.FocusTrace = phase => File.AppendAllText(path+".trace",phase+"\n");
                            }
                            Log($"menu-origin index={index} offset={rows.NativeViewport!.VerticalOffset:F2} y={RowY():F2} initial={startY:F2}");
                            bool MenuOn(string action) => FocusManager.GetFocusedElement(XamlRoot) is FrameworkElement item &&
                                AutomationProperties.GetAutomationId(item).EndsWith(".Context."+action, StringComparison.Ordinal);
                            await Press(ControllerButton.Menu);
                            await Wait("row-menu",()=>MenuOn("play.next"));
                            surface.MoveFocus(FocusNavigationDirection.Down,false);
                            await Wait("menu-info",()=>MenuOn("info"));
                            await Press(ControllerButton.A);
                            await Wait("track-info",()=>MainFocusEnabled && surface.PlayerControlForValidation("detail.sources") is {IsLoaded:true});
                            await Task.Delay(400);
                            Validation.NativeContextProbeInput.Escape();
                            await Wait("track-info-back",()=>MainFocusEnabled && surface.PlayerRowsForValidation(group) is
                                { HasPendingNativeNavigation:false } restored && restored.FocusIndexForValidation==index &&
                                restored.FocusedRow()?.Item.Key==origin);
                            await Task.Delay(450);
                            rows=surface.PlayerRowsForValidation(group)!;
                            Log($"restored index={index} before={before:F1} after={rows.NativeViewport!.VerticalOffset:F1} startY={startY:F2} y={RowY():F2} viewport={rows.NativeViewport.ViewportHeight:F1} pending={surface.HasPendingMemoryRestore}");
                            surface.FocusTrace=null;
                            CheckViewport();
                            if (surface.HasPendingMemoryRestore || Current()!=track ||
                                track.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Paused)
                                throw new InvalidOperationException("Details changed playback or left a pending restoration");
                        }
                    }
                    await Press(ControllerButton.X);
                    await Wait("resumed-with-X", () => track.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                    await CurrentSongMenu("stop");
                    await Wait("stopped", () => Current()==null && MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-check-return"))
                {
                    var decoder = track.Player;
                    foreach (var playing in new[] { true, false, true })
                    {
                        await SelectAsync("settings", true);
                        await Wait("away", () => activeWidget == "settings" && track.Mounted == null);
                        if (playing) decoder.Play();
                        else decoder.Pause();
                        await Wait("background-command", () => decoder.PlaybackSession.PlaybackState ==
                            (playing ? MediaPlaybackState.Playing : MediaPlaybackState.Paused));
                        await Task.Delay(400);
                        await SelectAsync(id, true);
                        await Wait("music-return", () => activeWidget == id && track.Mounted != null &&
                            surface?.PlayerControlForValidation("main.play") is { IsEnabled: true });
                        await Task.Delay(600);
                        var button = surface!.PlayerControlForValidation("main.play")!;
                        var label = AutomationProperties.GetName(button);
                        Log("returned-label-" + label);
                        if (label != (playing ? "Pause" : "Play") || decoder != Current()?.Player)
                            throw new InvalidOperationException("Stale transport after reattaching the same player");
                    }
                }
                if (Environment.GetCommandLineArgs().Contains("--native-check-dock"))
                {
                    // Use the real hidden-dock command resolver and the bridge.
                    // A two-track fixture makes each direction unambiguous.
                    ImmediateHideRequested?.Invoke();
                    await Wait("dock-hidden", () => !visible && !App.Window!.AppWindow.IsVisible);
                    if (!Environment.GetCommandLineArgs().Contains("--native-immediate-dock"))
                        await Task.Delay(600); // Also exercise the settled, background worker.
                    var target = catalogItems.Single(entry => entry.Id == id);
                    Func<Task<TrayActionResult>>? Transport(string name) => DesktopCommands(target)
                        .SingleOrDefault(command => command.Id == "$native-playback" && command.Name == name)?.Invoke;
                    await Wait("native-dock-playing", () => Transport("Pause") != null);
                    var pause = Transport("Pause")!;
                    var sameDecoder = track.Player!;
                    if (!(await pause()).Handled) throw new InvalidOperationException("Dock pause rejected");
                    await Wait("native-dock-paused", () => Transport("Play") != null);
                    if (Environment.GetCommandLineArgs().Contains("--native-paused-expiry"))
                    {
                        // Inject a decoder failure into the isolated stream only.
                        // Neither a foreground presenter nor a flyout can rescue it.
                        await Wait("paused-session", () => track.StatePublication?.IsCompletedSuccessfully == true &&
                            track.Mounted == null && track.AudioOnly && track.Definition.Source.Kind == MediaPlayerSourceKind.StreamReference);
                        sameDecoder.PlaybackSession.Position = TimeSpan.FromSeconds(8);
                        await Wait("paused-seek", () => Math.Abs(sameDecoder.PlaybackSession.Position.TotalSeconds - 8) < .3);
                        await Task.Delay(400);
                        var failedRevision = track.Definition.Revision;
                        Log("expire-paused");
                        track.SimulateDecoderFailure();
                        await Wait("renewed-paused", () => Current() is { Ready:true, Player:{ } p } fresh &&
                            fresh.Definition.Revision > failedRevision && !fresh.Definition.Options.AutoPlay &&
                            p.PlaybackSession.PlaybackState == MediaPlaybackState.Paused && Transport("Play") != null &&
                            Math.Abs(p.PlaybackSession.Position.TotalSeconds - 8) < .4);
                        var recovered = Current()!;
                        recovered.Player!.Volume = 0;
                        await PublishedPlayerAsync(systemManager, "recovered-paused", recovered.Definition.SystemTitle, false);
                        if (visible || MediaPlayerView.ResidentPlayers != 1 || (await pause()).Handled ||
                            !(await Transport("Play")!()).Handled)
                            throw new InvalidOperationException("Hidden recovery did not retain the new player");
                        await Wait("renewed-playing", () => Transport("Pause") != null &&
                            recovered.Player.PlaybackSession.Position.TotalSeconds > 8.5);
                        await PublishedPlayerAsync(systemManager, "recovered-playing", recovered.Definition.SystemTitle);
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Wait("renewed-return", () => MainFocusEnabled && recovered.Mounted != null && recovered == Current());
                        await CurrentSongMenu("stop");
                        await Wait("renewed-stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        await PublishedPlayerAsync(systemManager, "recovered-stopped", null);
                        Log("PASS");
                        return;
                    }
                    if (verifyCovers)
                    {
                        using var dock = CreateDesktopStrip(1520, _ => { }, availableHeight: 920);
                        using var peer = new PinnedWidgetWindow("Offline cover validation");
                        peer.Place(new(64,120,1900,240));
                        peer.SetContent(dock.Panel);
                        peer.Show();
                        dock.SetShown(true);
                        try
                        {
                            if (Appearance.Contrast == ContrastPreference.High)
                            {
                                // The high-contrast dock intentionally uses static icons.
                                var slot = dock.Layout.Slots.Single(s => s.Id == id);
                                // Panel declarations remain available through the split menu.
                                if (slot.Actions || !slot.Split)
                                    throw new InvalidOperationException($"Expected compact split icon, got {slot}");
                                Log("dock-contrast-icon");
                            }
                            else await CheckCover("dock",dock.Panel);
                            if (Environment.GetCommandLineArgs().Contains("--native-panel-retirement"))
                            {
                                await CaptureSettingsListAsync(dock.Panel,path+".dock.png");
                                if (!await dock.TestOfferLossAsync()) throw new InvalidOperationException("Stale command appearance");
                            }
                        }
                        finally { dock.SetShown(false); }
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-inspect-dock"))
                    {
                        // For pointer inspection, keep the production strip visible in
                        // a dedicated test window without monitoring the desktop edge.
                        using var strip = CreateDesktopStrip(1520, _ => { }, availableHeight: 920);
                        // Keep this validation surface discoverable to accessibility
                        // clients. Production dock peers are hidden from task switching.
                        // Keep the popup inside the test window so a real pointer can
                        // operate it through the same XAML root on either rail edge.
                        var stage = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
                        strip.Panel.VerticalAlignment = Appearance.RailAtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                        stage.Children.Add(strip.Panel);
                        var dockWindow = new Window { Title = "WidgetRail music dock test", Content = stage };
                        dockWindow.AppWindow.MoveAndResize(new(80,80,(int)Math.Ceiling(Math.Max(strip.Width,540)*XamlRoot.RasterizationScale)+20,
                            (int)Math.Ceiling((strip.Height+440)*XamlRoot.RasterizationScale)+60));
                        dockWindow.Activate();
                        try
                        {
                        strip.SetShown(true);
                        Log("inspect-paused");
                        var deadline = timer.Elapsed + TimeSpan.FromSeconds(150);
                        if (Environment.GetCommandLineArgs().Contains("--native-inspect-skip"))
                        {
                            while (timer.Elapsed < deadline && (desktopPanel?.Presenter == null ||
                                sameDecoder.PlaybackSession.PlaybackState != MediaPlaybackState.Playing))
                                await Task.Delay(75);
                            if (timer.Elapsed >= deadline) throw new TimeoutException("No active dock popup");
                            Log("inspect-panel-playing");
                            while (timer.Elapsed < deadline && Current() == track) await Task.Delay(75);
                            await Wait("inspect-next", () => desktopPanel == null && Current() is { Ready: true, Player: { } p } next &&
                                next != track && p.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                            if (visible || track.Player != null || MediaPlayerView.ResidentPlayers != 1)
                                throw new InvalidOperationException("Unexpected playback ownership after panel close");
                            Current()!.Player!.IsMuted = true;
                            strip.DismissPopup();
                            ((MainWindow)App.Window!).ShowOverlay();
                            await Wait("inspect-return", () => MainFocusEnabled && Current()?.Mounted != null);
                            await CurrentSongMenu("stop");
                            await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                            Log("PASS");
                            return;
                        }
                        while (timer.Elapsed < deadline && sameDecoder.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
                            await Task.Delay(75);
                        Log("inspect-resume");
                        strip.Refresh?.Invoke();
                        while (timer.Elapsed < deadline && sameDecoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                            await Task.Delay(75);
                        Log("inspect-paused-again");
                        if (Environment.GetCommandLineArgs().Contains("--native-inspect-seek"))
                        {
                            var resumed = sameDecoder.PlaybackSession.Position;
                            while (timer.Elapsed < deadline && Math.Abs((sameDecoder.PlaybackSession.Position-resumed).TotalSeconds)<4)
                                await Task.Delay(75);
                            Log($"inspect-sought-{sameDecoder.PlaybackSession.Position.TotalSeconds:F1}");
                            if (sameDecoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused)
                                throw new InvalidOperationException("Pause lost after seek");
                            while (timer.Elapsed < deadline && desktopPanel != null) await Task.Delay(75);
                            Log("inspect-dismissed");
                        }
                        strip.DismissPopup();
                        if (timer.Elapsed >= deadline || Current()?.Player != sameDecoder)
                            throw new InvalidOperationException("No matching pointer playback cycle");
                        }
                        finally
                        {
                            strip.SetShown(false);
                            dockWindow.Close();
                        }
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-dock-panels"))
                    {
                        // Mount the real dock projection in a separate XAML root, without a
                        // timing dependency on cursor dwell, reveal or light dismissal.
                        foreach (var layout in new[] { "music.compact", "music.upcoming" })
                        {
                            using var probe = new PinnedWidgetWindow("Playback panel validation");
                            var body = new DesktopPanelBody { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                            probe.Place(new(64,120,600,560));
                            probe.SetContent(body);
                            probe.SetInteraction(true);
                            probe.Show();
                            var panelTarget = catalogItems.Single(entry => entry.Id == id);
                            var close = PresentDesktopPanel(panelTarget, panelTarget.DockPanels!.Single(p => p.LayoutId == layout),
                                body, () => !visible);
                            try
                            {
                                Button? PlayButton() => desktopPanel?.Presenter?.PlayerControlForValidation(layout+".play") as Button;
                                await Wait(layout + "-panel-ready", () => PlayButton() is { IsEnabled:true, IsLoaded:true } play &&
                                    AutomationProperties.GetName(play) == "Play" && track.Mounted?.PinViewport == true);
                                if (sameDecoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused || track.Player != sameDecoder)
                                    throw new InvalidOperationException("Panel open changed playback");
                                if (Environment.GetCommandLineArgs().Contains("--native-panel-retirement"))
                                {
                                    // This changes stopped state in the specified catalogue.
                                    // Require the private test profile and its nested catalogue.
                                    var root = Path.GetFullPath(options.SettingsRoot);
                                    var testBase = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                        "WidgetRail-Validation") + Path.DirectorySeparatorChar;
                                    if (!root.StartsWith(testBase,StringComparison.OrdinalIgnoreCase) ||
                                        !Path.GetFullPath(options.InstalledCatalogRoot).Equals(Path.Combine(root,"widgets"),StringComparison.OrdinalIgnoreCase))
                                        throw new InvalidOperationException("Panel retirement needs its own disposable catalogue");
                                    var stale = Transport("Play") ?? throw new InvalidOperationException("Missing transport");
                                    var panel = desktopPanel!;
                                    var before = panel.Presenter!;
                                    await CaptureSettingsListAsync(body,path+".panel.png");
                                    await PublishedPlayerAsync(systemManager,"before shutdown",track.Definition.SystemTitle,false);
                                    var naturalEnd = Environment.GetCommandLineArgs().Contains("--native-complete-queue");
                                    if (naturalEnd)
                                    {
                                        if (DesktopCommands(target).Any(c => c.Id=="next" && c.Invoke != null))
                                            throw new InvalidOperationException("Expected the final queue item");
                                        var session = sameDecoder.PlaybackSession;
                                        session.Position = session.NaturalDuration - TimeSpan.FromSeconds(1.5);
                                        await Wait("near-end",()=>Math.Abs((session.NaturalDuration-session.Position).TotalSeconds-1.5)<.3);
                                        ((IInvokeProvider)new ButtonAutomationPeer(PlayButton()!).GetPattern(PatternInterface.Invoke)).Invoke();
                                        await Wait("ending",()=>session.PlaybackState==MediaPlaybackState.Playing);
                                    }
                                    else await ChangeWidgetStoppedAsync(id,stopped:true);
                                    await Wait(naturalEnd ? "queue-retired" : "shutdown-retired",()=>Current()==null &&
                                        MediaPlayerView.ResidentPlayers==0 && desktopPanel==null &&
                                        !closingPanels.ContainsKey(id) && !before.IsLoaded);
                                    var currentTarget = catalogItems.Single(item=>item.Id==id);
                                    if (visible || panel.Selection?.IsCurrent==true || (await stale()).Handled ||
                                        currentTarget.IsStopped==naturalEnd ||
                                        DesktopCommands(currentTarget).Any(command=>command.Id==DesktopDockCommands.NativeTransport))
                                        throw new InvalidOperationException("Retired player retained its transport or selection");
                                    await PublishedPlayerAsync(systemManager,"after retirement",null);
                                    Log("PASS");
                                    return;
                                }
                                if (Environment.GetCommandLineArgs().Contains("--native-panel-seek"))
                                {
                                    // Use the native range peer while the main overlay is hidden.
                                    // The real dock popup is exercised separately with the pointer.
                                    Slider? Timeline() => desktopPanel?.Presenter?.PlayerControlForValidation(layout+".seek") as Slider;
                                    await Wait(layout+"-timeline", () =>
                                        Timeline() is { IsEnabled:true, ActualWidth: > 90 } &&
                                        sameDecoder.PlaybackSession.NaturalDuration.TotalSeconds > 30);
                                    var seek = Timeline()!;
                                    var fraction = layout == "music.compact" ? .60 : .30;
                                    var duration = sameDecoder.PlaybackSession.NaturalDuration.TotalSeconds;
                                    if (Math.Abs(seek.Value - 100 * sameDecoder.PlaybackSession.Position.TotalSeconds / duration) > 1)
                                        throw new InvalidOperationException("Reopened panel lost the current position");
                                    if (AutomationProperties.GetHelpText(seek) != "Press A to adjust.")
                                        throw new InvalidOperationException("Timeline announced its static placeholder");
                                    var peer = FrameworkElementAutomationPeer.CreatePeerForElement(seek);
                                    ((IRangeValueProvider)peer.GetPattern(PatternInterface.RangeValue)).SetValue(fraction * 100);
                                    await Wait(layout+"-sought", () =>
                                        Math.Abs(sameDecoder.PlaybackSession.Position.TotalSeconds / duration - fraction) < .06 &&
                                        Timeline() is { } currentSlider &&
                                        Math.Abs(currentSlider.Value - 100 * sameDecoder.PlaybackSession.Position.TotalSeconds / duration) < 1);
                                    if (visible || sameDecoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused ||
                                        track.Player != sameDecoder || MediaPlayerView.ResidentPlayers != 1)
                                        throw new InvalidOperationException("Panel seek changed the paused player");
                                    Log($"{layout}-paused-at-{sameDecoder.PlaybackSession.Position.TotalSeconds:F2}");
                                }
                                void InvokePlay() => ((IInvokeProvider)new ButtonAutomationPeer(PlayButton()!)
                                    .GetPattern(PatternInterface.Invoke)).Invoke();
                                InvokePlay();
                                await Wait(layout + "-panel-play", () => sameDecoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                                    PlayButton() is { } pauseButton && AutomationProperties.GetName(pauseButton)=="Pause");
                                InvokePlay();
                                await Wait(layout + "-panel-pause", () => sameDecoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                                if (layout == "music.upcoming" && Environment.GetCommandLineArgs().Contains("--native-panel-handoff"))
                                {
                                    // Hold the same transition gate as an in-flight pin release. No time-based
                                    // sleep is needed to exercise the gap between visual dismissal and revocation.
                                    var next = DesktopCommands(target).Single(command => command.Id == "next").Invoke!;
                                    var keyboard = Environment.GetCommandLineArgs().Contains("--native-panel-shortcut");
                                    var prior = preferences.TrayActions;
                                    if (keyboard)
                                        preferences = preferences with { TrayActions = prior.Assign(TrayDirection.Up,
                                            new(id, "next", target.PublisherId, Package: target.PackageId)) };
                                    Task pending;
                                    await transitions.WaitAsync(lifetime.Token);
                                    try
                                    {
                                        close();
                                        pending = keyboard ? InvokeKeyboardFavoriteAsync(KeyboardSlot(TrayDirection.Up)) : next();
                                        if (pending.IsCompleted || desktopPanel != null || !closingPanels.ContainsKey(id))
                                            throw new InvalidOperationException("Dock did not wait for the panel to retire");
                                        if (!keyboard && (await next()).Handled) throw new InvalidOperationException("Duplicate queued command");
                                        Log("handoff-pending");
                                    }
                                    finally { transitions.Release(); }
                                    try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
                                    finally { if (keyboard) preferences = preferences with { TrayActions = prior }; }
                                    if (!keyboard && !((Task<TrayActionResult>)pending).Result.Handled)
                                        throw new InvalidOperationException("Dock command lost during panel release");
                                    await Wait("handoff-playing", () => Current() is { Ready: true, Player: { } p } after &&
                                        after != track && after.Definition.Revision == track.Definition.Revision + 1 &&
                                        p.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                                    Current()!.Player!.IsMuted = true;
                                    if (visible || track.Player != null || MediaPlayerView.ResidentPlayers != 1 ||
                                        (await next()).Handled || closingPanels.ContainsKey(id))
                                        throw new InvalidOperationException("Stale offer, leaked selection or duplicate playback");
                                    ((MainWindow)App.Window!).ShowOverlay();
                                    await Wait("handoff-return", () => MainFocusEnabled && Current()?.Mounted != null);
                                    await CurrentSongMenu("stop");
                                    await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                                    Log("PASS");
                                    return;
                                }
                                if (Environment.GetCommandLineArgs().Contains("--native-panel-step"))
                                {
                                    var selected = desktopPanel!;
                                    var old = track;
                                    bool StillOpen()
                                    {
                                        if (desktopPanel != selected || selected.Closed || selected.Selection?.IsCurrent != true ||
                                            !ReferenceEquals(body.Content,selected.Presenter) || visible)
                                            throw new InvalidOperationException("Lost panel during skip: " + layout);
                                        return true;
                                    }
                                    async Task Hit(string suffix)
                                    {
                                        Button? ButtonForAction() => selected.Presenter?.PlayerControlForValidation(layout + suffix) as Button;
                                        await Wait(layout + suffix + "-ready", () => StillOpen() && ButtonForAction() is {IsEnabled:true});
                                        ((IInvokeProvider)new ButtonAutomationPeer(ButtonForAction()!).GetPattern(PatternInterface.Invoke)).Invoke();
                                    }
                                    bool missing = Environment.GetCommandLineArgs().Contains("--native-panel-missing");
                                    await Stable(layout,()=>selected.Presenter?.PlayerControlForValidation(layout+".next"),async ()=>
                                    {
                                        await Hit(".next");
                                        if (missing)
                                        {
                                            await Wait(layout+"-unavailable",()=> StillOpen() && Current()==null &&
                                                selected.Presenter?.PlayerControlForValidation(layout+".prev") is { IsEnabled:true } &&
                                                PlayButton()==null);
                                        }
                                        else
                                        {
                                            await Wait(layout+"-changed",()=> StillOpen() &&
                                                Current() is { Ready:true, Player: { } p } targetTrack && targetTrack!=old &&
                                                p.PlaybackSession.PlaybackState==MediaPlaybackState.Playing && PlayButton()!=null);
                                            Current()!.Player!.IsMuted=true;
                                        }
                                        var afterSkip=Current();
                                        await Hit(".prev");
                                        await Wait(layout+"-back",()=> StillOpen() && Current() is {Ready:true,Player:{ } p} back &&
                                            back!=old && back!=afterSkip && p.PlaybackSession.PlaybackState==MediaPlaybackState.Playing &&
                                            PlayButton() is { } button && AutomationProperties.GetName(button)=="Pause");
                                    });
                                    track=Current()!;
                                    track.Player!.IsMuted=true;
                                    InvokePlay();
                                    await Wait(layout+"-repaused",()=>StillOpen() && track.Player.PlaybackSession.PlaybackState==MediaPlaybackState.Paused);
                                    if (MediaPlayerView.ResidentPlayers!=1) throw new InvalidOperationException("Duplicate player");
                                    sameDecoder=track.Player;
                                    if (missing) break;
                                }
                            }
                            finally { close(); }
                            await Wait(layout + "-panel-retired", () => track.Mounted == null && desktopPanel == null);
                        }
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-panel-step"))
                    {
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Wait("panel-return",()=>MainFocusEnabled && track.Mounted!=null && track==Current());
                        await CurrentSongMenu("stop");
                        await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0);
                        Log("PASS");
                        return;
                    }
                    var positionAtPause = sameDecoder.PlaybackSession.Position;
                    if ((await pause()).Handled || !(await Transport("Play")!()).Handled)
                        throw new InvalidOperationException("Dock accepted stale pause or rejected resume");
                    await Wait("native-dock-resumed", () => Transport("Pause") != null &&
                        sameDecoder.PlaybackSession.Position > positionAtPause);
                    if (track.Player != sameDecoder || visible || MediaPlayerView.ResidentPlayers != 1)
                        throw new InvalidOperationException("Dock replaced current playback");
                    if (Environment.GetCommandLineArgs().Contains("--native-single-dock"))
                    {
                        if (DesktopCommands(target).Any(c => (c.Id is "previous" or "next") && c.Invoke != null))
                            throw new InvalidOperationException("One song offered a queue move");
                        if (Environment.GetCommandLineArgs().Contains("--native-demand-stream") &&
                            track.Definition.Source.Kind != MediaPlayerSourceKind.StreamReference)
                            throw new InvalidOperationException("Expected a real stream reference");
                        if (systemManager != null)
                        {
                            var shortDock = Environment.GetCommandLineArgs().Contains("--native-short-dock");
                            // Account for two compact neighbors plus the outer padding.
                            var minimum = 2 * Math.Clamp(dock.Size + 16, 50, 64) + 16;
                            using var strip = CreateDesktopStrip(1520, _ => { }, availableHeight: shortDock ? minimum : 920);
                            using var window = new PinnedWidgetWindow("Single-song transport");
                            window.Place(new(64,120,1900,240));
                            window.SetContent(strip.Panel);
                            window.Show();
                            strip.SetShown(true);
                            Button? Center() => strip.ActionForTest(DesktopDockCommands.NativeTransport);
                            bool Shows(Symbol symbol) => Center() is { IsLoaded:true, IsEnabled:true, ActualWidth:>0,
                                Content: FontIcon icon } button && AutomationProperties.GetName(button) == symbol.ToString() &&
                                icon.Glyph == char.ConvertFromUtf32((int)symbol) &&
                                strip.ActionForTest("previous")?.IsEnabled != true && strip.ActionForTest("next")?.IsEnabled != true;
                            if (shortDock)
                            {
                                var shape = strip.Layout.Slots.Single(s => s.Id == id);
                                Log($"short-dock icon={dock.Size} strip={strip.Width}x{strip.Height} tile={shape}");
                                if (!shape.Actions || shape.Panels is < 1 or > 2)
                                    throw new InvalidOperationException("Expected an interactive card at this icon size");
                            }
                            await Wait("rendered-pause", () => Shows(Symbol.Pause));
                            var center = Center()!;
                            var published = await PublishedPlayerAsync(systemManager, "resumed", track.Definition.SystemTitle);
                            if (published == null || !await published.TryPauseAsync())
                                throw new InvalidOperationException("Windows could not pause the fixture player");
                            await Wait("system-paused", () => Transport("Play") != null && Shows(Symbol.Play));
                            await PublishedPlayerAsync(systemManager, "paused", track.Definition.SystemTitle, false);
                            if (shortDock)
                            {
                                static TextBlock? StatusLine(DependencyObject root)
                                {
                                    if (root is TextBlock { Text: "Paused" } label) return label;
                                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                                        if (StatusLine(VisualTreeHelper.GetChild(root, i)) is { } match) return match;
                                    return null;
                                }
                                var slotIndex = Array.FindIndex(strip.Layout.Slots, s => s.Id == id);
                                var tile = strip.Buttons[slotIndex];
                                var slot = strip.Layout.Slots[slotIndex];
                                await Wait("short-status", () => StatusLine(tile) is { ActualHeight: > 0 });
                                var label = StatusLine(tile)!;
                                var box = label.TransformToVisual(tile).TransformBounds(new(0, 0, label.ActualWidth, label.ActualHeight));
                                Log($"short-dock label={box} body={tile.ActualWidth}x{tile.ActualHeight}");
                                if (label.IsTextTrimmed || box.Left < -1 || box.Top < -1 || box.Right > tile.ActualWidth + 1 ||
                                    box.Bottom > tile.ActualHeight + 1)
                                    throw new InvalidOperationException("Clipped playback status");
                                var lastEdge = center.TransformToVisual(tile).TransformPoint(new(center.ActualWidth, 0)).X;
                                foreach (var panel in new[] { "music.compact", "music.upcoming" }.Take(slot.Panels))
                                {
                                    var shortcut = strip.PanelForTest(panel) ??
                                        throw new InvalidOperationException($"Missing shortcut {panel}");
                                    var area = shortcut.TransformToVisual(tile).TransformBounds(new(0, 0, shortcut.ActualWidth, shortcut.ActualHeight));
                                    Log($"short-dock {panel}={area}");
                                    if (!shortcut.IsEnabled || area.Width < 32 || area.Height < 32 || area.Left < lastEdge - 1 ||
                                        area.Top < tile.ActualHeight - 1 || area.Right > slot.Width + 1 || area.Bottom > slot.Height + 1)
                                        throw new InvalidOperationException("Clipped or overlapping flyout shortcut");
                                    lastEdge = area.Right;
                                }
                            }
                            var play = Transport("Play")!;
                            if (center != Center()) throw new InvalidOperationException("Windows pause replaced the dock button");
                            var invoke = (IInvokeProvider)new ButtonAutomationPeer(center).GetPattern(PatternInterface.Invoke);
                            invoke.Invoke();
                            if (shortDock) invoke.Invoke(); // Two presses while the button still reads Play.
                            // MediaPlayer.Play returns before the decoder publishes Playing.
                            // Only then is a Play offer bound to the paused state stale.
                            await Wait("system-resumed", () => Transport("Pause") != null && Shows(Symbol.Pause));
                            if (center != Center()) throw new InvalidOperationException("Resume replaced the dock button");
                            if ((await play()).Handled)
                                throw new InvalidOperationException("Dock accepted stale Play after resume");
                            await PublishedPlayerAsync(systemManager, "playing", track.Definition.SystemTitle);
                            strip.SetShown(false);
                            window.Hide();
                        }
                        if (Current() != track || track.Player != sameDecoder || visible || MediaPlayerView.ResidentPlayers != 1)
                            throw new InvalidOperationException("Resuming replaced the player");
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Wait("single-return", () => MainFocusEnabled && track.Mounted != null && track == Current());
                        await CurrentSongMenu("stop");
                        await Wait("single-stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                        await PublishedPlayerAsync(systemManager, "stopped", null);
                        if ((await pause()).Handled || Transport("Play") != null || Transport("Pause") != null)
                            throw new InvalidOperationException("A retired session accepted input");
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-dock-buttons"))
                    {
                        // A fresh command lookup can pass while the rendered button
                        // still has a stale action. Exercise its actual Click handler.
                        using var strip = CreateDesktopStrip(1520, _ => { }, availableHeight: 920);
                        using var window = new PinnedWidgetWindow("Queue buttons");
                        window.Place(new(64,120,1900,240));
                        window.SetContent(strip.Panel);
                        window.Show();
                        strip.SetShown(true);
                        bool failedStep = Environment.GetCommandLineArgs().Contains("--native-failed-step");
                        try
                        {
                            await Wait("dock-buttons",()=>strip.ActionForTest("next") is { ActualWidth:>0 });
                            var directions = failedStep ? new[] { "next", Environment.GetCommandLineArgs().Contains("--native-skip-past") ? "next" : "previous" }
                                : new[] { "next", "previous", "next", "previous" };
                            int step=0;
                            foreach (var direction in directions)
                            {
                                var before=track.Definition.Revision;
                                var bar=strip.BarForTest(direction);
                                Log($"button-{direction} enabled={strip.ActionForTest(direction)?.IsEnabled} offered={DesktopCommands(target).Any(c=>c.Id==direction && c.Invoke!=null)}");
                                await Wait("enabled-"+direction,()=>strip.ActionForTest(direction) is {IsLoaded:true,IsEnabled:true});
                                var center=strip.ActionForTest(DesktopDockCommands.NativeTransport);
                                var adjacent=strip.ActionForTest(direction)!;
                                var startX=adjacent.TransformToVisual(strip.Panel).TransformPoint(default).X;
                                var started=bar.Started;
                                ((IInvokeProvider)new ButtonAutomationPeer(strip.ActionForTest(direction)!).GetPattern(PatternInterface.Invoke)).Invoke();
                                await Wait("clicked-"+direction,()=>started!=bar.Started);
                                await Wait("command-done-"+direction,()=>bar.Completed>bar.Started);
                                if (center == null || center != strip.ActionForTest(DesktopDockCommands.NativeTransport) ||
                                    adjacent != strip.ActionForTest(direction) ||
                                    Math.Abs(startX-adjacent.TransformToVisual(strip.Panel).TransformPoint(default).X) > 0.5)
                                    throw new InvalidOperationException("Dock action moved or was recreated during skip");
                                Log($"after-{direction} prev={strip.ActionForTest("previous")?.IsEnabled} next={strip.ActionForTest("next")?.IsEnabled}");
                                if (failedStep && ++step==1)
                                {
                                    await Wait("interrupted-queue",()=>Current()==null && MediaPlayerView.ResidentPlayers==0 &&
                                        strip.ActionForTest("next")?.IsEnabled==true && strip.ActionForTest("previous")?.IsEnabled==true &&
                                        strip.ActionForTest(DesktopDockCommands.NativeTransport) is { IsEnabled:false } &&
                                        Transport("Play")==null && Transport("Pause")==null);
                                    continue;
                                }
                                await Wait("playing-"+direction,()=>Current() is { Ready:true,Player:{ } p } c &&
                                    c.Definition.Revision>before && p.PlaybackSession.PlaybackState==MediaPlaybackState.Playing);
                                if (visible || track.Player!=null || MediaPlayerView.ResidentPlayers!=1)
                                    throw new InvalidOperationException("Dock playback owner lost");
                                track=Current()!;
                                track.Player!.IsMuted=true;
                                await Task.Delay(500);
                            }
                        }
                        finally { strip.SetShown(false); window.Hide(); }
                        if (failedStep)
                        {
                            ((MainWindow)App.Window!).ShowOverlay();
                            await Wait("recovered",()=>MainFocusEnabled && track.Mounted != null && track == Current());
                            await CurrentSongMenu("stop");
                            await Wait("stopped",()=>Current()==null && MediaPlayerView.ResidentPlayers==0 &&
                                !DesktopCommands(target).Any(c=>c.Invoke!=null));
                            Log("PASS");
                            return;
                        }
                    }
                    else foreach (var action in Enumerable.Range(0, Environment.GetCommandLineArgs().Contains("--native-rapid-dock") ? 20 : 2)
                        .Select(index => index % 2 == 0 ? "next" : "previous"))
                    {
                        if (Environment.GetCommandLineArgs().Contains("--native-check-paused-dock"))
                        {
                            track.Player!.Pause();
                            await Wait("paused-before-" + action, () =>
                                track.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                            await Task.Delay(400);
                        }
                        var item = catalogItems.Single(entry => entry.Id == id);
                        Func<Task<TrayActionResult>>? Resolve() => DesktopCommands(item)
                            .FirstOrDefault(command => command.Id == action)?.Invoke;
                        await Wait("dock-ready-" + action, () => Resolve() != null);
                        var command = Resolve()!;
                        var before = track.Definition.Revision;
                        var response = await command();
                        if (!response.Handled) throw new InvalidOperationException(action + " rejected: " + response.Reason);
                        await Wait("dock-playing-" + action, () => Current() is { Ready: true, Player: { } player } next &&
                            next.Definition.Revision > before && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        if (visible || track.Player != null || MediaPlayerView.ResidentPlayers != 1 || (await pause()).Handled ||
                            (await command()).Handled) throw new InvalidOperationException("Stale command or extra decoder");
                        track = Current()!;
                        track.Player!.IsMuted = true;
                    }
                    ((MainWindow)App.Window!).ShowOverlay();
                    // Wait for the reopened page to accept input before asking for a pin.
                    // A mounted viewport can still belong to the previous presentation.
                    await Wait("dock-return", () => MainFocusEnabled && activeWidget == id &&
                        track.Mounted != null && track == Current());
                }
                if (Environment.GetCommandLineArgs().Contains("--native-lyrics-pins"))
                {
                    // Fixture with the first track's timed sidecar. Verify the
                    // mounted presenter rather than just the serialized cues.
                    static TextBlock? Caption(DependencyObject root)
                    {
                        if (root is TextBlock block && AutomationProperties.GetAutomationId(block) == "Widget.music.lyrics.current")
                            return block;
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                            if (Caption(VisualTreeHelper.GetChild(root,i)) is { } match) return match;
                        return null;
                    }
                    // Use this mode for rapid playback handoffs. Ordinary external
                    // foreground return is tested separately by the foreground suite.
                    using var desktop = Environment.GetCommandLineArgs().Contains("--native-pin-peer") ? CreateDesktopPeer() : null;
                    var decoder = track.Player;
                    foreach (var layout in new[] { "music.compact", "music.cover", "music.upcoming", "music.lyrics" })
                    {
                        await PinAsync(id,layout);
                        await Wait(layout + "-attached", () => track.ViewCount == 2 && pinned?.Presenter is { IsLoaded:true });
                        bool checkWidth = Environment.GetCommandLineArgs().Contains("--native-minimum-pins");
                        if (checkWidth)
                        {
                            var pin = pinned!;
                            var commands = new HashSet<string>();
                            AddPinnedCommands(pin.Presenter!.CurrentBinding!.Frame.Descriptor, (_, key, _) => commands.Add(key));
                            if (commands.Contains("Pin." + layout) || commands.Count(k => k.StartsWith("Pin.music.", StringComparison.Ordinal)) != 3)
                                throw new InvalidOperationException("Pin menu must offer only the remaining music layouts");
                            await Wait(layout + "-adjustable", () => pin.IsCurrent && pin.Window.IsVisible && foreground &&
                                !switching && !savingPinnedAdjustment && !PinnedAdjustmentActive);
                            await BeginPinnedAdjustmentAsync();
                            if (!PinnedAdjustmentActive) throw new InvalidOperationException("Adjustment was not started");
                            await Wait(layout + "-adjust", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                            if (pinAdjustmentToolbar!.PendingClickThrough != true)
                                throw new InvalidOperationException("Unexpected initial click-through preference");
                            for (int step = 0; step < 16; step++)
                                StepPinnedPlacement(PinnedPlacementDirection.Left, resize: true);
                            await FinishPinnedAdjustmentAsync(save: true);
                            await Wait(layout + "-resized", () => foreground && !PinnedAdjustmentActive &&
                                Math.Abs(pin.Window.Bounds.Width / pin.Monitor.Scale - pin.Limits.MinWidth) < 1);
                        }
                        await EnterPinnedAsync();
                        await Wait(layout + "-focused", () => PinnedInputActive && track.Mounted?.PinViewport == true);
                        if (checkWidth)
                        {
                            await Task.Delay(200);
                            var view = pinned!.Presenter!;
                            foreach (var suffix in new[] { ".prev", ".play", ".next", ".seek" })
                            {
                                var control = view.PlayerControlForValidation(layout + suffix)
                                    ?? throw new InvalidOperationException("Missing pin control " + layout + suffix);
                                var bounds = control.TransformToVisual(view).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
                                File.AppendAllText(path, $"{layout}{suffix} {bounds} in {view.ActualWidth}x{view.ActualHeight}\n");
                                if (bounds.Left < -1 || bounds.Top < -1 || bounds.Right > view.ActualWidth + 1 || bounds.Bottom > view.ActualHeight + 1)
                                    throw new InvalidOperationException("Clipped control " + layout + suffix);
                            }
                        }
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.A,ControllerEventPhase.Released);
                        await Wait(layout + "-paused", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                        if (Environment.GetCommandLineArgs().Contains("--native-pin-transport"))
                        {
                            var view = pinned!.Presenter!;
                            var play = view.PlayerControlForValidation(layout + ".play")!;
                            var seek = view.PlayerControlForValidation(layout + ".seek") as Slider
                                ?? throw new InvalidOperationException("Missing seek control on " + layout);
                            var session = decoder.PlaybackSession;
                            var duration = session.NaturalDuration.TotalSeconds;
                            async Task Move(FocusNavigationDirection direction, Control target, string name)
                            {
                                view.MoveFocus(direction, false);
                                await Task.Delay(200);
                                var actual = FocusManager.GetFocusedElement(view.XamlRoot) as FrameworkElement;
                                string focused = actual == null ? "none" : AutomationProperties.GetAutomationId(actual);
                                Log($"pin-route {layout} {name} focus={focused}");
                                if (!ReferenceEquals(actual, target))
                                    throw new InvalidOperationException("Wrong focus after " + direction + " on " + layout);
                            }
                            async Task Press(ControllerButton key)
                            {
                                await RouteButtonAsync(key, ControllerEventPhase.Pressed);
                                await RouteButtonAsync(key, ControllerEventPhase.Released);
                                await Task.Delay(100);
                            }
                            await Move(FocusNavigationDirection.Up, seek, "seek");
                            if (duration <= 0 || seek.ActualWidth < 100 || !seek.IsEnabled)
                                throw new InvalidOperationException("Unusable seek bar on " + layout);
                            void TraceSeek(string stage) =>
                                Log($"seek-check {layout} {stage} value={seek.Value:F6} position={session.Position.TotalSeconds:F6} duration={duration:F3} enabled={seek.IsEnabled} hint={AutomationProperties.GetHelpText(seek)}");
                            var start = seek.Value;
                            var beforeSeek = session.Position.TotalSeconds;
                            TraceSeek("before");
                            await Press(ControllerButton.A);
                            TraceSeek("entered");
                            await Move(FocusNavigationDirection.Right, seek, "adjusting");
                            TraceSeek("right");
                            await Wait(layout + "-adjusted", () => seek.Value > start &&
                                Math.Abs(session.Position.TotalSeconds - Math.Min(duration, beforeSeek+5)) < .15 &&
                                Math.Abs(100 * session.Position.TotalSeconds / duration - seek.Value) < .25);
                            var adjusted = seek.Value;
                            await Press(ControllerButton.B);
                            if (!PinnedInputActive || !ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), seek) ||
                                session.PlaybackState != MediaPlaybackState.Paused || track.Player != decoder ||
                                Math.Abs(seek.Value-adjusted) > .25 || MediaPlayerView.ResidentPlayers != 1)
                                throw new InvalidOperationException("B closed the pin or lost the paused seek on " + layout);
                            await CaptureSettingsListAsync(view, path + "." + layout + ".png");
                            await Move(FocusNavigationDirection.Down, play, "play");
                            Log($"pin-transport {layout} width={seek.ActualWidth:F1} from={start:F2} to={adjusted:F2} seconds={session.Position.TotalSeconds:F2}");
                        }
                        ExitPinnedInteraction(restoreMain:true);
                        await Wait(layout + "-return", () => foreground && !PinnedInputActive && track.Mounted?.PinViewport == false);
                        if (desktop != null) await HideOnPeer(desktop);
                        else ImmediateHideRequested?.Invoke();
                        await Wait(layout + "-hidden", () => !visible && track.Mounted?.PinViewport == true);
                        if (verifyCovers && layout == "music.cover") await CheckCover("pin",pinned!.Presenter!);
                        if (checkWidth && (pinned!.Window.NativeInputEnabled || pinned.Window.DesktopInput))
                            throw new InvalidOperationException("Click-through pin intercepted desktop input");
                        if (Environment.GetCommandLineArgs().Contains("--native-pin-dock"))
                        {
                            // The four current music pins share one selection. A conflicting
                            // panel must remain unavailable, but the transport is independent.
                            var item = catalogItems.Single(entry => entry.Id == id);
                            if (item.DockPanels is not { Count: 2 } panels || panels.Any(p => !PanelPinned(item,p)))
                                throw new InvalidOperationException("Conflicting panel allowed with " + layout);
                            using var strip = CreateDesktopStrip(1520, _ => { }, availableHeight: 920);
                            using var window = new PinnedWidgetWindow("Pinned music transport");
                            window.Place(new(64,120,1900,240));
                            window.SetContent(strip.Panel);
                            window.Show();
                            strip.SetShown(true);
                            try
                            {
                                Button? Center() => strip.ActionForTest(DesktopDockCommands.NativeTransport);
                                bool Shows(Symbol symbol)
                                {
                                    var name = symbol.ToString();
                                    return Center() is { IsLoaded:true, IsEnabled:true, ActualWidth:>0, Content:FontIcon icon } center &&
                                        AutomationProperties.GetName(center) == name && icon.Glyph == char.ConvertFromUtf32((int)symbol) &&
                                        pinned?.Presenter?.PlayerControlForValidation(layout+".play") is Button pinButton &&
                                        AutomationProperties.GetName(pinButton) == name;
                                }
                                await Wait(layout+"-dock-ready", () => Shows(Symbol.Play));
                                foreach (var state in new[] { MediaPlaybackState.Playing, MediaPlaybackState.Paused })
                                {
                                    var center = Center()!;
                                    ((IInvokeProvider)new ButtonAutomationPeer(center).GetPattern(PatternInterface.Invoke)).Invoke();
                                    await Wait(layout+"-dock-"+state, () => decoder.PlaybackSession.PlaybackState == state &&
                                        Shows(state == MediaPlaybackState.Playing ? Symbol.Pause : Symbol.Play));
                                    await PublishedPlayerAsync(systemManager, layout + "-dock-" + state, track.Definition.SystemTitle,
                                        state == MediaPlaybackState.Playing);
                                    if (visible || Center() != center || track.Player != decoder || MediaPlayerView.ResidentPlayers != 1 ||
                                        pinned?.IsCurrent != true || track.Mounted?.PinViewport != true || desktopPanel != null)
                                        throw new InvalidOperationException("Dock displaced the pin or decoder");
                                    if (state == MediaPlaybackState.Playing && verifyCovers)
                                    {
                                        var tile = strip.Tiles.Single(t => t.Descriptor?.Id == id);
                                        await Wait(layout + "-live", () => tile.HasLiveFragment && tile.CoverForValidation != null);
                                        var presenter = tile.LivePresenter;
                                        var cover = tile.CoverForValidation;
                                        strip.SetShown(false);
                                        await Task.Delay(100);
                                        if (Center() != null || tile.ClockRunning || tile.HasLiveFragment || presenter?.RunningAnimations > 0 ||
                                            !ReferenceEquals(cover, tile.TestRetainedCover))
                                            throw new InvalidOperationException("Hidden dock retained live work or discarded the cover");
                                        strip.SetShown(true);
                                        if (!ReferenceEquals(cover, tile.CoverForValidation))
                                            throw new InvalidOperationException("Revealing the dock lost the current artwork");
                                        await Wait(layout + "-reveal", () => Shows(Symbol.Pause) && tile.HasLiveFragment);
                                        if (Center() == center)
                                            throw new InvalidOperationException("Reveal retained a retired control");
                                    }
                                }
                            }
                            finally { strip.SetShown(false); }
                        }
                        if (layout == "music.lyrics")
                        {
                            decoder.PlaybackSession.Position = TimeSpan.FromSeconds(12);
                            await Wait("cue-middle", () => Caption(pinned!.Presenter!)?.Text == "Middle");
                            decoder.PlaybackSession.Position = TimeSpan.FromSeconds(1);
                            await Wait("cue-rewind", () => Caption(pinned!.Presenter!)?.Text == "Opening");
                        }
                        decoder.Play();
                        await Wait(layout + "-playing", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        if (layout == "music.lyrics") await Wait("cue-advance", () => Caption(pinned!.Presenter!)?.Text == "Return");
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Wait(layout + "-reattached", () => visible && foreground && track.Mounted?.PinViewport == false);
                        await UnpinAsync(save:false);
                        await Wait(layout + "-released", () => track.ViewCount == 1);
                        if (Environment.GetCommandLineArgs().Contains("--native-pin-dock"))
                        {
                            var restored = catalogItems.Single(entry => entry.Id == id);
                            if (restored.DockPanels!.Any(p => PanelPinned(restored,p)))
                                throw new InvalidOperationException("Dock panel still blocked after unpinning " + layout);
                        }
                        if (track.Player != decoder || MediaPlayerView.ResidentPlayers != 1)
                            throw new InvalidOperationException("Pin replaced the decoder");
                    }
                    await CurrentSongMenu("stop");
                    await Wait("stopped", () => Current() == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                await Task.Delay(750);
                ImmediateHideRequested?.Invoke();
                await Wait("hidden", () => !visible && !App.Window!.AppWindow.IsVisible);
                for (int i = 0; i < 2; i++)
                {
                    track.Player!.PlaybackSession.Position = track.Player.PlaybackSession.NaturalDuration - TimeSpan.FromSeconds(1.5);
                    await Wait("hidden-advance", () => Current() is { Ready: true, Player: { } player } next &&
                        next.Definition.Revision > track.Definition.Revision && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                    if (visible || MediaPlayerView.ResidentPlayers != 1) throw new InvalidOperationException("Hidden decoder count");
                    if (track.Player != null) throw new InvalidOperationException("Previous decoder survived advancement.");
                    track = Current()!;
                    track.Player!.IsMuted = true;
                    await Task.Delay(700);
                }
                ((MainWindow)App.Window!).ShowOverlay();
                await Wait("reattached", () => visible && track.Mounted != null && track == Current());
                await CurrentSongMenu("stop");
                await Wait("stopped", () => MediaPlayerView.ResidentPlayers == 0 && Current() == null);
                Log("PASS");
            }
            catch (Exception e) { Log("FAIL " + e); }
        };
    }
}
