using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;
using Windows.Media.Playback;
using Windows.Media.Control;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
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
                File.AppendAllText(path, $"{watch.ElapsedMilliseconds} {message} private={host.PrivateMemorySize64} ws={host.WorkingSet64} resident={MediaPlayerView.ResidentPlayers}\n");
            }
            async Task Until(string name, Func<bool> check)
            {
                stage = name;
                var end = Environment.TickCount64 + 12000;
                while (!check())
                {
                    if (Environment.TickCount64 > end)
                        throw new TimeoutException($"{name} active={activeWidget} visible={visible} interactive={interactive} foreground={foreground} switching={switching} mainFocus={MainFocusEnabled}");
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
            async Task Button(ControllerButton button)
            {
                await RouteButtonAsync(button, ControllerEventPhase.Pressed);
                await RouteButtonAsync(button, ControllerEventPhase.Released);
                await Task.Delay(100);
            }
            async Task Click(string element)
            {
                // Mounted decoder and foreground window can precede the main
                // presentation becoming interactive. The router rejects A during
                // a switch, so first wait for the same admission as real focus.
                await Until("interactive " + element, () => MainFocusEnabled && surface?.CurrentBinding?.IsCurrent == true);
                stage = "click " + element;
                var control = Walk(surface!).OfType<Control>().Single(c => AutomationProperties.GetAutomationId(c) == "Widget." + element);
                if (!control.Focus(FocusState.Keyboard)) throw new InvalidOperationException(stage);
                await Until("focus " + element, () => ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control));
                await Button(ControllerButton.A);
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
            bool HasTransport(NativePlaybackOwner.Track track) => track.Mounted is { } mounted &&
                Walk(mounted).OfType<Button>().Any(c => c.IsLoaded && c.ActualWidth > 0 &&
                    AutomationProperties.GetAutomationId(c) == "MediaPlayer.Play");
            GlobalSystemMediaTransportControlsSessionManager? manager = null;
            async Task<GlobalSystemMediaTransportControlsSession?> Published(string? title, bool playing = true)
            {
                if (manager == null) return null;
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
                        catch (System.Runtime.InteropServices.COMException) { }
                    }
                    if (found.Count > 1) throw new InvalidOperationException("Duplicate native test publication");
                    if (title == null && found.Count == 0) return null;
                    if (found.Count == 1 && (await found[0].TryGetMediaPropertiesAsync()).Title == title + NativePlaybackOwner.Track.ValidationSuffix &&
                        found[0].GetTimelineProperties().EndTime > TimeSpan.Zero &&
                        found[0].GetPlaybackInfo().PlaybackStatus == (playing ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing :
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)) return found[0];
                    await Task.Delay(100);
                }
                throw new InvalidOperationException("Expected Windows session missing or stale in " + stage);
            }

            async Task Handoff(NativePlaybackOwner.Track track, bool capture = false)
            {
                await PinAsync(id, "mini");
                await Until("two viewports", () => track.ViewCount == 2 && track.Mounted == Main());
                if (capture)
                {
                    await EnterPinnedAsync();
                    await Until("interactive pin", () => PinnedInputActive && track.Mounted?.PinViewport == true);
                    var entered = track.Mounted!;
                    var focused = FocusManager.GetFocusedElement(entered.XamlRoot);
                    if (focused == null || !Walk(entered).Contains(focused))
                        throw new InvalidOperationException("Ready pin entered without transport focus");
                    Log($"pin-entry audio={track.AudioOnly} focus={focused.GetType().Name} playing={entered.IsPlaying}");
                    await Button(ControllerButton.X);
                    await Until("pause in pin", () => track.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    await Button(ControllerButton.X);
                    await VerifyProgress(track);
                    ExitPinnedInteraction(restoreMain: true);
                    await Until("return from pin input", () => foreground && !PinnedInputActive && track.Mounted == Main());
                    Log("interactive-pin");
                }
                await Hide();
                await Until("pin mounted", () => track.Mounted?.PinViewport == true);
                if (track.AudioOnly) await Until("audio pin transport", () => HasTransport(track));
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
                await Until("main", () => activeWidget == id && interactive && Main()?.Track is { Ready: true, Mounted: not null });
                var video = Main()!.Track!;
                video.Player!.IsMuted = true;
                if (Environment.GetCommandLineArgs().Contains("--native-player-system"))
                {
                    manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    await Published(null);
                }
                Log("video-ready");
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
                for (int i = 0; i < (soak ? 16 : 3); i++)
                {
                    await Handoff(video, rapidPinInput || i == 0);
                    Log($"video-pin-roundtrip-{i}");
                }
                if (!interactive) await SelectAsync(id, true);
                // Exercising None deliberately removes the focused native button.
                // Check natural startup focus before running that layout matrix.
                Main()!.VerifyNativeControls();
                Log("native-layouts");
                await Click("audio");
                await Until("audio replacement", () => Main()?.Track is { Ready: true } t && t != video && t.Definition.Source.Location!.EndsWith(".wav"));
                if (video.Player != null) throw new InvalidOperationException("Previous track still owns a decoder.");
                var audio = Main()!.Track!;
                audio.Player!.IsMuted = true;
                await Published(null);
                await Click("play");
                await Until("custom play", () => Main()!.IsPlaying);
                await VerifyProgress(audio);
                await Click("play");
                await Until("custom pause", () => !Main()!.IsPlaying);
                await Click("mute");
                await Until("custom mute", () => !audio.Player.IsMuted);
                await Click("mute");
                await Until("restore test mute", () => audio.Player.IsMuted);
                var seek = Walk(surface!).OfType<Slider>().Single(x => AutomationProperties.GetAutomationId(x) == "Widget.seek");
                seek.Value = 25;
                await Until("custom seek", () => Math.Abs(Main()!.NativeProgress - 25) < 2);
                var gain = Walk(surface!).OfType<Slider>().Single(x => AutomationProperties.GetAutomationId(x) == "Widget.volume");
                gain.Value = 20;
                await Until("custom volume", () => Math.Abs(audio.Player.Volume - .20) < .01);
                audio.Player.IsMuted = true;
                await Click("play");
                await VerifyProgress(audio);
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
                await Click("stop");
                await Until("stop", () => audio.Player == null && MediaPlayerView.ResidentPlayers == 0);
                await Published(null);
                Log("stopped");
                for (int i = 0; i < 4; i++)
                {
                    await Click("video");
                    await Click("audio");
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
                await Click("audio");
                await Until("retry after failure", () => Main()?.Track is { Ready: true, AudioOnly: true } &&
                    Walk(surface!).OfType<Button>().Any(c => AutomationProperties.GetAutomationId(c) == "Widget.play" && c.IsEnabled));
                Log("failure-recovery");
                await Click("video");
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
