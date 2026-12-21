using WidgetRail.RemoteMediaTransport;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed partial class EclipseMusic
{
    // Per worker, not per widget surface. A Home cover, Search and the player
    // can ask for the same metadata concurrently. Keep response bytes only
    // for idempotent reads. A stream reply can have side effects or expire.
    private sealed record Response(ReadOnlyMemory<byte> Bytes, PublicMediaBytes? Http, TimeSpan? Fresh = null)
    {
        public bool MayStore => Http?.MayStore ?? true;
    }
    private sealed record Cached(Response Result, long Until, long Version);
    private sealed class Flight
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<Response> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Subscribers;
        internal long Epoch;
    }
    private sealed class Origin
    {
        internal readonly SemaphoreSlim Start = new(1, 1);
        internal long Next, Retry;
        internal int Uses;
    }
    private readonly object sync = new();
    private readonly Dictionary<string, Flight> requests = [];
    private readonly Dictionary<string, Cached> cache = [];
    private readonly Dictionary<string, Origin> origins = [];
    private readonly SemaphoreSlim active = new(4, 4);
    private int bytesHeld;
    internal ProviderCooldowns Cooldowns { get; } = new();
    internal const int ByteLimit = 4 * 1024 * 1024;
    private int budget = ByteLimit;
    private long epoch;
    internal void SetMemoryBudget(int bytes)
    {
        lock (sync)
        {
            budget = Math.Clamp(bytes, 0, 8 * 1024 * 1024);
            epoch++;
            Trim(0);
        }
    }
    internal void ClearResponses()
    {
        // Forget completed reads without aborting an unrelated stream in flight.
        lock (sync) { epoch++; cache.Clear(); bytesHeld = 0; }
    }
    // A manual refresh checks only resources it actually touches. A response
    // published during that job may serve a second occurrence normally.
    private long published;
    internal long ResponseVersion { get { lock(sync) return published; } }
    private void Trim(int incoming)
    {
        while (cache.Count > (incoming == 0 ? 96 : 95) || bytesHeld + incoming > budget)
        {
            var oldest = cache.MinBy(pair => pair.Value.Until);
            cache.Remove(oldest.Key);
            bytesHeld -= oldest.Value.Result.Bytes.Length;
        }
    }
    internal int CachedBytes { get { lock (sync) return bytesHeld; } }

    internal void Forget()
    {
        Flight[] cancel;
        lock (sync)
        {
            cancel = requests.Values.ToArray();
            requests.Clear();
            cache.Clear();
            bytesHeld = 0;
        }
        foreach (var f in cancel) Cancel(f);
    }

    private static void Cancel(Flight operation)
    {
        try { operation.Stop.Cancel(); } catch (ObjectDisposedException) { }
    }

    // Only discard the response the caller actually parsed. A different
    // subscriber may already have replaced it with a successful refresh.
    private void RejectResponse(Uri uri, Response invalid, bool artist = false)
    {
        var key = Library.Id(artist ? "artist" : "resource", uri.AbsoluteUri);
        lock (sync)
        {
            if (!cache.TryGetValue(key, out var cached) || !ReferenceEquals(cached.Result, invalid)) return;
            cache.Remove(key);
            bytesHeld -= invalid.Bytes.Length;
        }
    }

    private async Task<Response> ReadAsync(Uri uri, bool reusable, CancellationToken token, long newerThan, bool stream = false, bool artist = false)
    {
        token.ThrowIfCancellationRequested();
        var key = Library.Id(artist ? "artist" : stream ? "stream" : reusable ? "resource" : "fresh", uri.AbsoluteUri);
        Flight flight;
        bool start = false;
        PublicMediaBytes? previous=null;
        lock (sync)
        {
            if (reusable && cache.TryGetValue(key, out var cached))
            {
                if (cached.Version > newerThan && cached.Until > Environment.TickCount64) return cached.Result;
                previous = cached.Result.Http;
                cache.Remove(key);
                bytesHeld -= cached.Result.Bytes.Length;
            }
            if (!requests.TryGetValue(key, out flight!))
            {
                if (requests.Count >= 24) throw new PublicMediaException(PublicMediaFailure.Busy);
                requests.Add(key, flight = new() { Epoch = epoch });
                start = true;
            }
            flight.Subscribers++;
        }
        if (start) _ = FetchAsync(key, uri, flight, reusable, previous, stream, artist);
        try { return await flight.Result.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            bool cancel = false;
            lock (sync)
                if (--flight.Subscribers == 0 && requests.GetValueOrDefault(key) == flight)
                    cancel = requests.Remove(key);
            if (cancel) Cancel(flight);
        }
    }

    private async Task FetchAsync(string key, Uri uri, Flight flight, bool reusable, PublicMediaBytes? previous, bool stream, bool artist)
    {
        Origin? origin = null;
        var token = flight.Stop.Token;
        try
        {
            lock (sync)
            {
                if (!origins.TryGetValue(uri.IdnHost, out origin))
                {
                    if (origins.Count >= 48)
                    {
                        var expired = origins.FirstOrDefault(p => p.Value.Uses == 0 &&
                            Math.Max(p.Value.Next, p.Value.Retry) < Environment.TickCount64);
                        if (expired.Key == null) throw new PublicMediaException(PublicMediaFailure.Busy);
                        origins.Remove(expired.Key);
                        expired.Value.Start.Dispose();
                    }
                    origins.Add(uri.IdnHost, origin = new());
                }
                origin.Uses++;
            }
            await origin.Start.WaitAsync(token).ConfigureAwait(false);
            Response result;
            try
            {
                // Limit starts across accounts on the same service. Bound even
                // fast cache misses and do not queue work behind a throttled origin.
                if (Interlocked.Read(ref origin.Retry) > Environment.TickCount64 || Cooldowns.Waiting(uri.IdnHost))
                    throw new PublicMediaException(PublicMediaFailure.Busy);
                long delay = origin.Next - Environment.TickCount64;
                if (delay > 0) await Task.Delay((int)delay, token).ConfigureAwait(false);
                await active.WaitAsync(token).ConfigureAwait(false);
                origin.Next = Environment.TickCount64 + 300;
            }
            finally { origin.Start.Release(); }
            try
            {
                if (Interlocked.Read(ref origin.Retry) > Environment.TickCount64) throw new PublicMediaException(PublicMediaFailure.Busy);
                // Preparing playback may take longer than a metadata or image
                // lookup. Only the stream command gets the larger allowance.
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (!stream)
                    request.CancelAfter(TimeSpan.FromSeconds(9));
                try
                {
                    if (Get != null)
                        result = new(await Get(uri, request.Token).WaitAsync(request.Token).ConfigureAwait(false), null);
                    else if (artist)
                    {
                        var reply = await RecordingMetadata.ReadMusicBrainzAsync(uri,request.Token,Cooldowns).ConfigureAwait(false);
                        result = new(reply.Bytes,null,reply.Fresh);
                    }
                    else
                    {
                        var http = await Transport.RevalidateAsync(uri, PublicMediaPolicy.SameOrigin(uri), 1048576,
                            previous, request.Token).ConfigureAwait(false);
                        result = new(http.Bytes, http);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { throw new PublicMediaException(PublicMediaFailure.Timeout); }
                if (result.Bytes.Length is 0 or > 1048576) throw new InvalidDataException();
            }
            catch (PublicMediaException ex) when (ex.RetryAfter is { } delay)
            {
                // Eclipse 503 on /stream means this item is preparing. It does
                // not throttle unrelated searches or other songs like a 429.
                if (stream && ex.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    Cooldowns.Record(key, delay);
                    throw;
                }
                Cooldowns.Record(uri.IdnHost, delay);
                lock (sync) origin.Retry = Math.Max(origin.Retry, Environment.TickCount64 +
                    (long)Math.Clamp(delay.TotalMilliseconds, 1000, 3600000));
                throw;
            }
            finally { active.Release(); }
            lock (sync)
            {
                if (requests.GetValueOrDefault(key) != flight) throw new OperationCanceledException();
                if (reusable && result.MayStore && result.Fresh?.TotalSeconds is not <= 0 && flight.Epoch == epoch && result.Bytes.Length <= budget)
                {
                    var ttl = Math.Clamp((result.Http?.FreshFor ?? result.Fresh)?.TotalMilliseconds ?? 90000, 0, 90000);
                    Trim(result.Bytes.Length);
                    cache.Add(key, new(result, Environment.TickCount64 + (long)ttl, ++published));
                    bytesHeld += result.Bytes.Length;
                }
                requests.Remove(key);
            }
            flight.Result.TrySetResult(result);
        }
        catch (OperationCanceledException) { flight.Result.TrySetCanceled(); }
        catch (Exception error) { flight.Result.TrySetException(error); }
        finally
        {
            lock (sync)
            {
                if (origin != null) origin.Uses--;
                if (requests.GetValueOrDefault(key) == flight) requests.Remove(key);
            }
            flight.Stop.Dispose();
        }
    }
}
