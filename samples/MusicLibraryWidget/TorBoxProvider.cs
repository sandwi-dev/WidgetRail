using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

// Carry only a failure category across the provider boundary. The original
// transport exception can contain the delivery URL and account token.
internal enum TorBoxFailure { Access, Offline, Timeout, Unavailable, InvalidResponse }
internal sealed class TorBoxRequestException(TorBoxFailure failure) : IOException("TorBox request failed.")
{
    internal TorBoxFailure Failure { get; } = failure;
}

/// <summary>Listing and playback are read-only. Only explicit cache confirmation can submit an addition.</summary>
internal sealed partial class TorBoxProvider : ITorBoxLibrary, ITorBoxSearch
{
    private const int PageSize = 100;
    private const string Endpoint = "https://api.torbox.app/v1/api/";
    private static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
    private readonly HttpClient http;
    private readonly Func<string?> credential;
    private readonly Func<string, CancellationToken, ValueTask<MediaPlayerSource>> prepare;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private bool reuseLinks = true;
    private int linkVersion;
    internal int LinkCount { get { lock (gate) return links.Count; } }
    internal void ConfigureLinks(bool reuse)
    {
        lock (gate) { reuseLinks = reuse; linkVersion++; links.Clear(); }
    }
    private readonly Dictionary<(string, string), (string Url, DateTimeOffset Until)> links = [];

    private static string? ReadKey() =>
        (Environment.GetEnvironmentVariable("TORBOX_KEY", EnvironmentVariableTarget.User) ??
         Environment.GetEnvironmentVariable("TORBOX_KEY"))?.Trim();

    internal static ITorBoxLibrary? Create(WidgetHostServices services) =>
        string.IsNullOrWhiteSpace(ReadKey()) ? null : new TorBoxProvider(Shared, ReadKey, services.Files.PrepareStreamAsync, TimeProvider.System);

    internal TorBoxProvider(HttpClient http, Func<string?> credential,
        Func<string, CancellationToken, ValueTask<MediaPlayerSource>> prepare, TimeProvider clock)
    {
        this.http = http;
        this.credential = credential;
        this.prepare = prepare;
        this.clock = clock;
    }

    // Rotating the credential conservatively starts a new local scope.
    private static string Scope(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("music-library/torbox/" + value)))[..32];
    public string? AccountId => credential() is { Length: > 0 } key ? Scope(key) : null;

    public async Task<TorBoxPage> ListAsync(string? cursor, CancellationToken token)
    {
        var key = credential() ?? throw Unavailable();
        var offset = 0;
        if (cursor != null && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset > 30000))
            throw Unavailable();
        using var result = await ReadAsync(FormattableString.Invariant($"mylist?limit={PageSize}&offset={offset}"), key, token);
        var array = result.RootElement.GetProperty("data");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > PageSize) throw Unavailable();
        var account = Scope(key);
        List<TorBoxFile> files = [];
        foreach (var item in array.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            ReadFiles(item, account, files);
        }
        if (AccountId != account) throw Unavailable();
        return new(files, array.GetArrayLength() == PageSize ? (offset + PageSize).ToString(CultureInfo.InvariantCulture) : null);
    }

    private static bool Flag(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.True;
    private static string? Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long Number(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : -1;

    private static void ReadFiles(JsonElement item, string account, List<TorBoxFile> target)
    {
        if (item.ValueKind != JsonValueKind.Object || !Flag(item, "download_present") || Flag(item, "airlocked") ||
            Number(item, "id") is not (>= 0 and var torrent) || Text(item, "hash") is not { Length: > 0 } hash ||
            !item.TryGetProperty("files", out var list) || list.ValueKind != JsonValueKind.Array) return;
        foreach (var file in list.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object || Flag(file, "infected") || Flag(file, "zipped")) continue;
            var path = (Text(file, "name") ?? "").Replace('\\', '/');
            var name = Path.GetFileName((Text(file, "short_name") ?? path).Replace('\\', '/'));
            var slash = path.LastIndexOf('/');
            var album = slash > 0 ? Path.GetFileName(path[..slash]) : list.GetArrayLength() > 1 ? Text(item, "name") : null;
            if (!WidgetFileContract.Name(album) || album is "." or "..") album = null;
            var id = Number(file, "id");
            var size = Number(file, "size");
            if (id < 0 || size <= 0 || !WidgetFileContract.Name(name) || !LocalMusic.Supported(name)) continue;
            var identity = FormattableString.Invariant($"{torrent}/{id}");
            var revision = Scope(FormattableString.Invariant($"{hash}/{id}/{size}/{Text(file, "hash")}/{name}"));
            if (target.Count >= 10000) throw Unavailable();
            target.Add(new(account, identity, revision, name, size, album));
        }
    }

    public async Task<MediaPlayerSource> ResolveAsync(TorBoxFile file, bool renew, CancellationToken token)
    {
        var url = await DeliveryAsync(file,renew,token).ConfigureAwait(false);
        return await PrepareAsync(file,url,token).ConfigureAwait(false);
    }

    internal async Task<string> DeliveryAsync(TorBoxFile file, bool renew, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = credential() ?? throw Unavailable();
        if (file.AccountId != Scope(key) || file.Id.Split('/') is not [var torrent, var index] ||
            !long.TryParse(torrent, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !long.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out _)) throw Unavailable();
        var identity = (file.AccountId, file.Id + "/" + file.Revision);
        string? url = null;
        int version;
        lock (gate)
        {
            version = linkVersion;
            if (reuseLinks && !renew && links.TryGetValue(identity, out var cached) && cached.Until > clock.GetUtcNow()) url = cached.Url;
        }
        if (url == null)
        {
            // An old saved file index may now refer to a different edition or no longer exist.
            using var details = await ReadAsync($"mylist?id={torrent}", key, token);
            List<TorBoxFile> current = [];
            ReadFiles(details.RootElement.GetProperty("data"), file.AccountId, current);
            if (!current.Any(f => f.Id == file.Id && f.Revision == file.Revision && f.Size == file.Size) ||
                AccountId != file.AccountId) throw Unavailable();
            using var result = await ReadAsync($"requestdl?torrent_id={torrent}&file_id={index}&token={Uri.EscapeDataString(key)}", null, token);
            url = Text(result.RootElement, "data");
            if (url == null || !IsDeliveryUrl(url) || AccountId != file.AccountId) throw Unavailable();
            lock (gate)
            {
                if (reuseLinks && version == linkVersion)
                {
                    if (links.Count >= 16) links.Remove(links.MinBy(pair => pair.Value.Until).Key);
                    links[identity] = (url, clock.GetUtcNow().AddMinutes(15));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return url;
    }

    internal async Task<MediaPlayerSource> PrepareAsync(TorBoxFile file,string url,CancellationToken token)
    {
        if (!IsDeliveryUrl(url) || AccountId != file.AccountId) throw Unavailable();
        var prepared = await prepare(url, token).ConfigureAwait(false);
        if (AccountId != file.AccountId) throw Unavailable();
        return prepared;
    }

    // requestdl may embed the key itself in the delivery query. Fail closed
    // outside TorBox's published CDN zones. Host redirects stay same-origin.
    // https://support.torbox.app/en/articles/13181686-accessing-torbox-with-nextdns
    internal static bool IsDeliveryUrl(string url)
    {
        if (!MediaPlayerSource.IsPublicMediaLocation(url)) return false;
        var host = new Uri(url).IdnHost;
        return host.EndsWith(".tb-cdn.io", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.cx", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.pw", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.sh", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.st", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.to", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".tb-cdn.earth", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".torbox.app", StringComparison.OrdinalIgnoreCase);
    }

    private Task<JsonDocument> ReadAsync(string path, string? key, CancellationToken token)
        => GetAsync("torrents/" + path, key, token);

    private async Task<JsonDocument> GetAsync(string path, string? key, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + path);
            if (key != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new MusicRateLimit();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new TorBoxRequestException(TorBoxFailure.Access);
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
                throw new TorBoxRequestException(TorBoxFailure.Timeout);
            if ((int)response.StatusCode >= 500)
                throw new TorBoxRequestException(TorBoxFailure.Unavailable);
            if (!response.IsSuccessStatusCode) throw Unavailable();
            var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            if (result.RootElement.ValueKind == JsonValueKind.Object && Flag(result.RootElement, "success") &&
                result.RootElement.TryGetProperty("data", out _)) return result;
            result.Dispose();
        }
        catch (MusicRateLimit) { throw; }
        catch (TorBoxRequestException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TimeoutException or
            JsonException or FormatException or IOException or SocketException)
        {
            throw error switch
            {
                OperationCanceledException or TimeoutException => new TorBoxRequestException(TorBoxFailure.Timeout),
                JsonException => new TorBoxRequestException(TorBoxFailure.InvalidResponse),
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
                    new TorBoxRequestException(TorBoxFailure.Access),
                _ when error.GetBaseException() is SocketException { SocketErrorCode: SocketError.NetworkDown or SocketError.NetworkUnreachable } =>
                    new TorBoxRequestException(TorBoxFailure.Offline),
                _ => Unavailable()
            };
        }
        throw Unavailable();
    }

    private static IOException Unavailable() => new("The TorBox library or track is unavailable. Refresh and try again.");
}
