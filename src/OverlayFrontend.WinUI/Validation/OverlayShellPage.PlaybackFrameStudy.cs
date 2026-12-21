using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Media;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Diagnostic only. Sample a strip through the moving fixture, never the
    // toolbar. Keep scalar pixel deltas, not screenshots of the desktop.
    internal static async Task StudyPlaybackFramesAsync(string path, MediaPlayerView view, MediaPlayer player, MediaFullscreenLayer fullscreenLayer)
    {
        var track = view.Track;
        // MediaOpened may arrive before the transition first arranges the
        // element. A zero-sized crop reports no changes even during playback.
        var ready = Stopwatch.StartNew();
        while (view.ValidationVideoBounds is not { Width: > 100, Height: > 100 } && ready.Elapsed < TimeSpan.FromSeconds(4))
            await Task.Delay(30);
        await Task.Delay(350);
        // The standalone test page has a header outside the fullscreen layer.
        // Desktop sampling needs the XAML root coordinates in either shell.
        var bounds = view.ValidationVideoRootBounds;
        if (bounds.Width <= 100 || bounds.Height <= 100) throw new InvalidOperationException("Video was not arranged.");
        var scale = view.XamlRoot.RasterizationScale;
        var window = App.Window!.AppWindow.Position;
        var rect = new Windows.Graphics.RectInt32(window.X + (int)((bounds.X + bounds.Width * .05) * scale),
            window.Y + (int)((bounds.Y + bounds.Height * .25) * scale), (int)(bounds.Width * .9 * scale), (int)(bounds.Height * .47 * scale));
        var log = new List<string> { $"viewport={bounds} scale={scale}" };
        var clock = Stopwatch.StartNew();
        var audible = Environment.GetCommandLineArgs().Contains("--native-audio-study");
        if (audible) { player.Volume = .15; player.IsMuted = false; }
        long paused = 0;
        void Changed(MediaPlaybackSession session, object args)
        {
            if (session.PlaybackState == MediaPlaybackState.Paused)
                Interlocked.Exchange(ref paused, clock.ElapsedMilliseconds);
        }
        player.PlaybackSession.PlaybackStateChanged += Changed;
        try
        {
            for (int trial = 0; trial < 4; trial++)
            {
                player.Play();
                await Task.Delay(450 + trial * 27);
                var sample = Task.Run(() => FrameSampler.Measure(rect, clock, 1950));
                await Task.Delay(425);
                var request = clock.ElapsedMilliseconds;
                var utcRequest = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                view.Toggle();
                var returned = clock.ElapsedMilliseconds;
                var samples = await sample;
                if (samples.Skip(1).Count(p => p.At < request && p.Delta > 6) < 2)
                    throw new InvalidOperationException("No moving fixture detected in the capture area.");
                var last = samples.LastOrDefault(p => p.Delta > 6).At;
                var gap = samples.Zip(samples.Skip(1), (a, b) => b.At - a.At).DefaultIfEmpty().Max();
                log.Add($"trial={trial} pause={request} call={returned - request} state={Interlocked.Read(ref paused)-request} last-change={last-request} max-gap={gap} count={samples.Count} utc={utcRequest} audible={audible}");
                log.Add(string.Join(" ", samples.Where(p => p.Delta > 6).Select(p => $"{p.At-request}:{p.Delta}")));
            }
            for (int trial = 0; trial < 3; trial++)
            {
                log.Add($"inline={view.ValidationVideoBounds}");
                var opening = view.ValidationExpandAsync();
                await Task.Delay(620);
                log.Add($"fullscreen={view.ValidationVideoBounds} expanded={view.IsExpanded}");
                var start = clock.ElapsedMilliseconds;
                fullscreenLayer.Close();
                for (var i = 0; i < 42; i++)
                {
                    await Task.Delay(9);
                    log.Add($"{clock.ElapsedMilliseconds-start} expanded={view.IsExpanded} rect={view.ValidationVideoBounds}");
                }
                await opening.WaitAsync(TimeSpan.FromSeconds(3));
                if (view.Track != track || (track != null && track.Player != player))
                    throw new InvalidOperationException("Fullscreen replaced the active decoder.");
            }
            player.PlaybackSession.Position = TimeSpan.Zero;
            await Task.Delay(250);
        }
        finally
        {
            if (audible) player.IsMuted = true;
            player.PlaybackSession.PlaybackStateChanged -= Changed;
            await File.WriteAllLinesAsync(path + ".frames", log);
        }
    }

    // Use only with a synthetic high-contrast video fixture. A geometry trace can miss
    // an empty frame while the video element is being attached to its parent.
    internal static Func<Task<string>> ReturnSampler(FrameworkElement viewport)
    {
        var bounds = viewport.TransformToVisual((UIElement)viewport.XamlRoot.Content)
            .TransformBounds(new(0, 0, viewport.ActualWidth, viewport.ActualHeight));
        var scale = viewport.XamlRoot.RasterizationScale;
        var window = App.Window!.AppWindow.Position;
        var area = new Windows.Graphics.RectInt32(window.X + (int)((bounds.X + .25 * bounds.Width) * scale),
            window.Y + (int)((bounds.Y + .35 * bounds.Height) * scale),
            (int)(bounds.Width * .50 * scale), (int)(bounds.Height * .30 * scale));
        if (area.Width < 40 || area.Height < 20) throw new InvalidOperationException("Empty return sample");
        return () => Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            var spans = new List<int>();
            var samples = FrameSampler.Measure(area, clock, 730, spans);
            var gaps = samples.Zip(samples.Skip(1), (a, b) => b.At - a.At).ToArray();
            if (spans.Count < 10 || spans.Max() < 16) throw new InvalidOperationException("No usable video samples");
            return $"area={area.X},{area.Y},{area.Width},{area.Height} scale={scale} samples={samples.Count} max-gap-ms={gaps.Max()} min-range={spans.Min()} " +
                $"flat-ms=[{string.Join(",", samples.Where((_, i) => spans[i] < 8).Select(s => s.At))}]";
        });
    }

    private static class FrameSampler
    {
        [DllImport("user32.dll")] private static extern nint GetDC(nint window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
        [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
        [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, int[] info, int usage, out nint data, nint section, int offset);
        [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
        [DllImport("gdi32.dll")] private static extern int StretchBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, uint flags);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
        [DllImport("gdi32.dll")] private static extern int GdiFlush();
        [DllImport("gdi32.dll")] private static extern int DeleteDC(nint dc);
        [DllImport("gdi32.dll")] private static extern int DeleteObject(nint obj);

        internal static List<(long At, int Delta)> Measure(Windows.Graphics.RectInt32 r, Stopwatch clock, int duration, List<int>? spans = null)
        {
            const int w = 200, h = 56;
            var screen = GetDC(0);
            var dc = CreateCompatibleDC(screen);
            int[] info = [40, w, -h, 32 << 16 | 1, 0, 0, 0, 0, 0, 0, 0];
            var image = CreateDIBSection(dc, info, 0, out var bits, 0, 0);
            var original = SelectObject(dc, image);
            try
            {
                if (bits == 0 || SetStretchBltMode(dc, 3) == 0) throw new InvalidOperationException("Frame sampler unavailable.");
                var prior = new int[w*h];
                var current = new int[w*h];
                List<(long,int)> samples = [];
                var start = clock.ElapsedMilliseconds;
                while (clock.ElapsedMilliseconds - start < duration)
                {
                    var at = clock.ElapsedMilliseconds;
                    if (StretchBlt(dc, 0,0,w,h,screen,r.X,r.Y,r.Width,r.Height,0x00CC0020)==0)
                        throw new InvalidOperationException("Frame read failed.");
                    GdiFlush();
                    Marshal.Copy(bits, current, 0, current.Length);
                    if (spans != null)
                    {
                        int lo = 765, hi = 0;
                        foreach (var p in current)
                        {
                            var sum = (p & 255) + ((p >> 8) & 255) + ((p >> 16) & 255);
                            lo = Math.Min(sum, lo);
                            hi = Math.Max(sum, hi);
                        }
                        spans.Add((hi - lo) / 3);
                    }
                    var delta = 0;
                    for(var i = 0; i < prior.Length; i++)
                        if (Math.Abs((prior[i] & 255) - (current[i] & 255)) > 12 ||
                            Math.Abs(((prior[i] >> 8) & 255) - ((current[i] >> 8) & 255)) > 12) delta++;
                    samples.Add(((at + clock.ElapsedMilliseconds)/2, delta));
                    (prior,current)=(current,prior);
                    Thread.Sleep(4);
                }
                return samples;
            }
            finally { SelectObject(dc,original); DeleteObject(image); DeleteDC(dc); ReleaseDC(0,screen); }
        }
    }
}
