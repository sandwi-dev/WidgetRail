using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private sealed record Jump(long Route, string Target, string? Origin, IndexedCollectionFocusTarget? Item);
    private Jump? jump;
    private FocusGroupEntryRequest? jumpRequest;
    private long jumpRoute;

    private Playlist? FeaturedList() => library.Playlists.LastOrDefault(p => p.Link != null && p.Entries.Length > 0)
        ?? library.Playlists.LastOrDefault(p => p.Entries.Length > 0);

    private Recording? FeaturedSong() => FeaturedList()?.Entries.FirstOrDefault() is { } id &&
        library.Songs.TryGetValue(id, out var song) && Visible(song) && CanAttempt(song) ? song : null;

    private string? TransportTarget => loaded != null ? "main.play" : pendingFile != null ? "current.more" : retryHold != null ? "current.sources" :
        library.Current is { } current && Visible(current) ? "continue" : navigation.Value.Route == Page.Home && FeaturedSong() != null ? "intro.play" : null;

    private string HeaderTarget(Page page) => page switch
    {
        Page.Search => "search",
        Page.Discover when lists[page].Items.Count > 0 => "mix.all",
        Page.Discover when library.SavedCount > 0 => "browse.albums",
        Page.Lyrics when loaded is { Lyrics.Cues.Length: > 0 } => "lyrics.follow",
        Page.Lyrics when loaded != null => "lyrics.file",
        Page.Library => "filter." + filter,
        Page.List or Page.Album or Page.Artist or Page.Mix or Page.Explore or Page.Shelf or Page.ArtistMatches or Page.Credits => "back",
        Page.Now when loaded != null => "lyrics",
        Page.Now when library.Queue.Count > 0 => "save.queue",
        Page.Review when preview != null => "save.import",
        Page.Home when lists[page].Items.Count > 0 => "albums",
        Page.Add => FirstImportAction,
        Page.Home when lists[page].Items.Count == 0 && !providers.Any(a=>!a.Native && a.Enabled) => FirstImportAction,
        _ => "settings"
    };

    private void JumpTo(WidgetActionEvent action, string? target)
    {
        if (target == null) return;
        var page = navigation.Value;
        var request = CreateFocusRequest();
        jumpRoute = page.Revision;
        if (jump is { } back && back.Route == jumpRoute && back.Target == target && action.FocusedElementId == target)
        {
            jump = null;
            jumpRequest = null;
            if (back.Item is { } item)
            {
                var source = item.CollectionId == Scroll(page.Route) ? lists.GetValueOrDefault(page.Route) :
                    rails.FirstOrDefault(r => r.Descriptor.SourceId == item.SourceId);
                if (source != null && source.Descriptor.SourceId == item.SourceId && source.Items.Count != 0)
                {
                    int index = item.Index;
                    if (source.Descriptor.QueryGeneration != item.QueryGeneration)
                    {
                        index = source.Items.ToList().FindIndex(row => row.Key == item.ItemKey);
                        if (index < 0) index = Math.Min(item.Index, source.Items.Count - 1);
                    }
                    if (index < source.Items.Count)
                        jumpRequest = request.ReturnToCollection(source, item.CollectionId,
                            source.FocusTarget(item.CollectionId, new(source.Items[index].Key), index));
                }
            }
            else if (back.Origin != null) jumpRequest = request.FocusElement("root", back.Origin);
        }
        else
        {
            jump = new(page.Revision, target, action.FocusedElementId, action.FocusedCollectionItem);
            jumpRequest = request.FocusElement("root", target);
        }
        Invalidate();
    }
}
