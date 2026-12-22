using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Browser
{
    internal sealed partial class BrowserOwner
    {
        internal BrowserSurface? MusicFixturePlayer() => entries.Values.SingleOrDefault(e =>
            e.Authority.WidgetInstanceId == "ytm-navigation-wave" && e.Hosted != null &&
            e.Surface.MotionKey == "playback" && e.Surface.IsReady)?.Surface;
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Presentation
{
    internal sealed partial class WidgetViewPresenter
    {
        internal bool? EnvelopeDriven(string id) =>
            bindings.TryGetValue(id, out var binding) && elementAnimations?.GetValueOrDefault(binding) is { Running:true } animation
                ? animation.DrivenForValidation : null;

        internal float? EnvelopeScale(string id) => bindings.GetValueOrDefault(id)?.MotionHost is
            { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } layer
            ? ElementCompositionPreview.GetElementVisual(layer).Scale.Y : null;
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Shell
{
    internal sealed partial class OverlayShellPage
    {
        private sealed record WaveReading(double t, float? seekBass, float? seekLead, float? railBass, float? railLead);

        internal void EnableWaveformValidation(string path)
        {
            _ = ControllerTestProfile(path);
            bool started = false;
            Loaded += async (_, _) =>
            {
                if (started) return;
                started = true;
                var step = "startup";
                string? error = null;
                List<WaveReading> points = [];
                bool seeked = false, fallback = false;
                int transfers = 0, connections = 0;
                WidgetCatalogItemContent? Tile() => statusTiles.FirstOrDefault(t => t.IsLoaded && t.Descriptor?.Id == "indexed-owned");
                var cover = FrontendArguments.Value(Environment.GetCommandLineArgs(), "--wave-cover");
                try
                {
                    if (cover != null)
                    {
                        var file = new FileInfo(cover);
                        if (file.Length > 1024 * 1024) throw new InvalidDataException("Test artwork is too large");
                        var bytes = await File.ReadAllBytesAsync(file.FullName);
                        NativeArtworkStream.ValidationWidgetImage = NativeArtworkStream.ValidationPublicImage = uri => uri.AbsoluteUri == "https://example.invalid/cover.png"
                            ? bytes : throw new InvalidDataException("Unexpected artwork source");
                    }
                    if (startup != null) await startup;
                    step = "player";
                    await WebAppUntil(() => activeWidget == "indexed-owned" && MainFocusEnabled &&
                        browserOwner?.MusicFixturePlayer() != null && surface?.CurrentBinding != null);
                    var player = browserOwner!.MusicFixturePlayer()!;
                    var core = ((WebView2)player.CompositionRoot).CoreWebView2;
                    core.IsMuted = true;
                    if (FindIntroductionTarget(surface!, "setup.waveform") != null)
                        await surface!.HandleControllerButtonAsync(WidgetProtocol.ControllerButton.B);
                    await WebAppUntil(() => FindIntroductionTarget(surface!, "player.main.toggle") != null);
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(32));
                    using var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    var origin = new Uri(core.Source).GetLeftPart(UriPartial.Authority);
                    var serving = HostedWebSessionValidationPage.ServeWaveAsync(listener, Task.FromResult(origin),
                        () => Interlocked.Increment(ref connections), () => Interlocked.Increment(ref transfers), stop.Token, true);
                    try
                    {
                        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/fixture.wav";
                        player.AuthorizeHostedResource(url);
                        var load = new { widgetRail=1, kind="request", id=Guid.NewGuid().ToString("N"), method="load",
                            payload=new { generation=1, trackId="sample", title="After the Rain", artist="Midnight Orchestra", volume=.2, analyze=true, url } };
                        step = "start";
                        player.PostHostedMessage(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(load)));
                        await WebAppUntilScript(player, "!audio.paused && audio.currentTime > 0");
                        step = "main and rail";
                        await WebAppUntil(() => surface?.EnvelopeScale("player.main.seek.wave.bass") != null &&
                            Tile()?.LivePresenter?.EnvelopeScale("track.bass") != null);
                        // Observe only. The two actual presenters must create all demand.
                        step = "sample";
                        var watch = Stopwatch.StartNew();
                        while (watch.ElapsedMilliseconds < 5100)
                        {
                            var main = surface!;
                            var rail = Tile()!.LivePresenter!;
                            var t = double.Parse(await player.EvaluateFixtureAsync("audio.currentTime"),
                                System.Globalization.CultureInfo.InvariantCulture);
                            var point = new WaveReading(t, main.EnvelopeScale("player.main.seek.wave.bass"),
                                main.EnvelopeScale("player.main.seek.wave.lead"), rail.EnvelopeScale("track.bass"),
                                rail.EnvelopeScale("track.lead"));
                            points.Add(point);
                            await Task.Delay(32, stop.Token);
                        }
                        if (surface?.EnvelopeDriven("player.main.seek.wave.bass") != true ||
                            Tile()?.LivePresenter?.EnvelopeDriven("track.bass") != true ||
                            transfers != 1 || await player.EvaluateFixtureAsync("!!meter && !!demand") != "true")
                            throw new InvalidOperationException("Expected one analyzed playback stream");

                        step = "pause and seek";
                        var frame = surface!.CurrentBinding!.Frame;
                        await InvokeAsync(new(frame, new("player.toggle", "player.main.toggle", WidgetProtocol.ControllerButton.A,
                            InputScopeId: frame.Authority.ActiveInputScopeId)));
                        await WebAppUntilScript(player, "audio.paused && !meter");
                        await WebAppUntil(() => surface?.PlayerControlForValidation("player.main.seek.slider") is Slider { IsEnabled:true });
                        var slider = (Slider)surface!.PlayerControlForValidation("player.main.seek.slider")!;
                        slider.Value = 5000;
                        await WebAppUntilScript(player, "audio.paused && Math.abs(audio.currentTime - 5) < .1");
                        seeked = true;

                        step = "playback-only";
                        var unmeasured = load with { payload = load.payload with { generation = 2, analyze = false } };
                        player.PostHostedMessage(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(unmeasured)));
                        await WebAppUntilScript(player, "generation === 2 && !audio.paused && audio.currentTime > .1 && !meter");
                        await WebAppUntil(() => surface?.EnvelopeDriven("player.main.seek.wave.bass") == false &&
                            Tile()?.LivePresenter?.EnvelopeDriven("track.bass") == false);
                        fallback = true;
                        if (transfers != 2) throw new InvalidOperationException($"Unexpected transfer count: {transfers}");

                        step = "visual response";
                        // Require sustained separation between quiet, bass and midrange.
                        // A scrolling loop alone cannot satisfy all three windows.
                        if (points.Count(p => p.t % 2 is > .65 and < .95 && p.seekBass is > .24f and < .50f && p.seekLead is > .30f and < .55f &&
                                p.railBass < .30 && p.railLead < .38) < 3 ||
                            points.Count(p => p.t % 2 is > 1.25 and < 1.50 && p.seekBass > .86 && p.railBass > .78) < 3 ||
                            points.Count(p => p.t % 2 is > 1.75 and < 1.99 && p.seekLead > .80 && p.railLead > .70 &&
                                p.railBass < .35 && p.seekBass < .68) < 3)
                            throw new InvalidOperationException("Missing silence, bass or midrange response in the native visuals");
                        if (cover != null)
                        {
                            step = "search";
                            await surface!.HandleControllerButtonAsync(WidgetProtocol.ControllerButton.RightTrigger);
                            await WebAppUntil(() => FindIntroductionTarget(surface!, "search") != null);
                            var search = surface.CurrentBinding!.Frame;
                            await InvokeAsync(new(search, new("search", "search", null,
                                InputScopeId: search.Authority.ActiveInputScopeId) { CommittedText = "Tidal Lines" }));
                            step = "search results";
                            await WebAppUntil(() => surface.PlayerRowsForValidation("music.scroll.search") != null);
                            step = "first album";
                            await WebAppUntil(() => WidgetStylesValidationPage.PanelChildren(surface).OfType<TextBlock>()
                                .Any(t => t.Text.Contains("Shoreline", StringComparison.Ordinal)));
                            step = "album art";
                            await WebAppUntil(() => surface.HasCoverForValidation);
                            await SaveGalleryImageAsync(path);
                        }
                        step = "complete";
                    }
                    finally { stop.Cancel(); listener.Stop(); await serving; }
                }
                catch (Exception ex) { error = ex.ToString(); }
                finally { if (cover != null) NativeArtworkStream.ValidationWidgetImage = NativeArtworkStream.ValidationPublicImage = null; }
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = error == null, step, error, seeked, fallback, transfers, connections, points,
                    activeWidget, main=surface?.RunningAnimations, rail=Tile()?.LivePresenter?.RunningAnimations,
                    width=Tile()?.ActualWidth, browsers=browserOwner?.ResidentCount }));
            };
        }
    }
}
