using System.Text.Json;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WindowsSpotifyProvider;

// Keep read-only transfers separate from playback paging. Playback skips
// unsupported items, whereas an import must account for every position.
internal sealed partial class SpotifyLibraryApi
{
    private static string Text(JsonElement row,string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name,out var field) && field.ValueKind == JsonValueKind.String
            ? WidgetPlayerTimeline.Label(field.GetString()) : "";
    private static JsonElement Field(JsonElement row,string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name,out var value) ? value : default;

    private async Task<JsonElement> ReadPage(SpotifyIntegrationIdentity identity, string account,
        string path, CancellationToken token, bool liked = false)
    {
        var response = await _sender.SendAsync(identity, new(HttpMethod.Get,
            new Uri("https://api.spotify.com/v1/" + path),
            liked ? WindowsSpotifyPlatformBackend.LibraryReadScope : WindowsSpotifyPlatformBackend.PlaylistReadPrivateScope,
            ExpectedAccount:account),token).ConfigureAwait(false);
        SpotifyResponseParser.EnsureSuccess(response);
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }

    private static int Page(JsonElement json, int offset, int? total, int max)
    {
        var count = json.GetProperty("total").GetInt32();
        var size = json.GetProperty("items").GetArrayLength();
        if (count < 0 || count > max || json.GetProperty("offset").GetInt32() != offset ||
            size > 50 || offset + size > count || size == 0 && offset != count ||
            total.HasValue && count != total)
            throw new TransferProblem("The collection changed or exceeds the import limit. Retry or import an account export.");
        return count;
    }

    internal async Task<ExportMenu> CollectionsAsync(SpotifyIntegrationIdentity identity,string account,CancellationToken token)
    {
        List<ExportChoice> lists = [new("liked","Liked Songs")];
        try
        {
            var me = Text(await ReadPage(identity,account,"me",token),"id");
            if (me.Length == 0) throw new InvalidDataException();
            int offset = 0;
            int? total = null;
            do
            {
                var page = await ReadPage(identity, account, FormattableString.Invariant($"me/playlists?offset={offset}&limit=50"), token);
                total = Page(page,offset,total,5000);
                foreach(var row in page.GetProperty("items").EnumerateArray())
                {
                    offset++;
                    if (Text(Field(row,"owner"),"id") != me) continue;
                    string id = Text(row,"id"), name = Text(row,"name");
                    if (id.Length == 0 || name.Length == 0 || !id.All(char.IsAsciiLetterOrDigit)) continue;
                    lists.Add(new(id,name,Text(row,"snapshot_id")));
                }
            } while (offset < total);
            return new(account,lists.ToArray(),"Only playlists you own are listed.");
        }
        catch (Exception e) when (e is SpotifyProviderException or InvalidDataException or HttpRequestException or JsonException)
        {
            return new(account,[lists[0]],"Could not verify playlist ownership. Reconnect Spotify or use a downloaded export.");
        }
    }

    internal async Task<MusicTransfer> ReadAsync(SpotifyIntegrationIdentity identity,ExportMenu menu,ExportChoice choice,CancellationToken token)
    {
        bool liked = choice.Id == "liked";
        if (!menu.Choices.Contains(choice)) throw new InvalidDataException();
        SpotifyApiValidation.ValidateOpaqueId(choice.Id,"collection");
        async Task VerifyOwner()
        {
            var details = await ReadPage(identity,menu.Account,$"playlists/{choice.Id}?fields=owner(id),snapshot_id",token);
            var me = Text(await ReadPage(identity,menu.Account,"me",token),"id");
            if (me.Length == 0 || Text(Field(details,"owner"),"id") != me ||
                string.IsNullOrEmpty(choice.Snapshot) || Text(details,"snapshot_id") != choice.Snapshot)
                throw new TransferProblem("This playlist changed or belongs to another account. Refresh and choose again.");
        }
        if (!liked) await VerifyOwner();
        var path = liked ? "me/tracks" : $"playlists/{choice.Id}/items";
        List<TransferTrack> tracks = [];
        int? total = null;
        do
        {
            var page = await ReadPage(identity,menu.Account,
                FormattableString.Invariant($"{path}?limit=50&offset={tracks.Count}"),token,liked);
            total = Page(page,tracks.Count,total,MusicTransfer.MaximumTracks);
            foreach(var row in page.GetProperty("items").EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var song = Field(row,"item");
                if (song.ValueKind == JsonValueKind.Undefined) song = Field(row,"track");
                var id = Text(song,"id");
                var title = Text(song,"name");
                if (Text(song,"type") != "track" || id.Length == 0 || title.Length == 0 || !id.All(char.IsAsciiLetterOrDigit))
                {
                    tracks.Add(new($"unavailable-{tracks.Count}", "Unavailable Spotify entry", Unavailable:true));
                    continue;
                }
                var artists = Field(song,"artists");
                var artist = artists.ValueKind == JsonValueKind.Array ? WidgetPlayerTimeline.Label(
                    string.Join(", ",artists.EnumerateArray().Select(a=>Text(a,"name")))) : "";
                var duration = Field(song,"duration_ms");
                tracks.Add(new(id,title,artist,Text(Field(song,"album"),"name"),
                    duration.ValueKind == JsonValueKind.Number && duration.TryGetInt64(out var ms) ? ms : 0,
                    Text(Field(song,"external_ids"),"isrc")));
            }
        } while(tracks.Count < total);
        if (tracks.Count == 0) throw new TransferProblem("This collection is empty. Choose another.");
        if (!liked) await VerifyOwner();
        return new(menu.Account, choice.Id, choice.Label, tracks.ToArray());
    }
}
