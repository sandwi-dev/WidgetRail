using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;
using Windows.Media.Control;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // The private fixture starts with twelve songs, including a repeated
    // recording. Identify occurrences from the seed, never from title text.
    private async Task VerifyQueuePinAsync(string id, string path, NativePlaybackOwner.Track track,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        const string layout = "music.upcoming";
        var queue = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path + ".seed"))!["Queue"]!.AsArray();
        var ids = queue.Select(item => item!["Id"]!.GetValue<string>()).ToArray();
        var repeats = queue.Skip(1).Take(10).GroupBy(item => item!["RecordingId"]!.GetValue<string>())
            .First(group => group.Count() >= 2);
        var duplicate = repeats.Skip(1).First()!["Id"]!.GetValue<string>();
        var decoder = track.Player!;
        decoder.Pause();
        await wait("paused", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
        await PinAsync(id, layout);
        await wait("queue-loaded", () => pinned?.LayoutId == layout && pinned.IsCurrent && !switching && foreground);
        await EnterPinnedAsync();
        var view = pinned!.Presenter!;
        await wait("queue-input", () => PinnedInputActive && track.Mounted?.PinViewport == true);
        if (Environment.GetCommandLineArgs().Contains("--trace-pin-order"))
        {
            view.FocusTracePhasesOnly = true;
            view.FocusTrace = phase => log($"{phase} focus={FocusId()}");
            view.GotFocus += (_, _) => log("got-focus " + FocusId());
        }
        Control? Row(string key) => view.PlayerControlForValidation("upcoming." + key);
        Control? Focused() => FocusManager.GetFocusedElement(view.XamlRoot) as Control;
        string? FocusId() => Focused() is { } item ?
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item) : null;
        static IEnumerable<ViewNode> Flatten(ViewNode root) =>
            root.Children.SelectMany(Flatten).Prepend(root);
        string[] Rows() => Flatten(view.CurrentBinding!.View.Root).Where(node =>
            node.ActionId?.StartsWith("pin.play.", StringComparison.Ordinal) == true)
            .Select(node => node.Id["upcoming.".Length..]).ToArray();
        async Task Press(ControllerButton key)
        {
            await RouteButtonAsync(key, ControllerEventPhase.Pressed);
            await RouteButtonAsync(key, ControllerEventPhase.Released);
        }
        async Task Choose(string key, string action)
        {
            await wait("row-" + action, () => Row(key) is { IsEnabled: true } && view.CurrentBinding?.IsCurrent == true);
            if (!view.FocusHostTarget("upcoming." + key)) throw new InvalidOperationException("Cannot focus queue row");
            await wait("row-focus-" + action, () => ReferenceEquals(Row(key), Focused()));
            var target = Flatten(view.CurrentBinding!.View.Root).Single(node => node.Id == "upcoming." + key)
                .ContextActions.Single(item => item.ActionId.StartsWith("pin." + action + ".", StringComparison.Ordinal));
            await Press(ControllerButton.Menu);
            await wait("row-menu-" + action, () => FocusId()?.EndsWith(".Context." + target.ActionId, StringComparison.Ordinal) == true);
            await Press(ControllerButton.A);
            await wait("menu-closed", () => !view.HasTransientControl);
        }
        await wait("preview-first-ten", () => Rows().SequenceEqual(ids.Skip(1).Take(10)));
        var edited = ids.Skip(6).First(key => key != duplicate && key != ids[10]);
        var untouched = ids[2];
        var original = Row(untouched) ?? throw new InvalidOperationException("Missing retained row");
        var moving = Row(edited);
        await Choose(edited, "next");
        await wait("promoted", () => Rows().FirstOrDefault() == edited);
        await Task.Delay(220);
        log($"promotion movedRetained={ReferenceEquals(moving, Row(edited))} sameRow={ReferenceEquals(original, Row(untouched))} movedFocus={ReferenceEquals(Focused(),Row(edited))} focus={FocusId()}");
        if (!ReferenceEquals(original, Row(untouched)) || !ReferenceEquals(Focused(),Row(edited)))
            throw new InvalidOperationException("Promotion rebuilt an unrelated row or lost the selected occurrence");
        await Choose(edited, "remove");
        var remaining = ids.Where(key => key != edited).ToList();
        await wait("removal", () => Rows().SequenceEqual(remaining.Skip(1).Take(10)));
        if (!ReferenceEquals(original, Row(untouched)) || track.Player != decoder ||
            decoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused)
            throw new InvalidOperationException("Unexpected row or playback replacement on removal");
        var successor = remaining[remaining.IndexOf(duplicate) + 1];
        await wait("later-duplicate", () => Row(duplicate) != null && view.CurrentBinding?.IsCurrent == true);
        if (!view.FocusHostTarget("upcoming." + duplicate)) throw new InvalidOperationException("No focus on later duplicate");
        await Press(ControllerButton.A);
        await wait("duplicate-selected", () => Rows().FirstOrDefault() == successor &&
            nativePlayback?.ValidationTrack(id) is { Ready:true, Player: { } playing } && playing != decoder);
        var next = nativePlayback!.ValidationTrack(id)!;
        var session = next.Player!.PlaybackSession;
        next.Player.IsMuted = true;
        await wait("playing-duplicate", () => session.PlaybackState == MediaPlaybackState.Playing && session.CanSeek);
        var follow = Rows().Last();
        if (follow == successor || !view.FocusHostTarget("upcoming." + follow)) throw new InvalidOperationException("Need a retained row");
        var followed = Row(follow);
        session.Position = session.NaturalDuration - TimeSpan.FromMilliseconds(500);
        await wait("advanced", () => nativePlayback.ValidationTrack(id) is { Ready:true } current && current != next &&
            Rows().SequenceEqual(remaining.Skip(remaining.IndexOf(successor) + 1).Take(10)));
        nativePlayback.ValidationTrack(id)!.Player!.IsMuted = true;
        await Task.Delay(250);
        log($"advance sameRow={ReferenceEquals(followed, Row(follow))} focused={ReferenceEquals(followed, Focused())} focus={FocusId()}");
        if (followed == null || followed != Row(follow) || followed != Focused()) throw new InvalidOperationException("Lost browsing row on advance");
        ExitPinnedInteraction(restoreMain:true);
        await wait("back-to-main", () => !PinnedInputActive && foreground);
        await UnpinAsync(save:false);
        await wait("one-player", () => MediaPlayerView.ResidentPlayers == 1 && MainFocusEnabled);
    }

    // The fixture owns one local song. Fail the actual native session while
    // the controller is on Play, then retry without navigating to another widget.
    private async Task VerifyPinRecoveryAsync(string id, string path, NativePlaybackOwner.Track original,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        const string layout = "music.cover";
        original.Player!.Play();
        await wait("started", () => original.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
            original.Player.PlaybackSession.Position.TotalSeconds > .4 && original.StatePublication?.IsCompletedSuccessfully == true);
        original.Player.Pause();
        await wait("paused", () => original.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
        await PinAsync(id, layout);
        await wait("pin-ready", () => pinned?.LayoutId == layout && pinned.IsCurrent && !switching && foreground);
        await EnterPinnedAsync();
        var view = pinned!.Presenter!;
        Control? Part(string key) => view.PlayerControlForValidation(layout + "." + key);
        bool Selected(string key) => PinnedInputActive && Part(key) is { IsEnabled:true, IsLoaded:true } part &&
            ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), part);
        await wait("play-focused", () => Selected("play") && original.Mounted?.PinViewport == true);
        var probe = Environment.GetCommandLineArgs().Contains("--native-recovery-frames");
        var appearance = savedAppearance;
        string[] anchors = ["art.frame", "title", "star", "progress", "prev", "play", "next", "volume"];
        Windows.Foundation.Rect? Bounds(string key) => view.PlayerElementForValidation(layout + "." + key) is
            { IsLoaded:true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 } element
            ? element.TransformToVisual(view).TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight)) : null;
        var reference = new Dictionary<string,Windows.Foundation.Rect>();
        int samples = 0, lostFocus = 0, missingArt = 0, inactive = 0;
        string? issue = null;
        string phase = "baseline";
        double drift = 0;
        void Observe(object? sender, object e)
        {
            ++samples;
            foreach (var key in anchors)
            {
                if (Bounds(key) is not { } rect) { issue ??= phase + " missing " + key; continue; }
                var before = reference[key];
                var delta = Math.Max(Math.Abs(before.X - rect.X), Math.Abs(before.Y - rect.Y));
                drift = Math.Max(drift, delta);
                if (delta > 1 || rect.X < -1 || rect.Y < -1 || rect.Right > view.ActualWidth + 1 ||
                    rect.Bottom > view.ActualHeight + 1) issue ??= $"{phase} {key} {before} became {rect}";
            }
            if (view.PlayerElementForValidation(layout + ".art") is not Presentation.WidgetArtworkView { Source: not null })
                missingArt++;
            var control = Part("play");
            var focused = FocusManager.GetFocusedElement(view.XamlRoot) as FrameworkElement;
            if (control is null || control != focused)
            {
                ++lostFocus;
                issue ??= $"{phase} focus={(focused == null ? "none" : Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(focused))} " +
                    $"enabled={control?.IsEnabled} active={PinnedInputActive}";
            }
            if (control?.IsEnabled != true) ++inactive;
        }
        var pinRoot = pinned.Window.AutomationRoot;
        try
        {
            async Task Capture(string state)
            {
                await Task.Delay(220);
                var focus = FocusManager.GetFocusedElement(view.XamlRoot) as FrameworkElement;
                log(state + " focus=" + (focus == null ? "none" : Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(focus)));
                await CaptureSettingsListAsync(pinRoot, path + "." + state + ".png");
            }
            await Capture("before");
            if (probe)
            {
                foreach (var key in anchors) reference.Add(key, Bounds(key) ?? throw new InvalidOperationException("Missing " + key));
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Observe;
                foreach (var mode in new[] { "reduced", "contrast", "restored" })
                {
                    phase = mode;
                    savedAppearance = mode switch
                    {
                        "reduced" => appearance with { Motion = PlatformSettings.MotionPreference.Reduced },
                        "contrast" => appearance with { Contrast = PlatformSettings.ContrastPreference.High },
                        _ => appearance
                    };
                    ApplyEffectiveAppearance();
                    await Capture(mode);
                }
            }
            phase = "failure";
            original.SimulateDecoderFailure();
            await wait("failed", () => MediaPlayerView.ResidentPlayers == 0);
            await Capture("unavailable");
            var published = owner!.Session.GetState(id)?.LastGood?.Snapshot.PinnedLayouts;
            log($"layouts={published?.Count} pin={pinned?.LayoutId} active={PinnedInputActive} retry={Part("play")?.IsEnabled} " +
                $"waiting={Part("waiting")!=null} play={Part("play")!=null}");
            await wait("retry-offered", () => Part("play") is { IsEnabled:true, IsLoaded:true } retry &&
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(retry).Contains("Retry"));
            if (!Selected("play")) throw new InvalidOperationException("Play did not transfer focus to Retry");
            phase = "retry";
            await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
            await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
            await wait("retried", () => nativePlayback?.ValidationTrack(id) is { Ready:true } current &&
                current != original && current.Mounted?.PinViewport == true && current.Definition.SystemTitle == original.Definition.SystemTitle);
            var recovered = nativePlayback!.ValidationTrack(id)!;
            recovered.Player!.IsMuted = true;
            await Capture("recovered");
            if (!Selected("play") || MediaPlayerView.ResidentPlayers != 1)
                throw new InvalidOperationException("Retry lost the primary control or single player");
            if (probe)
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Observe;
                log($"recovery frames={samples} drift={drift} artMissing={missingArt} focusLost={lostFocus} disabled={inactive} issue={issue}");
                if (issue != null || samples < 5 || missingArt > 0 || lostFocus > 0)
                    throw new InvalidOperationException("Recovery geometry, cover or focus changed");
            }
            ExitPinnedInteraction(restoreMain:true);
            await wait("main-focus", () => !PinnedInputActive && foreground);
            await UnpinAsync(save:false);
            await wait("returned", () => MainFocusEnabled && recovered.Mounted?.PinViewport == false);
        }
        finally
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Observe;
            if (savedAppearance != appearance) { savedAppearance = appearance; ApplyEffectiveAppearance(); }
        }
    }

    // Exercise real pin routing while the media owner replaces its decoder.
    // The disposable queue starts with short, long and duplicate titles.
    private async Task VerifyFullPlayerChangesAsync(string id, string path, NativePlaybackOwner.Track first,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        const string layout = "music.cover";
        first.Player!.Pause();
        await PinAsync(id, layout);
        await wait("cover-window", () => pinned?.LayoutId == layout && pinned.IsCurrent && !switching && foreground);
        await EnterPinnedAsync();
        var pin = pinned!;
        var view = pin.Presenter!;
        Control? Part(string name) => view.PlayerControlForValidation(layout + "." + name);
        await wait("cover-active", () => PinnedInputActive && first.Mounted?.PinViewport == true &&
            Part("play") is { } start && ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), start));
        var background = (Panel)view.Content;
        var previous = background.Background;
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        background.Background = ShellChromePalette.Brush(palette.Surface with { A = 255 });
        string[] keys = ["star","progress","shuffle","prev","play","next","repeat","volume"];
        FrameworkElement? Slot(string key) => view.PlayerElementForValidation(layout + "." + key);
        Windows.Foundation.Rect Bounds(FrameworkElement control) =>
            control.TransformToVisual(view).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
        try
        {
            foreach (var scale in new[] { 1d, 1.5 })
            {
                Presentation.NativeTextScaleScope.Set(view, scale);
                await Task.Delay(200);
                if (Environment.GetCommandLineArgs().Contains("--trace-pin-skip"))
                {
                    view.FocusTracePhasesOnly = true;
                    view.FocusTrace = message => log(message);
                }
                var anchors = keys.ToDictionary(key => key, key => Bounds(Slot(key) ??
                    throw new InvalidOperationException("Missing " + key)));
                var name = $"{view.ActualWidth:F0}-{scale:F1}";
                log($"cover {name} size={view.ActualWidth}x{view.ActualHeight}");
                await CaptureSettingsListAsync(view, path + "." + name + "-start.png");
                int frames = 0, missing = 0;
                double drift = 0;
                string? failure = null;
                void Measure(object? sender, object args)
                {
                    ++frames;
                    foreach (var (key, before) in anchors)
                    {
                        // During preparation seek and gain are deliberately inert.
                        // The timeline and volume rows must still reserve their slots.
                        if (Slot(key) is not { } control) { ++missing; continue; }
                        var rect = Bounds(control);
                        if (rect.X < -1 || rect.Y < -1 || rect.Right > view.ActualWidth + 1 ||
                            rect.Bottom > view.ActualHeight + 1 || rect.Width < 20 || rect.Height < 20)
                            failure ??= $"clipped {key} {rect}";
                        var delta = Math.Max(Math.Abs(before.X - rect.X), Math.Abs(before.Y - rect.Y));
                        drift = Math.Max(drift, delta);
                        if (delta > 1) failure ??= $"moved {key} from {before} to {rect}";
                    }
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Measure;
                try
                {
                    foreach (var (direction, title) in new[] {
                        (ControllerButton.RightBumper, "Where the River"),
                        (ControllerButton.RightBumper, "Golden Hour"),
                        (ControllerButton.LeftBumper, "Where the River"),
                        (ControllerButton.LeftBumper, "After the Rain") })
                    {
                        var prior = nativePlayback!.ValidationTrack(id);
                        await RouteButtonAsync(direction, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(direction, ControllerEventPhase.Released);
                        await wait("cover-" + direction, () => nativePlayback.ValidationTrack(id) is { Ready:true } current &&
                            prior != current && current.Definition.SystemTitle?.StartsWith(title, StringComparison.Ordinal) == true &&
                            current.Mounted?.PinViewport == true && pin.IsCurrent && Part("play") != null);
                        var player = nativePlayback.ValidationTrack(id)!.Player!;
                        player.IsMuted = true;
                        if (Part("play") is not { } currentPlay ||
                            !ReferenceEquals(currentPlay, FocusManager.GetFocusedElement(view.XamlRoot)))
                            throw new InvalidOperationException($"Play lost focus after {direction} to {title}");
                        if (direction == ControllerButton.LeftBumper && title == "Where the River")
                        {
                            player.Pause();
                            await wait("long-paused", () => player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                            await CaptureSettingsListAsync(view, path + "." + name + "-long.png");
                        }
                    }
                    var final = nativePlayback!.ValidationTrack(id)!.Player!;
                    final.Pause();
                    await wait("cover-settled", () => MediaPlayerView.ResidentPlayers == 1 &&
                        final.PlaybackSession.PlaybackState == MediaPlaybackState.Paused && Part("play") is { IsEnabled:true });
                    if (Part("play") is not { AllowFocusWhenDisabled:false } button ||
                        !ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), button))
                        throw new InvalidOperationException("Bumper changed the next A action");
                    foreach (var state in new[] { MediaPlaybackState.Playing, MediaPlaybackState.Paused })
                    {
                        await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                        await wait("cover-A-" + state, () => final.PlaybackSession.PlaybackState == state &&
                            nativePlayback.ValidationTrack(id)?.Player == final);
                    }
                }
                finally
                {
                    Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Measure;
                    log($"cover {name} frames={frames} missing={missing} drift={drift:F2} {failure}");
                }
                if (failure != null || missing != 0 || frames < 4) throw new InvalidOperationException(failure ?? "Frame continuity");
            }
        }
        finally
        {
            background.Background = previous;
            Presentation.NativeTextScaleScope.Set(view, Appearance.TextScale);
        }
        ExitPinnedInteraction(restoreMain:true);
        await wait("return-from-cover", () => !PinnedInputActive && foreground);
        await UnpinAsync(save:false);
        await wait("cover-unpinned", () => MainFocusEnabled && MediaPlayerView.ResidentPlayers == 1);
    }

    // Only synthetic playback in a disposable profile. Reopen existing placements,
    // including a compact minimum restored from a previous host process.
    private async Task VerifyReopenedPlayerAsync(string id, string path, NativePlaybackOwner.Track track,
        GlobalSystemMediaTransportControlsSessionManager? observer, Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        var player = track.Player!;
        var clock = player.PlaybackSession;
        var title = track.Definition.SystemTitle ?? throw new InvalidOperationException("Missing system title");
        async Task CheckPublication(string stage, bool playing)
        {
            if (observer is null) return;
            try { await PublishedPlayerAsync(observer, stage, title, playing); }
            finally
            {
                var controls = player.SystemMediaTransportControls;
                log($"publication-{stage} expectedPlaying={playing} decoder={clock.PlaybackState} " +
                    $"localEnabled={controls.IsEnabled} localStatus={controls.PlaybackStatus} duration={clock.NaturalDuration.TotalSeconds}");
            }
        }
        var profile = ControllerTestProfile(path);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(profile, "winui-pinned-state.json")))!["Placements"]!;
        async Task Press(ControllerButton key)
        {
            await RouteButtonAsync(key, ControllerEventPhase.Pressed);
            await RouteButtonAsync(key, ControllerEventPhase.Released);
        }
        try
        {
            player.Volume = 0;
            player.IsMuted = false;
            player.Play();
            await wait("one-player", () => clock.CanSeek && clock.PlaybackState == MediaPlaybackState.Playing);
            await CheckPublication("playing", true);
            player.Pause();
            await wait("paused", () => clock.PlaybackState == MediaPlaybackState.Paused);
            await CheckPublication("paused", false);
            clock.Position = TimeSpan.FromSeconds(3);
            await wait("initial-position", () => Math.Abs(clock.Position.TotalSeconds - 3) < .15);
            foreach (var layout in new[] { "music.compact", "music.cover", "music.upcoming", "music.lyrics" })
            {
                var prior = saved[id + ":" + layout] ?? throw new InvalidOperationException("No previous placement " + layout);
                await PinAsync(id, layout);
                await wait("open-" + layout, () => pinned?.LayoutId == layout && pinned.IsCurrent &&
                    pinned.Presenter is { IsLoaded:true } && track.ViewCount == 2 && !switching && foreground);
                var pin = pinned!;
                var view = pin.Presenter!;
                var width = pin.Window.Bounds.Width / pin.Monitor.Scale;
                var height = pin.Window.Bounds.Height / pin.Monitor.Scale;
                log($"{layout} restored {width:F1} x {height:F1}");
                if (Math.Abs(width - prior["WidthDip"]!.GetValue<double>()) > 1 ||
                    Math.Abs(height - prior["HeightDip"]!.GetValue<double>()) > 1 ||
                    pin.Window.DesktopInput != prior["DesktopInput"]!.GetValue<bool>())
                    throw new InvalidOperationException("Lost placement or click-through for " + layout);
                var commands = new HashSet<string>();
                AddPinnedCommands(view.CurrentBinding!.Frame.Descriptor, (_, key, _) => commands.Add(key));
                if (commands.Contains("Pin." + layout) || commands.Count(k => k.StartsWith("Pin.music.", StringComparison.Ordinal)) != 3)
                    throw new InvalidOperationException("Duplicate pin commands for " + layout);
                await EnterPinnedAsync();
                Control Part(string suffix) => view.PlayerControlForValidation(layout + "." + suffix)
                    ?? throw new InvalidOperationException("Missing " + layout + "." + suffix);
                bool Focused(string suffix) => ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), Part(suffix));
                await wait("focus-" + layout, () => PinnedInputActive && track.Mounted?.PinViewport == true && Focused("play"));
                foreach (var name in new[] { "play", "prev", "next", "seek" })
                {
                    var control = Part(name);
                    var box = control.TransformToVisual(view).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
                    if (box.Left < -1 || box.Top < -1 || box.Right > view.ActualWidth + 1 || box.Bottom > view.ActualHeight + 1 ||
                        box.Width < 24 || box.Height < 20)
                        throw new InvalidOperationException($"Bad target {layout}.{name} {box} in {view.ActualWidth}x{view.ActualHeight}");
                }
                await CaptureSettingsListAsync(view, path + "." + layout + ".focused.png");
                if (!view.CaptureControllerGuide().Any(hint => hint.Button == ControllerButton.X))
                    throw new InvalidOperationException("No play/pause shortcut on " + layout);
                await Press(ControllerButton.X);
                await wait("shortcut-play-" + layout, () => clock.PlaybackState == MediaPlaybackState.Playing);
                await Press(ControllerButton.X);
                await wait("shortcut-pause-" + layout, () => clock.PlaybackState == MediaPlaybackState.Paused);
                foreach (var state in new[] { MediaPlaybackState.Playing, MediaPlaybackState.Paused })
                {
                    if (!Focused("play") || PinnedNativeForeground() != pin.Window.Handle)
                        throw new InvalidOperationException("Lost keyboard target on " + layout);
                    Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Space);
                    await wait($"space-{layout}-{state}", () => clock.PlaybackState == state);
                }
                await Press(ControllerButton.A);
                await wait("play-" + layout, () => clock.PlaybackState == MediaPlaybackState.Playing);
                await CheckPublication(layout, true);
                await Press(ControllerButton.A);
                await wait("pause-" + layout, () => clock.PlaybackState == MediaPlaybackState.Paused);
                await CheckPublication(layout, false);
                var at = clock.Position.TotalSeconds;
                view.MoveFocus(FocusNavigationDirection.Up, false);
                await wait("seek-focus-" + layout, () => Focused("seek"));
                await Press(ControllerButton.A);
                view.MoveFocus(FocusNavigationDirection.Right, false);
                await wait("seek-step-" + layout, () => Math.Abs(clock.Position.TotalSeconds - at - 5) < .15);
                if (view.CaptureControllerGuide().Any(hint => hint.Button == ControllerButton.X))
                    throw new InvalidOperationException("Playback shortcut offered during seek adjustment");
                await Press(ControllerButton.B);
                if (!PinnedInputActive || !Focused("seek") || clock.PlaybackState != MediaPlaybackState.Paused)
                    throw new InvalidOperationException("Back changed transport or exited " + layout);
                ExitPinnedInteraction(restoreMain:true);
                await wait("return-" + layout, () => foreground && !PinnedInputActive && track.Mounted?.PinViewport == false);
                await UnpinAsync(save:false);
                await wait("unpin-" + layout, () => track.ViewCount == 1 && MainFocusEnabled);
                if (track.Player != player || MediaPlayerView.ResidentPlayers != 1 ||
                    Math.Abs(clock.Position.TotalSeconds - at - 5) >= .15)
                    throw new InvalidOperationException("Lost playback handoff " + layout);
            }
        }
        finally { player.IsMuted = true; }
    }
}
