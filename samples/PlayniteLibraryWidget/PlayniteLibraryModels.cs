using System.Security.Cryptography;
using System.Text;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed record PlayniteLibraryItem(
    WidgetAppLibraryItem Value,
    WidgetCollectionItemKey Key)
{
    internal static PlayniteLibraryItem From(WidgetAppLibraryItem item) =>
        new(item, PlayniteLibraryIdentity.Key(item.SavedId));

    internal PlayniteLibraryItem WithProjectedValue(WidgetAppLibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!string.Equals(Value.SavedId, item.SavedId, StringComparison.Ordinal) ||
            Key != PlayniteLibraryIdentity.Key(item.SavedId))
            throw new InvalidOperationException(
                "A projected Playnite item cannot change its exact saved identity or key.");
        return new(item, Key);
    }

    internal WidgetAppLibraryPresentation Presentation => Value.Presentation;
}

internal sealed record PlayniteLibraryDisplayItem(
    string SavedId,
    string DisplayName,
    string SourceAttribution);

internal sealed record PlayniteLibraryFixedRows(
    IReadOnlyList<PlayniteLibraryItem> Recent,
    IReadOnlyList<PlayniteLibraryItem> Manual,
    IReadOnlyList<PlayniteLibraryItem> TitleMatches)
{
    internal static PlayniteLibraryFixedRows Empty { get; } = new([], [], []);
    internal IEnumerable<PlayniteLibraryItem> All => Recent.Concat(Manual).Concat(TitleMatches);
}

internal sealed record PlayniteLibraryBrowseReload(long AttemptId);

internal sealed record PlayniteLibraryQueryCount(long Generation, int? Count);

internal sealed record PlayniteLibraryIndexedBrowseState
{
    internal long CatalogRevision { get; init; }
    internal PlayniteLibraryBrowseContent? Publication { get; init; }
    internal WidgetPagedResourceStatus Status { get; init; } = WidgetPagedResourceStatus.NotLoaded;
    internal WidgetResourceError? Error { get; init; }
    internal long Attempt { get; init; }
    internal PlayniteLibraryCollectionState? Selection { get; init; }
    internal string? Category { get; init; }
}

internal sealed record PlayniteLibraryIndexedHomeState
{
    internal long CatalogRevision { get; init; }
    internal PlayniteLibraryHomeContent? Publication { get; init; }
    internal WidgetPagedResourceStatus Status { get; init; } = WidgetPagedResourceStatus.NotLoaded;
    internal WidgetResourceError? Error { get; init; }
    internal long Attempt { get; init; }
    internal PlayniteLibraryCollectionState? Selection { get; init; }
}

internal sealed class PlayniteLibraryActionFeedback(
    string title,
    string message,
    bool succeeded,
    string scopeId)
{
    internal string Title { get; } = title;
    internal string Message { get; } = message;
    internal bool Succeeded { get; } = succeeded;
    internal string ScopeId { get; } = scopeId;
}

internal enum DiscordStartState { Idle, Starting, Retry, ReadFailed }

internal sealed record PlayniteLibraryRenderState
{
    internal Integrations.DiscordActivitySummary? DiscordSummary { get; init; }
    internal string? DiscordActionNotice { get; init; }
    internal string? DiscordPanelGame { get; init; }
    internal DiscordStartState DiscordStart { get; init; }
    internal bool DiscordWide { get; init; }
    internal bool DiscordSummaryChecked { get; init; }
    internal bool DiscordProviderRunning { get; init; }
    internal bool DiscordNeedsConsent { get; init; }
    internal CaptureGameChooser? GameChooser { get; init; }
    internal PlayniteCaptureDraft CaptureSettings { get; init; } = new(false, new Dictionary<string, System.Text.Json.JsonElement>());
    internal PlayniteProgressState Progress { get; init; } = new();
    internal bool SetupDialogOpen { get; init; }
    // Focus-group request IDs are monotonic across every page and modal in
    // this widget, not independently within each destination.
    internal PlayniteLibraryFilterDraft? FilterDraft { get; init; }
    internal PlayniteAchievementHubState AchievementHub { get; init; } = new();
    // Collection is the Home route's independent query/selection model.
    internal required PlayniteLibraryCollectionState Collection { get; init; }
    internal required PlayniteLibraryCollectionState BrowseCollection { get; init; }
    internal PlayniteLibraryIndexedHomeState IndexedHome { get; init; } = new();
    internal PlayniteLibraryIndexedBrowseState IndexedBrowse { get; init; } = new();
    internal long CatalogChangeRevision { get; init; }
    internal required WidgetAppLibraryQuery HiddenQuery { get; init; }
    internal PlayniteLibraryFixedRows FixedRows { get; init; } =
        PlayniteLibraryFixedRows.Empty;
    internal IReadOnlyList<WidgetAppLibrarySource> SourceObservations { get; init; } = [];
    internal string? ActiveCategoryId { get; init; }
    internal long FixedRowsRevision { get; init; }
    internal string? PendingRestoredSavedId { get; init; }
    internal bool PreferLibraryContentFocus { get; init; }
    internal PlayniteLibraryItem? DetailsItem { get; init; }
    internal PlayniteLibraryGameTarget? DetailsCapturedTarget { get; init; }
    internal PlayniteDetailsExtras DetailsExtras { get; init; } = new();
    internal long DetailsGeneration { get; init; }
    internal long DetailsOpening { get; init; }
    internal WidgetNavigationSnapshot<PlayniteLibraryRoute>? DetailsParent { get; init; }
    internal string DetailsScopePrefix { get; init; } = "playnite-library.details." + Guid.NewGuid().ToString("N");
    internal bool DetailsLoading { get; init; }
    internal string? DetailsError { get; init; }
    internal bool SearchFocusPending { get; init; }
    internal bool SearchExpanded { get; init; }
    internal string? BrowseInitialFocusId { get; init; }
    internal WidgetFocusRequest? ContentEntryRequest { get; init; }
    internal string? ContentEntryScopeId { get; init; }
    internal PlayniteLibraryBrowseReload? ActiveBrowseReload { get; init; }
    internal PlayniteLibraryQueryCount? HomeGameCount { get; init; }
    internal PlayniteLibraryQueryCount? BrowseGameCount { get; init; }
    internal string? HeroSavedId { get; init; }
    internal int HeroIndex { get; init; }
    internal string? BrowseHeroSavedId { get; init; }
    internal int BrowseHeroIndex { get; init; }
    internal bool OrganizationBusy { get; init; }
    internal PlayniteLibraryActionFeedback? ActionFeedback { get; init; }
    internal string Status { get; init; } = "Playnite Library loads when visible";
    internal string? LaunchingSavedId { get; init; }
    internal PlayniteLaunchPrompt? LaunchPrompt { get; init; }
    internal WindowAccessPrompt? WindowAccess { get; init; }
    internal PlayniteLibraryItem? LaunchSplash { get; init; }
    internal IReadOnlyDictionary<string, long>? RunningSince { get; init; }
    internal IReadOnlyDictionary<string, string>? RunningNames { get; init; }
    internal bool ManagingPlayingCards { get; init; }
    internal string? HiddenCardFocusOrigin { get; init; }
    internal WidgetFocusRequest? PlayingEntry { get; init; }
    internal string? PlayingGame { get; init; }
    internal PlayingReader? NewsReader { get; init; }
    internal IReadOnlySet<string>? RunningGames { get; init; }
    internal IReadOnlyDictionary<string, string>? RunningProcesses { get; init; }
    internal PlayniteBridgeConnectionKind PlayniteKind { get; init; } =
        PlayniteBridgeConnectionKind.NotConfigured;
    internal string PlayniteCode { get; init; } = "credential_missing";
    internal bool PlayniteBusy { get; init; }
    internal PlayniteSetupView Setup { get; init; } = new();
    internal bool SetupRequired { get; init; }
    internal PlayniteLibraryConnectionFeedback? PlayniteFeedback { get; init; }

    internal static PlayniteLibraryRenderState Initial(WidgetAppLibraryQuery query) => new()
        {
            Collection = new(query),
            BrowseCollection = new(query with { InstalledOnly = false }),
            HiddenQuery = query,
        };
}

internal sealed record PlayniteLibraryFilterDraft(PlayniteLibraryCollectionState Collection, string? CategoryId);

internal enum PlayniteLibraryRoute
{
    // Library is cinematic Home. Browse owns query/filtering; dedicated
    // routes own Categories, Hidden games, and Playnite connection.
    Library,
    Browse,
    Achievements,
    Hidden,
    Categories,
    PlayniteConnection,
    GameDetails,
    Settings,
}

internal enum PlayniteLibraryLaunchState
{
    RequestAccepted,
    LauncherStarted,
    Running,
    Failed,
    Ended,
}

internal static class PlayniteLibraryIdentity
{
    internal static WidgetCollectionItemKey Key(string savedId) =>
        new("game." + Hash(savedId));

    internal static string FocusId(string mode, WidgetCollectionItemKey key) =>
        $"playnite-library.item.{mode}.{key.Value}";

    internal static string GroupId(string first, string second) =>
        "variant." + Hash(string.CompareOrdinal(first, second) <= 0
            ? first + "\0" + second : second + "\0" + first);

    internal static string SourceKey(string source) => "source." + Hash(source);

    private static string Hash(string value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 10))
        .ToLowerInvariant();
}
