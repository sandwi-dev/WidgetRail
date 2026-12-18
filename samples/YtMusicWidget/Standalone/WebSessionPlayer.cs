using System.Text.Json.Nodes;
using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

internal sealed class WebSessionPlayer : IMusicProcess
{
    private readonly WidgetWebSession session;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task receiving;
    public event Action<JsonElement>? Event;
    private WebSessionPlayer(WidgetWebSession session) { this.session = session; receiving = ReceiveAsync(); }
    internal static async Task<IMusicProcess> OpenAsync(WidgetWebSessionService service, CancellationToken token)
    {
        var source = WebSessionSource.Package("web/player.html",
            [new() { Path = "web/player.html", ContentType = "text/html" },
             new() { Path = "web/web-session.js", ContentType = "text/javascript" }]) with { AllowAutoplay = true };
        return new WebSessionPlayer(await service.OpenAsync(new("playback", "YouTube Music playback", source)
            { Browser = new() { Chrome = BrowserChrome.OnDemand, Background = BrowserBackgroundMode.KeepAlive } }, token).ConfigureAwait(false));
    }
    public async Task<JsonElement> CallAsync(string method, JsonObject? args, CancellationToken token)
    {
        try
        {
            if (method == "load")
            {
                var url = args?["url"]?.GetValue<string>() ?? throw new IOException("Missing playback URL.");
                await session.AuthorizeLocalResourceAsync(new(url), token).ConfigureAwait(false);
            }
            return await session.RequestJsonAsync(method, args, token).ConfigureAwait(false);
        }
        catch (WidgetCapabilityException error) { throw new IOException("The music playback session is unavailable.", error); }
    }
    private async Task ReceiveAsync()
    {
        try { await foreach (var message in session.ReadMessagesAsync(lifetime.Token).ConfigureAwait(false)) Event?.Invoke(message); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (lifetime.IsCancellationRequested) return;
            var reason = error switch
            {
                WidgetCapabilityException { ErrorCode: "message_overflow" } => "overflow",
                WidgetCapabilityException { ErrorCode: "malformed_response" } or JsonException or
                    KeyNotFoundException or InvalidOperationException or FormatException => "invalid",
                _ => "disconnected",
            };
            Event?.Invoke(JsonSerializer.SerializeToElement(new PlayerFailure("failed", reason), MusicProcessJson.Default.PlayerFailure));
        }
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        await receiving.ConfigureAwait(false);
        await session.DisposeAsync().ConfigureAwait(false);
        lifetime.Dispose();
    }
}
