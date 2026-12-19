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
