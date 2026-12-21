using WidgetRail.WidgetProtocol;
using System.Buffers.Binary;
using System.Text;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.Shared;

internal sealed record Tags(string Title, string Artist = "", string Album = "", string AlbumArtist = "",
    int Track = 0, int Disc = 0, string Year = "", string? Isrc = null, long DurationMs = 0,
    string Format = "", int SampleRate = 0, int Bits = 0, bool Tagged = false, bool HasArt = false)
{
    internal string Credit => Artist.Length > 0 ? Artist : "Unknown artist";
    internal string Edition => Album.Length > 0 ? Album : "Unknown album";
    internal string Clock => DurationMs <= 0 ? "" : $"{DurationMs / 60000}:{DurationMs / 1000 % 60:00}";
    internal string Details => string.Join(" · ", new[]
    {
        Format, Clock, SampleRate > 0 ? $"{SampleRate / 1000d:0.###} kHz" : "",
        Bits > 0 ? $"{Bits} bit" : ""
    }.Where(text => text.Length > 0));
}

// Metadata is advisory. Windows still decides whether it can decode the file.
// Read bounded prefixes even if an input declares a very large tag or block.
internal static class AudioTags
{
    internal static string? Isrc(string? code)
    {
        var value = code?.Replace("-", "").ToUpperInvariant();
        return value is { Length: 12 } && value.Take(2).All(char.IsAsciiLetter) &&
            value.Skip(2).Take(3).All(char.IsAsciiLetterOrDigit) && value.Skip(5).All(char.IsAsciiDigit) ? value : null;
    }

    internal const int MetadataBytes = 64 * 1024;
    internal const int ArtworkBytes = 3 * 1024 * 1024;

    internal static async Task<(Tags Tags, WidgetEncodedArtwork? Cover)> ReadAsync(Stream input, string name,
        bool artwork, CancellationToken token)
    {
        var limit = artwork ? ArtworkBytes : MetadataBytes;
        var bytes = new byte[Math.Min(input.Length, limit)];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return Decode(bytes, name, artwork, input.Length);
    }

    internal static (Tags Tags, WidgetEncodedArtwork? Cover) Decode(ReadOnlySpan<byte> data, string name, bool artwork, long? fileLength = null)
    {
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int sampleRate = 0, bits = 0;
        long duration = 0;
        string format = "";
        bool hasArt = false;
        WidgetEncodedArtwork? cover = null;
        // A partial scan may defer a larger picture to the on-demand read,
        // but a block beyond the file or the artwork limit can never be read.
        long readable = Math.Min(fileLength ?? data.Length, ArtworkBytes);
        void InspectPicture(ReadOnlySpan<byte> bytes)
        {
            var type = AudioArtwork.Identify(bytes);
            if (type is not (WidgetArtworkContentType.Png or WidgetArtworkContentType.Jpeg)) return;
            hasArt = true;
            if (artwork) cover = new(type.Value, bytes.ToArray());
        }
        if (data.Length >= 42 && data.StartsWith("fLaC"u8) && (data[4] & 127) == 0 && Big24(data[5..]) == 34)
        {
            var info = BinaryPrimitives.ReadUInt64BigEndian(data[18..]);
            sampleRate = (int)(info >> 44);
            bits = (int)((info >> 36) & 31) + 1;
            if (sampleRate > 0 && bits >= 4)
            {
                format = "FLAC";
                duration = (long)(info & 0xfffffffff) * 1000 / sampleRate;
            }
            var blocks = data[4..];
            for (int i = 0; i < 128 && blocks.Length >= 4; i++)
            {
                var type = blocks[0] & 127;
                var last = (blocks[0] & 128) != 0;
                int count = Big24(blocks[1..]);
                if (count > blocks.Length - 4)
                {
                    if (type == 6 && data.Length - blocks.Length + 4L + count <= readable) hasArt = true;
                    break;
                }
                var payload = blocks.Slice(4, count);
                if (type == 4) Comments(payload, metadata);
                if (type == 6 && !hasArt && payload.Length >= 32)
                {
                    var picture = payload[4..];
                    if (Block(ref picture, true, out _) && Block(ref picture, true, out _) && picture.Length >= 20)
                    {
                        picture = picture[16..];
                        if (Block(ref picture, true, out var content)) InspectPicture(content);
                    }
                }
                if (last) break;
                blocks = blocks[(count + 4)..];
            }
        }
        else if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WAVE"u8))
        {
            format = "WAVE";
            var chunks = data[12..];
            int bytesPerSecond = 0;
            for (int i = 0; i < 512 && chunks.Length >= 8; ++i)
            {
                int size = BinaryPrimitives.ReadInt32LittleEndian(chunks[4..]);
                if (size < 0) break;
                if (chunks.StartsWith("data"u8) && bytesPerSecond > 0) duration = 1000L * size / bytesPerSecond;
                if (size > chunks.Length - 8) break;
                if (chunks.StartsWith("fmt "u8) && size >= 16)
                {
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunks[12..]);
                    bytesPerSecond = BinaryPrimitives.ReadInt32LittleEndian(chunks[16..]);
                    bits = BinaryPrimitives.ReadUInt16LittleEndian(chunks[22..]);
                }
                if (chunks.StartsWith("LIST"u8) && size >= 4 && chunks[8..].StartsWith("INFO"u8))
                {
                    var list = chunks.Slice(12, size - 4);
                    while (list.Length >= 8)
                    {
                        int length = BinaryPrimitives.ReadInt32LittleEndian(list[4..]);
                        if (length < 0 || length > list.Length - 8) break;
                        string key = Encoding.ASCII.GetString(list[..4]);
                        if (key is "INAM" or "IART" or "IPRD" or "ITRK" or "ICRD" && length <= 2048)
                            metadata[key] = Encoding.UTF8.GetString(list.Slice(8, length));
                        list = list[Math.Min(list.Length, 8 + length + (length & 1))..];
                    }
                }
                chunks = chunks[Math.Min(chunks.Length, size + 8 + (size & 1))..];
            }
        }
        else if (data.Length >= 10 && data.StartsWith("ID3"u8) && data[3] is 3 or 4 && (data[5] & 0xc0) == 0)
        {
            bool v4 = data[3] == 4;
            int size = SyncSafe(data[6..]);
            var frames = data.Slice(10, Math.Clamp(size, 0, data.Length - 10));
            for (int i = 0; i < 256 && frames.Length > 10 && frames[0] != 0; ++i)
            {
                string id = Encoding.ASCII.GetString(frames[..4]);
                int length = v4 ? SyncSafe(frames[4..]) : BinaryPrimitives.ReadInt32BigEndian(frames[4..]);
                if (length <= 0 || length > size || frames[9] != 0) break;
                if (length > frames.Length - 10)
                {
                    if (id == "APIC" && data.Length < size + 10 &&
                        data.Length - frames.Length + 10L + length <= Math.Min(readable, size + 10L)) hasArt = true;
                    break;
                }
                var content = frames.Slice(10, length);
                if (id == "APIC" && !hasArt && content.Length > 4)
                {
                    int mime = content[1..].IndexOf((byte)0);
                    if (mime >= 0 && mime + 3 < content.Length)
                    {
                        int step = content[0] is 1 or 2 ? 2 : 1;
                        for (int pos = mime + 3; pos + step <= content.Length; pos += step)
                            if (content[pos] == 0 && (step == 1 || content[pos + 1] == 0))
                            {
                                InspectPicture(content[(pos + step)..]);
                                break;
                            }
                    }
                }
                else if (id.StartsWith('T') && length <= 4096)
                {
                    var encoding = content[0] switch
                    {
                        0 => Encoding.Latin1,
                        1 when content[1..].StartsWith(new byte[] { 0xfe, 0xff }) => Encoding.BigEndianUnicode,
                        1 => Encoding.Unicode,
                        2 => Encoding.BigEndianUnicode,
                        _ => Encoding.UTF8
                    };
                    metadata[id] = encoding.GetString(content[1..]).TrimStart('\ufeff');
                }
                frames = frames[(10 + length)..];
            }
        }

        string Text(params string[] keys)
        {
            foreach (var key in keys)
                if (metadata.TryGetValue(key, out var value)) return WidgetPlayerTimeline.Label(value);
            return "";
        }
        int Number(params string[] keys) => int.TryParse(Text(keys).Split('/')[0], out var n) ? Math.Clamp(n, 0, 9999) : 0;

        string title = Text("TIT2", "TITLE", "INAM");
        if (duration == 0 && long.TryParse(Text("TLEN"), out var ms)) duration = ms;
        var year = Text("TYER", "TDRC", "DATE", "ICRD");
        return (new Tags(title.Length > 0 ? title : WidgetPlayerTimeline.Label(Path.GetFileNameWithoutExtension(name), "Untitled"),
            Text("TPE1", "ARTIST", "IART"), Text("TALB", "ALBUM", "IPRD"), Text("TPE2", "ALBUMARTIST"),
            Number("TRCK", "TRACKNUMBER", "ITRK"), Number("TPOS", "DISCNUMBER"),
            year.Length >= 4 && year[..4].All(char.IsAsciiDigit) ? year[..4] : "",
            Isrc(Text("TSRC", "ISRC")), Math.Clamp(duration, 0, 604800000), format,
            sampleRate is > 0 and <= 1048575 ? sampleRate : 0, bits is > 0 and <= 64 ? bits : 0,
            title.Length > 0, hasArt), cover);
    }

    private static int Big24(ReadOnlySpan<byte> bytes) => bytes[0] << 16 | bytes[1] << 8 | bytes[2];
    private static int SyncSafe(ReadOnlySpan<byte> bytes) =>
        ((bytes[0] | bytes[1] | bytes[2] | bytes[3]) & 128) == 0 ?
        bytes[0] << 21 | bytes[1] << 14 | bytes[2] << 7 | bytes[3] : -1;

    private static bool Block(ref ReadOnlySpan<byte> bytes, bool bigEndian, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (bytes.Length < 4) return false;
        var size = bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (size < 0 || size > bytes.Length - 4) return false;
        payload = bytes.Slice(4, size);
        bytes = bytes[(size + 4)..];
        return true;
    }

    private static void Comments(ReadOnlySpan<byte> data, Dictionary<string, string> output)
    {
        if (!Block(ref data, false, out _) || data.Length < 4) return;
        int count = Math.Min(256, BinaryPrimitives.ReadInt32LittleEndian(data));
        data = data[4..];
        for (int i = 0; i < count && Block(ref data, false, out var field); ++i)
        {
            int equals = field.IndexOf((byte)'=');
            if (equals is < 1 or > 32 || field.Length > 2048) continue;
            output.TryAdd(Encoding.UTF8.GetString(field[..equals]), Encoding.UTF8.GetString(field[(equals + 1)..]));
        }
    }
}

// Owned by a single playback item. A new pin can request its first image
// after the original picker grant has expired. Reuse only bytes already
// obtained for that item. Never retain the audio stream, renew a grant, or
// cache a failed read. A cold cover still requires a valid picker reference.
internal sealed class PickedAudioCover(WidgetFileReference file)
{
    private readonly SemaphoreSlim reader = new(1, 1);
    private WidgetEncodedArtwork? image;

    internal async ValueTask<WidgetEncodedArtwork?> GetAsync(WidgetFileService files, CancellationToken token)
    {
        await reader.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (image != null) return image;
            await using var input = await files.OpenReadAsync(file, token).ConfigureAwait(false);
            var (_, cover) = await AudioTags.ReadAsync(input, file.Name, true, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return image = cover;
        }
        finally { reader.Release(); }
    }
}

internal static class AudioArtwork
{
    // Keep provider responses and persisted files on the same acceptance path.
    // The SDK checks the transport envelope. Also reject a truncated PNG
    // before promoting the new image over an existing cover.
    internal static WidgetArtworkContentType? Identify(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16) return null;
        var type = WidgetEncodedArtwork.IdentifyContentType(bytes);
        if (type == WidgetArtworkContentType.Png && !CompletePng(bytes)) return null;
        return type;
    }

    private static bool CompletePng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 57 || !bytes[12..16].SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(bytes[8..]) != 13) return false;
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        if (width is <= 0 or > ProtocolConstants.MaximumEncodedArtworkDimension ||
            height is <= 0 or > ProtocolConstants.MaximumEncodedArtworkDimension) return false;
        var image = false;
        bytes = bytes[33..];
        while (bytes.Length >= 12)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes);
            if (length < 0 || length > bytes.Length - 12) return false;
            var chunk = bytes[4..8];
            if (chunk.SequenceEqual("IEND"u8)) return image && length == 0 && bytes.Length == 12;
            if (chunk.SequenceEqual("IHDR"u8)) return false;
            if (length != 0 && chunk.SequenceEqual("IDAT"u8)) image = true;
            bytes = bytes[(12 + length)..];
        }
        return false;
    }
}
