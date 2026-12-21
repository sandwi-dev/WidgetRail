using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.Samples.MusicLibrary;
using WidgetRail.WidgetProtocol;

[JsonSerializable(typeof(TorBoxFile))]
[JsonSerializable(typeof(MediaPlayerSource))]
[JsonSerializable(typeof(string))]
internal sealed partial class ProviderTestJson : JsonSerializerContext;

internal static class TorBoxProviderTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Api : HttpMessageHandler
    {
        public int Issued;
        public string Delivery = "https://example.tb-cdn.io/audio?token=fake";
        public string Hash = "first";
        public Action? BeforeReply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (request.Method != HttpMethod.Get || uri.Scheme != "https" || uri.Host != "api.torbox.app")
                throw new Exception("Unexpected write or origin");
            var json = """{"success":true,"data":""";
            if (uri.AbsolutePath.EndsWith("/mylist", StringComparison.Ordinal))
            {
                if (uri.Query.Contains("token") || request.Headers.Authorization?.Parameter != "fake")
                    throw new Exception("Wrong authentication for listing");
                var item = $$"""
                    {"id":123,"hash":{{JsonSerializer.Serialize(Hash, ProviderTestJson.Default.String)}},"download_present":true,
                     "files":[{"id":1,"name":"album/song.flac","size":999,"infected":false},
                              {"id":2,"name":"album/skip.flac","size":111,"infected":true},
                              {"id":3,"name":"album/info.txt","size":3,"infected":false}]}
                    """;
                json += uri.Query.Contains("id=123") ? item : "[" + item + "]";
            }
            else
            {
                if (!uri.AbsolutePath.EndsWith("/requestdl", StringComparison.Ordinal) ||
                    !uri.Query.Contains("torrent_id=123&file_id=1&token=fake") || request.Headers.Authorization != null)
                    throw new Exception("Wrong delivery request");
                ++Issued;
                json += JsonSerializer.Serialize(Delivery, ProviderTestJson.Default.String);
            }
            BeforeReply?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json + "}") });
        }
    }

    public static async Task Run()
    {
        static void Assert(bool ok) { if (!ok) throw new Exception("TorBox contract failed"); }
        static async Task Reject(Func<Task> operation)
        {
            try { await operation(); }
            catch (IOException e) when (!e.ToString().Contains("token=")) { return; }
            throw new Exception("Unsafe stream was admitted.");
        }
        var clock = new Clock();
        var api = new Api();
        using var client = new HttpClient(api);
        string key = "fake";
        int grants = 0;
        var provider = new TorBoxProvider(client, () => key, (url, token) =>
        {
            Assert(url == api.Delivery);
            ++grants;
            return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")));
        }, clock);
        var page = await provider.ListAsync(null, default);
        var file = page.Files.Single();
        Assert(file.Name == "song.flac" && file.Album == "album" && page.NextCursor == null);
        var first = await provider.ResolveAsync(file, false, default);
        var second = await provider.ResolveAsync(file, false, default);
        Assert(first != second && api.Issued == 1 && grants == 2);
        Assert(!JsonSerializer.Serialize(file, ProviderTestJson.Default.TorBoxFile).Contains("fake"));
        Assert(!JsonSerializer.Serialize(first, ProviderTestJson.Default.MediaPlayerSource).Contains("fake"));
        clock.Now += TimeSpan.FromMinutes(16);
        await provider.ResolveAsync(file, false, default);
        await provider.ResolveAsync(file, true, default);
        Assert(api.Issued == 3 && grants == 4);
        api.Hash = "changed";
        await Reject(() => provider.ResolveAsync(file, true, default));
        Assert(api.Issued == 3);
        api.Hash = "first";
        foreach (var unsafeUrl in new[] { "http://example.tb-cdn.io/a", "https://evil-tb-cdn.io/a",
            "https://example.tb-cdn.io.invalid/a", "https://example.tb-cdn.io:444/a", "https://user@example.tb-cdn.io/a" })
        {
            api.Delivery = unsafeUrl + "?token=fake";
            await Reject(() => provider.ResolveAsync(file, true, default));
        }
        api.Delivery = "https://example.tb-cdn.io/audio?token=fake";
        var issued = api.Issued;
        provider.ConfigureLinks(false);
        await provider.ResolveAsync(file, false, default);
        await provider.ResolveAsync(file, false, default);
        Assert(api.Issued == issued + 2 && provider.LinkCount == 0);
        provider.ConfigureLinks(true);
        await provider.ResolveAsync(file, false, default);
        await provider.ResolveAsync(file, false, default);
        Assert(api.Issued == issued + 3 && provider.LinkCount == 1);
        provider.ConfigureLinks(true);
        Assert(provider.LinkCount == 0);
        api.BeforeReply = () => key = "other";
        await Reject(() => provider.ResolveAsync(file, true, default));
        await Reject(() => provider.ResolveAsync(file, false, default));
        Assert(grants == 8);
        Console.WriteLine("PASS TorBox read-only requests, identity, expiry, secret isolation and delivery origins");
    }
}
