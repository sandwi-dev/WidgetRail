using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WidgetRail.OverlayFrontend.WinUI.Browser;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class HostedWebSessionValidationPage
{
    private async Task VerifyMusicAdaptersAsync()
    {
        var runtimeScript = Resource("Runtime.js");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        // The origin of an unsigned installed package changes with its contents.
        // A fixed fixture origin previously masked a broken player/relay handshake.
        var documentOrigin = $"https://app-{Guid.NewGuid():N}.widgetrail.internal";
        var originReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int connections = 0, transfers = 0;
        var serving = ServeWaveAsync(listener, originReady.Task, () => Interlocked.Increment(ref connections),
            () => Interlocked.Increment(ref transfers), stop.Token);
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/fixture.wav";
        try
        {
            await using var youtube = MusicSurface("youtube", Resource("YouTube.html"), runtimeScript);
            parking.Children.Add(youtube);
            try
            {
                await youtube.StartHostedSessionAsync(lifetime.Token);
                ((Microsoft.UI.Xaml.Controls.WebView2)youtube.CompositionRoot).CoreWebView2.IsMuted = true;
                await Message(youtube, m => m.TryGetProperty("event", out var e) && e.GetString() == "ready");
                var hello = Send(youtube, "ready", new {});
                var ready = await Message(youtube, m => m.TryGetProperty("id", out var id) && id.GetString() == hello);
                var actual = ready.GetProperty("payload").GetProperty("origin").GetString();
                Check(actual == documentOrigin, "Music RPC supplies the actual installed-page origin");
                originReady.SetResult(actual!);
                youtube.AuthorizeHostedResource(url);
                // WebView can connect before it has a request. Hold one socket
                // idle so the test would hang with a serial loopback server.
                using var idle = new TcpClient();
                await idle.ConnectAsync((IPEndPoint)listener.LocalEndpoint, lifetime.Token);
                Send(youtube, "load", new { generation=1,trackId="fixture",title="Synthetic tones",artist="Fixture",volume=.1,url });
                try
                {
                    await Message(youtube, m => m.TryGetProperty("state", out var state) && state.GetProperty("playing").GetBoolean() && state.GetProperty("duration").GetDouble()>0);
                }
                catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
                {
                    var state = await youtube.EvaluateFixtureAsync("JSON.stringify([generation,failed,audio?.readyState,audio?.networkState,audio?.currentTime,audio?.paused,audio?.error?.code])");
                    throw new InvalidOperationException($"Music playback timeout, player={state}, server={serving.Status}, connections={connections}, transfers={transfers}");
                }
                Check(true, "The actual YouTube Music page plays an exactly authorized loopback stream while hidden");
                Check(await youtube.EvaluateFixtureAsync("meter===null && demand===null && !audio.paused")=="true",
                    "No analysis before visual demand");
                var lows = new List<double>();
                var mids = new List<double>();
                var light = new List<double>();
                var lightLease = youtube.SubscribeMotion(3, value => { if (value.HasValue) light.Add(value.Value); });
                var firstBar = youtube.SubscribeMotion(0, value => { if (value.HasValue) lows.Add(value.Value); });
                var secondBar = youtube.SubscribeMotion(1, value => { if (value.HasValue) mids.Add(value.Value); });
                await Task.Delay(2100, lifetime.Token);
                var detail = await youtube.EvaluateFixtureAsync("JSON.stringify([!!demand,!!meter,meter?.context?.state,audio?.crossOrigin,audio.currentTime])");
                Check(lows.Count >= 6 && lows.Count == mids.Count &&
                    lows.Zip(mids).Any(v=>v.First > v.Second+.03) && lows.Zip(mids).Any(v=>v.Second > v.First+.03),
                    $"Real waveform follows alternating bass and mid tones, {lows.Count} samples, peaks {lows.DefaultIfEmpty().Max():F3}/{mids.DefaultIfEmpty().Max():F3} {detail}");
                Check(light.Count == lows.Count && light.Max() - light.Min() > .04 && light.Max() < .5 && lows.Max() < .5,
                    "Wave height follows the signal and retains headroom");
                lightLease!.Dispose();
                firstBar!.Dispose();
                var lowCount = lows.Count;
                await Task.Delay(300, lifetime.Token);
                Check(lows.Count == lowCount && mids.Count > lowCount, "Remaining listener owns analysis");
                secondBar!.Dispose();
                var stopped = mids.Count;
                await Task.Delay(260, lifetime.Token);
                Check(mids.Count == stopped && await youtube.EvaluateFixtureAsync("meter===null && demand===null && !audio.paused")=="true",
                    "Releasing last listener closes the analysis graph and leaves playback running");
                using var resumed = youtube.SubscribeMotion(2, _ => {});
                await Task.Delay(320, lifetime.Token);
                Check(await youtube.EvaluateFixtureAsync("!!meter && !audio.paused")=="true", "Demand resumes without reloading the song");
                Check(transfers == 1, $"One audio transfer for playback and analysis ({connections} connections including idle)");
                Send(youtube, "pause", new {});
                await Message(youtube, m => m.TryGetProperty("state", out var state) && !state.GetProperty("playing").GetBoolean());
                Check(await youtube.EvaluateFixtureAsync("meter===null")=="true", "Pause releases the analysis graph");

                // Keep one lease open, as happens when Next replaces the song
                // without hiding the player. No external media or account.
                await Task.Delay(70, lifetime.Token);
                List<double?> frames = [];
                using var observer = youtube.SubscribeMotion(0, frames.Add);
                await youtube.EvaluateFixtureAsync("""
                    chrome.webview.postMessage({widgetRailMotion:demand,values:[.31,0,0,0]});
                    chrome.webview.postMessage({widgetRailMotion:"retired",values:null});
                    for (let i = 0; i < 2; ++i)
                        chrome.webview.postMessage({widgetRailMotion:demand,values:null});
                    """);
                await Task.Delay(120, lifetime.Token);
                var resetOnce = frames is [.31, null];
                checks.Add($"One sample, a stale reset and two valid resets produced {frames.Count} updates");

                // Simulate an element that plays normally but cannot be analyzed.
                // The replacement below uses the real captureStream implementation.
                await youtube.EvaluateFixtureAsync("audio.captureStream = () => { throw new Error('No analysis'); }; true");
                Send(youtube, "play", new {});
                await Message(youtube, m => m.TryGetProperty("state", out var s) && s.GetProperty("playing").GetBoolean());
                Check(await youtube.EvaluateFixtureAsync("meter===null && !audio.paused")=="true",
                    "Capture failure keeps the current song playing");
                frames.Clear();
                Send(youtube, "load", new { generation=2,trackId="next",title="Next",artist="Fixture",volume=.1,url });
                await Message(youtube, m => m.TryGetProperty("state", out var s) && s.GetProperty("trackId").GetString()=="next" &&
                    s.GetProperty("playing").GetBoolean());
                for (int i=0; i<40 && !frames.Any(x => x > .1); ++i) await Task.Delay(50, lifetime.Token);
                checks.Add($"Next song produced {frames.Count} updates under the original lease");
                Check(resetOnce, "Immediate fallback survives the sample throttle and duplicate resets are ignored");
                Check(frames.Any(x => x > .1), "Next song supplies real audio levels without reopening the panel");
                Send(youtube, "volume", new { muted=true });
                await Message(youtube, m => m.TryGetProperty("state", out var s) && s.GetProperty("muted").GetBoolean());
                Check(frames.LastOrDefault() == null && frames.Count(x => x == null) == 1,
                    "Muting restores the authored loop exactly once");
                frames.Clear();
                Send(youtube, "volume", new { muted=false });
                await Message(youtube, m => m.TryGetProperty("state", out var s) && !s.GetProperty("muted").GetBoolean());
                for (int i=0; i<40 && !frames.Any(x => x > .1); ++i) await Task.Delay(50, lifetime.Token);
                Check(frames.Any(x => x > .1), "Unmuting restores measured animation on the original lease");
            }
            finally { parking.Children.Remove(youtube); }
        }
        finally { stop.Cancel(); listener.Stop(); await serving; }

        if (Environment.GetCommandLineArgs().Contains("--music-motion-only")) return;

        // Replace only the provider script URL in this fixture copy. The actual
        // package adapter and shared messaging library otherwise run unchanged.
        var spotifyHtml = Resource("Spotify.html").Replace("sdkScript.src = 'https://sdk.scdn.co/spotify-player.js';", "sdkScript.src = './fake-sdk.js';", StringComparison.Ordinal);
        Check(!spotifyHtml.Contains("sdkScript.src = 'https://sdk.scdn.co/spotify-player.js';", StringComparison.Ordinal), "Spotify fixture replaces the remote SDK without contacting an account");
        const string fakeSdk = """
            window.Spotify={Player:class {
                constructor(options){this.options=options;this.listeners={};this.volume=options.volume;}
                addListener(name,callback){this.listeners[name]=callback;}
                connect(){this.listeners.ready?.({device_id:'synthetic-device'});return Promise.resolve(true);}
                getVolume(){return Promise.resolve(this.volume);}
                setVolume(value){this.volume=value;return Promise.resolve();}
                pause(){return Promise.resolve();}
                disconnect(){}
            }};
            window.onSpotifyWebPlaybackSDKReady();
            """;
        await using var spotify = MusicSurface("spotify", spotifyHtml, runtimeScript, fakeSdk);
        parking.Children.Add(spotify);
        try
        {
            await spotify.StartHostedSessionAsync(lifetime.Token);
            await Message(spotify, m => m.TryGetProperty("type", out var e) && e.GetString()=="sdk_loaded");
            var connected = Send(spotify, "connect", new { deviceName="Synthetic device", initialVolume=.25 });
            var connection = await Message(spotify, m => m.TryGetProperty("id", out var id) && id.GetString()==connected);
            Check(connection.TryGetProperty("payload", out var outcome) && outcome.GetProperty("type").GetString()=="command_completed", "Synthetic Spotify connect reply: " + connection.GetRawText());
            var request = Send(spotify, "get_volume", new {});
            var reply = await Message(spotify, m => m.TryGetProperty("id",out var id) && id.GetString()==request);
            Check(reply.TryGetProperty("payload", out var envelope) && envelope.TryGetProperty("payload", out var payload) && payload.TryGetProperty("volume", out var volume) && volume.GetDouble()==.25,
                "The actual Spotify page connects and returns typed SDK responses with a synthetic provider: " + reply.GetRawText());
        }
        finally { parking.Children.Remove(spotify); }

        BrowserSurface MusicSurface(string name, string html, string script, string? fake = null)
        {
            var resources = new List<BridgeWebSessionResource> { Asset("web/player.html","text/html",html), Asset("web/web-session.js","text/javascript",script) };
            if (fake is not null) resources.Add(Asset("web/fake-sdk.js","text/javascript",fake));
            var source = WebSessionSource.Package("web/player.html", resources.Select(r=>new EmbeddedMediaResource{Path=r.Path,ContentType=r.ContentType}).ToArray()) with {AllowAutoplay=true};
            var definition = new WebSessionDefinition("music", "Synthetic music adapter", source);
            var surface = new BrowserSurface(name, new(name,1,documentOrigin + "/web/player.html","Synthetic music adapter") {Options=definition.Browser, InteractionMode=BrowserInteractionMode.ActivateToInteract}, runtime.GetAsync);
            surface.ConfigureHostedSession(definition, resources);return surface;
        }
        string Send(BrowserSurface surface, string method, object payload)
        {
            var id=Guid.NewGuid().ToString("N");
            surface.PostHostedMessage(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new {widgetRail=1,kind="request",id,method,payload})));return id;
        }
        async Task<JsonElement> Message(BrowserSurface surface, Func<JsonElement,bool> accepts)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(8));
            while(true)
            {
                using var json=JsonDocument.Parse(WebSessionContract.DecodeMessage(await surface.HostedMessages.ReadAsync(timeout.Token)));
                var value=json.RootElement;
                if(value.TryGetProperty("error", out var error)) throw new InvalidOperationException("Fixture request failed: " + error);
                if(value.TryGetProperty("event",out var name) && name.GetString()=="playback-failed") throw new InvalidOperationException("Synthetic music playback failed: "+value.GetRawText());
                if(accepts(value))return value.Clone();
            }
        }
    }
    private static string Resource(string name)
    {
        using var stream=typeof(HostedWebSessionValidationPage).Assembly.GetManifestResourceStream("WidgetRail.SessionFixture."+name) ?? throw new InvalidOperationException("Missing fixture resource");
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    private static BridgeWebSessionResource Asset(string path,string type,string text)
    {
        var bytes=Encoding.UTF8.GetBytes(text);return new(path,type,Convert.ToHexString(SHA256.HashData(bytes)),Convert.ToBase64String(bytes));
    }
    internal static async Task ServeWaveAsync(TcpListener listener, Task<string> origin, Action connected,
        Action transferred, CancellationToken token, bool includeSilence = false)
    {
        var data = new byte[44+160000];
        using(var writer=new BinaryWriter(new MemoryStream(data)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(data.Length-8);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(8000);writer.Write(16000);
            writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(data.Length-44);
            for (int i=0; i<80000; i++)
            {
                var frequency = i / 4000 % 2 == 0 ? 120 : 1100;
                var amplitude = i / 2000 % 2 == 0 ? 1500 : 4500;
                if (includeSilence && i / 8000 % 2 == 0) amplitude = 0;
                writer.Write((short)(amplitude * Math.Sin(2 * Math.PI * frequency * i / 8000)));
            }
        }
        // A small fixed pool avoids both head-of-line blocking from speculative
        // connections and unbounded per-client task creation.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ServeAsync()));

        async Task ServeAsync()
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(token);
                    connected();
                    using var stream = client.GetStream();
                    var header = new byte[8192];
                    var count = 0;
                    while (count < header.Length)
                    {
                        var read = await stream.ReadAsync(header.AsMemory(count), token);
                        if (read == 0) break;
                        count += read;
                        if (header.AsSpan(0, count).IndexOf("\r\n\r\n"u8) >= 0) break;
                    }
                    var request = Encoding.ASCII.GetString(header, 0, count);
                    if (!request.StartsWith("GET /fixture.wav HTTP/", StringComparison.Ordinal)) continue;
                    var status = request.Contains("\r\nRange: bytes=0-", StringComparison.OrdinalIgnoreCase)
                        ? $"206 Partial Content\r\nContent-Range: bytes 0-{data.Length - 1}/{data.Length}" : "200 OK";
                    var response = $"HTTP/1.1 {status}\r\nAccept-Ranges: bytes\r\nContent-Type: audio/wav\r\n" +
                        $"Access-Control-Allow-Origin: {await origin.WaitAsync(token)}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
                    transferred();
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token);
                    await stream.WriteAsync(data, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocketException) when (token.IsCancellationRequested) { }
            catch (IOException) when (token.IsCancellationRequested) { }
        }
    }
}
