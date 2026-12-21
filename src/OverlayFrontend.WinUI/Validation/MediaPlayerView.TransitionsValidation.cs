using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Playback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    // Supply a local fixture with two supported audio tracks and embedded subtitles.
    internal async Task ValidateTrackOptionsAsync(MediaFullscreenLayer host, Action<string> log)
    {
        if (player?.Source is not MediaPlaybackItem item) throw new InvalidOperationException("Missing playback item");
        log($"streams audio={item.AudioTracks.Count} timed={item.TimedMetadataTracks.Count}");
        var retained = player;
        async Task Choose(string suffix)
        {
            RevealVideoControls();
            UpdateLayout();
            OpenPlaybackOptions();
            await Task.Delay(250);
            if (optionsMenu == null) throw new InvalidOperationException("Options did not open");
            var entries = optionsMenu.Items.OfType<MenuFlyoutItem>().Concat(
                optionsMenu.Items.OfType<MenuFlyoutSubItem>().SelectMany(group => group.Items.OfType<MenuFlyoutItem>()));
            var option = entries.SingleOrDefault(entry => AutomationProperties.GetAutomationId(entry) == "MediaPlayer.Options." + suffix)
                ?? throw new InvalidOperationException("Missing option " + suffix);
            option.Command.Execute(null);
            await Task.Delay(300);
            if (HasOptionsMenu || player != retained) throw new InvalidOperationException("Option failed " + suffix);
        }
        await Choose("audio.1");
        if (item.AudioTracks.SelectedIndex != 1) throw new InvalidOperationException("Audio selection did not change");
        await Choose("caption.0");
        if (item.TimedMetadataTracks.GetPresentationMode(0) != TimedMetadataTrackPresentationMode.PlatformPresented)
            throw new InvalidOperationException("Caption was not selected");
        await Choose("caption.off");
        if (item.TimedMetadataTracks.GetPresentationMode(0) != TimedMetadataTrackPresentationMode.Disabled)
            throw new InvalidOperationException("Caption was not disabled");
        log("audio-and-subtitles");
        var original = video.Stretch;
        var completion = ToggleExpandedAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!IsExpanded || host.IsTransitioning || changingPlacement) await Task.Delay(25, timeout.Token);
        await Choose("fit");
        if (video.Stretch != Stretch.UniformToFill || Math.Abs(stage.ActualWidth - card.ActualWidth) > 1)
            throw new InvalidOperationException("Video did not fill fullscreen");
        host.Close();
        await completion.WaitAsync(timeout.Token);
        if (video.Stretch != original || player != retained || item.AudioTracks.SelectedIndex != 1)
            throw new InvalidOperationException("Inline fit, playback or audio selection lost");
        log("fullscreen-crop-return");
    }

    internal async Task ValidateMatchedReturnAsync(MediaFullscreenLayer host, Action<string> log)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var decoder = player ?? throw new InvalidOperationException("No decoder");
        decoder.IsMuted = true;
        decoder.Play();
        while (!IsPlaying || host.BoundsOf(video) is not { Width:>0, Height:>0 }) await Task.Delay(20,timeout.Token);
        RevealVideoControls();
        if (!playbackOptions.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Options unavailable");
        await Task.Delay(150,timeout.Token);
        var original = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value, VideoAspectRatio);
        var parent = HasGallery ? body.Parent : card.Parent;
        var radius = card.CornerRadius;
        var sample = Shell.OverlayShellPage.ReturnSampler(video);
        var completion = ToggleExpandedAsync();
        while (!IsExpanded || host.IsTransitioning || changingPlacement) await Task.Delay(20,timeout.Token);
        var readings = new List<string>();
        var elapsed = Stopwatch.StartNew();
        var restored = 0;
        var unloaded = 0;
        var lostDecoder = false;
        void Detached(object sender, RoutedEventArgs args) => unloaded++;
        void Observe(object? _, object args)
        {
            if (!video.IsLoaded || host.BoundsOf(video) is not { } viewport) return;
            var inline = ReferenceEquals(parent, HasGallery ? body.Parent : card.Parent);
            if (inline && ++restored>4) return;
            lostDecoder |= !ReferenceEquals(decoder,video.MediaPlayer) || player != decoder;
            var picture = MediaTransitionGeometry.Fit(viewport, VideoAspectRatio);
            var chrome = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(inlineChrome);
            var focus = FocusManager.GetFocusedElement(XamlRoot);
            readings.Add($"{elapsed.ElapsedMilliseconds} inline={inline} viewport={viewport} picture={picture} clip={stage.Clip?.GetType().Name??"none"}/{card.Clip?.GetType().Name??"none"} radius={card.CornerRadius.TopLeft:F1} toolbar={videoChrome.Visible}/{chrome.Opacity:F2} focus={(ReferenceEquals(focus,playbackOptions)?"options":focus?.GetType().Name)} mounted={ReferenceEquals(decoder,video.MediaPlayer)}");
        }
        video.Unloaded += Detached;
        CompositionTarget.Rendering += Observe;
        try
        {
            var samples = sample();
            await Task.Delay(120,timeout.Token);
            var closing = elapsed.ElapsedMilliseconds;
            host.Route(ControllerButton.B, ControllerEventPhase.Pressed);
            host.Route(ControllerButton.B, ControllerEventPhase.Released);
            if (host.AnimatesReturnForValidation && !host.MediaEndpointMatches(original))
                throw new InvalidOperationException("Animated endpoint differs from original picture");
            await completion.WaitAsync(timeout.Token);
            var settled = elapsed.ElapsedMilliseconds;
            var pixels = await samples;
            log($"gallery={HasGallery} close={closing} settled={settled} unloaded={unloaded} {pixels}");
        }
        finally
        {
            video.Unloaded -= Detached;
            CompositionTarget.Rendering -= Observe;
            foreach (var frame in readings) log(frame);
        }
        var result = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value, VideoAspectRatio);
        if (lostDecoder || restored==0 || !ReferenceEquals(parent, HasGallery ? body.Parent : card.Parent) ||
            card.CornerRadius!=radius || !IsPlaying || !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),playbackOptions) ||
            Math.Abs(result.X-original.X)>1 || Math.Abs(result.Y-original.Y)>1 ||
            Math.Abs(result.Width-original.Width)>1 || Math.Abs(result.Height-original.Height)>1)
            throw new InvalidOperationException("Player, parent, frame, focus or picture changed after return");
        log("matched-return-ok");
    }

    internal async Task ValidateResizeReturnAsync(MediaFullscreenLayer host, Action<string> log)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var retained = player ?? throw new InvalidOperationException("Missing decoder");
        var track = Track ?? throw new InvalidOperationException("Missing track");
        retained.IsMuted = true;
        // A decoder can be ready before its first attached frame has layout.
        while (host.BoundsOf(video) is not { Width: >0, Height: >0 } || ActualWidth <= 0 || ActualHeight <= 0)
            await Task.Delay(20,timeout.Token);
        var width = ActualWidth;
        var height = ActualHeight;
        var originalWidth = MaxWidth;
        var originalHeight = MaxHeight;
        foreach (var crop in new[] { false, true })
        {
            if (crop) retained.Play(); else retained.Pause();
            while (IsPlaying != crop) await Task.Delay(20,timeout.Token);
            RevealVideoControls();
            if (!playbackOptions.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Missing options focus");
            while (!ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),playbackOptions) ||
                host.BoundsOf(video) is not { Width:>0, Height:>0 }) await Task.Delay(20,timeout.Token);
            var opening = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value,VideoAspectRatio);
            var completion = ToggleExpandedAsync();
            while (!IsExpanded || host.IsTransitioning || changingPlacement) await Task.Delay(20,timeout.Token);
            if (crop)
            {
                ToggleFullscreenFit();
                if (!cropFullscreen) throw new InvalidOperationException("Missing crop");
            }
            card.UpdateLayout();
            var viewport = host.BoundsOf(video)!.Value;
            // Resize the real hidden inline destination without changing Windows
            // display settings or resizing the user's foreground application.
            if (crop) MaxHeight = height * .68;
            else MaxWidth = width * .72;
            await Task.Delay(150,timeout.Token);
            var positionBefore = retained.PlaybackSession.Position;
            if (crop) Validation.NativeContextProbeInput.Escape();
            else host.Close();
            while (!host.IsClosing && host.IsOpen) await Task.Delay(10,timeout.Token);
            var target = Content is Border { Child:FrameworkElement slot } ? FittedGalleryBounds(host,slot) : null;
            if (host.AnimatesReturnForValidation)
            {
                if (target == null) throw new InvalidOperationException("Lost return slot on resize");
                log($"resize-{crop} {host.ReturnGeometryForValidation(stage, viewport, VideoAspectRatio)}");
            }
            await completion.WaitAsync(timeout.Token);
            await Task.Delay(180,timeout.Token);
            var after = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value, VideoAspectRatio);
            log($"resize crop={crop} opening={opening} target={target} after={after} focus={ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),playbackOptions)}");
            if (after.Width >= opening.Width - 10 || after.Height >= opening.Height - 10 ||
                target is { } destination && (Math.Abs(destination.X-after.X)>1 || Math.Abs(destination.Y-after.Y)>1 ||
                    Math.Abs(destination.Width-after.Width)>1 || Math.Abs(destination.Height-after.Height)>1) ||
                player != retained || Track != track || mountedPlayer != retained || IsPlaying != crop ||
                !crop && Math.Abs((retained.PlaybackSession.Position-positionBefore).TotalSeconds)>.1 ||
                !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),playbackOptions))
                throw new InvalidOperationException("Resized destination did not settle at the animated endpoint");
            MaxWidth = originalWidth;
            MaxHeight = originalHeight;
            UpdateLayout();
            await Task.Delay(250,timeout.Token);
        }
    }

    internal async Task ValidateTransportBackAsync(MediaFullscreenLayer host, Action<string> log)
    {
        var retained = player ?? throw new InvalidOperationException("No decoder");
        var track = Track ?? throw new InvalidOperationException("No track");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        async Task Until(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(25,timeout.Token);
        }
        void Press(ControllerButton button)
        {
            if (!host.Route(button,ControllerEventPhase.Pressed) || !host.Route(button,ControllerEventPhase.Released))
                throw new InvalidOperationException("Fullscreen did not own " + button);
        }
        void Require(bool condition, string name)
        {
            var selected = FocusManager.GetFocusedElement(XamlRoot) as Control;
            log($"{name} expanded={IsExpanded} adjusting={adjustingVolume} visible={videoChrome.Visible} menu={HasOptionsMenu} focus={selected?.GetType().Name}");
            if (!condition || player != retained || mountedPlayer != retained || track != Track)
                throw new InvalidOperationException(name);
        }
        bool On(Control expected) => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),expected);
        retained.IsMuted = true;
        retained.Play();
        await Until(() => IsPlaying);
        RevealVideoControls();
        if (!playbackOptions.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Missing playback options");
        var completion = ToggleExpandedAsync();
        await Until(() => IsExpanded && !host.IsTransitioning && !changingPlacement && On(playbackOptions));
        if (!volume.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Volume unavailable");
        Press(ControllerButton.A);
        Require(adjustingVolume && On(volume), "volume-entered");
        await Task.Delay(3400,timeout.Token);
        Require(adjustingVolume && videoChrome.Visible && On(volume) && IsPlaying, "volume-active-at-idle");
        Press(ControllerButton.B);
        Require(!adjustingVolume && IsExpanded && On(volume), "volume-first-back");
        Press(ControllerButton.A);
        Require(adjustingVolume, "volume-again");
        Validation.NativeContextProbeInput.Escape();
        await Task.Delay(500,timeout.Token);
        Require(!adjustingVolume && IsExpanded && On(volume) && !host.IsTransitioning, "volume-first-escape");
        Press(ControllerButton.A);
        if (!playbackOptions.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Options unavailable");
        await Task.Delay(100,timeout.Token);
        Require(!adjustingVolume && On(playbackOptions), "volume-focus-exit");
        Press(ControllerButton.A);
        await Until(() => HasOptionsMenu);
        await Task.Delay(3400,timeout.Token);
        Require(HasOptionsMenu && videoChrome.Visible && IsPlaying, "menu-active-at-idle");
        Validation.NativeContextProbeInput.Escape();
        await Task.Delay(450,timeout.Token);
        Require(!HasOptionsMenu && IsExpanded && On(playbackOptions), "menu-first-escape");
        Validation.NativeContextProbeInput.Escape();
        await completion.WaitAsync(timeout.Token);
        await Task.Delay(300,timeout.Token);
        Require(!IsExpanded && !adjustingVolume && On(playbackOptions) && IsPlaying, "fullscreen-second-escape");
    }

    internal async Task ValidatePictureInputAsync(MediaFullscreenLayer host, Action<string> log)
    {
        var decoder = player ?? throw new InvalidOperationException("Missing native player");
        var session = decoder.PlaybackSession;
        decoder.IsMuted = true;
        decoder.Pause();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        async Task WaitFor(string name, Func<bool> predicate)
        {
            var end = Environment.TickCount64 + 7000;
            while (!predicate())
            {
                if (Environment.TickCount64 >= end)
                    throw new TimeoutException($"{name} state={session.PlaybackState} visible={videoChrome.Visible} options={HasOptionsMenu}");
                await Task.Delay(24, timeout.Token);
            }
        }
        void SamePlayer(bool playing, bool expanded)
        {
            if (IsPlaying != playing || IsExpanded != expanded || mountedPlayer != decoder || player != decoder ||
                !CurrentPlaybackView || MediaPlayerView.ResidentPlayers != 1)
                throw new InvalidOperationException($"Unexpected player state playing={IsPlaying} expanded={IsExpanded}");
        }
        Windows.Foundation.Point Center() => new(video.ActualWidth * .5, video.ActualHeight * .5);
        async Task CheckClicks(bool expanded)
        {
            await WaitFor("video paused", () => session.PlaybackState == MediaPlaybackState.Paused);
            await Validation.NativeContextProbeInput.HoverAsync(video, async () =>
            {
                var center = Center();
                await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                await WaitFor("start from picture", () => IsPlaying && videoChrome.Visible);
                await WaitFor("toolbar idle", () => !videoChrome.Visible);
                await Task.Delay(200);
                SamePlayer(true, expanded);
                await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                await WaitFor("pause from hidden", () => session.PlaybackState == MediaPlaybackState.Paused && videoChrome.Visible);
                var paused = session.Position;
                await Task.Delay(620);
                SamePlayer(false, expanded);
                if (Math.Abs((session.Position - paused).TotalMilliseconds) > 180)
                    throw new InvalidOperationException("Paused click drifted");
                await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                await WaitFor("resume from picture", () => IsPlaying && session.Position > paused + TimeSpan.FromMilliseconds(150));
                SamePlayer(true, expanded);
                await Task.Delay(570);
                await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                await WaitFor("pause with toolbar", () => session.PlaybackState == MediaPlaybackState.Paused);
                log($"picture-{(expanded ? "fullscreen" : "inline")}-pause-resume at={paused.TotalMilliseconds:F0}");

                // Respect the user's double-click interval. WinUI can recognize the
                // pair as Tap then DoubleTap, or as two complete single taps.
                await Task.Delay(650, timeout.Token);
                int taps = 0, doubles = 0;
                TappedEventHandler tap = (_, _) => taps++;
                DoubleTappedEventHandler pair = (_, _) => doubles++;
                video.AddHandler(UIElement.TappedEvent, tap, true);
                video.AddHandler(UIElement.DoubleTappedEvent, pair, true);
                try
                {
                    await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                    await Validation.NativeContextProbeInput.LeftClickAsync(video, center);
                    await Task.Delay(320, timeout.Token);
                    log($"picture-pair expanded={expanded} taps={taps} double={doubles} playing={IsPlaying}");
                    if (taps + doubles != 2 || taps == 0)
                        throw new InvalidOperationException("Both picture gestures must reach the player");
                    SamePlayer(taps == 1, expanded);
                    if (IsPlaying)
                    {
                        decoder.Pause();
                        await WaitFor("pause after pair", () => session.PlaybackState == MediaPlaybackState.Paused);
                    }
                }
                finally
                {
                    video.RemoveHandler(UIElement.TappedEvent, tap);
                    video.RemoveHandler(UIElement.DoubleTappedEvent, pair);
                }
            });
        }

        await WaitFor("picture ready", () => CanClickPicture && session.PlaybackState == MediaPlaybackState.Paused);
        await Task.Delay(350);
        await CheckClicks(false);
        var point = Center();
        await Validation.NativeContextProbeInput.PointerGestureAsync(video, point, new(point.X + 80, point.Y), returnToStart:true);
        SamePlayer(false, false);
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        await Validation.NativeContextProbeInput.ClickWindowElementAsync(hwnd, video, right:true);
        SamePlayer(false, false);
        log("picture-drag-right");
        OpenPlaybackOptions();
        await WaitFor("playback menu", () => HasOptionsMenu);
        await Validation.NativeContextProbeInput.ClickWindowElementAsync(hwnd, video);
        await WaitFor("light dismiss", () => !HasOptionsMenu);
        SamePlayer(false, false);
        log("picture-dismiss");
        Task? completion = null;
        await Validation.NativeContextProbeInput.LeftClickAsync(video, point, () => completion = ToggleExpandedAsync());
        await WaitFor("fullscreen interruption", () => IsExpanded && !host.IsTransitioning && !changingPlacement);
        SamePlayer(false, true);
        log("picture-press-across-expansion");
        await CheckClicks(true);
        TappedEventHandler observeReturn = (_, args) =>
            log($"picture-return-tap handled={args.Handled} transitioning={host.IsTransitioning} expanded={IsExpanded}");
        video.AddHandler(UIElement.TappedEvent, observeReturn, true);
        try
        {
            await Validation.NativeContextProbeInput.LeftClickAsync(video, Center(), () =>
            {
                SamePlayer(false, true);
                host.Close();
            });
            await completion!.WaitAsync(timeout.Token);
        }
        finally { video.RemoveHandler(UIElement.TappedEvent, observeReturn); }
        await Task.Delay(300);
        SamePlayer(false, false);
        log("picture-press-across-return");
    }

    // Exercise the actual SDK player. The standalone media fixture does not
    // bind a persistent track, so it has no live inline return destination.
    internal async Task ValidateInlineReturnAsync(MediaFullscreenLayer host, Action<string> log)
    {
        var retained = player ?? throw new InvalidOperationException("No decoder");
        var track = Track ?? throw new InvalidOperationException("No track");
        var originalOpacity = card.Opacity;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        foreach (var mode in new[] { "fit", "playing-fit", "crop", "missing", "reopen" })
        {
            var playing = mode is "crop" or "playing-fit";
            if (playing) retained.Play(); else retained.Pause();
            while (IsPlaying != playing) await Task.Delay(20, timeout.Token);
            RevealVideoControls();
            UpdateLayout();
            if (!playbackOptions.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Options not focusable");
            await Task.Delay(150, timeout.Token);
            var before = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value, VideoAspectRatio);
            var sample = mode != "missing" && Environment.GetCommandLineArgs().Contains("--native-return-pixels")
                ? Shell.OverlayShellPage.ReturnSampler(video) : null;
            var completion = ToggleExpandedAsync();
            while (!IsExpanded || host.IsTransitioning || changingPlacement) await Task.Delay(20, timeout.Token);
            if (Content is not Border slot || slot.Child == null) throw new InvalidOperationException("Missing return slot");
            if (mode == "crop")
            {
                ToggleFullscreenFit();
                UpdateLayout();
                if (!cropFullscreen) throw new InvalidOperationException("Crop not active");
            }
            if (mode == "missing") slot.Child = null;
            await Task.Delay(150, timeout.Token);
            if (sample != null)
            {
                var expanded = Shell.OverlayShellPage.ReturnSampler(video);
                var screen = App.Window!.AppWindow;
                log($"expanded-{mode} viewport={ValidationVideoRootBounds} window={screen.Position.X},{screen.Position.Y},{screen.Size.Width},{screen.Size.Height} {await expanded()}");
            }
            var sampleClock = Stopwatch.StartNew();
            var samples = sample?.Invoke();
            if (samples != null) await Task.Delay(120, timeout.Token);
            long closeAt = sampleClock.ElapsedMilliseconds, restoredAt;
            var frames = new List<string>();
            var coordinates = ValidationVideoRootBounds;
            var viewport = host.BoundsOf(video)!.Value;
            double opacity = card.Opacity;
            void Observe(object? _, object args)
            {
                opacity = Math.Min(opacity, card.Opacity);
                if (samples == null || !video.IsLoaded) return;
                var box = ValidationVideoRootBounds;
                if (coordinates == box) return;
                coordinates = box;
                frames.Add($"{sampleClock.ElapsedMilliseconds}:{box.X:F0},{box.Y:F0},{box.Width:F0},{box.Height:F0}");
            }
            CompositionTarget.Rendering += Observe;
            try
            {
                if (mode == "fit")
                {
                    host.Route(ControllerButton.B, ControllerEventPhase.Pressed);
                    host.Route(ControllerButton.B, ControllerEventPhase.Released);
                }
                else host.Close();
                if (host.AnimatesReturnForValidation && mode != "missing")
                {
                    var endpoint = host.ReturnGeometryForValidation(stage, viewport, VideoAspectRatio);
                    if (endpoint == "absent") throw new InvalidOperationException("No return target for " + mode);
                    log($"endpoint-{mode} {endpoint}");
                }
                await completion.WaitAsync(timeout.Token);
                restoredAt = sampleClock.ElapsedMilliseconds;
                await Task.Delay(120, timeout.Token);
            }
            finally { CompositionTarget.Rendering -= Observe; }
            if (samples != null)
            {
                log($"return-{mode} {await samples} close={closeAt} restored={restoredAt} root={ValidationVideoRootBounds}");
                log($"motion-{mode} {string.Join(" ",frames)}");
            }
            var after = MediaTransitionGeometry.Fit(host.BoundsOf(video)!.Value, VideoAspectRatio);
            log($"return-{mode} minimum-opacity={opacity:F2} before={before} after={after}");
            if (Math.Abs(before.X - after.X) > 1 || Math.Abs(before.Y - after.Y) > 1 ||
                Math.Abs(before.Width - after.Width) > 1 || Math.Abs(before.Height - after.Height) > 1 ||
                card.Opacity != originalOpacity || Track != track || player != retained || mountedPlayer != retained ||
                IsPlaying != playing || !ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), playbackOptions))
                throw new InvalidOperationException("Fullscreen return lost picture bounds, state or focus in " + mode);
            if (mode == "missing" && host.AnimatesReturnForValidation && opacity > .95)
                throw new InvalidOperationException("Missing destination did not fade");
            if (mode != "missing" && opacity != originalOpacity)
                throw new InvalidOperationException("Valid destination unexpectedly faded");
        }
        for (int i = 0; i < 3; i++)
        {
            var completion = ToggleExpandedAsync();
            if (i > 0) await Task.Delay(i * 35, timeout.Token);
            if (!host.Route(ControllerButton.B, ControllerEventPhase.Pressed))
                throw new InvalidOperationException("Rapid return lost fullscreen input");
            host.Route(ControllerButton.B, ControllerEventPhase.Released);
            await completion.WaitAsync(timeout.Token);
            if (host.IsOpen || changingPlacement || player != retained || Track != track ||
                mountedPlayer != retained || card.Opacity != originalOpacity || IsPlaying ||
                !ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), playbackOptions))
                throw new InvalidOperationException("Rapid reversal lost paused player or focus at step " + i);
        }
        log("return-rapid");
    }

    internal async Task ValidateNativeTransitionsAsync(string mp4, string result)
    {
        var checks = new List<string>();
        var frames = new List<object>();
        var clock = Stopwatch.StartNew();
        var phase = "loading";
        var unloads = 0;
        var strict = Environment.GetCommandLineArgs().Contains("--assert-resident-video");
        DependencyObject? retainedParent = null;
        double renderWidth = 0, renderHeight = 0;
        var renderChanged = false;
        video.Unloaded += OnUnload;
        CompositionTarget.Rendering += OnFrame;
        try
        {
            SetActive(true, true);
            var loop = !Environment.GetCommandLineArgs().Contains("--frame-study-no-loop");
            var definition = new MediaPlayerDefinition(MediaPlayerSource.LocalFile(mp4), new(Muted: true, Loop: loop));
            Apply(_ => Task.FromResult(new HostMediaPlayerSource(definition, new Uri(mp4).AbsoluteUri)), definition, () => true);
            await Until(() => player?.PlaybackSession.NaturalVideoWidth > 0);
            await Task.Delay(500);
            var parent = video.Parent;
            var width = video.ActualWidth; var height = video.ActualHeight;
            var host = MediaFullscreenLayer.Find(this)!;
            var origin = host.BoundsOf(video)!.Value;
            var retained = player;
            if (Environment.GetCommandLineArgs().Contains("--native-frame-study"))
            {
                var studyStart = Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--frame-study-start");
                if (studyStart != null)
                {
                    if (!int.TryParse(studyStart, out var seconds) || seconds < 0 ||
                        seconds >= player!.PlaybackSession.NaturalDuration.TotalSeconds)
                        throw new ArgumentOutOfRangeException(nameof(studyStart));
                    player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
                    await Task.Delay(800);
                }
                await Shell.OverlayShellPage.StudyPlaybackFramesAsync(result, this, player!, host);
                if (!ReferenceEquals(player, retained))
                    throw new InvalidOperationException("Playback study replaced the original decoder.");
                checks.Add("Sampled playback with the same decoder");
            }
            unloads = 0; // Initial placement is complete; measure fullscreen handoffs only.
            retainedParent = parent; renderWidth = width; renderHeight = height;
            // A fresh video can start with the toolbar collapsed. Exercise the
            // same reveal path as keyboard input before testing return focus.
            RevealVideoControls();
            UpdateLayout();
            if (!playbackOptions.Focus(FocusState.Keyboard) ||
                !ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), playbackOptions))
                throw new InvalidOperationException("Playback options did not take focus before expansion.");
            await File.WriteAllTextAsync(result + ".ready", "ready");
            await Until(() => File.Exists(result + ".go"));
            bool soak = Environment.GetCommandLineArgs().Contains("--native-player-soak");
            int dwell = soak ? 180 : 600;
            for (var cycle = 0; cycle < (soak ? 50 : 4); cycle++)
            {
                var playing = cycle % 2 == 1;
                if (playing) player!.Play(); else player!.Pause();
                await Until(() => IsPlaying == playing);
                phase = $"cycle-{cycle}-inline"; await Task.Delay(dwell);
                phase = $"cycle-{cycle}-enter";
                var completion = ToggleExpandedAsync();
                await Until(() => IsExpanded && !host.IsTransitioning && !changingPlacement);
                phase = $"cycle-{cycle}-expanded"; await Task.Delay(dwell);
                phase = $"cycle-{cycle}-exit"; host.Close(); await completion;
                if (!string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(host)))
                    throw new InvalidOperationException("Closed fullscreen layer retained the previous media title.");
                phase = $"cycle-{cycle}-returned"; await Task.Delay(dwell);
                if (!ReferenceEquals(player, retained) || IsPlaying != playing)
                    throw new InvalidOperationException("Playback changed during transition.");
                if (!ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), playbackOptions))
                    throw new InvalidOperationException("Playback options did not regain focus after the transition.");
                checks.Add($"Cycle {cycle}: playback and focus lifetime settle inline");
                if (strict && (unloads != 0 || renderChanged))
                    throw new InvalidOperationException("Native video attachment or render size changed");
                var returned = host.BoundsOf(video)!.Value;
                if (Math.Abs(returned.X - origin.X) > 1 || Math.Abs(returned.Y - origin.Y) > 1 || Math.Abs(returned.Width - origin.Width) > 1 || Math.Abs(returned.Height - origin.Height) > 1)
                    throw new InvalidOperationException("Returned native video does not match its original bounds");
                checks.Add($"Cycle {cycle}: exact inline bounds restored");
            }
            if (strict) checks.Add("Native video retains one attachment and render size across every sampled frame");
            await File.WriteAllTextAsync(result, JsonSerializer.Serialize(new { passed = true, checks, unloads, frames }));
        }
        catch (Exception error) { await File.WriteAllTextAsync(result, JsonSerializer.Serialize(new { passed = false, checks, unloads, frames, error = error.ToString() })); }
        finally { CompositionTarget.Rendering -= OnFrame; video.Unloaded -= OnUnload; }

        void OnUnload(object sender, RoutedEventArgs args) => unloads++;
        void OnFrame(object? sender, object args)
        {
            if (!video.IsLoaded || XamlRoot is null) return;
            if (retainedParent is not null && (!ReferenceEquals(video.Parent, retainedParent) || Math.Abs(video.ActualWidth - renderWidth) > .1 || Math.Abs(video.ActualHeight - renderHeight) > .1))
                renderChanged = true;
            var bounds = video.TransformToVisual((UIElement)XamlRoot.Content).TransformBounds(new(0, 0, video.ActualWidth, video.ActualHeight));
            var paintedFrame = IsExpanded && card.Background != null;
            frames.Add(new { ms = clock.ElapsedMilliseconds, phase, paintedFrame, width = video.ActualWidth, height = video.ActualHeight,
                x = bounds.X, y = bounds.Y, renderedWidth = bounds.Width, renderedHeight = bounds.Height, playing = IsPlaying });
        }
        static async Task Until(Func<bool> condition)
        {
            var until = Environment.TickCount64 + 20000;
            while (!condition()) { if (Environment.TickCount64 >= until) throw new TimeoutException("Native transition probe timed out"); await Task.Delay(20); }
        }
    }
}
