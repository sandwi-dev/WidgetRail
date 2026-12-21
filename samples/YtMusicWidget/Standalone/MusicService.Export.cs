using System.Text.Json;
using System.Text.Json.Nodes;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class MusicService : IMusicExportSource
{
    private async Task<JsonElement> ExportCallAsync(string kind, string? account, CancellationToken token,
        string? key = null, string? ticket = null, int offset = 0)
    {
        await InitializeAsync(token).ConfigureAwait(false);
        long generation;
        lock (_gate)
        {
            if (!_state.Connected || _ratingAccountChanging)
                throw new TransferProblem("Close this window, sign in under YouTube Music settings, then return to Music Library.");
            generation = _providerAccountGeneration;
        }
        var page = await _backend!.CallAsync("export_collection", new JsonObject
        {
            ["accountGeneration"] = generation, ["scope"] = account, ["kind"] = kind,
            ["key"] = key, ["ticket"] = ticket, ["offset"] = offset,
        },token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        lock (_gate)
            if (!_state.Connected || _ratingAccountChanging || generation != _providerAccountGeneration)
                throw new TransferProblem("Your account changed. Refresh the list to continue.");
        return page;
    }

    private async Task<string> ExportScopeAsync(CancellationToken token) =>
        (await ExportCallAsync("scope",null,token).ConfigureAwait(false)).GetProperty("scope").GetString()
            ?? throw new InvalidDataException();

    async Task<bool> IMusicExportSource.IsExportAccountAsync(string account,CancellationToken token) =>
        await ExportScopeAsync(token).ConfigureAwait(false) == account;

    async Task<ExportMenu> IMusicExportSource.CollectionsAsync(CancellationToken token)
    {
        var scope = await ExportScopeAsync(token).ConfigureAwait(false);
        var data = await ExportCallAsync("menu",scope,token).ConfigureAwait(false);
        var choices = data.GetProperty("choices").EnumerateArray()
            .Select(row => new ExportChoice(row.GetProperty("id").GetString()!,
                WidgetPlayerTimeline.Label(row.GetProperty("name").GetString(), "Untitled")))
            .ToArray();
        return new(scope, choices, data.GetProperty("limited").GetBoolean()
            ? "Showing the first 2,000 playlists and albums. Use an export for more." : null);
    }

    async Task<MusicTransfer> IMusicExportSource.ReadCollectionAsync(ExportMenu menu,ExportChoice choice,CancellationToken token)
    {
        if (!menu.Choices.Contains(choice)) throw new InvalidDataException();
        var data = await ExportCallAsync("tracks",menu.Account,token,key:choice.Id).ConfigureAwait(false);
        var total = data.GetProperty("total").GetInt32();
        int? reported = data.TryGetProperty("reported", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var expected) ? expected : null;
        if (total == 0 && reported > 0)
            throw new TransferProblem("YouTube Music did not return the listed entries. Retry or choose a Takeout export.");
        if (total == 0) throw new TransferProblem("This collection is empty. Try another.");
        if (total is < 0 or > MusicTransfer.MaximumTracks) throw new InvalidDataException();
        string? ticket = data.GetProperty("ticket").GetString();
        List<TransferTrack> tracks = new(total);
        while (true)
        {
            if (string.IsNullOrEmpty(ticket) || data.GetProperty("ticket").GetString() != ticket ||
                data.GetProperty("total").GetInt32() != total) throw new InvalidDataException();
            var items = data.GetProperty("tracks");
            if (items.GetArrayLength() != Math.Min(256,total - tracks.Count)) throw new InvalidDataException();
            foreach (var item in items.EnumerateArray())
            {
                string Text(string key) => item.TryGetProperty(key,out var prop) ? WidgetPlayerTimeline.Label(prop.GetString()) : "";
                tracks.Add(new(Text("id"),Text("title"),Text("artist"),Text("album"),
                    item.TryGetProperty("ms",out var ms) ? ms.GetInt64() : 0,
                    Unavailable:item.TryGetProperty("unavailable",out var missing) && missing.GetBoolean()));
            }
            if (tracks.Count == total) break;
            data = await ExportCallAsync("continue",menu.Account,token,ticket:ticket,offset:tracks.Count).ConfigureAwait(false);
        }
        return new(menu.Account,choice.Id,choice.Label,tracks.ToArray()) { ReportedCount = reported };
    }
}
