using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.Shared;

// Metadata only. No URLs, account names, access tokens or audio. WidgetRail
// authenticates both endpoints and grants temporary, recipient-only reads.
internal sealed record TransferTrack(string Id, string Title, string Artist = "", string Album = "",
    long DurationMs = 0, string? Isrc = null, bool Unavailable = false);
internal sealed record MusicTransfer(string Account, string Collection, string Name, TransferTrack[] Tracks)
{
    // A provider may count entries it does not return. Never guess their positions.
    public int? ReportedCount { get; init; }
    internal bool Incomplete => ReportedCount > Tracks.Length;
    internal const string Library = "widgetrail.samples.music-library", Spotify = "widgetrail.samples.spotify",
        YouTube = "widgetrail.samples.ytmusic";
    internal const int MaximumTracks = 20000;
    private const int MaximumBytes = 12 * 1024 * 1024;
    private const string Mime = "application/vnd.widgetrail.music+gzip";
    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement;
    internal static readonly JsonElement Blank = Empty;
    internal static WidgetIntentContract Choose(string provider) =>
        new(provider switch { Spotify => "music.spotify.choose", YouTube => "music.ytmusic.choose",
            _ => throw new ArgumentException(nameof(provider)) }, 1,
            JsonDocument.Parse("""{"type":"object","additionalProperties":false,"properties":{}}""").RootElement);
    internal static bool Accepts(WidgetIntentRequest request, WidgetIntentContract contract)
    {
        var compiled = CompiledWidgetIntentContract.Create(contract);
        return request.ContractId == compiled.Id && request.Version == compiled.Version &&
            request.SchemaDigest == compiled.SchemaDigest && request.Presentation == WidgetIntentPresentation.OpenWidget &&
            compiled.Accepts(request.Payload);
    }
    internal static JsonElement Address(string sender, string offer) => JsonSerializer.SerializeToElement(
        new MusicAddress(offer, sender, Library), TransferJson.Default.MusicAddress);

    internal static bool Safe(string? value, int limit = 160) => value != null && value.Length <= limit &&
        !value.Any(char.IsControl) && !value.Contains("://", StringComparison.Ordinal);
    internal void Validate()
    {
        if (!Safe(Name) || string.IsNullOrWhiteSpace(Name) || !Safe(Account,128) || string.IsNullOrWhiteSpace(Account) ||
            !Safe(Collection,256) || string.IsNullOrWhiteSpace(Collection) || Tracks is not { Length: >0 and <= MaximumTracks } ||
            ReportedCount < Tracks.Length || Tracks.Any(t => t is null || !Safe(t.Id,256) || string.IsNullOrWhiteSpace(t.Id) || !Safe(t.Title) ||
                string.IsNullOrWhiteSpace(t.Title) || !Safe(t.Artist) || !Safe(t.Album) ||
                t.DurationMs is <0 or >604800000 || t.Isrc != null && !Safe(t.Isrc, 24)))
            throw new InvalidDataException();
    }

    internal byte[] Encode()
    {
        Validate();
        var data = JsonSerializer.SerializeToUtf8Bytes(this, TransferJson.Default.MusicTransfer);
        if (data.Length > MaximumBytes) throw new InvalidDataException();
        using var output = new MemoryStream();
        using (var encoder = new GZipStream(output, CompressionLevel.Fastest, leaveOpen:true)) encoder.Write(data);
        if (output.Length > WidgetFileContract.MaximumFiles * WidgetFileContract.ChunkBytes) throw new InvalidDataException();
        return output.ToArray();
    }

    internal static MusicTransfer Decode(byte[] bytes)
    {
        if (bytes.Length > WidgetFileContract.MaximumFiles * WidgetFileContract.ChunkBytes) throw new InvalidDataException();
        using var decoder = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        var buffer = new byte[32768];
        int read;
        while ((read = decoder.Read(buffer)) > 0)
        {
            if (raw.Length + read > MaximumBytes) throw new InvalidDataException();
            raw.Write(buffer,0,read);
        }
        var result = JsonSerializer.Deserialize(raw.GetBuffer().AsSpan(0,(int)raw.Length), TransferJson.Default.MusicTransfer)
            ?? throw new InvalidDataException();
        result.Validate();
        return result;
    }

    private static string Part(int index) => $"collection-{index:D2}.gz";
    internal static async Task<WidgetFileShareOffer> OfferAsync(WidgetFileService files, byte[] encoded, CancellationToken token)
    {
        var parts = new List<WidgetFileReference>();
        try
        {
            foreach (var bytes in encoded.Chunk(WidgetFileContract.ChunkBytes))
                parts.Add(await files.GenerateAsync(new(Part(parts.Count), Mime, bytes), token).ConfigureAwait(false));
            return await files.CreateShareOfferAsync(parts,token).ConfigureAwait(false);
        }
        finally { await ReleaseAsync(files, parts).ConfigureAwait(false); }
    }

    internal static async Task<MusicTransfer> ReceiveAsync(WidgetFileService files, string offer, CancellationToken token)
    {
        var parts = await files.AcceptShareAsync(offer,token).ConfigureAwait(false);
        try
        {
            using var output = new MemoryStream();
            for (int i = 0; i < parts.Count; ++i)
            {
                var part = parts[i];
                if (part.Name != Part(i) || part.ContentType != Mime ||
                    part.ByteLength is <= 0 or > WidgetFileContract.ChunkBytes) throw new InvalidDataException();
                await using var stream = await files.OpenReadAsync(part,token).ConfigureAwait(false);
                await stream.CopyToAsync(output,token).ConfigureAwait(false);
            }
            return Decode(output.ToArray());
        }
        finally { await ReleaseAsync(files,parts).ConfigureAwait(false); }
    }

    private static async Task ReleaseAsync(WidgetFileService files, IEnumerable<WidgetFileReference> parts)
    {
        foreach (var part in parts)
            try { await files.ReleaseAsync(part, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception e) when (e is WidgetCapabilityException or WidgetCapabilityUnavailableException or OperationCanceledException or ObjectDisposedException) { }
    }
}

internal sealed record MusicAddress(string offerId, string sourcePackageId, string packageId);
[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(MusicTransfer))]
[JsonSerializable(typeof(MusicAddress))]
internal sealed partial class TransferJson : JsonSerializerContext;
