using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed partial class PlayniteLibraryApplicationService
{
    // Fit the visible lettering. Keep both the publisher's file and the host's thumbnail cache intact.
    internal static async ValueTask<WidgetEncodedArtwork?> ReadWordmarkAsync(string path, CancellationToken token)
    {
        try
        {
            using var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (source.Length is <= 0 or > 8 * 1024 * 1024) return null;
            using var input = source.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, input).AsTask(token).ConfigureAwait(false);
            if (decoder.PixelWidth is 0 or > 8192 || decoder.PixelHeight is 0 or > 8192 ||
                (ulong)decoder.PixelWidth * decoder.PixelHeight > 16 * 1024 * 1024) return null;
            var factor = Math.Min(1, 1024d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var width = (int)Math.Max(1, Math.Round(decoder.PixelWidth * factor));
            var height = (int)Math.Max(1, Math.Round(decoder.PixelHeight * factor));
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token).ConfigureAwait(false);
            var pixels = data.DetachPixelData();
            int left = width, top = height, right = -1, bottom = -1;
            for (var y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    if (pixels[(y * width + x) * 4 + 3] < 12) continue;
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
            }
            if (right < left) return null;
            var pad = Math.Max(1, (int)Math.Round(Math.Max(right - left + 1, bottom - top + 1) * .015));
            left = Math.Max(0, left - pad); top = Math.Max(0, top - pad);
            var cropWidth = Math.Min(width, right + pad + 1) - left;
            var cropHeight = Math.Min(height, bottom + pad + 1) - top;
            var crop = new byte[cropWidth * cropHeight * 4];
            for (var y = 0; y < cropHeight; y++)
                System.Buffer.BlockCopy(pixels, ((y + top) * width + left) * 4, crop, y * cropWidth * 4, cropWidth * 4);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(token).ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)cropWidth, (uint)cropHeight, 96, 96, crop);
            await encoder.FlushAsync().AsTask(token).ConfigureAwait(false);
            using var stream = output.AsStreamForRead();
            stream.Position = 0;
            var bytes = new byte[checked((int)stream.Length)];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return new WidgetEncodedArtwork(WidgetArtworkContentType.Png, bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        { token.ThrowIfCancellationRequested(); return null; }
    }
}
