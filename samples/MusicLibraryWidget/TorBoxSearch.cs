using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed class MusicRateLimit : IOException;
internal enum CacheStatus { Missing, Cached, Owned, Pending }
internal sealed record CacheReview(string Account, string Hash, CacheStatus Status,
    string Name = "", int Files = 0, long Bytes = 0, string? Example = null);
internal interface ITorBoxSearch
{
    Task<TorBoxFile[]> SearchAsync(string query, CancellationToken token);
    Task<CacheReview> InspectAsync(string hash, CancellationToken token);
    Task<CacheReview> ConfirmAsync(CacheReview review, string directory, CancellationToken token);
}

internal sealed partial class TorBoxProvider
{
    public async Task<TorBoxFile[]> SearchAsync(string query, CancellationToken token)
    {
        var key = credential() ?? throw Unavailable();
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512) throw new ArgumentException(nameof(query));
        // TorBox searches filenames in a download and returns *all* its files.
        // Rank matching tracks first without hiding the rest of the album.
        using var result = await GetAsync("downloads/search?type=torrent&limit=50&files=true&query=" +
            Uri.EscapeDataString(query), key, token);
        var rows = result.RootElement.GetProperty("data");
        if (rows.ValueKind != JsonValueKind.Array) throw Unavailable();
        List<TorBoxFile> files = [];
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            ReadFiles(row, Scope(key), files);
        }
        if (AccountId != Scope(key)) throw Unavailable();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return files.OrderByDescending(f => words.Count(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(f => f.Id).ToArray();
    }

    public async Task<CacheReview> InspectAsync(string hash, CancellationToken token)
    {
        if (hash.Length != 40 || !hash.All(char.IsAsciiHexDigit)) throw new ArgumentException(nameof(hash));
        var key = credential() ?? throw Unavailable();
        string account = Scope(key);
        hash = hash.ToLowerInvariant();
        var owned = await MembershipAsync(hash, key, token);
        if (AccountId != account) throw Unavailable();
        if (owned != null) return new(account,hash,owned.Value);
        using var result = await ReadAsync($"checkcached?hash={hash}&format=list&list_files=true", key, token);
        var rows = result.RootElement.GetProperty("data");
        if (AccountId != account || rows.ValueKind != JsonValueKind.Array) throw Unavailable();
        if (rows.GetArrayLength() == 0) return new(account,hash,CacheStatus.Missing);
        var item = rows[0];
        if (rows.GetArrayLength() != 1 || !hash.Equals(Text(item,"hash"),StringComparison.OrdinalIgnoreCase) ||
            !item.TryGetProperty("files",out var files) || files.ValueKind != JsonValueKind.Array ||
            files.GetArrayLength() is 0 or > 10000 || Number(item,"size") <= 0 ||
            Text(item,"name") is not { Length: > 0 } name) throw Unavailable();
        var audio = files.EnumerateArray().FirstOrDefault(f => f.ValueKind == JsonValueKind.Object &&
            !Flag(f,"infected") && Number(f,"size") > 0 && Text(f,"name") is { } path && LocalMusic.Supported(path));
        return new(account,hash,CacheStatus.Cached,WidgetPlayerTimeline.Label(name),files.GetArrayLength(),
            Number(item,"size"),audio.ValueKind == JsonValueKind.Object ? WidgetPlayerTimeline.Label(Text(audio,"name")) : null);
    }

    private async Task<CacheStatus?> MembershipAsync(string hash, string key, CancellationToken token)
    {
        foreach (bool queue in new[]{false,true})
        {
            var endpoint = queue ? "queued/getqueued?type=torrent" : "torrents/mylist?files=false";
            for (int offset = 0; ; offset += PageSize)
            {
                if (offset >= 10000) throw Unavailable();
                using var page = await GetAsync($"{endpoint}&bypass_cache=true&offset={offset}&limit={PageSize}",key,token);
                var rows = page.RootElement.GetProperty("data");
                if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > PageSize) throw Unavailable();
                foreach (var row in rows.EnumerateArray())
                {
                    var value = Text(row,"hash");
                    if (string.IsNullOrEmpty(value)) throw Unavailable();
                    if (value.Equals(hash,StringComparison.OrdinalIgnoreCase))
                        return !queue && Flag(row,"download_present") ? CacheStatus.Owned : CacheStatus.Pending;
                }
                if (rows.GetArrayLength() < PageSize) break;
            }
        }
        return null;
    }

    // A lost response may be a completed request. The per-account marker survives
    // a restart and prevents retry from enqueueing a second job before indexing.
    public async Task<CacheReview> ConfirmAsync(CacheReview review, string directory, CancellationToken token)
    {
        if (review.Status != CacheStatus.Cached || review.Example == null || review.Account != AccountId)
            throw Unavailable();
        var current = await InspectAsync(review.Hash, token);
        if (current.Account != review.Account) throw Unavailable();
        if (current != review) return current;
        var key = credential() ?? throw Unavailable();
        if (Scope(key) != review.Account) throw Unavailable();
        token.ThrowIfCancellationRequested();
        var marker = Receipt(directory, review);
        Directory.CreateDirectory(directory);
        try
        {
            using var record = new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            record.Flush(true);
        }
        catch (IOException) when (File.Exists(marker)) { return review with { Status = CacheStatus.Pending }; }

        bool sent = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint + "torrents/createtorrent");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
            request.Content = new MultipartFormDataContent
            {
                {new StringContent("magnet:?xt=urn:btih:" + review.Hash), "magnet"},
                {new StringContent("true"), "add_only_if_cached"},
                {new StringContent("false"), "allow_zip"},
                {new StringContent("false"), "as_queued"},
                {new StringContent("3"), "seed"}
            };
            token.ThrowIfCancellationRequested();
            if (AccountId != review.Account) throw Unavailable();
            sent = true;
            using var response = await http.SendAsync(request,token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests)
            {
                File.Delete(marker);
                if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new MusicRateLimit();
                throw Unavailable();
            }
        }
        finally { if (!sent) File.Delete(marker); }
        var after = await InspectAsync(review.Hash,token);
        return Reconcile(directory,after);
    }

    private static string Receipt(string directory, CacheReview item) =>
        Path.Combine(directory,Library.Id(item.Account,item.Hash) + ".pending");

    internal static CacheReview Reconcile(string directory, CacheReview item)
    {
        var path = Receipt(directory,item);
        if (!File.Exists(path)) return item;
        if (item.Status != CacheStatus.Owned) return item with { Status = CacheStatus.Pending };
        File.Delete(path);
        return item;
    }
}
