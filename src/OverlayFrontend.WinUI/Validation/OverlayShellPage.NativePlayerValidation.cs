using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.WidgetProtocol;
using Windows.Media.Playback;
using Windows.Media.Control;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task CheckPlayerGuideAsync(string phase, Action<string> log, bool modal = false)
    {
        if (!Environment.GetCommandLineArgs().Contains("--native-player-guide")) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await Task.Delay(300);
        while (trayGuide.HasPendingHints || trayGuide.DisplayedHints.Count == 0)
            await Task.Delay(35, timeout.Token);

        var published = trayGuide.PublishedHintsForValidation;
        var buttons = published.Where(h => h.Button.HasValue).Select(h => h.Button!.Value).ToArray();
        log($"guide-{phase} " + string.Join(" ", published.Select(h => $"{h.Button}={h.Label}")));
        if (buttons.Length != buttons.Distinct().Count() || !buttons.Contains(ControllerButton.B))
            throw new InvalidOperationException("Duplicate button or missing Back in " + phase);
        foreach (var button in new[] { ControllerButton.LeftStick, ControllerButton.RightStick, ControllerButton.Y })
            if (buttons.Contains(button) == modal)
                throw new InvalidOperationException($"Incorrect {button} in {phase}");
        foreach (var family in new[] { WidgetRail.OverlayPlatformClient.ControllerFamily.Xbox,
            WidgetRail.OverlayPlatformClient.ControllerFamily.PlayStation, WidgetRail.OverlayPlatformClient.ControllerFamily.Xbox })
        {
            surface!.SetControllerFamily(family);
            await Task.Delay(110);
            var sony = family == WidgetRail.OverlayPlatformClient.ControllerFamily.PlayStation;
            if (!published.SequenceEqual(trayGuide.PublishedHintsForValidation) || trayGuide.DisplayedHints.Count == 0 ||
                trayGuide.DisplayedHints.Any(h => !trayGuide.HelpText.Contains(
                    Presentation.WidgetGlyphs.AccessibleName(h.Prompt, sony) + ": " + h.Label, StringComparison.Ordinal)))
                throw new InvalidOperationException($"Stale {family} actions in {phase}");
        }
    }

    private static async Task<GlobalSystemMediaTransportControlsSession?> PublishedPlayerAsync(
        GlobalSystemMediaTransportControlsSessionManager? manager, string stage, string? title, bool playing = true,
        bool expectUnknownDuration = false)
    {
        if (manager == null) return null;
        var observed = "no matching session";
        var matchingSamples = 0;
        var metadataFailures = 0;
        int? lastMetadataError = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var found = new List<GlobalSystemMediaTransportControlsSession>();
            foreach (var entry in manager.GetSessions())
            {
                if (!entry.SourceAppUserModelId.Contains("OverlayFrontend", StringComparison.OrdinalIgnoreCase) &&
                    !entry.SourceAppUserModelId.Contains("WidgetRail", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var properties = await entry.TryGetMediaPropertiesAsync();
                    if (properties?.Title?.EndsWith(NativePlaybackOwner.Track.ValidationSuffix, StringComparison.Ordinal) == true) found.Add(entry);
                }
                catch (System.Runtime.InteropServices.COMException error)
                {
                    metadataFailures++;
                    lastMetadataError = error.HResult;
                }
            }
            if (found.Count > 1) throw new InvalidOperationException("Duplicate native test publication");
            if (title == null && found.Count == 0) return null;
            if (found.Count == 1)
            {
                matchingSamples++;
                var matched = (await found[0].TryGetMediaPropertiesAsync()).Title == title + NativePlaybackOwner.Track.ValidationSuffix;
                var end = found[0].GetTimelineProperties().EndTime;
                var state = found[0].GetPlaybackInfo().PlaybackStatus;
                if (matched && (expectUnknownDuration ? end == TimeSpan.Zero : end > TimeSpan.Zero) && state == (playing ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing :
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)) return found[0];
                observed = $"last match={matched} state={state} duration={end.TotalSeconds}";
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException($"Expected Windows session missing or stale in {stage} ({observed}, " +
            $"matching samples={matchingSamples}/40, metadata failures={metadataFailures}, HRESULT={lastMetadataError:X8})");
    }

    internal void EnableNativePlayerValidation(string path, bool soak)
    {
        Loaded += async (_, _) =>
        {
            const string id = "widgetrail.samples.media-player";
            string stage = "startup";
            bool evidence = Environment.GetCommandLineArgs().Contains("--native-player-evidence");
            async Task Capture(string phase)
            {
                if (!evidence) return;
                await Task.Delay(1300);
                Log("capture-" + phase);
                await Task.Delay(3000);
            }
            var watch = Stopwatch.StartNew();
            using var host = Process.GetCurrentProcess();
            void Log(string message)
            {
                host.Refresh();
                File.AppendAllText(path, $"{watch.ElapsedMilliseconds} {message} private={host.PrivateMemorySize64} ws={host.WorkingSet64} resident={MediaPlayerView.ResidentPlayers} handles={host.HandleCount} cpuMs={(long)host.TotalProcessorTime.TotalMilliseconds}\n");
            }
            async Task Until(string name, Func<bool> check)
            {
                stage = name;
                var end = Environment.TickCount64 + 12000;
                while (!check())
                {
                    if (Environment.TickCount64 > end)
                        throw new TimeoutException($"{name} animations={surface?.AnimationDiagnostics} active={activeWidget} visible={visible} interactive={interactive} foreground={foreground} switching={switching} mainFocus={MainFocusEnabled}");
                    await Task.Delay(35);
                }
            }
            static IEnumerable<DependencyObject> Walk(DependencyObject root)
            {
                yield return root;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                    foreach (var child in Walk(VisualTreeHelper.GetChild(root, i))) yield return child;
            }
            MediaPlayerView? Main() => surface == null ? null : Walk(surface).OfType<MediaPlayerView>().FirstOrDefault();
            void ReleasePickerGesture()
            {
                // Programmatic selection omits the neutral frame normally sent by the input pump.
                var idle = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                idle.Connected = 1;
                Receive(idle);
                if (shellGestures.Owns(ControllerButton.A)) throw new InvalidOperationException("Picker retained A after neutral");
            }
            async Task Button(ControllerButton button)
            {
                await RouteButtonAsync(button, ControllerEventPhase.Pressed);
                await RouteButtonAsync(button, ControllerEventPhase.Released);
                await Task.Delay(100);
            }
            // Dialog chrome can be projected to the shell's modal layer outside
            // the presenter visual tree. Resolve only the current scope's binding.
            Control? FindControl(string element) => surface?.PlayerControlForValidation(element);
            async Task Click(string element)
            {
                // Mounted decoder and foreground window can precede the main
                // presentation becoming interactive. The router rejects A during
                // a switch, so first wait for the same admission as real focus.
                await Until("interactive " + element, () => MainFocusEnabled && surface?.CurrentBinding?.IsCurrent == true &&
                    FindControl(element) is { IsEnabled: true });
                stage = "click " + element;
                var control = FindControl(element)!;
                if (!control.Focus(FocusState.Keyboard))
                {
                    for (DependencyObject? node = control; node != null; node = VisualTreeHelper.GetParent(node))
                        if (node is FrameworkElement part)
                            Log($"focus-miss {part.GetType().Name} visible={part.Visibility} input={part.IsHitTestVisible} enabled={(part as Control)?.IsEnabled} width={part.ActualWidth}");
                    throw new InvalidOperationException(stage);
                }
                await Until("focus " + element, () => ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control));
                if (element == "file" && !surface!.ReadyActionForValidation(element))
                {
                    Log("picker-focused-before-ready");
                    await Until("file action ready", () => surface!.ReadyActionForValidation(element) &&
                        ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control));
                    Log("picker-action-ready");
                }
                await Button(ControllerButton.A);
            }
            async Task CheckSourceDialogAsync(NativePlaybackOwner.Track video)
            {
                // Exercise the real, wrapped validation error without contacting a server.
                var decoder = video.Player!;
                decoder.Pause();
                await Until("paused before modal", () => !Main()!.IsPlaying);
                await Click("open");
                await Until("source dialog", () => FindControl("location") is { IsLoaded:true });
                var entry = FindControl("location")!;
                static T Parent<T>(DependencyObject child) where T : FrameworkElement
                {
                    for (DependencyObject? part=child; part != null; part=VisualTreeHelper.GetParent(part))
                        if (part is T match) return match;
                    throw new InvalidOperationException("Missing ancestor " + typeof(T).Name);
                }
                var panel = Parent<Presentation.WidgetModalPanel>(entry);
                var layer = Parent<Presentation.WidgetModalLayer>(panel);
                var scroll = Parent<ScrollViewer>(entry);
                await Task.Delay(350);
                var normal = panel.ActualHeight;
                Log($"modal-normal height={normal:F1} max={panel.MaxHeight:F1} overflow={scroll.ScrollableHeight:F1}");
                if (scroll.ScrollableHeight > 1) throw new InvalidOperationException("Short source list unexpectedly scrolls");
                if (!entry.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Source link cannot focus");
                if (surface == null) throw new InvalidOperationException("Missing Media Player presenter");
                async Task SubmitLocation(string text)
                {
                    var frame = surface.CurrentBinding!.Frame;
                    await InvokeAsync(new(frame, new WidgetRail.WidgetSdk.WidgetActionEvent("open","location", InputScopeId:frame.Snapshot.ActiveInputScopeId)
                    {
                        FocusedElementId="location", CommittedText=text
                    }));
                }
                // File metadata remains available even when opening the payload
                // would fail. Keep the paused player until the test file is closed.
                var locked = Path.Combine(Path.GetTempPath(), $"widgetrail-{Guid.NewGuid():N}.mp4");
                using (var handle = new FileStream(locked, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 4096, FileOptions.DeleteOnClose))
                {
                    handle.SetLength(1024);
                    await SubmitLocation(locked);
                    await Until("locked file rejection", () => Walk(panel).OfType<TextBlock>().Any(t => t.Text.Contains("Check access")));
                    if (video.Player != decoder || Main()?.Track != video || Main()!.IsPlaying ||
                        MediaPlayerView.ResidentPlayers != 1 || Walk(panel).OfType<TextBlock>().Any(t => t.Text.Contains(locked)))
                        throw new InvalidOperationException("Locked source changed playback or exposed its path");
                    Log("locked-file-rejected");
                }
                await SubmitLocation("https://example.org/not-a-media-file");
                await Until("wrapped source error", () => Walk(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("Web pages")));
                await Task.Delay(350);
                var warning=Walk(panel).OfType<TextBlock>().First(t=>t.Text.Contains("Web pages"));
                Log($"modal-error height={panel.ActualHeight:F1} max={panel.MaxHeight:F1} overflow={scroll.ScrollableHeight:F1} error={warning.ActualHeight:F1} trimmed={warning.IsTextTrimmed}");
                await CaptureSettingsListAsync(panel,path+".expanded.png");
                if (panel.ActualHeight<=normal+5 && scroll.ScrollableHeight<=1 || warning.IsTextTrimmed)
                    throw new InvalidOperationException("Error not fully readable");
                // Constrain only the isolated modal stage, leaving the monitor and
                // the user's actual system and application scaling untouched.
                layer.MaxWidth = 496;
                layer.MaxHeight = 298;
                await Until("short viewport",()=>layer.ActualHeight<=299 && scroll.ScrollableHeight>1);
                await Task.Delay(200);
                var close=FindControl("sources.menu.close")!;
                var viewport = Presentation.WidgetScrollViewport.ContentBounds(scroll);
                var pixel = 1 / scroll.XamlRoot.RasterizationScale;
                Log($"modal-content viewport={viewport} error-trimmed={warning.IsTextTrimmed}");
                if (warning.IsTextTrimmed) throw new InvalidOperationException("Wrapped error clipped at minimum width");
                var height=panel.ActualHeight;
                if (!FindControl("file")!.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Lost File focus");
                foreach (var key in new[] {"file","audio","video","stop"})
                {
                    if (key!="file") surface.MoveFocus(FocusNavigationDirection.Down,false);
                    await Task.Delay(350);
                    var control=FindControl(key)!;
                    var focus=FocusManager.GetFocusedElement(control.XamlRoot) as FrameworkElement;
                    var box=control.TransformToVisual(scroll).TransformBounds(new(0,0,control.ActualWidth,control.ActualHeight));
                    var header=close.TransformToVisual(panel).TransformBounds(new(0,0,close.ActualWidth,close.ActualHeight));
                    Log($"modal-short {key} focus={focus?.Name}/{(focus!=null?AutomationProperties.GetAutomationId(focus):"none")} box={box} height={panel.ActualHeight:F1} viewport={scroll.ViewportHeight:F1} offset={scroll.VerticalOffset:F1}");
                    await CaptureSettingsListAsync(panel,path+".short."+key+".png");
                    if (focus!=control || box.Top < viewport.Top-pixel || box.Bottom > viewport.Bottom+pixel ||
                        box.Left < viewport.Left+4-pixel || box.Right > viewport.Right-4+pixel ||
                        header.Top < -pixel || header.Bottom > height+pixel ||
                        Math.Abs(panel.ActualHeight-height)>1 || panel.ActualHeight>layer.ActualHeight-31)
                        throw new InvalidOperationException("Clipped focus or navigation failure at "+key);
                }
                if (!close.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Close not reachable");
                await Button(ControllerButton.B);
                await Until("dismiss rejected source",()=>MainFocusEnabled && surface.HasClosingModal==false && FindControl("open")!=null);
                var returned=FocusManager.GetFocusedElement(surface.XamlRoot) as FrameworkElement;
                Log("modal-return "+(returned==null?"none":AutomationProperties.GetAutomationId(returned)));
                if (returned!=FindControl("open")) throw new InvalidOperationException("B lost the original Open button");
                if (video.Player!=decoder || Main()?.Track!=video || Main()!.IsPlaying || MediaPlayerView.ResidentPlayers!=1)
                    throw new InvalidOperationException("Error changed active playback");
            }
            async Task Source(string element, bool fromHome = false)
            {
                await Click(fromHome ? "samples" : "open");
                await Until("source menu", () => surface?.CurrentBinding?.View.Root.Kind == ViewNodeKind.ModalLayer);
                if (Environment.GetCommandLineArgs().Contains("--native-modal-check"))
                {
                    var controls = fromHome ? new[] { "audio","video" } : new[] { "file","location","audio","video","stop" };
                    // Limit the overlay's actual modal stage, without changing any display setting.
                    var minimum = Environment.GetCommandLineArgs().Contains("--native-modal-minimum");
                    Presentation.WidgetModalLayer? constrained = null;
                    if (minimum)
                    {
                        await Until("first source", () => FindControl(controls[0])?.IsLoaded == true);
                        DependencyObject? ancestor = FindControl(controls[0]);
                        while (ancestor != null && ancestor is not Presentation.WidgetModalLayer)
                            ancestor = VisualTreeHelper.GetParent(ancestor);
                        constrained = (Presentation.WidgetModalLayer)ancestor!;
                        constrained.MaxWidth = fromHome ? 464 : 496;
                        constrained.MaxHeight = fromHome ? 316 : 298;
                        await Until("modal constrained", () => constrained.ActualWidth <= constrained.MaxWidth + 1 &&
                            constrained.ActualHeight <= constrained.MaxHeight + 1);
                        await Task.Delay(180);
                    }
                    double? height = null;
                    foreach (var key in controls)
                    {
                        await Until("sample action "+key, () => FindControl(key) is { IsLoaded:true, IsEnabled:true });
                        var button = FindControl(key)!;
                        if (!button.Focus(FocusState.Keyboard)) throw new InvalidOperationException(key);
                        await Task.Delay(350);
                        DependencyObject? node = button;
                        while (node != null && node is not Presentation.WidgetModalPanel)
                            node = VisualTreeHelper.GetParent(node);
                        var panel = (Presentation.WidgetModalPanel)node!;
                        height ??= panel.ActualHeight;
                        if (Math.Abs(panel.ActualHeight - height.Value) > 1) throw new InvalidOperationException("Modal resized on focus");
                        var area = button.TransformToVisual(panel).TransformBounds(new(0,0,button.ActualWidth,button.ActualHeight));
                        if (area.Left < 0 || area.Top < 0 || area.Bottom > panel.ActualHeight+1 || area.Right > panel.ActualWidth+1)
                            throw new InvalidOperationException("Clipped control "+key);
                        await CaptureSettingsListAsync(panel,path+(fromHome?".examples.":".open.")+key+".png");
                        if (minimum)
                        {
                            var viewport = Walk(panel).OfType<ScrollViewer>().First();
                            var bounds = Presentation.WidgetScrollViewport.ContentBounds(viewport);
                            var box = button.TransformToVisual(viewport).TransformBounds(new(0,0,button.ActualWidth,button.ActualHeight));
                            Log($"modal-min {key} size={panel.ActualWidth:F1},{panel.ActualHeight:F1} box={box} viewport={bounds}");
                            if (box.Left < bounds.Left - 1 || box.Right > bounds.Right + 1 ||
                                box.Top < bounds.Top - 1 || box.Bottom > bounds.Bottom + 1)
                                throw new InvalidOperationException("Minimum dialog clipped " + key);
                            var width = panel.ActualWidth;
                            await NativeContextProbeInput.HoverAsync(button, async () =>
                            {
                                await Task.Delay(200);
                                if (Math.Abs(panel.ActualHeight-height.Value)>1 || Math.Abs(panel.ActualWidth-width)>1)
                                    throw new InvalidOperationException("Hover resized dialog at " + key);
                            });
                        }
                    }
                    Log("modal-height="+height);
                    if (constrained != null)
                    {
                        constrained.ClearValue(MaxWidthProperty);
                        constrained.ClearValue(MaxHeightProperty);
                    }
                }
                await Click(element);
                await Until("source menu closed", () => surface is { HasClosingModal: false } &&
                    surface.CurrentBinding?.View.Root is { Kind: not ViewNodeKind.ModalLayer });
            }
            async Task Hide()
            {
                ImmediateHideRequested?.Invoke();
                await Until("hide", () => !visible && !App.Window!.AppWindow.IsVisible);
            }
            async Task Show()
            {
                ((MainWindow)App.Window!).ShowOverlay();
                await Until("show", () => visible && foreground && activeWidget == id && Main()?.Track?.Mounted == Main() && Main() != null);
            }
            async Task VerifyProgress(NativePlaybackOwner.Track track)
            {
                var player = track.Player!;
                var start = player.PlaybackSession.Position.TotalSeconds;
                await Task.Delay(450);
                if (player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing ||
                    Math.Abs(start - player.PlaybackSession.Position.TotalSeconds) < .12 ||
                    !ReferenceEquals(track.Player, player) || MediaPlayerView.ResidentPlayers != 1)
                    throw new InvalidOperationException($"Playback interrupted during {stage}: {player.PlaybackSession.PlaybackState}");
            }
            bool HasAudioTransport() => pinned?.Presenter is { } presenter &&
                Walk(presenter).OfType<Button>().Any(c => c.IsLoaded && c.ActualWidth > 0 &&
                    AutomationProperties.GetAutomationId(c) == "Widget.mini.play" && AutomationProperties.GetName(c) == "Pause");
            GlobalSystemMediaTransportControlsSessionManager? manager = null;
            Task<GlobalSystemMediaTransportControlsSession?> Published(string? title, bool playing = true) =>
                PublishedPlayerAsync(manager, stage, title, playing);

            bool testDrag = Environment.GetCommandLineArgs().Contains("--native-seek-drag");
            async Task CheckAudioCover(string phase, FrameworkElement region)
            {
                if (Environment.GetCommandLineArgs().Contains("--native-cover-pixels"))
                    await CheckFixtureCoverAsync(phase, region, path, Log);
                if (!Environment.GetCommandLineArgs().Contains("--native-fallback-cover")) return;
                // The damaged APIC fixture should use the drawn landscape on
                // both surfaces. Save just the test widget for visual review.
                await Until("fallback illustration " + phase, () => Walk(region)
                    .OfType<Presentation.WidgetDrawing>().Any(d => d.IsLoaded && d.ActualWidth > 0 &&
                        Walk(d).OfType<Microsoft.UI.Xaml.Shapes.Path>().Any() &&
                        Walk(d).OfType<Microsoft.UI.Xaml.Shapes.Ellipse>().Any()));
                await CaptureSettingsListAsync(region, path + "." + phase + ".png");
                Log("fallback-cover-" + phase);
            }
            async Task CheckTransportFocusAsync(Presentation.WidgetViewPresenter presenter, string prefix)
            {
                if (!Environment.GetCommandLineArgs().Contains("--native-transport-focus")) return;
                Control Find(string key) => Walk(presenter).OfType<Control>()
                    .Single(c => AutomationProperties.GetAutomationId(c) == "Widget." + prefix + key);
                var initialPlay = Find("play");
                if (!initialPlay.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Cannot focus Play");
                var origin = initialPlay.TransformToVisual(presenter).TransformPoint(new(0,0));
                var steps = new (FocusNavigationDirection Direction, string Key)[]
                {
                    (FocusNavigationDirection.Right, "forward10"), (FocusNavigationDirection.Left, "play"),
                    (FocusNavigationDirection.Left, "back10"), (FocusNavigationDirection.Left, "volume"),
                    (FocusNavigationDirection.Left, "mute"), (FocusNavigationDirection.Right, "volume"),
                    (FocusNavigationDirection.Right, "back10"), (FocusNavigationDirection.Up, "seek"),
                    (FocusNavigationDirection.Down, "play")
                };
                foreach (var (direction, key) in steps)
                {
                    presenter.MoveFocus(direction, false);
                    await Task.Delay(200);
                    var control = Find(key);
                    var focused = FocusManager.GetFocusedElement(presenter.XamlRoot) as FrameworkElement;
                    var point = initialPlay.TransformToVisual(presenter).TransformPoint(new(0,0));
                    var box = control.TransformToVisual(presenter).TransformBounds(new(0,0,control.ActualWidth,control.ActualHeight));
                    Log($"transport-check {prefix}{key} actual={(focused == null ? "none" : AutomationProperties.GetAutomationId(focused))} bounds={box} parent={presenter.ActualWidth:F1}x{presenter.ActualHeight:F1}");
                    if (key is "volume" or "seek" or "forward10" || focused != control)
                        await CaptureSettingsListAsync(presenter,path+"."+prefix+key+".png");
                    if (key == "volume" && box.Width < 60 || key == "seek" && box.Width < 100)
                        throw new InvalidOperationException("Unusable slider at " + prefix + key);
                    if (key == "volume" && direction == FocusNavigationDirection.Left && control is Slider gain)
                    {
                        var engine = Main()!.Track!.Player!;
                        var initial = engine.Volume;
                        var muted = engine.IsMuted;
                        await Button(ControllerButton.A);
                        presenter.MoveFocus(FocusNavigationDirection.Right, false);
                        await Until("volume adjusts " + prefix, () => engine.Volume > initial + .001 &&
                            Math.Abs(engine.Volume * 100 - gain.Value) < .01);
                        Log($"transport-gain {prefix}before={initial:F2} adjusted={engine.Volume:F2}");
                        presenter.MoveFocus(FocusNavigationDirection.Left, false);
                        await Until("volume restored " + prefix, () => Math.Abs(engine.Volume-initial) < .001);
                        engine.IsMuted = muted;
                        await Button(ControllerButton.B);
                        if (!ReferenceEquals(FocusManager.GetFocusedElement(presenter.XamlRoot), gain) ||
                            (prefix == "mini.") != PinnedInputActive)
                            throw new InvalidOperationException("Leaving adjustment lost transport focus");
                    }
                    if (key == "seek" && control is Slider timeline)
                    {
                        var session = Main()!.Track!.Player!.PlaybackSession;
                        var before = session.Position.TotalSeconds;
                        var duration = session.NaturalDuration.TotalSeconds;
                        var delta = duration <= 10 ? .5 : 5;
                        var forward = before + delta < duration;
                        var target = before + (forward ? delta : -delta);
                        presenter.MoveFocus(forward ? FocusNavigationDirection.Right : FocusNavigationDirection.Left, false);
                        await Until("timeline step " + prefix, () => Math.Abs(session.Position.TotalSeconds - target) < .15 &&
                            Math.Abs(timeline.Value - 100 * target / duration) < .25);
                        Log($"transport-seek {prefix}before={before:F2} after={session.Position.TotalSeconds:F2}");
                        presenter.MoveFocus(forward ? FocusNavigationDirection.Left : FocusNavigationDirection.Right, false);
                        await Until("timeline restored " + prefix, () => Math.Abs(session.Position.TotalSeconds - before) < .15);
                    }
                    if (prefix == "mini." && key == "seek")
                    {
                        var lower = Find("volume").TransformToVisual(presenter).TransformPoint(new(0,0));
                        if (box.Bottom > lower.Y + 1)
                            throw new InvalidOperationException("Mini seek overlaps transport");
                        foreach (var readout in new[] {"elapsed", "length"})
                        {
                            var label = Walk(presenter).OfType<TextBlock>()
                                .Single(c => AutomationProperties.GetAutomationId(c) == "Widget." + prefix + readout);
                            var clock = label.TransformToVisual(presenter).TransformBounds(new(0,0,label.ActualWidth,label.ActualHeight));
                            if (label.IsTextTrimmed || clock.Bottom > lower.Y || clock.Left < 0 || clock.Right > presenter.ActualWidth ||
                                (readout == "elapsed" ? clock.Right > box.Left : clock.Left < box.Right))
                                throw new InvalidOperationException("Clipped Mini " + readout);
                        }
                    }
                    if (focused != control || !control.IsEnabled || box.Top < -1 || box.Left < -1 ||
                        box.Right > presenter.ActualWidth+1 || box.Bottom > presenter.ActualHeight+1 ||
                        Math.Abs(origin.X-point.X)>1 || Math.Abs(origin.Y-point.Y)>1)
                        throw new InvalidOperationException("Focus or bounds failure at " + prefix + key);
                }
            }
            async Task ScrubAudio(NativePlaybackOwner.Track track, FrameworkElement root, string prefix)
            {
                stage = "pointer seek " + prefix;
                var nodes = Walk(root).OfType<FrameworkElement>().ToArray();
                T Find<T>(string part) where T : FrameworkElement => nodes.OfType<T>().Single(n =>
                    AutomationProperties.GetAutomationId(n) == "Widget." + prefix + part);
                var seek = Find<Slider>("seek");
                var readout = Find<TextBlock>("elapsed");
                var session = track.Player!.PlaybackSession;
                if (session.PlaybackState != MediaPlaybackState.Paused || !seek.IsEnabled)
                    throw new InvalidOperationException("Expected paused, seekable audio");
                var start = seek.Value;
                var duration = session.NaturalDuration.TotalSeconds;
                var target = start;
                var samples = new List<string>();
                void Record(string change)
                {
                    if (samples.Count >= 32) return;
                    var left = seek.TransformToVisual(root).TransformPoint(new(0, 0)).X;
                    samples.Add($"{watch.ElapsedMilliseconds} {prefix}{change} left={left:F1} width={seek.ActualWidth:F1} value={seek.Value:F2} clock={readout.Text}");
                }
                void Size(object sender, SizeChangedEventArgs args) => Record("size");
                void Value(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) => Record("value");
                void Move(object sender, PointerRoutedEventArgs args) => Record("mouse-" + args.GetCurrentPoint(root).Position.X.ToString("F1"));
                PointerEventHandler moved = Move;
                seek.SizeChanged += Size;
                seek.ValueChanged += Value;
                seek.AddHandler(UIElement.PointerMovedEvent, moved, true);
                try
                {
                    Record("start");
                    await Drag();
                }
                finally
                {
                    seek.SizeChanged -= Size;
                    seek.ValueChanged -= Value;
                    seek.RemoveHandler(UIElement.PointerMovedEvent, moved);
                    File.AppendAllLines(path + ".drag", samples);
                }

                Task Drag() => NativeContextProbeInput.HoldSliderDragAsync(seek, async () =>
                {
                    await Task.Delay(80);
                    if (!Input.PointerCaptureLifetime.HasCaptureWithin(seek) || Math.Abs(seek.Value - start) < 2)
                        throw new InvalidOperationException("Slider did not capture and move");
                    target = seek.Value;
                    Log($"drag-{prefix}held start={start:F2} target={target:F2} duration={duration:F3} seconds={session.Position.TotalSeconds:F3} label={readout.Text} width={seek.ActualWidth:F1}");
                    await Task.Delay(290);
                    if (Math.Abs(seek.Value - target) > .01 || Math.Abs(session.Position.TotalSeconds - duration * target / 100) > .2 ||
                        readout.Text != track.Mounted!.NativeTime(false))
                        throw new InvalidOperationException($"Seek mismatch at {seek.Value:F2}, {session.Position.TotalSeconds:F3}, {readout.Text}");
                }, () =>
                {
                    if (Input.PointerCaptureLifetime.HasCaptureWithin(seek) || Math.Abs(seek.Value - target) > .25 ||
                        session.PlaybackState != MediaPlaybackState.Paused || readout.Text != track.Mounted!.NativeTime(false))
                        throw new InvalidOperationException("Pointer release changed a paused seek");
                    Log($"drag-{prefix}released label={readout.Text} seconds={session.Position.TotalSeconds:F3}");
                    return Task.CompletedTask;
                });
                if (!Find<Button>("play").Focus(FocusState.Keyboard)) throw new InvalidOperationException("Return to play");
            }
            // Optional real-file journey. Keep path, title and video frames out of diagnostics.
            async Task<NativePlaybackOwner.Track> VideoBeforeAudio(string file)
            {
                await Source("video", fromHome: true);
                await Until("sample", () => MainFocusEnabled && Main()?.Track is { Ready:true, Mounted:not null });
                var sample = Main()!.Track!;
                sample.Player!.IsMuted = true;
                sample.Player.Play();
                await VerifyProgress(sample);
                await Click("open");
                await Click("file");
                await Until("video picker", () => fileBrowser is { IsLoaded:true });
                await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(file));
                await Until("picked video", () => !SystemFilePickerOpen && MainFocusEnabled && sample.Player == null &&
                    Main()?.Track is { Ready:true, Mounted:not null, AudioOnly:false, AcceptsCommand:true });
                ReleasePickerGesture();
                var view = Main()!;
                var track = view.Track!;
                var decoder = track.Player!;
                var session = decoder.PlaybackSession;
                decoder.IsMuted = true;
                if (track.Definition.Source.Kind != MediaPlayerSourceKind.PickedFile || track.Definition.SystemTitle != "Media Player")
                    throw new InvalidOperationException("Expected private picked video");
                decoder.Play();
                await VerifyProgress(track);
                await Published(track.Definition.SystemTitle);
                await Click("open");
                await Click("file");
                await Until("cancel playing", () => fileBrowser is { IsLoaded:true });
                await VerifyProgress(track);
                Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Escape);
                await Until("cancel focus", () => !SystemFilePickerOpen && MainFocusEnabled &&
                    FindControl("file") is { } button && ReferenceEquals(button,FocusManager.GetFocusedElement(button.XamlRoot)));
                ReleasePickerGesture();
                await Button(ControllerButton.B);
                await Until("resume view", () => surface is { HasClosingModal:false } && Main() == view &&
                    view.AcceptsPlaybackInput && FindControl("open")?.IsEnabled == true);
                await VerifyProgress(track);
                Log("picked-video-cancel-playing");
                var picture = Walk(view).OfType<MediaPlayerElement>().Single(c=>c.IsLoaded && c.ActualWidth>0);
                Task Tap() => NativeContextProbeInput.LeftClickAsync(picture,new(picture.ActualWidth/2,picture.ActualHeight/2));
                await Tap();
                await Until("picture pause", () => session.PlaybackState == MediaPlaybackState.Paused);
                var paused = session.Position;
                await Task.Delay(650);
                if (Math.Abs((session.Position-paused).TotalMilliseconds) > 180) throw new InvalidOperationException("Playback drifted");
                await Tap();
                await VerifyProgress(track);
                await Tap();
                await Until("pause before scrub", () => session.PlaybackState == MediaPlaybackState.Paused);
                var slider = Walk(view).OfType<Slider>().Single(c=>AutomationProperties.GetAutomationId(c)=="MediaPlayer.Position");
                double target = 0;
                await NativeContextProbeInput.HoldSliderDragAsync(slider, async () =>
                {
                    await Until("scrubbing", () => Input.PointerCaptureLifetime.HasCaptureWithin(slider) && slider.Value > slider.Maximum/2);
                    target = slider.Value;
                }, () => Until("scrub completed", () => Math.Abs(session.Position.TotalSeconds-target)<.5));
                Log("picked-video-paused-scrub");
                var expand = Walk(view).OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="MediaPlayer.Expand");
                if (!expand.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Expand unavailable");
                var origin = view.ValidationVideoRootBounds;
                await Button(ControllerButton.A);
                await Until("entered fullscreen", () => view.IsExpanded && !fullscreenLayer.IsTransitioning);
                Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Escape);
                await Until("back inline", () => !view.IsExpanded && !fullscreenLayer.IsTransitioning &&
                    ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot),expand));
                var current = view.ValidationVideoRootBounds;
                if (Math.Abs(current.X-origin.X)>1 || Math.Abs(current.Y-origin.Y)>1 ||
                    Math.Abs(current.Width-origin.Width)>1 || Math.Abs(current.Height-origin.Height)>1 ||
                    session.PlaybackState != MediaPlaybackState.Paused || Math.Abs(session.Position.TotalSeconds-target)>.5 ||
                    track.Player != decoder || track.Mounted != view)
                    throw new InvalidOperationException("Video changed on Escape");
                Log("picked-video-fullscreen-escape");
                decoder.Play();
                await VerifyProgress(track);
                await Handoff(track, true);
                Log("picked-video-unpinned");
                return track;
            }
            async Task Handoff(NativePlaybackOwner.Track track, bool capture = false)
            {
                await PinAsync(id, "mini");
                await Until("two viewports", () => track.ViewCount == 2 && track.Mounted == Main() &&
                    pinned?.Presenter is { IsLoaded: true } pin && Walk(pin).OfType<MediaPlayerView>()
                        .Any(view => view.IsLoaded && view.HasNativeTrack && view.Track == track && view.ActualWidth > 0));
                if (capture)
                {
                    if ((testDrag || Environment.GetCommandLineArgs().Contains("--native-transport-focus")) &&
                        track.AudioOnly && Environment.GetCommandLineArgs().Contains("--native-minimum-pins"))
                    {
                        await Until("adjustable", () => foreground && !switching && !PinnedAdjustmentActive);
                        await BeginPinnedAdjustmentAsync();
                        await Until("adjustment", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                        for (var step = 0; step < 16; step++)
                        {
                            StepPinnedPlacement(PinnedPlacementDirection.Left, resize: true);
                            StepPinnedPlacement(PinnedPlacementDirection.Up, resize: true);
                        }
                        await FinishPinnedAdjustmentAsync(save: true);
                        await Until("minimum pin", () => foreground && !PinnedAdjustmentActive &&
                            Math.Abs(pinned!.Window.Bounds.Width / pinned.Monitor.Scale - pinned.Limits.MinWidth) < 1);
                    }
                    await EnterPinnedAsync();
                    await Until("interactive pin", () => PinnedInputActive && track.Mounted?.PinViewport == true);
                    var entered = track.Mounted!;
                    var focused = FocusManager.GetFocusedElement(entered.XamlRoot);
                    if (focused == null || (track.AudioOnly
                        ? focused is not Button audioPlay || AutomationProperties.GetAutomationId(audioPlay) != "Widget.mini.play"
                        : !Walk(entered).Contains(focused)))
                        throw new InvalidOperationException($"Ready pin entered without transport focus, audio={track.AudioOnly} loaded={entered.IsLoaded} ready={entered.HasNativeTrack} input={entered.AcceptsPlaybackInput} focus={focused?.GetType().Name ?? "none"}");
                    Log($"pin-entry audio={track.AudioOnly} focus={focused.GetType().Name} playing={entered.IsPlaying}");
                    var toggle = track.AudioOnly ? ControllerButton.A : ControllerButton.X;
                    await Button(toggle);
                    await Until("pause in pin", () => track.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    if (track.AudioOnly) await CheckTransportFocusAsync(pinned!.Presenter!, "mini.");
                    if (testDrag && track.AudioOnly) await ScrubAudio(track, pinned!.Presenter!, "mini.");
                    await Button(toggle);
                    await VerifyProgress(track);
                    ExitPinnedInteraction(restoreMain: true);
                    await Until("return from pin input", () => foreground && !PinnedInputActive && track.Mounted == Main());
                    Log("interactive-pin");
                }
                var desktopAudio = track.AudioOnly && Environment.GetCommandLineArgs().Contains("--native-audio-desktop-pin");
                using var desktop = desktopAudio ? CreateDesktopPeer() : null;
                if (desktop != null)
                {
                    await BeginPinnedAdjustmentAsync();
                    await Until("audio adjustment", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                    pinAdjustmentToolbar!.ClickThrough.IsOn = false;
                    await FinishPinnedAdjustmentAsync(save:true);
                    await Until("audio placement", () => foreground && !PinnedAdjustmentActive);
                    desktop.Activate();
                    await Until("audio desktop", () => PinnedNativeForeground() == desktop.Handle);
                    if (visible) ((MainWindow)App.Window!).HideOnDesktopPeerForValidation();
                }
                else await Hide();
                await Until("pin mounted", () => track.Mounted?.PinViewport == true);
                if (track.AudioOnly)
                {
                    await Until("audio pin transport", HasAudioTransport);
                    await CheckAudioCover("mini", pinned!.Presenter!);
                    await Until("hidden disc stopped", () => surface?.RunningAnimations is null or 0);
                    if (desktop != null)
                    {
                        var pin = pinned!;
                        await Until("audio desktop input", () => !visible && !App.Window!.AppWindow.IsVisible &&
                            pin.Window.NativeInputEnabled && track.Mounted!.AcceptsPlaybackInput);
                        Task Press() => NativeContextProbeInput.ClickWindowElementAsync(pin.Window.Handle,
                            pin.Presenter!.PlayerControlForValidation("mini.play")!, pin.Window.AutomationRoot);
                        await Press();
                        await Until("desktop paused", () => !track.Mounted!.IsPlaying);
                        await Published(track.Definition.SystemTitle,false);
                        await Press();
                        await VerifyProgress(track);
                        if (visible || track.Mounted?.PinViewport != true) throw new InvalidOperationException("Pin opened the overlay");
                        Log("audio-pin-desktop-pause-resume");
                    }
                }
                if (capture) await Published(track.Definition.SystemTitle);
                if (capture) await Capture("pin-" + pinned!.Window.Handle);
                await VerifyProgress(track);
                await Show();
                await Until("return to primary", () => Main()?.Track == track && track.Mounted?.PinViewport == false);
                await UnpinAsync(save: false);
                await Until("pin released", () => track.ViewCount == 1);
                await VerifyProgress(track);
            }
            try
            {
                if (startup != null) await startup;
                await PrepareNativeReadableValidationAsync(path);
                async Task CheckEmpty(string phase)
                {
                    await Until(phase, () => activeWidget == id && interactive &&
                        FindControl("file") is { IsEnabled:true } file &&
                        ReferenceEquals(FocusManager.GetFocusedElement(file.XamlRoot), file));
                    if (Main() != null || FindControl("stop") != null || MediaPlayerView.ResidentPlayers != 0)
                        throw new InvalidOperationException("Empty state started playback or exposed Stop");
                    Log(phase);
                }
                await CheckEmpty("empty home");
                await Capture("home");
                if (Environment.GetCommandLineArgs().Contains("--gallery-image"))
                {
                    _ = ControllerTestProfile(path);
                    await Source("audio", fromHome: true);
                    await Until("sample", () => MainFocusEnabled && Main()?.Track is { Ready:true, Mounted:not null });
                    var decoder = Main()!.Track!.Player!;
                    decoder.IsMuted = true;
                    decoder.Play();
                    await Until("playing", () => decoder.PlaybackSession.Position.TotalSeconds >= 1);
                    await SaveGalleryImageAsync(path);
                    decoder.Pause();
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-audio-error"))
                {
                    async Task VerifyError(FrameworkElement presenter, string name)
                    {
                        TextBlock? Message() => Walk(presenter).OfType<TextBlock>().FirstOrDefault(element =>
                            AutomationProperties.GetAutomationId(element) == "MediaPlayer.Status" &&
                            element.Visibility == Visibility.Visible && element.ActualWidth > 0);
                        await Until("error on " + name, () => Message() != null);
                        await Task.Delay(200);
                        var text = Message()!;
                        var view = Walk(presenter).OfType<MediaPlayerView>().Single();
                        var box = text.TransformToVisual(view).TransformBounds(new(0, 0, text.ActualWidth, text.ActualHeight));
                        var probe = new TextBlock { Text = text.Text, TextWrapping = TextWrapping.Wrap,
                            FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily };
                        // ActualWidth is the longest rendered line, sometimes narrower
                        // than the available slot by a word or a fractional glyph.
                        var slot = Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(text);
                        probe.Measure(new(Math.Min(text.MaxWidth, slot.Width), double.PositiveInfinity));
                        Log($"error {name} viewport={view.ActualWidth:F1},{view.ActualHeight:F1} box={box} need={probe.DesiredSize.Height:F1}");
                        await CaptureSettingsListAsync(presenter, path+"."+name+".png");
                        if (text.IsTextTrimmed || text.Text.Length == 0 || text.ActualHeight + 1 < probe.DesiredSize.Height ||
                            box.Left < -1 || box.Top < -1 || box.Bottom > view.ActualHeight + 1 || box.Right > view.ActualWidth + 1)
                            throw new InvalidOperationException("Clipped audio error " + name);
                    }
                    var badFile = Path.GetFullPath(path + ".invalid.mp3");
                    await File.WriteAllBytesAsync(badFile, new byte[4096]);
                    await Click("file");
                    await Until("bad audio picker", () => fileBrowser is { IsLoaded:true });
                    await fileBrowser!.ChooseFileForValidationAsync(badFile);
                    await Until("audio view", () => MainFocusEnabled && FindControl("play") != null);
                    ReleasePickerGesture();
                    await VerifyError(surface!, "unsupported");
                    await Source("audio");
                    await Until("recovered", () => Main()?.Track is { Ready:true, AudioOnly:true } &&
                        MainFocusEnabled && FindControl("seek") is Slider { IsLoaded:true, IsEnabled:true, ActualWidth:>0 });
                    await Task.Delay(250);
                    var recovered = Main()!.Track!;
                    recovered.Player!.IsMuted = true;
                    await ScrubAudio(recovered, surface!, "");
                    await PinAsync(id,"mini");
                    await Until("audio pin", () => pinned?.Presenter is { IsLoaded:true } && recovered.ViewCount == 2);
                    recovered.SimulateDecoderFailure();
                    await Until("retired", () => MediaPlayerView.ResidentPlayers == 0);
                    await VerifyError(pinned!.Presenter!, "pin-error");
                    await VerifyError(surface!, "main-error");
                    await UnpinAsync(save:false);
                    await Source("stop");
                    await CheckEmpty("restored after audio failure");
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-windows-picker"))
                {
                    await Click("file");
                    await Until("media picker", () => fileBrowser is { IsLoaded:true });
                    await fileBrowser!.OpenWindowsPickerForValidationAsync(Log);
                    await Until("native picker handoff", () => fileBrowser == null && fileBrowserLifetime != null && SystemFilePickerOpen);
                    await Task.Delay(850);
                    if (fileBrowserLifetime == null || !SystemFilePickerOpen) throw new InvalidOperationException("Windows picker retired early");
                    fileBrowserLifetime.Cancel();
                    await Until("native cancel", () => !SystemFilePickerOpen && MainFocusEnabled);
                    await CheckEmpty("native picker returned to file");
                    Log("PASS");
                    return;
                }
                if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--native-short-audio") is { } shortAudio)
                {
                    await Click("file");
                    await Until("short audio picker", () => fileBrowser is { IsLoaded:true });
                    await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(shortAudio));
                    await Until("short audio loaded", () => MainFocusEnabled && !SystemFilePickerOpen &&
                        Main()?.Track is { Ready:true, AudioOnly:true, AcceptsCommand:true });
                    ReleasePickerGesture();
                    var shortTrack = Main()!.Track!;
                    var engine = shortTrack.Player!;
                    engine.IsMuted = true;
                    var session = engine.PlaybackSession;
                    if (session.NaturalDuration.TotalSeconds is < 2 or > 10 || session.PlaybackState != MediaPlaybackState.Paused)
                        throw new InvalidOperationException("Expected paused short audio");
                    await CheckTransportFocusAsync(surface!, "");
                    var timeline = FindControl("seek") as Slider ?? throw new InvalidOperationException("No timeline");
                    if (!timeline.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Short audio did not take focus");
                    await Until("ready for right key", () => foreground && ReferenceEquals(FocusManager.GetFocusedElement(timeline.XamlRoot),timeline));
                    Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Right);
                    await Until("short keyboard step", () => Math.Abs(session.Position.TotalSeconds - .5)<.05);
                    Log($"short-step seconds={session.Position.TotalSeconds:F2}");
                    foreach (var value in new[] { 1d, 99d })
                    {
                        timeline.Value = value;
                        await Until("precise seek", () => Math.Abs(session.Position.TotalSeconds/session.NaturalDuration.TotalSeconds*100-value)<.1);
                        surface!.MoveFocus(value == 1 ? FocusNavigationDirection.Left : FocusNavigationDirection.Right, false);
                        var end = value == 1 ? 0 : session.NaturalDuration.TotalSeconds;
                        await Until("clamped endpoint", () => Math.Abs(session.Position.TotalSeconds-end)<.05);
                        Log($"short-endpoint seconds={session.Position.TotalSeconds:F2}");
                    }
                    if (session.PlaybackState!=MediaPlaybackState.Paused || Main()?.Track!=shortTrack)
                        throw new InvalidOperationException("Seek changed the paused source");
                    await Source("stop");
                    await Until("retired short audio", () => MediaPlayerView.ResidentPlayers==0);
                    Log("PASS");
                    return;
                }
                // Exercise the real expiring picker grant. Do not shorten the production
                // lifetime or use a package asset, which has different access rules.
                if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--native-audio-lease") is { } audioFixture)
                {
                    if (Environment.GetCommandLineArgs().Contains("--native-player-system"))
                    {
                        manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                        await Published(null);
                    }
                    NativePlaybackOwner.Track? prior = null;
                    if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--native-video-before-audio") is { } before)
                    {
                        prior = await VideoBeforeAudio(before);
                        await Click("open");
                    }
                    await Click("file");
                    await Until("audio picker", () => fileBrowser is { IsLoaded: true });
                    await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(audioFixture));
                    await Until("picked audio", () => MainFocusEnabled && Main()?.Track is { Ready: true, AudioOnly: true });
                    var picked = Main()!.Track!;
                    var decoder = picked.Player!;
                    if (prior != null)
                    {
                        await Until("video retired", () => prior.Player == null && MediaPlayerView.ResidentPlayers == 1);
                        Log("picked-video-to-audio");
                    }
                    if (picked.Definition.Source.Kind != MediaPlayerSourceKind.PickedFile ||
                        decoder.PlaybackSession.NaturalDuration.TotalMinutes < 16) throw new InvalidOperationException("Expected long picked audio");
                    decoder.IsMuted = true;
                    await Until("picker input released", () => !SystemFilePickerOpen && !switching && MainFocusEnabled &&
                        Main() is { HasNativeTrack: true, AcceptsPlaybackInput: true } && picked.AcceptsCommand &&
                        picked.Mounted == Main() && decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    ReleasePickerGesture();
                    Log("picked-audio-ready");
                    await CheckAudioCover("picked", surface!);
                    await Click("play");
                    await Until("audio play", () => Main()!.IsPlaying);
                    await VerifyProgress(picked);
                    await Published(picked.Definition.SystemTitle);
                    await Click("play");
                    await Until("paused", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    await CheckTransportFocusAsync(surface!, "");
                    if (testDrag) await ScrubAudio(picked, surface!, "");
                    await Hide();
                    Log("paused-audio-lease");
                    if (Environment.GetCommandLineArgs().Contains("--wait-past-file-grant"))
                    {
                        await Task.Delay(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(5), lifetime.Token);
                        Log("file-grant-elapsed");
                    }
                    await Show();
                    if (picked.Player != decoder || decoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused)
                        throw new InvalidOperationException("Paused decoder changed while the grant expired");
                    await CheckAudioCover("resumed", surface!);
                    await Click("play");
                    await Until("audio resume", () => Main()!.IsPlaying);
                    await VerifyProgress(picked);
                    await Handoff(picked, true);
                    var lateSeek = Walk(surface!).OfType<Slider>().Single(x => AutomationProperties.GetAutomationId(x) == "Widget.seek");
                    lateSeek.Value = 98;
                    await Until("late seek", () => picked.Player == decoder && decoder.PlaybackSession.Position.TotalMinutes > 15);
                    await VerifyProgress(picked);
                    if (Environment.GetCommandLineArgs().Contains("--native-player-crash-check"))
                    {
                        // The external harness retires only the test process after this
                        // second handoff. Keep the host and bridge under observation.
                        await PinAsync(id, "mini");
                        await Until("second pin", () => picked.ViewCount == 2 && pinned?.Presenter is { IsLoaded: true });
                        await Until("second pin adjustable", () => foreground && !switching && !PinnedAdjustmentActive);
                        await BeginPinnedAdjustmentAsync();
                        await Until("desktop input preference", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                        pinAdjustmentToolbar!.ClickThrough.IsOn = false;
                        await FinishPinnedAdjustmentAsync(save: true);
                        await Hide();
                        await Until("lease mounted on pin", () => picked.Mounted?.PinViewport == true && HasAudioTransport() &&
                            pinned?.Window.NativeInputEnabled == true && pinned.Window.DesktopInput);
                        await Published(picked.Definition.SystemTitle);
                        var slider = Walk(pinned!.Presenter!).OfType<Slider>()
                            .Single(s => AutomationProperties.GetAutomationId(s) == "Widget.mini.seek");
                        slider.Value = 95;
                        await Until("pin late seek", () => Math.Abs(decoder.PlaybackSession.Position.TotalSeconds -
                            decoder.PlaybackSession.NaturalDuration.TotalSeconds * .95) < 1);
                        await VerifyProgress(picked);
                        Log("waiting-for-test-worker-exit");
                        await Until("pinned worker retirement", () => picked.Player == null && MediaPlayerView.ResidentPlayers == 0);
                        await Published(null);
                        await Until("file released after worker exit", Released);
                        Log("PASS");
                        return;
                    }
                    await Source("stop");
                    await Until("release picked audio", () => picked.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    await Published(null);
                    await Until("file released after stop", Released);
                    await CheckEmpty("empty after audio stop");
                    Log("PASS");
                    return;

                    bool Released()
                    {
                        try
                        {
                            using var probe = File.Open(audioFixture, FileMode.Open, FileAccess.Read, FileShare.None);
                            return true;
                        }
                        catch (IOException) { return false; }
                    }
                }
                if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--native-track-fixture") is { } fixture)
                {
                    await Click("file");
                    await Until("fixture picker", () => fileBrowser is { IsLoaded: true });
                    await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(fixture));
                    await Until("picked video", () => MainFocusEnabled && Main()?.Track is { Ready: true, Mounted: not null });
                    var picked = Main()!.Track!;
                    picked.Player!.IsMuted = true;
                    await Until("video picker released", () => !SystemFilePickerOpen && !switching && MainFocusEnabled &&
                        Main() is { HasNativeTrack: true, AcceptsPlaybackInput: true } && picked.AcceptsCommand &&
                        picked.Mounted == Main());
                    ReleasePickerGesture();
                    if (Environment.GetCommandLineArgs().Contains("--native-matched-return"))
                    {
                        await Main()!.ValidateMatchedReturnAsync(fullscreenLayer,Log);
                        await Source("stop");
                        await Until("picked retirement", () => picked.Player == null && MediaPlayerView.ResidentPlayers == 0);
                        Log("PASS");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-repeat-picker"))
                    {
                        async Task OpenReplacement()
                        {
                            await Click("open");
                            await Until("source panel", () => FindControl("file")?.IsEnabled == true);
                            await Click("file");
                            await Until("replacement picker", () => fileBrowser is { IsLoaded:true });
                        }
                        var decoder = picked.Player!;
                        decoder.Play();
                        await VerifyProgress(picked);
                        await OpenReplacement();
                        var cancel = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                        cancel.Connected = 1;
                        Receive(cancel); // Arm the new dialog with neutral input.
                        cancel.PressedButtons = cancel.State.Buttons = 0x10;
                        Receive(cancel);
                        cancel.PressedButtons = cancel.State.Buttons = 0;
                        cancel.ReleasedButtons = 0x10;
                        Receive(cancel);
                        await Until("picker cancel", () => !SystemFilePickerOpen && MainFocusEnabled && FindControl("file")?.IsEnabled == true);
                        ReleasePickerGesture();
                        await Until("file focus after cancel", () => FindControl("file") is { } file &&
                            ReferenceEquals(FocusManager.GetFocusedElement(file.XamlRoot), file));
                        await VerifyProgress(picked);
                        LogPicker("cancel");
                        await Click("file");
                        await Until("invalid file picker", () => fileBrowser is { IsLoaded:true });
                        var empty = Path.GetFullPath(path + ".empty.mp4");
                        using (File.Open(empty, FileMode.CreateNew, FileAccess.Write)) { }
                        await fileBrowser!.ChooseFileForValidationAsync(empty);
                        static bool ShowsError(ViewNode node) =>
                            node.Id == "error" && !string.IsNullOrWhiteSpace(node.Text) || node.Children.Any(ShowsError);
                        await Until("invalid selection", () => !SystemFilePickerOpen && MainFocusEnabled &&
                            FindControl("file")?.IsEnabled == true && surface?.CurrentBinding?.View.Root is { } root && ShowsError(root));
                        ReleasePickerGesture();
                        await VerifyProgress(picked);
                        LogPicker("rejected");
                        await Button(ControllerButton.B);
                        await Until("return to player", () => Main()?.Track == picked && FindControl("open")?.IsEnabled == true);
                        decoder.Pause();
                        await Until("paused before cancel", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                        var at = decoder.PlaybackSession.Position;
                        await OpenReplacement();
                        Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Escape);
                        await Until("escape picker", () => !SystemFilePickerOpen && MainFocusEnabled && FindControl("file")?.IsEnabled == true);
                        ReleasePickerGesture();
                        await Until("file focus after escape", () => FindControl("file") is { } file &&
                            ReferenceEquals(FocusManager.GetFocusedElement(file.XamlRoot), file));
                        if (decoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused ||
                            Math.Abs((decoder.PlaybackSession.Position - at).TotalMilliseconds) > 150)
                            throw new InvalidOperationException("Cancel changed paused position");
                        LogPicker("escape");
                        for (int repeat = 0; repeat < 2; repeat++)
                        {
                            if (repeat == 0)
                            {
                                await Click("file");
                                await Until("retry picker", () => fileBrowser is { IsLoaded:true });
                            }
                            else await OpenReplacement();
                            await fileBrowser!.ChooseFileForValidationAsync(Path.GetFullPath(fixture));
                            await Until("reselected " + repeat, () => !SystemFilePickerOpen && MainFocusEnabled &&
                                Main()?.Track is { Ready:true, Mounted:not null } next && next != picked && picked.Player == null &&
                                MediaPlayerView.ResidentPlayers == 1);
                            ReleasePickerGesture();
                            picked = Main()!.Track!;
                            decoder = picked.Player!;
                            decoder.IsMuted = true;
                            decoder.Play();
                            await VerifyProgress(picked);
                            LogPicker("reselected");
                        }
                        await Source("stop");
                        await Until("repeat retirement", () => picked.Player == null && MediaPlayerView.ResidentPlayers == 0);
                        Log("PASS");
                        return;

                        void LogPicker(string step)
                        {
                            if (picked.Player != decoder || MediaPlayerView.ResidentPlayers != 1)
                                throw new InvalidOperationException("Unexpected replacement decoder at " + step);
                            Log("picker-" + step);
                        }
                    }
                    if (Environment.GetCommandLineArgs().Contains("--native-return-probe"))
                    {
                        await Main()!.ValidateInlineReturnAsync(fullscreenLayer, Log);
                        await Source("stop");
                        await Until("picked retirement", () => picked.Player == null && MediaPlayerView.ResidentPlayers == 0);
                        Log("PASS");
                        return;
                    }
                    await Main()!.ValidateTrackOptionsAsync(fullscreenLayer, Log);
                    picked.Player.Play();
                    await VerifyProgress(picked);
                    await Handoff(picked);
                    if (picked.Player.Source is not MediaPlaybackItem playback || playback.AudioTracks.SelectedIndex != 1)
                        throw new InvalidOperationException("Selected audio lost on pin handoff");
                    await ChangeWidgetStoppedAsync(id, stopped: true);
                    await Until("picked retirement", () => MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                await Source("video", fromHome: true);
                await Until("main", () => activeWidget == id && interactive && Main()?.Track is { Ready: true, Mounted: not null });
                var video = Main()!.Track!;
                video.Player!.IsMuted = true;
                if (Environment.GetCommandLineArgs().Contains("--native-player-system"))
                {
                    manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    await Published(null);
                }
                Log("video-ready");
                if (Environment.GetCommandLineArgs().Contains("--native-modal-overflow"))
                    await CheckSourceDialogAsync(video);
                if (Environment.GetCommandLineArgs().Contains("--native-resize-return"))
                {
                    await Main()!.ValidateResizeReturnAsync(fullscreenLayer, Log);
                    await Source("stop");
                    await Until("resize retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-player-guide"))
                {
                    await Until("ready player guide", () => MainFocusEnabled && surface!.IsGuidePresentationReady(true));
                    await CheckPlayerGuideAsync("video", Log);
                    await Button(ControllerButton.LeftStick);
                    await Until("header shortcut", () => ReferenceEquals(FindControl("open"), FocusManager.GetFocusedElement(XamlRoot)));
                    await CheckPlayerGuideAsync("header", Log);
                    await Button(ControllerButton.Y);
                    await Until("open menu", () => FindControl("file") is { IsLoaded: true });
                    await CheckPlayerGuideAsync("sources", Log, modal: true);
                    await Button(ControllerButton.B);
                    await Until("return to header", () => surface is { HasClosingModal:false } && MainFocusEnabled &&
                        ReferenceEquals(FindControl("open"), FocusManager.GetFocusedElement(XamlRoot)));
                    await Button(ControllerButton.RightStick);
                    await Until("player shortcut", () => Presentation.DialogChoiceNavigation.ContainsFocus(Main()!));
                    await CheckPlayerGuideAsync("transport", Log);
                    await Source("stop");
                    await Until("retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-transport-back"))
                {
                    await Main()!.ValidateTransportBackAsync(fullscreenLayer, Log);
                    await Source("stop");
                    await Until("transport retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-picture-input"))
                {
                    await Main()!.ValidatePictureInputAsync(fullscreenLayer, Log);
                    await Source("stop");
                    await Until("picture retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-return-probe"))
                {
                    await Main()!.ValidateInlineReturnAsync(fullscreenLayer, Log);
                    await Source("stop");
                    await Until("return retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-mini-picture"))
                {
                    var decoder = video.Player!;
                    decoder.Play();
                    await VerifyProgress(video);
                    await PinAsync(id, "mini");
                    var pin = pinned!;
                    using var peer = CreateDesktopPeer();
                    foreach (bool through in new[] { true, false, true })
                    {
                        await Until("mini ready", () => pin.IsCurrent && foreground && !switching &&
                            !savingPinnedAdjustment && !PinnedAdjustmentActive && pin.Window.IsVisible);
                        await BeginPinnedAdjustmentAsync();
                        await Until("mini adjustment", () => pinAdjustmentToolbar?.Save.IsLoaded == true);
                        pinAdjustmentToolbar!.ClickThrough.IsOn = through;
                        await FinishPinnedAdjustmentAsync(save: true);
                        await Until("mini saved", () => foreground && !PinnedAdjustmentActive);
                        peer.Activate();
                        await Until("mini desktop", () => PinnedNativeForeground() == peer.Handle);
                        if (visible) ((MainWindow)App.Window!).HideOnDesktopPeerForValidation();
                        await Until("mini mounted", () => !visible && !App.Window!.AppWindow.IsVisible &&
                            video.Mounted is { PinViewport:true, IsLoaded:true } && pin.Window.DesktopInput == !through);
                        await VerifyProgress(video);
                        if (through)
                        {
                            if (pin.Window.NativeInputEnabled || video.Mounted!.AcceptsPlaybackInput)
                                throw new InvalidOperationException("Click-through left an interactive picture");
                            Log("mini-passive");
                        }
                        else
                        {
                            await Until("mini input", () => pin.Window.NativeInputEnabled && video.Mounted!.AcceptsPlaybackInput);
                            var picture = Walk(video.Mounted!).OfType<MediaPlayerElement>().Single(c=>c.IsLoaded && c.ActualWidth>0);
                            Task Tap() => Validation.NativeContextProbeInput.ClickWindowElementAsync(
                                pin.Window.Handle, picture, pin.Window.AutomationRoot);
                            await Tap();
                            await Until("mini paused", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                            var paused = decoder.PlaybackSession.Position;
                            await Task.Delay(650);
                            if (decoder.PlaybackSession.PlaybackState != MediaPlaybackState.Paused ||
                                Math.Abs((decoder.PlaybackSession.Position - paused).TotalSeconds) > .2)
                                throw new InvalidOperationException("Mini did not stay paused");
                            await Tap();
                            await VerifyProgress(video);
                            if (visible || video.Player != decoder || video.Mounted?.PinViewport != true)
                                throw new InvalidOperationException("Mini click changed player ownership");
                            Log("mini-picture-pause-resume");
                        }
                        await Show();
                    }
                    await UnpinAsync(save: false);
                    await ChangeWidgetStoppedAsync(id, stopped: true);
                    await Until("mini retired", () => video.Player == null && MediaPlayerView.ResidentPlayers == 0);
                    Log("PASS");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--native-frame-study"))
                    await StudyPlaybackFramesAsync(path, Main()!, video.Player!, fullscreenLayer);
                await Capture("video");
                await Button(ControllerButton.X);
                await Until("controller play", () => Main()?.IsPlaying == true);
                await VerifyProgress(video);
                await Button(ControllerButton.X);
                await Until("controller pause", () => !Main()!.IsPlaying);
                await Button(ControllerButton.RightTrigger);
                await Until("controller seek", () => video.Player!.PlaybackSession.Position.TotalSeconds > 2);
                var position = video.Player!.PlaybackSession.Position;
                await Hide(); await Task.Delay(400); await Show();
                if (Math.Abs((position - video.Player!.PlaybackSession.Position).TotalSeconds) > .25)
                    throw new InvalidOperationException("Paused seek position lost");
                if (Main()?.Track != video || Main()!.IsPlaying) throw new InvalidOperationException("Paused state lost");
                Log("pause-preserved");
                video.Player!.Play();
                await Hide();
                await Until("video without viewport", () => video.Mounted == null);
                await VerifyProgress(video);
                await Show();
                if (await Published(video.Definition.SystemTitle) is { } system)
                {
                    if (!await system.TryPauseAsync()) throw new InvalidOperationException("Windows pause rejected");
                    await Until("system paused", () => video.Player!.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    if (!await system.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(3).Ticks))
                        throw new InvalidOperationException("Windows seek rejected");
                    await Until("system seek", () => Math.Abs(video.Player!.PlaybackSession.Position.TotalSeconds - 3) < .15);
                    await Published(video.Definition.SystemTitle, false);
                    if (video.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Paused || !await system.TryPlayAsync())
                        throw new InvalidOperationException("Windows resume rejected");
                    await VerifyProgress(video);
                    Log("system-play-pause");
                }
                Log("background-video");
                await SelectAsync("settings", true);
                await Until("switch away", () => activeWidget == "settings" && video.Mounted == null);
                await VerifyProgress(video);
                await SelectAsync(id, true);
                await Until("switch back", () => Main()?.Track == video && video.Mounted != null);
                Log("widget-switch");
                var rapidPinInput = Environment.GetCommandLineArgs().Contains("--native-player-pin-entry");
                for (int i = 0; i < (soak ? 50 : 3); i++)
                {
                    await Handoff(video, rapidPinInput || i == 0);
                    Log($"video-pin-roundtrip-{i}");
                }
                if (!interactive) await SelectAsync(id, true);
                // Exercising None deliberately removes the focused native button.
                // Check natural startup focus before running that layout matrix.
                Main()!.VerifyNativeControls();
                Log("native-layouts");
                await Source("audio");
                await Until("audio replacement", () => Main()?.Track is { Ready: true } t && t != video && t.Definition.Source.Location!.EndsWith(".wav"));
                if (video.Player != null) throw new InvalidOperationException("Previous track still owns a decoder.");
                var audio = Main()!.Track!;
                audio.Player!.IsMuted = true;
                await Published(null);
                await Click("play");
                await Until("custom play", () => Main()!.IsPlaying);
                Log($"disc playback active={surface!.IsPresentationActive} enabled={surface.ElementMotionEnabled} starts={surface.ElementStarts} running={surface.RunningAnimations} diagnostics={surface.AnimationDiagnostics}");
                await Until("disc follows playback", () => surface!.RunningAnimations == (surface.ElementMotionEnabled ? 1 : 0));
                var motionStarts = surface!.ElementStarts;
                await VerifyProgress(audio);
                await Click("play");
                await Until("custom pause", () => !Main()!.IsPlaying && surface.RunningAnimations == 0);
                await Click("mute");
                await Until("custom mute", () => !audio.Player.IsMuted);
                await Click("mute");
                await Until("restore test mute", () => audio.Player.IsMuted);
                var seek = Walk(surface!).OfType<Slider>().Single(x => AutomationProperties.GetAutomationId(x) == "Widget.seek");
                seek.Value = 25;
                await Until("custom seek", () => Math.Abs(Main()!.NativeProgress - 25) < 2);
                if (testDrag) await ScrubAudio(audio, surface!, "");
                var gain = Walk(surface!).OfType<Slider>().Single(x => AutomationProperties.GetAutomationId(x) == "Widget.volume");
                gain.Value = 20;
                await Until("custom volume", () => Math.Abs(audio.Player.Volume - .20) < .01);
                audio.Player.IsMuted = true;
                await Click("play");
                await VerifyProgress(audio);
                await Until("disc resumes", () => surface.RunningAnimations == (surface.ElementMotionEnabled ? 1 : 0));
                if (surface.ElementStarts != motionStarts) throw new InvalidOperationException("Resume restarted the record animation");
                await Published(audio.Definition.SystemTitle);
                Log("audio-ready");
                if (audio.Player!.PlaybackSession.NaturalVideoWidth != 0) throw new InvalidOperationException("Audio has a video plane.");
                await Until("custom transport", () => Walk(surface!).OfType<Button>().Any(x =>
                    AutomationProperties.GetAutomationId(x) == "Widget.play" && AutomationProperties.GetName(x) == "Pause"));
                await Capture("audio");
                for (int i = 0; i < (rapidPinInput ? 3 : 1); i++)
                    await Handoff(audio, true);
                Log("audio-pin-roundtrip");
                await Hide();
                for (int i = 0; i < (soak ? 60 : 3); ++i)
                {
                    await Task.Delay(soak ? 1500 : 100);
                    await VerifyProgress(audio);
                    if (i % 5 == 0) Log($"background-audio-{i}");
                }
                await Show();
                if (!interactive) await SelectAsync(id, true);
                await Source("stop");
                await Until("stop", () => audio.Player == null && MediaPlayerView.ResidentPlayers == 0);
                await Published(null);
                Log("stopped");
                for (int i = 0; i < 4; i++)
                {
                    await Source("video", fromHome: i == 0);
                    await Source("audio");
                }
                await Until("rapid replacement", () => Main()?.Track?.Ready == true &&
                    Main()?.Track?.AudioOnly == true && MediaPlayerView.ResidentPlayers == 1);
                Log("rapid-replacement");
                var interrupted = Main()!.Track!;
                interrupted.Player!.IsMuted = true;
                await Click("play");
                await Until("playing before failure", () => Main()!.IsPlaying);
                interrupted.SimulateDecoderFailure();
                await Until("failed decoder retired", () => interrupted.Player == null && MediaPlayerView.ResidentPlayers == 0);
                var unavailable = Walk(surface!).OfType<Control>().Where(x => AutomationProperties.GetAutomationId(x)
                    is "Widget.play" or "Widget.mute" or "Widget.seek" or "Widget.volume").ToArray();
                if (unavailable.Length != 4 || unavailable.Any(c => c.IsEnabled))
                    throw new InvalidOperationException("Enabled controls after failure: " +
                        string.Join(", ", unavailable.Where(c => c.IsEnabled).Select(AutomationProperties.GetAutomationId)));
                await Source("audio");
                await Until("retry after failure", () => Main()?.Track is { Ready: true, AudioOnly: true } &&
                    Walk(surface!).OfType<Button>().Any(c => AutomationProperties.GetAutomationId(c) == "Widget.play" && c.IsEnabled));
                Log("failure-recovery");
                await Source("video");
                await Until("fresh playback", () => Main()?.Track is { Ready: true, AudioOnly: false });
                var last = Main()!.Track!;
                last.Player!.IsMuted = true;
                last.Player.Play();
                await VerifyProgress(last);
                if (Environment.GetCommandLineArgs().Contains("--native-player-crash-check"))
                {
                    await Hide();
                    Log("waiting-for-test-worker-exit");
                }
                else await ChangeWidgetStoppedAsync(id, stopped: true);
                await Until("worker retirement", () => last.Player == null && MediaPlayerView.ResidentPlayers == 0);
                await Task.Delay(500);
                await Published(null);
                Log("PASS");
            }
            catch (Exception error) { Log("FAIL " + stage + " " + error); }
        };
    }
}
