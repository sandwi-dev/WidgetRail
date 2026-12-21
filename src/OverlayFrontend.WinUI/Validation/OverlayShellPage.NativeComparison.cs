using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Validation-only. For a paired run index two copies of the reference
    // sample WAV in an isolated Music Library profile. No media paths logged.
    internal void EnableNativeComparison(string path)
    {
        Loaded += async (_, _) =>
        {
            var timer = Stopwatch.StartNew();
            using var process = Process.GetCurrentProcess();
            string stage = "open";
            NativePlaybackOwner.Track? observed = null;
            var oldTracks = new List<WeakReference>();
            var oldViews = new List<WeakReference>();
            async Task CheckRetirement()
            {
                await Task.Run(() =>
                {
                    GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,true,true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
                await Task.Delay(350);
                Log($"retained tracks={oldTracks.Count(x=>x.IsAlive)} views={oldViews.Count(x=>x.IsAlive)} managed={GC.GetTotalMemory(false)}");
            }
            void Log(string label)
            {
                process.Refresh();
                File.AppendAllText(path, $"{timer.ElapsedMilliseconds} {label} utc={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} " +
                    $"private={process.PrivateMemorySize64} handles={process.HandleCount} cpu={(long)process.TotalProcessorTime.TotalMilliseconds} " +
                    $"players={MediaPlayerView.ResidentPlayers} motion={surface?.RunningAnimations} bytes={observed?.TransferredForValidation ?? 0}\n");
            }
            async Task Until(string label, Func<bool> ready)
            {
                stage = label;
                var deadline = timer.ElapsedMilliseconds + 20000;
                while (!ready())
                {
                    if (timer.ElapsedMilliseconds > deadline) throw new TimeoutException(label);
                    await Task.Delay(10);
                }
            }
            async Task Click(string element, string? mark = null)
            {
                await Until("focus-" + element, () => MainFocusEnabled && surface?.CurrentBinding?.IsCurrent == true &&
                    surface.PlayerControlForValidation(element) is { IsEnabled:true, IsLoaded:true });
                var control = surface!.PlayerControlForValidation(element)!;
                if (!control.Focus(FocusState.Keyboard)) throw new InvalidOperationException(element);
                await Until(element, () => ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot),control));
                if (mark != null) Log(mark);
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
            }

            try
            {
                if (startup != null) await startup;
                await Until("initial", () => interactive && activeWidget is "widgetrail.samples.media-player" or "widgetrail.samples.music-library");
                string id = activeWidget!;
                bool library = id == "widgetrail.samples.music-library";
                bool remote = Environment.GetCommandLineArgs().Contains("--compare-resume");
                if (remote) NativePublicMediaSource.OpenStageForValidation = Log;
                NativePlaybackOwner.Track? Current() => nativePlayback?.ValidationTrack(id);
                if (library && !remote) await Click("tab.Library");
                Log("idle");
                await Task.Delay(1250);
                int iterations = Environment.GetCommandLineArgs().Contains("--compare-soak") ? 25 : 5;
                for (var pass = 0; pass < (remote ? 1 : iterations); pass++)
                {
                    if (!library) await Click("samples");
                    await Click(library ? remote ? "continue" : "play.all" : "audio", "select");
                    await Until("source", () => Current() != null);
                    observed = Current();
                    Log("source");
                    await Until("decoder", () => Current() is { Ready:true, Player:not null, Mounted:not null } && MainFocusEnabled);
                    var track = Current()!;
                    oldTracks.Add(new(track));
                    oldViews.Add(new(track.Mounted!));
                    var decoder = track.Player!;
                    Log("ready");
                    if (Environment.GetCommandLineArgs().Contains("--native-open-before-mount") && track.HadViewportAtOpen != false)
                        throw new InvalidOperationException("The early-open path was not exercised.");
                    decoder.Volume = .08;
                    if (!library) await Click("play","request");
                    await Until("playing", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                        decoder.PlaybackSession.Position.TotalMilliseconds > 0);
                    Log("playing");
                    await Task.Delay(pass == 0 ? 1300 : 600);
                    await Click(library ? "main.play" : "play","pause");
                    await Until("paused", () => decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                    Log("paused");
                    var target = decoder.PlaybackSession.NaturalDuration.TotalSeconds * .42;
                    await Until("seek enabled",()=>track.Mounted is {NativeSeekable:true});
                    Log("seek");
                    track.Mounted!.ExecuteControl(NativeMediaRole.Timeline,42);
                    await Until("seek", () => Math.Abs(decoder.PlaybackSession.Position.TotalSeconds - target) < .2);
                    Log("seeked");
                    if (!library || pass == 0 || remote)
                    {
                        await Click(library ? "main.play" : "play","resume");
                        await Until("resumed",()=>decoder.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        Log("resumed");
                    }
                    if (pass == 0)
                    {
                        await PinAsync(id, library ? "music.compact" : "mini");
                        await Until("pin", () => track.ViewCount == 2 && pinned?.Presenter is { IsLoaded:true });
                        ImmediateHideRequested?.Invoke();
                        await Until("mounted pin", () => !visible && track.Mounted?.PinViewport == true);
                        Log("pinned");
                        await Task.Delay(1200);
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Until("return",()=>visible && foreground && track.Mounted?.PinViewport == false);
                        await UnpinAsync(save:false);
                        await Until("unpin",()=>track.ViewCount==1);
                        ImmediateHideRequested?.Invoke();
                        await Until("background",()=>!visible && track.Mounted == null);
                        Log("background");
                        await Task.Delay(1200);
                        Log("wake");
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Until("mounted",()=>visible && foreground && track.Mounted?.PinViewport == false);
                        if (track.Player != decoder) throw new InvalidOperationException("Replaced during handoff");
                    }
                    if (library && !remote)
                    {
                        if (pass > 0) await Click("main.play");
                        await Task.Delay(350);
                        await Click("main.next","next");
                        await Until("next decoder", () => Current() is { Ready:true } item &&
                            item.Definition.Revision > track.Definition.Revision);
                        Log(Current()!.HadViewportAtOpen == true ? "opened-mounted" : "opened-unmounted");
                        await Until("advanced", () => Current() is { Player:{ } player } next &&
                            next.Definition.Revision > track.Definition.Revision &&
                            player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                        if (track.Player != null || MediaPlayerView.ResidentPlayers != 1)
                            throw new InvalidOperationException("Overlapping decoders");
                        Log("advanced");
                        await Task.Delay(450);
                    }
                    if (!library) await Click("open");
                    await Click("stop","stop");
                    await Until("stopped",()=>MediaPlayerView.ResidentPlayers == 0 && Current() == null);
                    Log("stopped");
                    observed = null;
                    if ((pass + 1) % 5 == 0 && iterations > 5) await CheckRetirement();
                    await Task.Delay(300);
                }
                await Task.Delay(1800);
                observed = null;
                if (iterations > 5)
                {
                    Log("settling");
                    await Task.Delay(12000);
                    await CheckRetirement();
                    if (oldViews.Any(view => view.IsAlive) || oldTracks.Any(track => track.IsAlive))
                        throw new InvalidOperationException("A stopped playback session still retains a view or track.");
                }
                Log("PASS");
            }
            catch (Exception e) { Log("FAIL-" + stage + "-" + e.GetType().Name); }
            finally { NativePublicMediaSource.OpenStageForValidation = null; }
        };
    }
}
