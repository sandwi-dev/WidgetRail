using System.Net;
using System.Net.Http.Headers;
using WidgetRail.Samples.MusicLibrary;

internal sealed class DiscoveryApi : HttpMessageHandler
{
    internal const string Hash = "0123456789abcdef0123456789abcdef01234567";
    internal int Posts, Reads;
    internal bool LoseReply, Owned, Queued, Uncached, Revoked, Replaced, Untrusted, Limit;
    internal string Key = "fixture";
    internal HttpStatusCode? Status;
    internal Exception? Failure;
    internal string? LastSearch;
    internal Func<CancellationToken,Task>? BeforeCacheReply;
    internal TorBoxProvider Provider(HttpClient client) => new(client,()=>Key,(_,_)=>throw new Exception("Unexpected playback"),TimeProvider.System);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var url = request.RequestUri!;
        if (url.Scheme != "https") throw new Exception("Insecure origin");
        if (url.AbsolutePath == "/v1/api/downloads/search")
        {
            LastSearch = Uri.UnescapeDataString(url.Query);
            if (Failure != null) throw Failure;
            if (Status != null) return new(Status.Value) { Content = new StringContent("private account response") };
        }
        if (Limit) return new(HttpStatusCode.TooManyRequests);
        if (url.Host == "api.torbox.app")
        {
            if (request.Headers.Authorization?.Parameter != Key) throw new Exception("Invalid account");
            const string json = $$"""
                {"id":5,"hash":"{{Hash}}","name":"Collection","size":10240,"download_present":true,
                 "files":[{"id":7,"name":"Collection/Allegro.mp3","size":10240}]}
                """;
            if (request.Method==HttpMethod.Post)
            {
                if (url.AbsolutePath != "/v1/api/torrents/createtorrent" || request.Content is not MultipartFormDataContent form)
                    throw new Exception("Unexpected write");
                var fields = new Dictionary<string,string>();
                foreach (var part in form)
                    fields.Add(part.Headers.ContentDisposition!.Name!.Trim('"'), await part.ReadAsStringAsync(token));
                if (fields["magnet"]!="magnet:?xt=urn:btih:" + Hash || fields["add_only_if_cached"]!="true" ||
                    fields["as_queued"]!="false" || fields["seed"]!="3") throw new Exception("Unsafe submission");
                Interlocked.Increment(ref Posts);
                if (LoseReply) throw new HttpRequestException("Interrupted after sending");
            }
            else if (request.Method!=HttpMethod.Get) throw new Exception("Unexpected operation");
            if (url.AbsolutePath == "/v1/api/torrents/checkcached" && BeforeCacheReply is { } intercept)
                await intercept(token);
            bool include = url.AbsolutePath switch
            {
                "/v1/api/downloads/search" => url.Query.Contains("files=true") && url.Query.Contains("query=Allegro"),
                "/v1/api/torrents/checkcached" => !Uncached,
                "/v1/api/torrents/mylist" => Owned,
                "/v1/api/queued/getqueued" => Queued,
                "/v1/api/torrents/createtorrent" => true,
                _ => throw new Exception("Unexpected API")
            };
            return Reply("{\"success\":true,\"data\":["+(include?json:"")+"]}");
        }
        if (url.Host!="archive.org" || request.Headers.Authorization!=null || request.Method!=HttpMethod.Get)
            throw new Exception("Unexpected destination or credential disclosure");
        if (url.AbsolutePath=="/advancedsearch.php")
            return Reply("""{"response":{"docs":[{"identifier":"fixture","title":"Sonata","creator":""}]}}""");
        if (url.AbsolutePath=="/metadata/fixture")
        {
            var license = Revoked ? "" : "https://creativecommons.org/publicdomain/zero/1.0/";
            var hash = Replaced ? new string('a',40) : Hash;
            return Reply($$"""
                {"metadata":{"identifier":"fixture","mediatype":"audio","licenseurl":"{{license}}"},
                 "files":[{"name":"Sonata/Allegro.mp3","creator":"Piano","title":"Allegro","length":"01:22",
                           "size":"10240","sha1":"{{hash}}","format":"VBR MP3"}]}
                """);
        }
        if (url.AbsolutePath!="/download/fixture/Sonata/Allegro.mp3"||request.Headers.Range==null)
            throw new Exception("Expected selected byte range");
        if (Untrusted) return new(HttpStatusCode.Found){Headers={Location=new Uri("https://archive.org.example.com/audio.mp3")}};
        Reads++;
        var audio = new ByteArrayContent(new byte[1024]);
        audio.Headers.ContentRange = new ContentRangeHeaderValue(0,1023,10240);
        audio.Headers.ContentType = new("audio/mpeg");
        return new(HttpStatusCode.PartialContent){Content=audio};
    }

    private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK){Content=new StringContent(json)};

    internal static async Task Verify(string directory)
    {
        static void Assert(bool valid) { if(!valid) throw new Exception("Discovery contract"); }
        var api = new DiscoveryApi();
        using var client = new HttpClient(api);
        var service = api.Provider(client);
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { await service.SearchAsync("Allegro", cancelled.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException e) { Assert(e.CancellationToken == cancelled.Token); }
        }
        api.Failure = new HttpRequestException("private account error", null, HttpStatusCode.Forbidden);
        try { await service.SearchAsync("Allegro", default); throw new Exception("Access denial ignored"); }
        catch (TorBoxRequestException e)
        {
            Assert(e.Failure == TorBoxFailure.Access && e.InnerException == null && !e.ToString().Contains("private account"));
        }
        api.Failure = null;
        var result = await service.SearchAsync("Allegro",default);
        Assert(result.Single().Name=="Allegro.mp3" && api.Posts==0);
        var review = await service.InspectAsync(Hash,default);
        Assert(review.Status==CacheStatus.Cached && review.Files==1 && api.Posts==0);
        api.Key="other";
        try { await service.ConfirmAsync(review,directory,default);throw new Exception("Account switch ignored"); } catch(IOException){}
        api.Key="fixture";
        api.Uncached=true;
        Assert((await service.ConfirmAsync(review,directory,default)).Status==CacheStatus.Missing);
        api.Uncached=false;
        api.Queued=true;
        Assert((await service.ConfirmAsync(review,directory,default)).Status==CacheStatus.Pending && api.Posts==0);
        api.Queued=false;
        api.LoseReply=true;
        try {await service.ConfirmAsync(review,directory,default); throw new Exception("Expected lost response");}catch(HttpRequestException){}
        var restarted=api.Provider(client);
        Assert((await restarted.ConfirmAsync(review,directory,default)).Status==CacheStatus.Pending && api.Posts==1);
        api.Owned=true;
        Assert(TorBoxProvider.Reconcile(directory,await restarted.InspectAsync(Hash,default)).Status==CacheStatus.Owned);
        Assert((await service.ConfirmAsync(review,directory,default)).Status==CacheStatus.Owned && api.Posts==1);
        api.Owned=api.LoseReply=false;
        var pair=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>service.ConfirmAsync(review,directory,default))));
        Assert(pair.All(r=>r.Status==CacheStatus.Pending)&&api.Posts==2);
        var archive=new ArchiveMusic(client);
        var track=(await archive.FilesAsync("fixture",default)).Single();
        Assert(track.Tags.DurationMs==82000 && api.Reads==0);
        for(int i=0;i<3;i++)
        {
            api.Revoked=i==0;api.Replaced=i==1;api.Untrusted=i==2;
            try { await archive.ResolveAsync(track.Archive!,default);throw new Exception("Unsafe stream"); } catch(InvalidDataException){}
        }
        api.Limit=true;
        try {await service.SearchAsync("Allegro",default);throw new Exception("Rate limit ignored");}catch(MusicRateLimit){}
        Console.WriteLine("PASS search, cached-only review, changed account, rate limit, queue, lost response, delayed indexing, restart, duplicate confirmation, revoked or substituted stream");
    }
}
