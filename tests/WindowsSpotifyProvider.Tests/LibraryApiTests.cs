using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.WindowsSpotifyProvider;

internal static class LibraryApiTests
{
    internal static async Task Export()
    {
        string account = "session-a";
        string owner = "self";
        var sender = new FakeAuthorizedSender(request =>
        {
            Assert.Equal(account, request.ExpectedAccount!);
            Assert.Equal(HttpMethod.Get, request.Method);
            return Response(200,request.Uri.AbsolutePath switch
            {
                "/v1/me" => """{"id":"self"}""",
                "/v1/me/playlists" => """
                    {"total":2,"offset":0,"items":[
                    {"id":"abc","name":"Mine","snapshot_id":"snap","owner":{"id":"self"}},
                    {"id":"def","name":"Other","snapshot_id":"snap","owner":{"id":"other"}}]}
                    """,
                "/v1/playlists/abc" => System.Text.Json.JsonSerializer.Serialize(new { owner = new { id = owner }, snapshot_id = "snap" }),
                "/v1/playlists/abc/items" => """
                    {"total":3,"offset":0,"items":[
                    {"item":{"type":"track","id":"aaa","name":"A","artists":[{"name":"Artist"}],"album":{"name":"Studio"}}},
                    {"item":null},
                    {"track":{"type":"track","id":"aaa","name":"A","artists":[{"name":"Artist"}],"album":{"name":"Studio"}}}]}
                    """,
                "/v1/me/tracks" => request.Uri.Query.Contains("offset=0") ?
                    """{"total":2,"offset":0,"items":[{"track":{"id":"aaa","type":"track","name":"One"}}]}""" :
                    """{"total":2,"offset":1,"items":[{"track":{"id":"bbb","type":"track","name":"Two"}}]}""",
                _ => throw new InvalidDataException()
            });
        });
        var api = new SpotifyLibraryApi(sender);
        var menu = await api.CollectionsAsync(Identity, account, default);
        Assert.SequenceEqual(new[] { "liked", "abc" }, menu.Choices.Select(list => list.Id));
        var transfer = await api.ReadAsync(Identity,menu,menu.Choices[1],default);
        Assert.Equal(3,transfer.Tracks.Length);
        Assert.Equal(true,transfer.Tracks[1].Unavailable);
        Assert.Equal(transfer.Tracks[0],transfer.Tracks[2]);
        Assert.Equal("Studio",transfer.Tracks[0].Album);
        var liked = await api.ReadAsync(Identity,menu,menu.Choices[0],default);
        Assert.SequenceEqual(new[] { "aaa", "bbb" }, liked.Tracks.Select(item => item.Id));
        owner = "changed";
        try { await api.ReadAsync(Identity,menu,menu.Choices[1],default); throw new Exception("Ownership change ignored"); }
        catch (WidgetRail.Samples.Shared.TransferProblem) { }

        // Never transfer an authoritative-looking mix from two playlist revisions.
        var pages = 0;
        var changed = new SpotifyLibraryApi(new FakeAuthorizedSender(request =>
        {
            Assert.Equal(account, request.ExpectedAccount!);
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.Uri.AbsolutePath == "/v1/me") return Response(200, """{"id":"self"}""");
            if (request.Uri.AbsolutePath == "/v1/playlists/abc")
                return Response(200, pages == 0 ? """{"owner":{"id":"self"},"snapshot_id":"snap"}""" :
                    """{"owner":{"id":"self"},"snapshot_id":"changed"}""");
            Assert.Equal("/v1/playlists/abc/items", request.Uri.AbsolutePath);
            return Response(200, pages++ == 0 ?
                """{"total":2,"offset":0,"items":[{"item":{"type":"track","id":"first","name":"First"}}]}""" :
                """{"total":2,"offset":1,"items":[{"item":{"type":"track","id":"other","name":"Other"}}]}""");
        }));
        try { await changed.ReadAsync(Identity,menu,menu.Choices[1],default); throw new Exception("Mixed playlist revisions"); }
        catch (WidgetRail.Samples.Shared.TransferProblem) { }
        Assert.Equal(2, pages);
        foreach (var (code, reason) in new[] { (401, "authorization_expired"), (403, "forbidden"), (429, "rate_limited") })
        {
            var failed = new FakeAuthorizedSender(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Response(code);
            });
            var denied = new SpotifyLibraryApi(failed);
            await Assert.ThrowsAsync<SpotifyProviderException>(() =>
                denied.ReadAsync(Identity,menu,menu.Choices[0],default), reason);
            Assert.Equal(1, failed.Requests.Count);
        }
    }

    private const string Track = "spotify:track:11dFghVXANMlKmJXsNCbNl";
    private const string OtherTrack = "spotify:track:4iV5W9uYEdYUVa79Axb7Rh";
    private static SpotifyIntegrationIdentity Identity => new("test", "library");
    private static SpotifyHttpResponse Response(int code, string body = "") =>
        new(code, body, new Dictionary<string, string>());

    internal static async Task ExactEndpoints()
    {
        var sender = new FakeAuthorizedSender(request =>
            request.Method == HttpMethod.Get ? Response(200, "[true,false,true]") : Response(204));
        var api = new SpotifyLibraryApi(sender);
        var uris = new[] { Track, OtherTrack, Track };
        var saved = await api.GetSavedItemsAsync(Identity, uris, default);
        Assert.SequenceEqual(new[] { true, false, true }, saved);
        Assert.Equal(1, sender.Requests.Count);
        Assert.Equal("https://api.spotify.com/v1/me/library/contains?uris=" +
            Uri.EscapeDataString(string.Join(',', uris)), sender.Requests[0].Uri.AbsoluteUri);
        Assert.Equal(WindowsSpotifyPlatformBackend.LibraryReadScope, sender.Requests[0].RequiredScope);

        await api.SetSavedItemAsync(Identity, Track, true, default);
        await api.SetSavedItemAsync(Identity, Track, false, default);
        Assert.Equal(HttpMethod.Put, sender.Requests[1].Method);
        Assert.Equal(HttpMethod.Delete, sender.Requests[2].Method);
        foreach (var request in sender.Requests.Skip(1))
        {
            Assert.Equal("https://api.spotify.com/v1/me/library?uris=" +
                Uri.EscapeDataString(Track), request.Uri.AbsoluteUri);
            Assert.Equal(WindowsSpotifyPlatformBackend.LibraryModifyScope, request.RequiredScope);
            Assert.Equal(null, request.JsonBody);
        }
        Assert.True(SpotifyApplicationContract.RequiredAuthorizationScopes.Contains(SpotifyAuthorizationScope.LibraryRead));
        Assert.True(SpotifyApplicationContract.RequiredAuthorizationScopes.Contains(SpotifyAuthorizationScope.LibraryModify));
    }

    internal static async Task BoundsAndResponseValidation()
    {
        var sender = new FakeAuthorizedSender(_ => Response(200, "[]"));
        var api = new SpotifyLibraryApi(sender);
        foreach (var invalid in new[] { "spotify:episode:11dFghVXANMlKmJXsNCbNl",
                     "spotify:local:track", Track + "&uris=other", "https://open.spotify.com/track/abc", "" })
        {
            await Assert.ThrowsAsync<SpotifyProviderException>(() =>
                api.SetSavedItemAsync(Identity, invalid, true, default), "invalid_request");
            await Assert.ThrowsAsync<SpotifyProviderException>(() =>
                api.GetSavedItemsAsync(Identity, [Track, invalid], default), "invalid_request");
        }
        foreach (var count in new[] { 0, 41 })
            await Assert.ThrowsAsync<SpotifyProviderException>(() =>
                api.GetSavedItemsAsync(Identity, Enumerable.Repeat(Track, count).ToArray(), default), "invalid_request");
        Assert.Equal(0, sender.Requests.Count);

        var maximumApi = new SpotifyLibraryApi(new FakeAuthorizedSender(_ =>
            Response(200, "[" + string.Join(',', Enumerable.Repeat("true", 40)) + "]")));
        Assert.Equal(40, (await maximumApi.GetSavedItemsAsync(Identity,
            Enumerable.Repeat(Track, 40).ToArray(), default)).Count);
        foreach (var body in new[] { "[]", "[true,false]", "{}", "[null]", "[1]", "[\"true\"]",
                     "[true", "[[true]]", new string(' ', 4097) })
        {
            var invalidApi = new SpotifyLibraryApi(new FakeAuthorizedSender(_ => Response(200, body)));
            await Assert.ThrowsAsync<SpotifyProviderException>(() =>
                invalidApi.GetSavedItemsAsync(Identity, [Track], default), "invalid_response");
        }
        var failedApi = new SpotifyLibraryApi(new FakeAuthorizedSender(_ => Response(403,
            "{\"error\":{\"message\":\"secret server body\"}}")));
        await Assert.ThrowsAsync<SpotifyProviderException>(() =>
            failedApi.SetSavedItemAsync(Identity, Track, true, default), "forbidden");
    }

    internal static async Task AuthorizationAndSafeErrors()
    {
        var apiCalls = 0;
        var forbid = false;
        var scopes = new HashSet<string>(StringComparer.Ordinal)
        {
            WindowsSpotifyPlatformBackend.PlaybackReadScope,
            WindowsSpotifyPlatformBackend.PlaybackControlScope,
            WindowsSpotifyPlatformBackend.LibraryReadScope,
            WindowsSpotifyPlatformBackend.LibraryModifyScope,
        };
        var http = new FakeHttp(request =>
        {
            if (request.Uri.Host == "accounts.spotify.com")
                return Response(200, "{\"access_token\":\"private-access\",\"token_type\":\"Bearer\"," +
                    "\"expires_in\":3600,\"scope\":\"" + string.Join(' ', scopes) + "\"}");
            apiCalls++;
            Assert.Equal("Bearer private-access", request.Headers!["Authorization"]);
            if (forbid) return Response(403, "{\"error\":{\"message\":\"secret server body\"}}");
            return request.Method == HttpMethod.Get ? Response(200, "[true]") : Response(204);
        });
        await using var backend = new WindowsSpotifyPlatformBackend(
            new FakeConfigurationStore("Client123456789"), new FakeVault("refresh", scopes),
            http, new NullBrowser(), new NullCallback(), new FakeDelay(), TimeProvider.System);
        Assert.True((await backend.GetSpotifySavedItemsAsync(Identity, [Track], default))[0]);
        await backend.SetSpotifySavedItemAsync(Identity, Track, true, default);
        Assert.Equal(2, apiCalls);
        forbid = true;
        var error = await Assert.ThrowsAsync<SpotifyApplicationException>(() =>
            backend.SetSpotifySavedItemAsync(Identity, Track, false, default), "");
        Assert.Equal("forbidden", error.Code);
        Assert.True(!error.Message.Contains("secret server body", StringComparison.Ordinal));

        await using var insufficient = new WindowsSpotifyPlatformBackend(
            new FakeConfigurationStore("Client123456789"), new FakeVault("refresh"),
            new FakeHttp(request => request.Uri.Host == "accounts.spotify.com"
                ? Response(200, "{\"access_token\":\"limited\",\"token_type\":\"Bearer\",\"expires_in\":3600}")
                : throw new InvalidOperationException("Missing scope must not call library API.")),
            new NullBrowser(), new NullCallback(), new FakeDelay(), TimeProvider.System);
        var permissionError = await Assert.ThrowsAsync<SpotifyApplicationException>(() =>
            insufficient.GetSpotifySavedItemsAsync(Identity, [Track], default), "");
        Assert.Equal("authorization_scope_required", permissionError.Code);
    }

    internal static async Task CancellationAndCallerMutation()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<SpotifyHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new SpotifyAuthorizedRequestSender((_, _, _) =>
        {
            entered.TrySetResult();
            return completion.Task;
        });
        var api = new SpotifyLibraryApi(sender);
        using var cancellation = new CancellationTokenSource();
        var pending = api.GetSavedItemsAsync(Identity, [Track], cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        completion.SetResult(Response(200, "[true]"));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending, "");

        using var writeCancellation = new CancellationTokenSource();
        var canceledWriter = new SpotifyLibraryApi(new SpotifyAuthorizedRequestSender((_, _, _) =>
        {
            writeCancellation.Cancel();
            return Task.FromResult(Response(204));
        }));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            canceledWriter.SetSavedItemAsync(Identity, Track, true, writeCancellation.Token), "");

        var tracks = new List<string> { Track, OtherTrack };
        var mutatingSender = new FakeAuthorizedSender(request =>
        {
            tracks.Clear();
            Assert.Equal("https://api.spotify.com/v1/me/library/contains?uris=" +
                Uri.EscapeDataString(Track + "," + OtherTrack), request.Uri.AbsoluteUri);
            return Response(200, "[true,false]");
        });
        Assert.SequenceEqual(new[] { true, false }, await new SpotifyLibraryApi(mutatingSender)
            .GetSavedItemsAsync(Identity, tracks, default));
    }
}
