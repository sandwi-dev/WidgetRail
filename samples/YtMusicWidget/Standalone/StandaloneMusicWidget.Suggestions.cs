using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class StandaloneMusicWidget
{
    // The provider caps keyword queries separately from the length of shared links.
    private const int MaximumSearchLength = 96;
    private readonly List<string> _recentSearches = [];
    private string _suggestionSource = "music.search.initial";
    private TextSuggestionCatalog _suggestions = new([]);

    private static bool IsLink(string text) => text.Contains("://", StringComparison.Ordinal);

    // Only the playlist ID goes to the existing catalogue provider. Never fetch pasted URLs.
    private static string? PlaylistId(string input)
    {
        if (!IsLink(input) || input.Length > TextSuggestionContract.MaximumQueryLength || input.Any(char.IsControl) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            !url.IsDefaultPort || url.UserInfo.Length != 0 || url.AbsolutePath != "/playlist" ||
            url.Host is not ("music.youtube.com" or "www.youtube.com" or "youtube.com" or "m.youtube.com"))
            return null;

        string? id = null;
        foreach (var part in url.Query.TrimStart('?').Split('&'))
        {
            if (!part.StartsWith("list=", StringComparison.Ordinal)) continue;
            var candidate = part[5..];
            if (id != null || candidate.Length is 0 or > 128 ||
                !candidate.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
            id = candidate;
        }
        return id;
    }

    private void RefreshSuggestions()
    {
        // Rebuilt only after catalogue changes, not on keystrokes or playback ticks.
        // Local fallback when the provider is unavailable or has no suggestions.
        var names = _recentSearches.Concat(_sections.Values.SelectMany(section => section.Items.Select(entry => entry.Item.Title)))
            .Concat(_service.State.Queue.Select(item => item.Title))
            .Where(name => !string.IsNullOrWhiteSpace(name) && name.Length <= MaximumSearchLength && !name.Any(char.IsControl))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(TextSuggestionCatalog.MaximumEntries);
        _suggestions = new(names.Select((name, index) => new TextSuggestion("music.name." + index, name, name))
            .Where(item => TextSuggestionContract.IsValid(new([item]), 1, MaximumSearchLength)));
        _suggestionSource = "music.search." + Guid.NewGuid().ToString("N");
    }

    public override async ValueTask<TextSuggestionResult> OnSuggestTextAsync(TextSuggestionQuery query, CancellationToken cancellationToken)
    {
        TextSuggestionCatalog catalog;
        long account;
        lock (_gate)
        {
            if (!Current() || IsLink(query.Text) || query.Text.Length > MaximumSearchLength) return TextSuggestionResult.NotAvailable;
            catalog = _suggestions;
            account = _service.State.RatingGeneration;
        }
        IReadOnlyList<string> remote = [];
        try { remote = await _service.SearchSuggestionsAsync(query.Text, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or TimeoutException) { }
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            if (!Current() || account != _service.State.RatingGeneration) return TextSuggestionResult.NotAvailable;
        // Keep provider order and whole-query semantics; music suggestions need not
        // start with the literal query (spelling corrections are useful here).
        var items = remote.Take(32).Where(value => !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumSearchLength && value.Length <= query.MaximumValueLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select((value, index) => new TextSuggestion("music.remote." + index, value, value))
            .Where(item => TextSuggestionContract.IsValid(new([item]), 1, query.MaximumValueLength))
            .Take(query.MaximumResults).ToArray();
        return items.Length > 0 ? new(items) : catalog.Search(query, cancellationToken);

        bool Current() => IsActive && _panel is null && _tab == "search" && query.FieldId == "search" && query.SourceKey == _suggestionSource;
    }
}
