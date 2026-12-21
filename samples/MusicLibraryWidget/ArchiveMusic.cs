using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record ArchiveAlbum(string Id, string Name, string Artist);
internal sealed record ArchiveFile(string Item, string Path, string Revision, long Bytes)
{
    internal bool Valid => ArchiveMusic.ItemId(Item) && Path is { Length: > 0 and <= 512 } &&
        !Path.Contains('\\') && !Path.Contains(':') && !Path.Any(char.IsControl) &&
        Path.Split('/').All(part => part is not ("" or "." or "..")) &&
        (Path.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".flac",StringComparison.OrdinalIgnoreCase)) &&
        Revision is { Length: 40 } && Revision.All(char.IsAsciiHexDigit) && Bytes > 0;
    internal string Identity => Library.Id("archive",Item,Path,Revision);
}

// Only the item's explicit CC0 dedication qualifies. Re-check it and the exact
// file version before playback. Search and browsing do not open audio files.
internal sealed class ArchiveMusic(HttpClient http)
{
    private const string Host = "https://archive.org/";
    private const string License = "creativecommons.org/publicdomain/zero/1.0/";
    internal static readonly ArchiveMusic Default = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 * 1024 * 1024 });
    internal static bool ItemId(string? id) => id is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static string Read(JsonElement row, string key)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty(key,out var value)) return "";
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0) value = value[0];
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    }

    private async Task<JsonDocument> GetAsync(string path, CancellationToken token)
    {
        using var response = await http.GetAsync(Host + path,token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new MusicRateLimit();
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
    }

    internal async Task<ArchiveAlbum[]> SearchAsync(string query, CancellationToken token)
    {
        var words = new string(query.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 32) throw new ArgumentException(nameof(query));
        var filter = $"mediatype:audio AND licenseurl:(\"https://{License}\" OR \"http://{License}\") AND " +
            string.Join(" AND ",words.Select(word => "(title:(" + word + ") OR creator:(" + word + ") OR description:(" + word + "))"));
        using var result = await GetAsync("advancedsearch.php?output=json&rows=40&fl[]=identifier&fl[]=title&fl[]=creator&q=" +
            Uri.EscapeDataString(filter),token);
        var docs = result.RootElement.GetProperty("response").GetProperty("docs");
        return docs.EnumerateArray().Take(40).Where(d => ItemId(Read(d,"identifier")))
            .Select(d => new ArchiveAlbum(Read(d,"identifier"), WidgetPlayerTimeline.Label(Read(d,"title"),"Untitled"),
                WidgetPlayerTimeline.Label(Read(d,"creator")))).DistinctBy(a => a.Id).ToArray();
    }

    internal async Task<MusicFile[]> FilesAsync(string id, CancellationToken token)
    {
        if (!ItemId(id)) throw new InvalidDataException();
        using var document = await GetAsync("metadata/" + id,token);
        var root = document.RootElement;
        var metadata = root.GetProperty("metadata");
        if (Read(metadata,"identifier") != id || Read(metadata,"mediatype") != "audio" ||
            !metadata.TryGetProperty("licenseurl",out var license) || license.ValueKind != JsonValueKind.String ||
            license.GetString() is not ("https://" + License or "http://" + License) ||
            metadata.TryGetProperty("access-restricted-item",out _)) throw new InvalidDataException();
        List<MusicFile> files = [];
        foreach (var row in root.GetProperty("files").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object || row.TryGetProperty("private",out _) ||
                !long.TryParse(Read(row,"size"),NumberStyles.None,CultureInfo.InvariantCulture,out long size)) continue;
            var track = new ArchiveFile(id,Read(row,"name"),Read(row,"sha1"),size);
            if (!track.Valid) continue;
            string name = Path.GetFileName(track.Path);
            if (!WidgetFileContract.Name(name)) continue;
            var format = Path.GetExtension(name)[1..].ToUpperInvariant();
            if (!Read(row,"format").Contains(format,StringComparison.OrdinalIgnoreCase)) continue;
            var tags = new Tags(WidgetPlayerTimeline.Label(Read(row,"title"),WidgetPlayerTimeline.Label(Path.GetFileNameWithoutExtension(name),"Untitled")),
                WidgetPlayerTimeline.Label(Read(row,"creator"),WidgetPlayerTimeline.Label(Read(metadata,"creator"))),
                WidgetPlayerTimeline.Label(Read(row,"album"),WidgetPlayerTimeline.Label(Read(metadata,"title"))),
                DurationMs:Duration(Read(row,"length")), Format:format);
            files.Add(new(track.Identity,track.Revision,name,tags) { Archive = track });
            if (files.Count > 2000) throw new InvalidDataException();
        }
        return files.DistinctBy(file => file.Id).ToArray();
    }

    private static long Duration(string value)
    {
        double seconds = 0;
        foreach (string part in value.Split(':'))
        {
            if (!double.TryParse(part,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)) return 0;
            seconds = seconds * 60 + n;
        }
        return seconds is > 0 and <= 604800 ? (long)(seconds * 1000) : 0;
    }

    internal async Task<MediaPlayerSource> ResolveAsync(ArchiveFile track, CancellationToken token)
    {
        if (!track.Valid || !(await FilesAsync(track.Item,token)).Any(x => x.Archive == track)) throw new InvalidDataException();
        var url = new Uri(Host + "download/" + track.Item + "/" + string.Join('/',track.Path.Split('/').Select(Uri.EscapeDataString)));
        for (int hop = 0; hop < 4; hop++)
        {
            if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 ||
                url.Fragment.Length != 0 || !(url.IdnHost == "archive.org" || url.IdnHost.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase)) ||
                !MediaPlayerSource.IsPublicMediaLocation(url.AbsoluteUri)) throw new InvalidDataException();
            using var request = new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.Range = new RangeHeaderValue(0,1023);
            using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if ((int)response.StatusCode is 301 or 302 or 307 or 308 && response.Headers.Location is { } target)
            {
                url = new Uri(url,target);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.PartialContent ||
                response.Content.Headers.ContentRange is not { From:0, Length:var size } || size != track.Bytes ||
                response.Content.Headers.ContentType?.MediaType is not ("audio/mpeg" or "audio/flac" or "audio/x-flac"))
                throw new InvalidDataException();
            return MediaPlayerSource.PublicFile(url.AbsoluteUri);
        }
        throw new InvalidDataException();
    }
}
