using System.Net;
using WidgetRail.RemoteMediaTransport;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private sealed record Shelf(MusicAddon Source, MusicShelf Row)
    {
        internal string Key => Library.Id(Source.Key, Row.Id);
    }
    private sealed class ShelfState(Shelf shelf)
    {
        internal Shelf Shelf { get; } = shelf;
        internal int Offset;
        internal bool More = true, Failed, Requested, Revisit, Replacing, Denied;
        internal long Until;
        internal string? CacheKey;
        internal AddonTrack[] Items = [];
    }
    private readonly Dictionary<string, ShelfState> pages = [];
    private readonly List<WidgetLoadedCollection<Query, Row>> rails = [];
    private int shelfStart;
    private Page? shelfRoute;
    private string? openedShelf;
    private ShelfState? CurrentShelf => openedShelf==null ? null : pages.GetValueOrDefault(openedShelf);

    private void InitializeRails()
    {
        for (int i = 0; i < 2; i++)
        {
            var index = i;
            rails.Add(CreateLoadedCollection<Query, Row>("shelf." + i, "Albums", new(Page.Home, "", true), [], new()
            {
                ItemKey = row => new(row.Key),
                PreserveOccurrences = true,
                RenderItem = (query, row, _) => RenderRow(query, row),
                ResolveArtwork = (_, row, handle, token) => row.Artwork == handle.Value ? OnResolveArtworkAsync(handle, token) :
                    ValueTask.FromResult<WidgetEncodedArtwork?>(null),
                OnAction = (query, row, action, token) =>
                {
                    using (EnterState())
                    {
                        var rail = rails[index];
                        if (IsActive && !settingsOpen && navigation.Value.Route == query.Page && rail.Context == query &&
                            rail.Items.Contains(row) && pages.TryGetValue(query.Scope, out var state) &&
                            state.Items.FirstOrDefault(i => i.Key == row.Target) is { } item)
                        {
                            if (item.Kind=="track" && action.ActionId=="open")
                                StartRemoteList(state.Items,Array.IndexOf(state.Items,item));
                            else if (item.Kind == "track") UseOnline(item, action.ActionId, false, row);
                            else
                            {
                                if (navigation.PushFromCollectionAction(Page.Collection, action, rail.Descriptor) != WidgetNavigationResult.Changed)
                                    return ValueTask.CompletedTask;
                                OpenCollection(item);
                            }
                            Refresh();
                        }
                    }
                    return ValueTask.CompletedTask;
                }
            }));
        }
    }



    private Shelf[] ShelfList(Page route)
    {
        var all = providers.Where(p => p.Enabled).SelectMany(p => p.Shelves.Select(s => new Shelf(p, s)));
        return route switch
        {
            Page.Home => all.Where(s => s.Row.Home > 0).OrderBy(s => s.Row.Home).ToArray(),
            Page.Discover => all.ToArray(),
            _ => []
        };
    }
    private void ClearShelves()
    {
        for (int i = 0; i < rails.Count; i++)
        {
            Operations.Cancel("shelf." + i);
            rails[i].Publish("clear", new(Page.Home, "", true), []);
        }
        openedShelf = null;
        pages.Clear();
        shelfStart = 0;
        shelfRoute = null;
    }

    private void SuspendShelfRequests()
    {
        // The lanes belong to viewport slots. Retire any pending write to
        // the old slot, retaining completed pages by installation and shelf.
        for (int i = 0; i < rails.Count; i++)
        {
            var cancelled = Operations.Cancel("shelf." + i);
            if (!pages.TryGetValue(rails[i].Context.Scope, out var state)) continue;
            state.Revisit = true;
            if (cancelled && state.Replacing) state.Requested = false;
        }
    }

    private FocusGroupEntryRequest? RestoreShelf(WidgetNavigationSnapshot<Page> nav)
    {
        if (nav.Route != shelfRoute || nav.CollectionReturnFocus is not { } back) return null;
        foreach (var rail in rails)
            if (rail.Items.Count != 0 && back.Resolve(rail.Descriptor.SourceId, rail.Descriptor) is { } target)
                return target;
        return null;
    }

    private void UpdateShelves(Page page)
    {
        // A detail page hides its parent's rails. Preserve the bounded pair of
        // published queries so the navigator can restore the exact occurrence.
        // Changing roots or replacing the provider registry still retires them.
        if (page==Page.Shelf && CurrentShelf != null) return;
        if (shelfRoute != null && shelfRoute == navigation.Value.RootRoute && page != shelfRoute)
        {
            SuspendShelfRequests();
            return;
        }
        if (shelfRoute != page)
        {
            if (shelfRoute != null) ClearShelves();
            if (page is not (Page.Home or Page.Discover)) return;
            shelfRoute = page;
        }
        if (!IsActive || settingsOpen) return;
        var visible = ShelfList(page).Skip(shelfStart).Take(rails.Count).ToArray();
        foreach (var key in pages.Keys.Where(k => !visible.Any(s => s.Key == k)).ToArray()) pages.Remove(key);
        for (var i = 0; i < visible.Length; i++)
        {
            var shelf = visible[i];
            if (!pages.TryGetValue(shelf.Key, out var state))
                state = pages[shelf.Key] = new(shelf);
            if (rails[i].Context.Scope != shelf.Key)
                PublishShelf(i, state);
            if (state.Revisit)
            {
                state.Revisit = false;
                var active = Eclipse.ActiveSource(shelf.Source);
                if (state.CacheKey != null && state.CacheKey != ShelfCache.PageKey(active,shelf.Row))
                {
                    // Network-specific options have changed. Old rows must not
                    // retain a URL intended for a different connection.
                    state = pages[shelf.Key] = new(shelf);
                    PublishShelf(i,state);
                }
                else if (!state.Failed && state.Until <= Shelves.Clock())
                    state.Requested = false;
            }
            if (!state.Requested && !state.Failed) FetchShelf(i, state, first:true);
        }
    }

    private void PublishShelf(int slot, ShelfState state)
    {
        if (shelfRoute is not { } page) return;
        var key = state.Shelf.Key;
        var rows = OnlineRows(state.Items).Select(r => r with { Key = r.Target }).ToArray();
        rails[slot].Publish("row." + key, new(page, key, true),rows);
        if (navigation.Value.Route==Page.Shelf && state==CurrentShelf)
            lists[Page.Shelf].Publish("Shelf."+key,new(Page.Shelf,key),rows);
    }

    private void FetchShelf(int slot, ShelfState state, bool first)
    {
        var shelf = state.Shelf;
        var active = Eclipse.ActiveSource(shelf.Source);
        var key = ShelfCache.PageKey(active,shelf.Row);
        var epoch = Shelves.Generation;
        int offset = first ? 0 : state.Offset;
        bool refresh = first && state.Offset>0;
        state.Requested = true;
        state.Failed = state.Denied = false;
        state.Replacing = first;
        state.CacheKey = key;
        Operations.RunLatest("shelf." + slot, async context =>
        {
            var token = context.CancellationToken;
            bool Current() => context.IsCurrent && pages.GetValueOrDefault(shelf.Key)==state &&
                rails[slot].Context.Scope==shelf.Key && IsActive && !settingsOpen;
            try
            {
                if (first && !refresh && await Task.Run(()=>Shelves.Restore(key,epoch),token).ConfigureAwait(false) is { } saved)
                {
                    var cached = saved.Items.Select(item=>new AddonTrack(shelf.Source,item.Id,
                        new(item.Title,item.Artist,item.Album,Isrc:item.Isrc,DurationMs:item.Duration,Tagged:true),
                        null,null,shelf.Row.Type,item.Explicit) { ShelfCover=item.Cover }).ToArray();
                    using (EnterState())
                    {
                        if (!Current() || epoch != Shelves.Generation) return;
                        state.Until = saved.Until;
                        state.Items = cached;
                        state.More = saved.More;
                        state.Offset = 100;
                        PublishShelf(slot,state);
                        if (saved.Until > Shelves.Clock()) return;
                        refresh = true;
                        Invalidate();
                    }
                }
                var (batch,more,seconds) = await Eclipse.ShelfAsync(active,shelf.Row,offset,token,refresh)
                    .ConfigureAwait(false);
                var until = Shelves.Clock()+seconds;
                if (first) await Task.Run(()=>Shelves.Save(key,batch,more,until,epoch,token),token).ConfigureAwait(false);
                using (EnterState())
                {
                    if (!Current()) return;
                    var previous = first ? Array.Empty<AddonTrack>() : state.Items;
                    var seen = previous.Select(i=>i.Key).ToHashSet();
                    var fresh = batch.Where(t=>seen.Add(t.Key)).Select(t=>t with { Provider=shelf.Source }).ToArray();
                    state.Items = previous.Concat(fresh).TakeLast(200).ToArray();
                    state.More = more && fresh.Length != 0;
                    state.Offset = offset + 100;
                    if (first) state.Until = until;
                    PublishShelf(slot,state);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                using (EnterState())
                {
                    if (!Current()) return;
                    state.Failed = true;
                    if (ex is PublicMediaException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized }
                        or HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
                    {
                        state.Denied = state.Replacing = true;
                        state.Items = [];
                        state.Offset = 0;
                        Shelves.Forget(key,epoch);
                        PublishShelf(slot,state);
                    }
                }
            }
        });
    }

    private bool ShelfAction(Page page, string action)
    {
        var all = ShelfList(page);
        if (action is "shelves.next" or "shelves.back")
        {
            var next = shelfStart + (action == "shelves.next" ? 2 : -2);
            if (next < 0 || next >= all.Length) return false;
            ClearShelves();
            shelfStart = next;
            return true;
        }
        for (int i = 0; i < 2 && shelfStart + i < all.Length; i++)
        {
            var shelf = all[shelfStart + i];
            if (action == "shelf.more." + shelf.Key && pages.TryGetValue(shelf.Key, out var state) &&
                (state.More || state.Failed) && !Operations.IsBusy("shelf." + i))
            { FetchShelf(i, state, first:state.Failed && state.Replacing); return true; }
            if (action != "shelf.home." + shelf.Key && action != "shelf.first." + shelf.Key) continue;
            var order = ShelfList(Page.Home).Select(s => s.Key).ToList();
            order.Remove(shelf.Key);
            if (action == "shelf.first." + shelf.Key) order.Insert(0, shelf.Key);
            else if (shelf.Row.Home == 0) order.Add(shelf.Key);
            CommitSources(providers.Select(a => a with
            {
                Shelves = a.Shelves.Select(s => s with
                {
                    Home = order.IndexOf(Library.Id(a.Key, s.Id)) + 1
                }).ToArray()
            }).ToArray(), shelvesOnly: true);
            return true;
        }
        return false;
    }

    private void AddShelves(List<WidgetElement> body, Page page)
    {
        var all = ShelfList(page);
        for (int i = 0; i < 2 && i + shelfStart < all.Length; i++)
        {
            var shelf = all[i + shelfStart];
            if (!pages.TryGetValue(shelf.Key, out var state)) continue;
            var busy = Operations.IsBusy("shelf." + i);
            if (!busy && !state.Failed && state.Items.Length == 0) continue;
            var key = "shelf." + i;
            List<WidgetElement> title =
            [
                UI.Stack(key + ".credit",
                    UI.Text(shelf.Row.Name, key + ".name").Classes("label"),
                    UI.Text(shelf.Source.Name, key + ".provider").Classes("credit")).Classes("stretch")
            ];
            if (state.Items.Length>0)
                title.Add(Destination("See all","shelf.all."+shelf.Key,key+".all"));
            if (busy) title.Add(UI.LoadingIndicator(key + ".wait"));
            else if (state.More || state.Failed) title.Add(UI.Button(state.Failed ? "Retry" : "More", "shelf.more." + shelf.Key, key + ".more").Classes("secondary"));
            if (page == Page.Discover || shelf.Row.Home > 1)
            {
                var label = page == Page.Home ? "Move first" : shelf.Row.Home > 0 ? "Hide on Home" : "Show on Home";
                var command = (page == Page.Home ? "shelf.first." : "shelf.home.") + shelf.Key;
                title.Add(UI.CommandMenu("Shelf", [new("placement."+shelf.Key, label, command)], key+".toggle",
                    WidgetPlayerTimeline.Label("Shelf options · "+shelf.Row.Name)).Classes("secondary"));
            }
            body.Add(UI.Row(key + ".title", title.ToArray()).Classes("section-header"));
            if (state.Denied)
                body.Add(UI.Text("Access was refused. Check this source in Settings.",key+".problem").Classes("hint"));
            else if (state.Failed && state.Items.Length>0)
                body.Add(UI.Text(state.Replacing ? "Showing saved results. Couldn’t refresh this shelf." :
                    "Couldn’t load more results.",key+".problem").Classes("hint"));
            if (state.Items.Length > 0) body.Add(UI.CollectionList(key, rails[i], 142, shelf.Row.Name, ScrollAxis.Horizontal).Classes("album-rail"));
        }
        if (all.Length > 2)
            body.Add(UI.Row("more.rows", UI.Button("Previous shelves", "shelves.back", "shelves.back").Disabled(shelfStart == 0).Classes("secondary"),
                UI.Button("More shelves", "shelves.next", "shelves.next").Disabled(shelfStart + 2 >= all.Length).Classes("secondary")).Classes("filters"));
    }
}
