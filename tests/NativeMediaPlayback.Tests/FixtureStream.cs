using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

// Synthetic content only. Verify Windows can request actual HTTP byte ranges
// without credentials, a browser, a remote account or a running widget.
internal sealed class FixtureStream : IAsyncDisposable
{
    private readonly HttpListener listener;
    private readonly Task serving;
    private int requests;
    private volatile bool stopping;
    internal Uri Address { get; }
    internal int Requests => Volatile.Read(ref requests);

    internal FixtureStream(byte[] audio, string extension = "m4a", string contentType = "audio/mp4")
    {
        for (int i = 0; ; i++)
        {
            listener = new HttpListener();
            var origin = $"http://127.0.0.1:{RandomNumberGenerator.GetInt32(49152, 65536)}/";
            listener.Prefixes.Add(origin);
            try { listener.Start(); }
            catch (HttpListenerException) when (i < 7) { listener.Close(); continue; }
            Address = new Uri(origin + "test." + extension);
            break;
        }
        serving = ServeAsync(audio, contentType);
    }

    private async Task ServeAsync(byte[] audio, string contentType)
    {
        while (!stopping)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (HttpListenerException) when (stopping) { return; }
            catch (ObjectDisposedException) when (stopping) { return; }
            using var response = context.Response;
            var request = context.Request;
            if (!request.IsLocal || request.Url != Address || request.HttpMethod is not ("HEAD" or "GET"))
            {
                response.StatusCode = 404;
                continue;
            }
            response.ContentType = contentType;
            response.Headers["Accept-Ranges"] = "bytes";
            response.Headers["Cache-Control"] = "no-store";
            long start = 0, end = audio.Length - 1;
            if (request.Headers["Range"] is { } range)
            {
                if (!RangeHeaderValue.TryParse(range, out var ranges) || ranges.Ranges.Count != 1 ||
                    ranges.Ranges.First() is not { From: long offset } part || offset > end)
                {
                    response.StatusCode = 416;
                    continue;
                }
                start = offset;
                end = Math.Min(end, part.To ?? end);
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {start}-{end}/{audio.Length}";
            }
            response.ContentLength64 = end - start + 1;
            if (request.HttpMethod == "HEAD") continue;
            Interlocked.Increment(ref requests);
            try
            {
                for (int position = (int)start; position <= end; position += 4096)
                    await response.OutputStream.WriteAsync(audio.AsMemory(position, Math.Min(4096, (int)end + 1 - position)));
            }
            catch (HttpListenerException) { /* A seek may retire the reader. */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // GetContextAsync can complete with ERROR_OPERATION_ABORTED during
        // Close, before IsListening becomes false.
        stopping = true;
        listener.Close();
        await serving.WaitAsync(TimeSpan.FromSeconds(3));
    }
}
