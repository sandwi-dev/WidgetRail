using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private sealed record Credits(string Artist, Guid? Identity, ArtistEntry[]? Items, string? Failure = null)
    {
        // The SDK retires active operations before the deactivation callback.
        // A request with no reply is distinct from a successful empty search.
        public string? Error => Failure ?? (Items == null ? "Artist lookup interrupted. Try again when you’re ready." : null);
    }
    private Credits? namesakes, discography;
    private string? creditSource;
    private bool CanCheckCredits => library.Preferences.Enabled("musicbrainz") && !IndexOnlySearch &&
        artist is { Length: > 0 and <= 160 } && lists[Page.Artist].Items.Count > 0;

    private MusicAddon? CreditSource => ArtistSources().FirstOrDefault(p => p.Key == creditSource);
    private string CreditAction => "credits." + Library.Id(artist ?? "");

    private void LoadCredits(string name, Guid? identity)
    {
        var page = identity == null ? Page.ArtistMatches : Page.Credits;
        var request = new Credits(name, identity, null);
        void Publish(Credits value)
        {
            if (identity == null) namesakes = value;
            else discography = value;
        }
        Publish(request);
        if (identity != null) creditSource = ArtistSources().FirstOrDefault()?.Key;
        Operations.RunLatest("artist.credits", async context =>
        {
            Credits result;
            try
            {
                var entries = await Eclipse.ArtistCreditsAsync(name, identity, context.CancellationToken).ConfigureAwait(false);
                result = request with { Items = entries };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                result = request with { Failure = Eclipse.Cooldowns.Waiting("musicbrainz.org")
                    ? "MusicBrainz is busy. Try again later." : "Couldn’t load artist details from MusicBrainz." };
            }
            lock (gate)
            {
                if (!context.IsCurrent || !IsActive || settingsOpen || navigation.Value.Route != page ||
                    !CanCheckCredits || !ReferenceEquals(identity == null ? namesakes : discography,request)) return;
                Publish(result);
                Refresh();
            }
        }, WidgetOperationLifetime.Active);
    }

    private void LeaveCredits(Page page)
    {
        if (page is not (Page.Credits or Page.ArtistMatches) && Operations.IsBusy("artist.credits"))
            Operations.Cancel("artist.credits");
        if (page is Page.Explore or Page.Collection or Page.ProviderAlbum or Page.Credits) return;
        discography = null;
        if (page != Page.ArtistMatches) namesakes = null;
    }

    private void CreditHeader(List<WidgetElement> body, Page page, Credits? result)
    {
        if (result == null || Operations.IsBusy("artist.credits")) return;
        if (result.Error != null)
        {
            body.Add(UI.Button("Try again",CreditAction,"credits.retry").Classes("secondary"));
            return;
        }
        if (result.Items is not { Length: >0 }) return;
        if (page == Page.ArtistMatches)
        {
            body.Add(UI.Text("Choose the artist you mean on MusicBrainz.","credits.hint").Classes("hint"));
            return;
        }
        var sources = ArtistSources().ToArray();
        var prompt = CreditSource is { } selected ? "Choose an album or artist to search " + ShortName(selected.Name) + "." :
            "Connect a search source to find music from these credits.";
        body.Add(UI.Text("Releases and credits from MusicBrainz. " + prompt,"credits.hint").Classes("hint"));
        if (sources.Length > 1 || sources.Length == 1 && CreditSource == null)
            body.Add(UI.HorizontalScroll("credits.sources", sources.Select(p =>
                UI.Button(ShortName(p.Name),"credits.source."+p.Key,"credits.source."+p.Key)
                    .Selected(p.Key==creditSource).Classes("secondary")).ToArray()).Classes("filter-scroll"));
    }
}
