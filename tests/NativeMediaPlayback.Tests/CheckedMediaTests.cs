using System.Net;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.RemoteMediaTransport;
using Windows.Media.Core;
using Windows.Storage.Streams;

internal static class CheckedMediaTests
{
    private static readonly Uri Address = new("https://media.example.test/audio.m4a");

    public static async Task RunAsync(byte[] clip, Func<MediaSource, Func<Task<IRandomAccessStream>>, Task> verify)
    {
        var handler = new Fixture(clip);
        await using var client = new PublicMediaClient(handler, new() { MaximumRedirects = 0 });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var bytes = await PublicMediaBlockSource.OpenAsync(client, Address, PublicMediaPolicy.SameOrigin(Address),
            cancellationToken: timeout.Token);
        var header = new byte[64];
        int count = await bytes.ReadAtAsync(0, header, timeout.Token);
        var type = PublicMediaFormat.Identify(header.AsSpan(0, count)) ?? throw new InvalidDataException("Unknown format");
        var snapshot = bytes.TryTakeBufferedSnapshot() ?? throw new InvalidDataException("Missing buffered clip");
        await using var media = await NativePublicMediaSource.OpenAsync(Address, timeout.Token, new(snapshot, type));
        await verify(media.Source, () => Task.FromResult(media.OpenTestView()));
        if (handler.Count != 1) throw new InvalidOperationException("Expected exactly one media fetch");
        Console.WriteLine("PASS host media from a single buffered response");
    }

    // Force a real Media Foundation seek beyond the already cached blocks.
    // No external network, global controls, account or audible output.
    internal static async Task ExpiredRangeAsync()
    {
        var handler = new ExpiringWav();
        await using var client = new PublicMediaClient(handler, new() { MaximumRedirects = 0 });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var bytes = await PublicMediaBlockSource.OpenAsync(client, Address, PublicMediaPolicy.SameOrigin(Address),
            new() { BlockBytes = 256 * 1024 }, timeout.Token);
        var snapshot = bytes.TryTakeBufferedSnapshot() ?? throw new InvalidOperationException("Cannot transfer checked blocks");
        await using var media = await NativePublicMediaSource.OpenAsync(Address, timeout.Token, new(snapshot, "audio/wav"));
        using var player = new Windows.Media.Playback.MediaPlayer { AutoPlay = false, IsMuted = true };
        player.CommandManager.IsEnabled = false;
        player.SystemMediaTransportControls.IsEnabled = false;
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaFailed += (_, args) => ended.TrySetResult(args.Error.ToString());
        player.MediaEnded += (_,_) => ended.TrySetResult("Ended");
        player.Source = media.Source;
        var session = player.PlaybackSession;
        player.Play();
        while (session.Position.TotalSeconds < .25 || !session.CanSeek)
        {
            if (ended.Task.IsCompleted) throw new InvalidOperationException("Unexpected initial " + await ended.Task);
            await Task.Delay(25, timeout.Token);
        }
        handler.Expired = true;
        session.Position = TimeSpan.FromSeconds(50);
        var terminal = await ended.Task.WaitAsync(TimeSpan.FromSeconds(9));
        player.Source = null;
        Console.WriteLine($"Range expiry: Windows={terminal} refused={handler.Refused}");
        if (handler.Refused == 0 || terminal == "Ended") throw new InvalidOperationException("A refused range looked like completion");
        if (media.RangeError != "Link unavailable or expired. Open a fresh link.")
            throw new InvalidOperationException("Lost the range failure behind the native error");
        Console.WriteLine("PASS expired link identified after native playback started");
    }

    private sealed class ExpiringWav : HttpMessageHandler
    {
        internal volatile bool Expired;
        internal int Refused;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri != Address || request.Method != HttpMethod.Get ||
                request.Headers.Range?.Ranges.Single() is not { From: long start, To: long requested })
                throw new InvalidOperationException("Unexpected range request");
            if (Expired)
            {
                Interlocked.Increment(ref Refused);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Gone));
            }
            const int rate = 44100, length = rate * 2 * 90, size = length + 44;
            long end = Math.Min(size - 1, requested);
            var chunk = new byte[end - start + 1];
            if (start == 0)
            {
                using var output = new BinaryWriter(new MemoryStream(chunk));
                output.Write("RIFF"u8); output.Write(length + 36); output.Write("WAVEfmt "u8); output.Write(16);
                output.Write((short)1); output.Write((short)1); output.Write(rate); output.Write(rate * 2);
                output.Write((short)2); output.Write((short)16); output.Write("data"u8); output.Write(length);
            }
            var reply = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(chunk) };
            reply.Content.Headers.ContentRange = new(start,end,size);
            reply.Content.Headers.ContentType = new("audio/wav");
            reply.Headers.ETag = new("\"wav-1\"");
            return Task.FromResult(reply);
        }
    }

    private sealed class Fixture(byte[] clip) : HttpMessageHandler
    {
        internal int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri != Address || request.Headers.Range == null ||
                request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                throw new InvalidOperationException("Expected anonymous range request for the fixture");
            Count++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(clip) });
        }
    }
}

// The probe compiles the real adapter. Use a new cursor over the same checked
// block source when decoding into memory without an audio output device.
namespace WidgetRail.OverlayFrontend.WinUI.Media
{
    internal sealed partial class NativePublicMediaSource
    {
        internal IRandomAccessStream OpenTestView() => stream.CreateView();
    }
}
