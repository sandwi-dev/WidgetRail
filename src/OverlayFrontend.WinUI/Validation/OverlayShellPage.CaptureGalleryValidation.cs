using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Collections;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Explicit own-app smoke test: real widget/provider/authority. The opt-in
    // favorite lane requires staged copied metadata; originals stay read-only.
    internal void EnableCaptureGalleryValidation(string output)
    {
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var path = Path.GetFullPath(output);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var checks = new List<string>();
            var step = "startup";
            Exception? failure = null;
            object? failedState = null;
            object? actionGeometry = null;
            MediaPlayerView? testedMedia = null;
            FrameworkElement? testedPlane = null;
            var originalPlayers = 0;
            var appliedFilter = false;
            var cacheReturn = Environment.GetCommandLineArgs().Contains("--capture-cache-return-only");
            var favoriteOnly = cacheReturn || Environment.GetCommandLineArgs().Contains("--capture-favorite-continuity-only");
            string[]? favoriteIds = null;
            Func<object>? favoriteDiagnostic = null;
            WidgetIndexedCollectionView? favoriteGallery = null;
            var favoriteObservations = new List<object>();
            var favoriteTrace = new List<string>();
            try
            {
                if (startup is not null) await startup;
                if (favoriteOnly)
                {
                    using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(options.SettingsRoot, "capture-favorite-fixture.json")));
                    var guard = fixture.RootElement;
                    if (guard.GetProperty("Schema").GetInt32() != 1 || !guard.GetProperty("AllowMetadataMutation").GetBoolean() ||
                        !Path.GetFullPath(guard.GetProperty("ProfilePath").GetString()!).Equals(Path.GetFullPath(options.SettingsRoot), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Favorite validation requires its explicitly staged isolated profile.");
                    favoriteIds = guard.GetProperty("CaptureIds").EnumerateArray().Select(value => value.GetString()!).ToArray();
                    if (favoriteIds.Length < 2 || favoriteIds.Any(id => !CaptureLimits.ValidToken(id)) || favoriteIds.Distinct().Count() != favoriteIds.Length)
                        throw new InvalidOperationException("Favorite fixture needs at least two exact copied captures.");
                }
                var spacing = Environment.GetCommandLineArgs().Contains("--capture-month-spacing");
                if (spacing) ControllerTestProfile(path);
                var widgetId = (favoriteOnly || spacing) && catalogItems.Any(item => item.Id == "capture-replay-fixture")
                    ? "capture-replay-fixture"
                    : catalogItems.Any(item => item.Id == "capture-library") ? "capture-library" : "widgetrail.firstparty.capture-library";
                if (owner is null || !catalogItems.Any(item => item.Id == widgetId))
                    throw new InvalidOperationException("The production Capture Library must be installed for this smoke test.");
                await SelectAsync(widgetId, true);
                await Until(() => MainFocusEnabled && Node("capture-library.entries")?.IndexedCollection is { Count: > 0 });
                await Until(() => !startupPresentationPending && startupIndicator?.IsShowing != true && StartupContentStage.IsHitTestVisible);
                App.Window!.Activate();
                await Until(() => App.Window is MainWindow { ValidationOwnsForeground: true });
                Check(activeWidget == widgetId, "The real first-party Capture Library is active with its actual broker data");
                Check(Node("capture-library.active.type") is null, "Smoke starts with the existing All captures media filter");
                if (spacing)
                {
                    if (widgetId != "capture-replay-fixture") throw new InvalidOperationException("Use the synthetic replay gallery");
                    await CheckMonthSpacing();
                }
                else if (Environment.GetCommandLineArgs().Contains("--capture-manual-refresh"))
                {
                    step = "refresh gallery";
                    ControllerTestProfile(path);
                    const string grid = "capture-library.entries";
                    var current = Node(grid)!.IndexedCollection!;
                    var panel = surface!;
                    if (Environment.GetCommandLineArgs().Contains("--gallery-image")) await SaveGalleryImageAsync(path);
                    await Until(() => Walk(panel).OfType<WidgetGroupHeader>().Any(h => h.IsFirst && h.IsLoaded));
                    var header = Walk(panel).OfType<WidgetGroupHeader>().First(h => h.IsFirst && h.IsLoaded);
                    Check(header.Margin.Top == 0, "First logical month omits the inter-group gap.");
                    Check(Walk(panel).OfType<WidgetGroupHeader>().Where(h => !h.IsFirst).All(h => h.Margin.Top == 16),
                        "Subsequent month separators keep their margin.");
                    var pointer = Environment.GetCommandLineArgs().Contains("--capture-refresh-pointer");
                    var more = Walk(panel).OfType<Control>().Single(control =>
                        AutomationProperties.GetAutomationId(control) == "Widget.capture-library.more");
                    double HeaderY() => Walk(panel).OfType<WidgetGroupHeader>().First(h => h.IsFirst && h.IsLoaded)
                        .TransformToVisual(panel).TransformPoint(new(0, 0)).Y;
                    var before = HeaderY();
                    const string refreshId = "Widget.capture-library.more.Option.refresh";
                    if (pointer)
                    {
                        await Validation.NativeContextProbeInput.ClickWindowElementAsync((nint)hostWindow, more);
                        await Until(() => FocusId() == refreshId &&
                            FocusManager.GetFocusedElement(XamlRoot) is FrameworkElement { IsLoaded: true, ActualWidth: > 0 });
                        var menuItem = (FrameworkElement)FocusManager.GetFocusedElement(XamlRoot);
                        await Validation.NativeContextProbeInput.ClickWindowElementAsync((nint)hostWindow, menuItem);
                    }
                    else
                    {
                        Check(panel.FocusHostTarget("capture-library.more"), "Refresh command source can take focus");
                        await Button(ControllerButton.A);
                        await Until(() => FocusId() == refreshId);
                        await Button(ControllerButton.A);
                    }
                    await Until(() => Node("capture-library.refresh.done") != null ||
                        Node("capture-library.refresh.spinner") != null);
                    panel.UpdateLayout();
                    var busy = Node("capture-library.refresh.spinner") != null;
                    Check(Math.Abs(HeaderY() - before) < 1, $"First {(busy ? "progress" : "completion")} frame retains heading position");
                    await Until(() => Node("capture-library.refresh.done") != null);
                    panel.UpdateLayout();
                    Check(Math.Abs(HeaderY() - before) < 1, "Toast does not shift the gallery");
                    Check(Node("capture-library.refresh.spinner") is null &&
                        Node(grid)?.IndexedCollection is { } after && after.Count == current.Count &&
                        after.QueryGeneration == current.QueryGeneration, "Completion toast retains the same gallery query.");
                    await Until(() => Node("capture-library.refresh.done") == null);
                    if (pointer)
                        Check(!panel.HasTransientControl && more.IsEnabled, "Pointer refresh closes the menu and leaves its source usable.");
                    else
                        Check(FocusId() == "Widget.capture-library.more", "Returning from Refresh keeps menu focus.");
                }
                else if (Environment.GetCommandLineArgs().Contains("--capture-selection-churn"))
                    await SelectionChurnAsync();
                else if(Environment.GetCommandLineArgs().Contains("--capture-selection-navigation"))
                    await SelectionNavigationAsync();
                else if(favoriteOnly) await FavoriteContinuityAsync();
                else if(Environment.GetCommandLineArgs().Contains("--capture-detail-focus-only"))
                    await DetailFocusAsync();
                else
                {
                originalPlayers = MediaPlayerView.ResidentPlayers;

                step = "native clip filter";
                Check(surface!.FocusHostTarget("capture-library.filters.toggle"), "Filters and view is reachable through native host focus");
                await Button(ControllerButton.A);
                await Until(() => surface.IsPreviewEnteredForValidation && PreviewControl("capture-library.filter") is Button);
                var select = (Button)PreviewControl("capture-library.filter")!;
                await Until(() => select.IsLoaded && select.ActualWidth > 0 && select.ActualHeight > 0);
                Check(select.Focus(FocusState.Keyboard), "The real preview Type selector accepts focus");
                ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(select).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                await Until(() => surface.PreviewMenuItemsForValidation.Any(item => item.IsLoaded &&
                    AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.clips"));
                var clips = surface.PreviewMenuItemsForValidation.Single(item =>
                    AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.clips");
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(clips).GetPattern(PatternInterface.Toggle)).Toggle();
                appliedFilter = true;
                await Until(() => Node("capture-library.active.type") is not null && Node("capture-library.entries")?.IndexedCollection is { Count: > 0 });
                Check(true, "The native Type option applies Clips through the widget's normal indexed query");
                if (surface.IsPreviewEnteredForValidation) await Button(ControllerButton.B);
                Check(surface.FocusHostTarget("capture-library.search"), "Search receives focus after leaving filter interaction");
                await Until(() => !surface.IsFocusPreviewOpen);

                step = "real saved clip preview";
                var gallery = Walk(surface).OfType<WidgetIndexedCollectionView>().Single(view =>
                    AutomationProperties.GetAutomationId(view) == "Widget.capture-library.entries");
                await Until(() => gallery.Enter());
                await Until(() => surface.FocusPreviewChrome is { } chrome && Walk(chrome).OfType<MediaPlayerView>().Any());
                testedMedia = Walk(surface.FocusPreviewChrome!).OfType<MediaPlayerView>().Single();
                await Until(() => testedMedia.IsPlaying && testedMedia.HasPlaybackLeaseForValidation);
                Check(testedMedia.Definition?.Source.Kind == MediaPlayerSourceKind.SavedCapture,
                    "The preview resolves the actual indexed saved-capture reference through its scoped playback lease");
                Check(testedMedia.PreviewMutedForValidation && testedMedia.PreviewSystemControlsDisabledForValidation && !surface.IsPreviewEnteredForValidation,
                    "The actual passive clip plays muted without taking system media controls or preview focus");
                Check(MediaPlayerView.ResidentPlayers == originalPlayers + 1, "The gallery starts exactly one additional native decoder");
                testedPlane = testedMedia.PreviewVideoForValidation ?? throw new InvalidOperationException("The actual clip has no native presentation stage.");
                Check(testedPlane.Parent is not null && !ReferenceEquals(testedPlane.Parent, ProductionRoot),
                    "The actual gallery clip uses the preview media band above its frame");
                var fragment = Walk(surface.FocusPreviewChrome!).OfType<WidgetViewPresenter>().Single();
                var actions = Walk(fragment).OfType<Button>().Where(button => button.Tag is WidgetElementIdentity { Kind: ViewNodeKind.Button }).ToArray();
                Check(actions.Length == 3 && actions.Any(button => AutomationProperties.GetName(button) == "Share capture"),
                    "The actual clip preview contains Open capture, Share and Favorite actions");
                await Until(() => actions.All(button => button.IsLoaded && button.ActualWidth > 0 && button.ActualHeight > 0));
                var contentViewport = Bounds(fragment);
                // Measure sibling host chrome independently of authored content;
                // do not infer the footer from a visible label or child index.
                var siblings = (VisualTreeHelper.GetParent(fragment) as Panel)?.Children.OfType<FrameworkElement>()
                    .Where(element => !ReferenceEquals(element, fragment) && element.Visibility == Visibility.Visible && element.ActualHeight > 0)
                    .Select(Bounds).ToArray() ?? [];
                var actionBounds = actions.Select(Bounds).ToArray();
                actionGeometry = new { contentViewport, siblingChrome = siblings, actions = actionBounds };
                Check(actionBounds.All(rect => rect.Left >= contentViewport.Left - .5 && rect.Top >= contentViewport.Top - .5 &&
                    rect.Right <= contentViewport.Right + .5 && rect.Bottom <= contentViewport.Bottom + .5),
                    "All preview actions fit fully inside the actual content viewport");
                Check(siblings.Length > 0 && actionBounds.All(rect => rect.Bottom <= siblings.Min(chrome => chrome.Top) + .5),
                    "All preview actions remain above the independently measured Interact footer");
                await Pixels("playing");
                try
                {
                    testedPlane.Visibility = Visibility.Collapsed;
                    await NativeFrame();
                    Check(ReferenceEquals(testedPlane, testedMedia.PreviewVideoForValidation) && testedPlane.Visibility == Visibility.Collapsed,
                        "Negative pixel control still owns the collapsed current media plane");
                    await Pixels("covered");
                }
                finally { testedPlane.Visibility = Visibility.Visible; }
                await Pixels("restored");
                Check(true, "Actual window pixels distinguish the playing/restored clip from its covered negative control");

                step = "clip fullscreen";
                await Button(ControllerButton.RightStick);
                await Until(() => surface.IsPreviewEnteredForValidation && testedMedia.PreviewExpandControlForValidation.IsEnabled);
                var retainedPlayer = testedMedia.PlaybackPlayerForValidation;
                ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(testedMedia.PreviewExpandControlForValidation)
                    .GetPattern(PatternInterface.Invoke)).Invoke();
                await Until(() => testedMedia.IsExpanded);
                Check(ReferenceEquals(testedMedia.PlaybackPlayerForValidation, retainedPlayer) && testedMedia.HasPlaybackLeaseForValidation,
                    "Fullscreen keeps the same saved-clip decoder and playback lease");
                await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.B, ControllerEventPhase.Released);
                await Until(() => !testedMedia.IsExpanded && surface.IsPreviewEnteredForValidation);
                Check(ReferenceEquals(testedMedia.PlaybackPlayerForValidation, retainedPlayer), "Controller Back returns fullscreen to the same preview player");
                await Button(ControllerButton.B);

                step = "preview withdrawal";
                Check(surface.FocusHostTarget("capture-library.search"), "Moving to search leaves the actual clip source");
                await Until(() => !surface.IsFocusPreviewOpen && !testedMedia.HasPlaybackLeaseForValidation &&
                    MediaPlayerView.ResidentPlayers == originalPlayers);
                await testedMedia.PlaybackRetirement.WaitAsync(TimeSpan.FromSeconds(15));
                Check(true, "Leaving the gallery preview retires its decoder and completes the playback-lease release task");

                step = "screenshot preview";
                Check(surface.FocusHostTarget("capture-library.filters.toggle"), "Filters reopen after clip interaction");
                await Button(ControllerButton.A);
                await Until(() => surface.IsPreviewEnteredForValidation && PreviewControl("capture-library.filter") is Button);
                var imageSelect = (Button)PreviewControl("capture-library.filter")!;
                await Until(() => imageSelect.IsLoaded && imageSelect.ActualWidth > 0);
                ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(imageSelect).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                await Until(() => surface.PreviewMenuItemsForValidation.Any(item => item.IsLoaded &&
                    AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.screenshots"));
                var screenshots = surface.PreviewMenuItemsForValidation.Single(item =>
                    AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.screenshots");
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(screenshots).GetPattern(PatternInterface.Toggle)).Toggle();
                await Until(() => Node("capture-library.entries")?.IndexedCollection is { Count: > 0 } &&
                    Node("capture-library.active.type")?.Text == "Screenshots ×");
                if (surface.IsPreviewEnteredForValidation) await Button(ControllerButton.B);
                Check(surface.FocusHostTarget("capture-library.search"), "Screenshot filter returns to the toolbar");
                await Until(() => !surface.IsFocusPreviewOpen);
                gallery = Walk(surface).OfType<WidgetIndexedCollectionView>().Single(view =>
                    AutomationProperties.GetAutomationId(view) == "Widget.capture-library.entries");
                await Until(() => gallery.Enter());
                await Until(() => surface.FocusPreviewChrome is { } chrome && Walk(chrome).OfType<MediaPlayerView>().Any());
                testedMedia = Walk(surface.FocusPreviewChrome!).OfType<MediaPlayerView>().Single();
                await Until(() => testedMedia.IsImage && testedMedia.CanControl && testedMedia.HasPlaybackLeaseForValidation);
                Check(MediaPlayerView.ResidentPlayers == originalPlayers, "A saved screenshot preview acquires its image lease without a video decoder");
                Check(Walk(surface.FocusPreviewChrome!).OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Share capture"),
                    "Screenshot previews expose the same Share action");
                await Pixels("screenshot", Bounds(testedMedia));
                await Button(ControllerButton.LeftStick);
                await Until(() => FocusId() == "Widget.capture-library.search" && !surface.IsFocusPreviewOpen);
                await testedMedia.PlaybackRetirement.WaitAsync(TimeSpan.FromSeconds(15));
                Check(!testedMedia.HasPlaybackLeaseForValidation, "L3 returns to Search and retires the screenshot preview lease");
                step = "restore media filter";
                Check(surface.FocusHostTarget("capture-library.active.type"), "The existing active filter chip can restore All captures");
                await Button(ControllerButton.A);
                await Until(() => Node("capture-library.active.type") is null && Node("capture-library.entries")?.IndexedCollection is { Count: > 0 });
                appliedFilter = false;
                Check(true, "The smoke returns the gallery to All captures without altering media or metadata");
                step = "capture detail navigation";
                gallery = Walk(surface).OfType<WidgetIndexedCollectionView>().Single(view =>
                    AutomationProperties.GetAutomationId(view) == "Widget.capture-library.entries");
                Check(gallery.Enter(), "Detail entry admits the current indexed gallery");
                await Until(() => gallery.CaptureFocusedItem() is not null);
                await Button(ControllerButton.A);
                await Until(() => Node("capture-library.back") is { Text: "Back to library", IsBusy: not true } &&
                    Node("capture-library.preview")?.MediaPlayer?.Source.Attachment is not null);
                Check(Node("capture-library.back")?.Glyph is null &&
                    Node("capture-library.viewer.previous")?.Glyph == WidgetGlyph.ChevronLeft &&
                    Node("capture-library.viewer.next")?.Glyph == WidgetGlyph.ChevronRight,
                    "Detail uses a labeled library return and distinct paired capture chevrons");
                Check(Node("capture-library.share")?.Text == "Share" && Node("capture-library.edit-copy")?.Text == "Edit a copy" &&
                    Node("capture-library.detail.more") is { IsCommandMenu: true } commands &&
                    commands.SelectOptions.Any(option => option.ActionId == "capture-library.copy") &&
                    commands.SelectOptions.Any(option => option.ActionId == "capture-library.delete"),
                    "Detail groups labeled primary actions and keeps secondary file commands in the native menu");
                await Until(() =>
                {
                    testedMedia = Walk(surface).OfType<MediaPlayerView>().SingleOrDefault();
                    return testedMedia is { IsLoaded: true, CanControl: true };
                });
                var detailPlayer = testedMedia!;
                await Pixels("detail", detailPlayer.TransformToVisual(XamlRoot.Content)
                    .TransformBounds(new(0, 0, detailPlayer.ActualWidth, detailPlayer.ActualHeight)));
                var detailMedia = Node("capture-library.preview")!.MediaPlayer!.Source.Attachment!.Id;
                Check(surface.FocusHostTarget("capture-library.back"), "Library return is reachable at the header");
                await Button(ControllerButton.RightBumper);
                await Until(() => Node("capture-library.back") is { IsBusy: not true } &&
                    Node("capture-library.preview")?.MediaPlayer?.Source.Attachment?.Id is { } next && next != detailMedia);
                Check(true,"RB navigates to the next capture when focus is outside the player");
                await Button(ControllerButton.B);
                await Until(() => Node("capture-library.entries") is not null && Node("capture-library.back") is null);
                Check(true,"B returns to the existing gallery without changing saved media");
                }
            }
            catch (Exception error)
            {
                failure = error;
                failedState = new { step, activeWidget, focus = FocusId(), preview = surface?.FocusPreviewDiagnostics(),
                    select = surface?.PreviewSelectReadinessForValidation("capture-library.filter"),
                    menu = surface?.PreviewMenuItemsForValidation.Select(item => new { id = AutomationProperties.GetAutomationId(item), item.IsLoaded, item.ActualWidth, item.ActualHeight }).ToArray(),
                    playing = testedMedia?.IsPlaying, lease = testedMedia?.HasPlaybackLeaseForValidation,
                    players = MediaPlayerView.ResidentPlayers, originalPlayers, appliedFilter,
                    indexed = Node("capture-library.entries")?.IndexedCollection,
                    detailBack = Node("capture-library.back")?.Text, detailBusy = Node("capture-library.back")?.IsBusy,
                    detailHasAttachment = Node("capture-library.preview")?.MediaPlayer?.Source.Attachment is not null,
                    favorite = FavoriteDiagnosticState() };
            }
            finally
            {
                if(testedPlane is not null)testedPlane.Visibility = Visibility.Visible;
                if (favoriteGallery is not null) favoriteGallery.NavigationTrace = null;
                if (appliedFilter && surface?.FocusHostTarget("capture-library.active.type") == true)
                {
                    try { await Button(ControllerButton.A); }
                    catch (Exception error) { failure ??= error; }
                }
            }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = failure is null, checks, failedState, actionGeometry,
                favoriteObservations, favoriteTrace, error = failure?.ToString() }));

            void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
            object? FavoriteDiagnosticState()
            {
                try { return favoriteDiagnostic?.Invoke(); }
                catch (Exception error) { return new { diagnosticError = error.ToString() }; }
            }
            string FocusId() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject item ? AutomationProperties.GetAutomationId(item) : "";
            Windows.Foundation.Rect Bounds(FrameworkElement element) => element.TransformToVisual(XamlRoot.Content)
                .TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight));
            ViewNode? Node(string id) => surface?.CurrentBinding is { } binding ? Nodes(binding.View.Root).FirstOrDefault(node => node.Id == id) : null;
            FrameworkElement? PreviewControl(string id) => surface?.FocusPreviewChrome is { } chrome
                ? Walk(chrome).OfType<FrameworkElement>().FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == "Widget." + id) : null;
            async Task Button(ControllerButton button)
            { await Until(() => MainFocusEnabled); await RouteButtonAsync(button, ControllerEventPhase.Pressed); await RouteButtonAsync(button, ControllerEventPhase.Released); }
            async Task CheckMonthSpacing()
            {
                const string id = "capture-library.entries";
                var view = surface!;
                WidgetIndexedCollectionView Gallery() => Walk(view).OfType<WidgetIndexedCollectionView>().Single(
                    item => AutomationProperties.GetAutomationId(item) == "Widget." + id);
                WidgetGroupHeader[] Headers() => Walk(Gallery()).OfType<WidgetGroupHeader>()
                    .Where(h => h.IsLoaded && h.ActualHeight > 0).ToArray();
                async Task Settled()
                {
                    await Until(() => Node(id)?.IndexedCollection is { Count: > 30 } &&
                        Walk(view).OfType<WidgetIndexedCollectionView>().Any(g => g.HasCurrentPresentedRowsForValidation));
                    await NativeFrame();
                    await NativeFrame();
                    view.UpdateLayout();
                }
                async Task Audit(string variant, bool scroll = false)
                {
                    step = variant;
                    await Settled();
                    var labels = Node(id)!.IndexedGroups!.Select(g => g.Header).ToArray();
                    if (labels.Length < 8) throw new InvalidOperationException($"Expected several synthetic months, got {labels.Length}");
                    var gallery = Gallery();
                    var viewport = Walk(gallery).OfType<ScrollViewer>().MaxBy(v => v.ScrollableHeight)!;
                    var seen = new HashSet<string>();
                    var visibleHeaders = new HashSet<string>();
                    void Inspect()
                    {
                        foreach (var h in Headers())
                        {
                            var index = Array.IndexOf(labels, h.Text);
                            if (index < 0 || h.IsFirst != (index == 0) || h.Margin.Top != (index == 0 ? 0 : 16) ||
                                h.IsTabStop || h.Margin.Bottom != 8)
                                throw new InvalidOperationException($"Wrong margin at {index}: {h.Margin.Top}, first={h.IsFirst}");
                            seen.Add(h.Text);
                            if (Bounds(h).Bottom > Bounds(viewport).Top && Bounds(h).Top < Bounds(viewport).Bottom)
                                visibleHeaders.Add(h.Text);
                        }
                    }
                    async Task<double> Top()
                    {
                        viewport.ChangeView(null, 0, null, true);
                        await Until(() => viewport.VerticalOffset < 1 && Headers().Any(h => h.Text == labels[0]));
                        await NativeFrame();
                        Inspect();
                        var first = Headers().First(h => h.Text == labels[0]);
                        // Measure in widget DIPs, before the display's interface scale.
                        var scale = Bounds(view).Width / view.ActualWidth;
                        var inset = (Bounds(first).Top - Bounds(gallery).Top) / scale;
                        var preceding = new[] { "capture-library.header", "capture-library.replay.panel", "capture-library.active.type" }
                            .Select(k => view.PlayerElementForValidation(k)).OfType<FrameworkElement>().Select(Bounds).Max(r => r.Bottom);
                        var gap = (Bounds(first).Top - preceding) / scale;
                        // The 4 DIP gallery padding also leaves room for the focus ring.
                        // Reject another 16 DIP group separator at the outer edge.
                        if (inset < -1 || inset > 10 || gap < 8 || gap > 25)
                            throw new InvalidOperationException($"Unexpected group inset={inset} and gap={gap}");
                        return gap;
                    }
                    var start = await Top();
                    await Until(() => Walk(gallery).OfType<WidgetArtworkView>().Any(image => image.Source != null));
                    await CaptureSettingsListAsync(view, path + "." + variant + ".png");
                    if (scroll)
                    {
                        // Range realization can revise the extent. Judge actual
                        // visible labels instead of a fraction of a moving estimate.
                        var firstOffscreen = false;
                        for (int visit = 0; visit < 32 && (!firstOffscreen || visibleHeaders.Count < 5); visit++)
                        {
                            var before = viewport.VerticalOffset;
                            step = $"{variant} scroll {visit} from {before:F1}/{viewport.ScrollableHeight:F1}";
                            viewport.ChangeView(null, before + viewport.ViewportHeight * .8, null, true);
                            await Until(() => viewport.VerticalOffset > before + 1);
                            await Settled();
                            Inspect();
                            firstOffscreen |= viewport.VerticalOffset > viewport.ViewportHeight &&
                                Headers().Where(h => h.IsFirst).All(h => Bounds(h).Bottom <= Bounds(viewport).Top);
                            if (viewport.VerticalOffset >= viewport.ScrollableHeight - 1) break;
                        }
                        step = variant + " return to top";
                        checks.Add($"{variant} visited {visibleHeaders.Count} headings and realized {seen.Count}, first scrolled away={firstOffscreen}");
                        Check(Math.Abs(await Top() - start) < 1 && firstOffscreen && visibleHeaders.Count >= 5,
                            variant + " later groups retain separation and scrolling back restores the first");
                    }
                    checks.Add($"{variant} first gap={start:F1} headers checked={seen.Count}, preview={Node("capture-library.gallery.preview") != null}");
                }
                async Task Open(string target)
                {
                    step = target;
                    Check(view.FocusHostTarget(target), target + " receives focus");
                    await Button(ControllerButton.A);
                    await Until(() => view.IsPreviewEnteredForValidation);
                }
                async Task Choose(string selector, string option)
                {
                    await Open("capture-library.filters.toggle");
                    step = option;
                    await Until(() => PreviewControl(selector) is Button { IsLoaded: true, ActualWidth: > 0 });
                    var select = (Button)PreviewControl(selector)!;
                    select.Focus(FocusState.Keyboard);
                    ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(select).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                    var key = "Widget." + selector + ".Option." + option;
                    await Until(() => view.PreviewMenuItemsForValidation.Any(item => item.IsLoaded && AutomationProperties.GetAutomationId(item) == key));
                    var item = view.PreviewMenuItemsForValidation.Single(item => AutomationProperties.GetAutomationId(item) == key);
                    ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(item).GetPattern(PatternInterface.Toggle)).Toggle();
                    await Until(() => !view.HasTransientControl || !view.PreviewMenuItemsForValidation.Any(item => item.IsLoaded));
                    if (view.IsPreviewEnteredForValidation) await Button(ControllerButton.B);
                }
                checks.Add(Node("capture-library.replay.status")?.Text ?? "Replay off");
                await Audit("grid", true);
                foreach (var control in new[] { "capture-library.photo.hint", "capture-library.video.hint" })
                {
                    var peer = view.PlayerElementForValidation(control) ?? throw new InvalidOperationException("Missing " + control);
                    var icon = peer as FontIcon ?? Walk(peer).OfType<FontIcon>().Single();
                    checks.Add($"{control} size={icon.FontSize:F1} in {icon.ActualWidth:F1} x {icon.ActualHeight:F1}");
                    Check(icon.FontSize <= Math.Min(icon.ActualHeight, icon.ActualWidth) + 1,
                        control + " fits the authored prompt box");
                }
                await Open("capture-library.view.toggle");
                await Until(() => PreviewControl("capture-library.view.details") is Button { IsLoaded: true });
                Check(PreviewControl("capture-library.view.details")!.Focus(FocusState.Keyboard), "Details option accepts focus");
                await Button(ControllerButton.A);
                await Until(() => Node(id)?.CollectionLayout?.Kind == CollectionLayoutKind.List);
                if (view.IsPreviewEnteredForValidation) await Button(ControllerButton.B);
                await Audit("details", true);
                Check(view.FocusHostTarget("capture-library.selection.toggle"), "Selection accepts focus");
                await Button(ControllerButton.A);
                await Until(() => Node(id)?.IndexedSelection?.IsActive == true);
                await Audit("selection");
                Check(view.FocusHostTarget("capture-library.selection.toggle"), "Selection can be dismissed");
                await Button(ControllerButton.A);
                await Until(() => Node(id)?.IndexedSelection?.IsActive == false);
                await Choose("capture-library.filter", "screenshots");
                await Until(() => Node("capture-library.active.type") != null);
                await Audit("filtered");
                await Choose("capture-library.sort", "Title");
                await Until(() => Node(id)?.IndexedGroups is { Count: 0 } || Node(id) is { IndexedGroups:null });
                await Settled();
                Check(Headers().Length == 0, "Ungrouped sort removes the old month headers");
            }
            async Task SelectionChurnAsync()
            {
                ControllerTestProfile(path);
                const string id = "capture-library.entries";
                WidgetIndexedCollectionView? Gallery() => surface is null ? null : Walk(surface).OfType<WidgetIndexedCollectionView>()
                    .SingleOrDefault(view => AutomationProperties.GetAutomationId(view) == "Widget." + id);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var identity = new Dictionary<string,int>(StringComparer.Ordinal);
                var timeline = new List<object>();
                // One UI-thread heartbeat measures intervals the dispatcher was
                // unavailable to this probe. This is not a GPU frame counter.
                var heartbeat = DispatcherQueue.CreateTimer();
                heartbeat.Interval = TimeSpan.FromMilliseconds(16);
                long lastTick = 0, peakGap = 0, busyMs = 0;
                int samples = 0;
                bool wasBusy = false;
                void Measure()
                {
                    long now = clock.ElapsedMilliseconds;
                    peakGap = Math.Max(peakGap, now - lastTick);
                    if (wasBusy) busyMs += now - lastTick;
                    lastTick = now;
                    wasBusy = Node("capture-library.more")?.IsBusy == true;
                    samples++;
                }
                heartbeat.Tick += (_,_) => Measure();
                void Trace(string phase)
                {
                    var gallery = Gallery();
                    var node = Node(id);
                    var descriptor = node?.IndexedCollection;
                    var focused = gallery?.CaptureFocusedItem();
                    var viewport = gallery == null ? null : Walk(gallery).OfType<ScrollViewer>().FirstOrDefault();
                    Measure();
                    int? occurrence = null;
                    if (focused?.ItemKey is { } key)
                    {
                        if (!identity.TryGetValue(key,out var known)) identity[key] = known = identity.Count + 1;
                        occurrence = known;
                    }
                    // Record only positions and equality, never file paths or search text.
                    timeline.Add(new
                    {
                        phase, ms = clock.ElapsedMilliseconds, epoch, visible, MainFocusEnabled, occurrence,
                        maxDispatchGapMs = peakGap, busyMs, samples,
                        count = descriptor?.Count, query = descriptor?.QueryGeneration, revision = descriptor?.ContentRevision,
                        selected = node?.IndexedSelection?.Count, index = focused?.Index, offset = viewport?.VerticalOffset,
                        rows = gallery?.PerformanceStatistics(), busy = Node("capture-library.more")?.IsBusy
                    });
                    peakGap = busyMs = samples = 0;
                }
                bool Settled() => Gallery() is { HasPendingNativeNavigation: false,
                    HasPendingContinuityForValidation: false, HasCurrentPresentedRowsForValidation: true };
                var count = Node(id)!.IndexedCollection!.Count;
                Check(count >= 150, "Large linked fixture spans multiple pages");
                heartbeat.Start();
                try { await ExerciseAsync(); }
                finally
                {
                    heartbeat.Stop();
                    // Serializing or opening a file in a measured phase can
                    // itself delay the next UI dispatch, especially on first use.
                    await Task.Run(() => File.WriteAllLines(path + ".timeline",
                        timeline.Select(sample => JsonSerializer.Serialize(sample))));
                }

                async Task ExerciseAsync()
                {
                    Trace("initial");
                    step = "enter selection";
                    Check(surface!.FocusHostTarget("capture-library.selection.toggle"), "Selection toolbar accepts focus");
                    await Button(ControllerButton.A);
                    await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.Index == 0);
                    Trace("selecting");
                    await Button(ControllerButton.A);
                    await Until(() => Node(id)?.IndexedSelection?.Count == 1);
                    Trace("first");
                    while (Gallery()!.CaptureFocusedItem()!.Index < 108)
                    {
                        var before = Gallery()!.CaptureFocusedItem()!.Index;
                        step = $"advance from {before}";
                        surface.MoveFocus(FocusNavigationDirection.Down, false);
                        await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.Index > before);
                        await Task.Delay(70);
                    }
                    await Button(ControllerButton.A);
                    await Until(() => Node(id)?.IndexedSelection?.Count == 2);
                    var deep = Gallery()!.CaptureFocusedItem()!;
                    var descriptor = Node(id)!.IndexedCollection!;
                    Trace("deep");
                    await Task.Delay(1000);
                    Trace("idle");
                    if (Environment.GetCommandLineArgs().Contains("--capture-settled-toggle"))
                    {
                        await Task.Delay(6000);
                        Trace("quiet");
                    }
                    Check(Gallery()?.HasFailedRowForValidation == false, "No failed gallery pages when idle");
                    Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey &&
                        Node(id)?.IndexedCollection?.QueryGeneration == descriptor.QueryGeneration, "Idle selection holds its occurrence and query");
                    step = "warm reactivation";
                    ImmediateHideRequested?.Invoke();
                    await Until(() => !visible && !App.Window!.AppWindow.IsVisible);
                    await Task.Delay(350);
                    Trace("hidden");
                    ((MainWindow)App.Window!).ShowOverlay();
                    await Until(() => visible && MainFocusEnabled && Gallery()?.CaptureFocusedItem() != null);
                    Trace("warm");
                    Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey && Node(id)?.IndexedSelection?.Count == 2,
                        "Warm reopen preserves both checked items and the focused key");
                    // Exercise the first action as soon as the host advertises
                    // input. A retained viewport can outlive its row leases.
                    if (Environment.GetCommandLineArgs().Contains("--capture-early-toggle"))
                    {
                        step = "first toggle after reopen";
                        await Button(ControllerButton.A);
                        await Until(() => Node(id)?.IndexedSelection?.Count == 1);
                        Trace("first-toggle");
                        await Until(Settled);
                        Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey, "First toggle keeps its original occurrence");
                        await Button(ControllerButton.A);
                        await Until(() => Node(id)?.IndexedSelection?.Count == 2);
                        Trace("toggle-back");
                    }
                    if (Environment.GetCommandLineArgs().Contains("--capture-abandon-toggle"))
                    {
                        step = "withdraw first toggle by moving away";
                        await Button(ControllerButton.A);
                        Check(Gallery()?.PendingToggleForValidation == true, "Toggle waiting for the same occurrence");
                        surface.MoveFocus(FocusNavigationDirection.Down, false);
                        Check(Gallery()?.PendingToggleForValidation == false, "Navigation withdraws the waiting toggle");
                        await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.Index > deep.Index);
                        await Task.Delay(300);
                        Check(Node(id)?.IndexedSelection?.Count == 2, "No selection delivered to a retired or replacement row");
                        Trace("withdrawn-toggle");
                        surface.MoveFocus(FocusNavigationDirection.Up, false);
                        await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey);
                    }
                    step = "first movement";
                    surface.MoveFocus(FocusNavigationDirection.Down, false);
                    await Until(() => Gallery()?.CaptureFocusedItem()?.Index > deep.Index);
                    Trace("first-down");
                    surface.MoveFocus(FocusNavigationDirection.Up, false);
                    await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey);
                    await Task.Delay(350);
                    Trace("return");
                    // Startup may have displayed the saved index before the first
                    // watcher reconciliation. Measure the single external change
                    // against the settled deep query, not the cold preview count.
                    count = Node(id)!.IndexedCollection!.Count;
                    Check(count == descriptor.Count, "No library mutation between deep selection and the insertion signal");
                    step = "arrival";
                    await File.WriteAllTextAsync(path + ".ready", "ready");
                    await Until(() => Node(id)?.IndexedCollection?.Count == count + 1 && Settled());
                    await Task.Delay(450);
                    Trace("arrival");
                    Check(Gallery()?.HasFailedRowForValidation == false, "No failed gallery pages after insertion");
                    Check(Node(id)?.IndexedSelection?.Count == 2, "Arrival preserves both selections");
                    Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey &&
                        Gallery()?.CaptureFocusedItem()?.Index == deep.Index + 1, "Arrival keeps the same focused capture after insertion");
                    step = "toggle shifted row";
                    await Button(ControllerButton.A);
                    await Until(() => Node(id)?.IndexedSelection?.Count == 1);
                    Trace("toggle");
                    await Button(ControllerButton.B);
                    step = "exit selection";
                    await Until(() => Node(id)?.IndexedSelection?.IsActive == false);
                    Trace("exit-published");
                    // Publication can replace the focused visual before WinUI has
                    // applied the collection entry request. Observe both phases.
                    await Until(() => Settled() && Gallery()?.CaptureFocusedItem() != null);
                    Trace("exit-focused");
                    Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey, "Exiting selection preserves the shifted capture");
                    step = "open shifted capture";
                    await Button(ControllerButton.A);
                    await Until(() => Node("capture-library.preview")?.MediaPlayer?.Source.Attachment != null &&
                        Node("capture-library.back") is { IsBusy: not true });
                    Trace("preview");
                    await Button(ControllerButton.B);
                    step = "return from preview";
                    await Until(() => Settled() && Gallery()?.CaptureFocusedItem() != null);
                    Trace("preview-return");
                    Check(Gallery()?.HasFailedRowForValidation == false, "No failed gallery pages on return from preview");
                    Check(Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey, "Preview returns to the same shifted capture");
                    if (Environment.GetCommandLineArgs().Contains("--capture-trace-refresh"))
                    {
                        // Repeat the first-press measurement once the insertion and
                        // preview are settled. No mutation of the active library.
                        await Task.Delay(800);
                        await Until(Settled);
                        var stable = Node(id)!.IndexedCollection!;
                        var firstItem = Gallery()!.CaptureFocusedItem()!;
                        Trace("settled");
                        ImmediateHideRequested?.Invoke();
                        await Until(() => !visible && !App.Window!.AppWindow.IsVisible);
                        await Task.Delay(350);
                        Trace("settled-hidden");
                        ((MainWindow)App.Window!).ShowOverlay();
                        await Until(() => visible && MainFocusEnabled && Gallery()?.CaptureFocusedItem()!=null);
                        Trace("settled-warm");
                        Check(Gallery()!.CaptureFocusedItem()!.ItemKey == firstItem.ItemKey,
                            "Unchanged settled reopen retains the highlighted capture");
                        step = "first action after settled reopen";
                        await Button(ControllerButton.A);
                        await Until(() => Node("capture-library.preview")?.MediaPlayer?.Source.Attachment != null &&
                            Node("capture-library.back") is { IsBusy: not true });
                        Trace("settled-open");
                        await Button(ControllerButton.B);
                        await Until(() => Settled() && Gallery()?.CaptureFocusedItem()?.ItemKey == firstItem.ItemKey);
                        Trace("settled-back");
                        step = "explicit refresh";
                        Check(surface.FocusHostTarget("capture-library.more"),"Refresh menu takes focus");
                        await Button(ControllerButton.A);
                        await Until(()=>FocusId()=="Widget.capture-library.more.Option.refresh");
                        Trace("refresh-request");
                        await Button(ControllerButton.A);
                        await Until(()=>Node("capture-library.refresh.spinner") != null || Node("capture-library.refresh.done") != null);
                        Trace("refresh-acknowledged");
                        await Until(() => Settled() && Node("capture-library.refresh.done") != null);
                        Trace("refresh-ready");
                        await Task.Delay(400);
                        Trace("refresh-complete");
                        Check(Node(id)?.IndexedCollection is { } final && stable.Count == final.Count &&
                            stable.QueryGeneration == final.QueryGeneration,
                            "Explicit refresh of an unchanged gallery preserves its query and count");
                    }
                }
            }

            async Task SelectionNavigationAsync()
            {
                ControllerTestProfile(path);
                const string id = "capture-library.entries";
                WidgetIndexedCollectionView? Gallery() => Walk(surface!).OfType<WidgetIndexedCollectionView>()
                    .SingleOrDefault(view => AutomationProperties.GetAutomationId(view) == "Widget." + id);
                const string batch = "Widget.capture-library.batch.";
                async Task Expect(string command, Func<bool> expected)
                {
                    step = command;
                    await Until(expected);
                    await Task.Delay(180);
                    Check(expected(), command + " (focus " + FocusId() + ")");
                }
                async Task Move(FocusNavigationDirection direction, string target)
                {
                    surface!.MoveFocus(direction, false);
                    await Expect(direction + " to " + target, () => FocusId() == target);
                }
                async Task Row(FocusNavigationDirection direction, IndexedCollectionFocusTarget target)
                {
                    surface!.MoveFocus(direction, false);
                    await Expect(direction + " to capture " + target.Index, () => Gallery()?.CaptureFocusedItem()?.ItemKey == target.ItemKey);
                }
                Check(surface!.FocusHostTarget("capture-library.selection.toggle"), "Select captures is available");
                await Button(ControllerButton.A);
                await Expect("Select enters the gallery", () => Node(id)?.IndexedSelection?.IsActive == true &&
                    Gallery()?.CaptureFocusedItem()?.Index == 0);
                await Button(ControllerButton.A);
                await Expect("First selection keeps focus", () => Node(id)?.IndexedSelection?.Count == 1 &&
                    Gallery()?.CaptureFocusedItem()?.Index == 0);
                await CaptureSettingsListAsync(surface!, path + ".selected.png");
                var first = Gallery()!.CaptureFocusedItem()!;
                await Move(FocusNavigationDirection.Up, batch + "share");
                // Run with both the default profile fixture and replay enabled (auto-start off).
                var replay = Node("capture-library.replay.controls")?.InitialChildFocusId;
                if (replay is not null) await Move(FocusNavigationDirection.Up, "Widget." + replay);
                await Move(FocusNavigationDirection.Up, "Widget.capture-library.selection.toggle");
                if (replay is not null) await Move(FocusNavigationDirection.Down, "Widget." + replay);
                await Move(FocusNavigationDirection.Down, batch + "share");
                await Row(FocusNavigationDirection.Down, first);
                surface.MoveFocus(FocusNavigationDirection.Right, false);
                await Expect("Second column", () => Gallery()?.CaptureFocusedItem()?.Index == 1);
                var second = Gallery()!.CaptureFocusedItem()!;
                await Move(FocusNavigationDirection.Up, batch + "share");
                await Move(FocusNavigationDirection.Right, batch + "link");
                await Move(FocusNavigationDirection.Right, batch + "favorite");
                if (replay is not null)
                {
                    // Favorite is horizontally aligned with Search, far from the replay buttons.
                    await Move(FocusNavigationDirection.Up, "Widget." + replay);
                    await Move(FocusNavigationDirection.Down, batch + "favorite");
                }
                await Row(FocusNavigationDirection.Down, second);
                await Move(FocusNavigationDirection.Up, batch + "favorite");
                await Row(FocusNavigationDirection.Down, second);
                for (var row = 0; row < 5; row++)
                {
                    int index = Gallery()!.CaptureFocusedItem()!.Index;
                    surface.MoveFocus(FocusNavigationDirection.Down, false);
                    await Expect("Next row", () => Gallery()?.CaptureFocusedItem()?.Index > index);
                }
                var deep = Gallery()!.CaptureFocusedItem()!;
                await Button(ControllerButton.A);
                await Expect("Second selection preserves the row", () => Node(id)?.IndexedSelection?.Count == 2 &&
                    Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey);
                await Button(ControllerButton.LeftStick);
                await Expect("Left stick to selection actions", () => FocusId() == batch + "favorite");
                await Row(FocusNavigationDirection.Down, deep);
                await Button(ControllerButton.B);
                await Expect("Done returns to the same capture", () => Node(id)?.IndexedSelection is { IsActive: false, Count: 0 } &&
                    Gallery()?.CaptureFocusedItem()?.ItemKey == deep.ItemKey);
                await Button(ControllerButton.LeftStick);
                await Expect("Left stick returns to library controls", () => FocusId() == "Widget.capture-library.search");
            }
            async Task DetailFocusAsync()
            {
                async Task Open()
                {
                    var gallery=Walk(surface!).OfType<WidgetIndexedCollectionView>().Single(view=>
                        AutomationProperties.GetAutomationId(view)=="Widget.capture-library.entries");
                    Check(gallery.Enter(),"Owned capture detail admits the current indexed source");
                    await Until(()=>gallery.CaptureFocusedItem() is not null&&!gallery.HasPendingNativeNavigation);
                    await Button(ControllerButton.A);
                    await Until(()=>Node("capture-library.back") is {IsBusy:not true}&&Node("capture-library.preview")?.MediaPlayer?.Source.Attachment is not null);
                }
                bool InActions()=>Node("capture-library.actions") is {} group&&Nodes(group).Any(node=>node.IsFocusable&&FocusId()=="Widget."+node.Id);
                step="detail L3 entry";await Open();
                Check(surface!.FocusHostTarget("capture-library.back"),"Detail header accepts focus before L3");
                await Until(()=>FocusId()=="Widget.capture-library.back");await Button(ControllerButton.LeftStick);
                await Until(()=>InActions());
                var intent=surface.CurrentBinding!.View.FocusGroupEntryRequest;
                Check(intent is {GroupId:"capture-library.actions",TargetId:null},"L3 uses current action-group entry without a retained exact child");
                Check(surface.FocusHostTarget("capture-library.favorite"),"The action group exposes a remembered child");
                await Until(()=>FocusId()=="Widget.capture-library.favorite");
                Check(surface.FocusHostTarget("capture-library.back"),"Focus leaves the action group through its real header");
                await Until(()=>FocusId()=="Widget.capture-library.back");await Button(ControllerButton.LeftStick);
                await Until(()=>FocusId()=="Widget.capture-library.favorite");
                Check(true,"L3 preserves the existing host remembered-child behavior");
                step="detail Back and reopen";await Button(ControllerButton.B);
                await Until(()=>Node("capture-library.entries") is not null&&Node("capture-library.back") is null);
                await Open();
                Check(validationFailure is null&&ViewSnapshotValidator.Validate(surface.CurrentBinding!.View).Count==0,
                    "Back and reopening do not reject the retained group request or enter host recovery");
                await Button(ControllerButton.LeftStick);await Until(()=>InActions());
                Check(surface.CurrentBinding!.View.FocusGroupEntryRequest is {TargetId:null} next&&next.RequestId>intent!.RequestId,
                    "Reopened detail accepts a fresh one-shot L3 group intent");
                await Button(ControllerButton.B);await Until(()=>Node("capture-library.entries") is not null&&Node("capture-library.back") is null);
                Check(validationFailure is null,"Targeted detail focus scenario ends in the gallery without mutations");
            }
            async Task FavoriteContinuityAsync()
            {
                const string id = "capture-library.entries";
                var gallery = Walk(surface!).OfType<WidgetIndexedCollectionView>().Single(view => AutomationProperties.GetAutomationId(view) == "Widget." + id);
                favoriteGallery = gallery;
                gallery.NavigationTrace = value => { if (favoriteTrace.Count == 160) favoriteTrace.RemoveAt(0); favoriteTrace.Add(value); };
                ListViewBase View() => Walk(gallery).OfType<ListViewBase>().Single();
                ScrollViewer Scroll() => Walk(View()).OfType<ScrollViewer>().First();
                IndexedCollectionDescriptor Definition() => Node(id)!.IndexedCollection!;
                WidgetIndexedRow? Row(int index) => index >= 0 && index < View().Items.Count && View().Items[index] is IndexedItem<WidgetIndexedRow> slot ? slot.Value : null;
                FrameworkElement? Container(int index) => View().ContainerFromIndex(index) as FrameworkElement;
                bool Star(int index) => Container(index) is { } container && Walk(container).OfType<TextBlock>().Any(text => text.IsLoaded && text.Text == "★");
                favoriteDiagnostic = () => new
                {
                    definition = Definition(), navigation = gallery.NavigationDiagnosticState(), focus = FocusId(),
                    offset = Scroll().VerticalOffset, maximum = Scroll().ScrollableHeight, viewport = Scroll().ViewportHeight,
                    preview = surface!.FocusPreviewDiagnostics(),
                    rows = Enumerable.Range(0, View().Items.Count).Where(index => Row(index) is not null).Take(32).Select(index => new
                    { index, key = Row(index)!.Item.Key, current = Row(index)!.Lease.IsCurrent, star = Star(index), bounds = Container(index) is { } container ? Bounds(container) : (Windows.Foundation.Rect?)null }).ToArray()
                };
                void Observe(string phase) => favoriteObservations.Add(new { phase, state = favoriteDiagnostic() });
                async Task WaitForRestingViewport()
                {
                    var scroll = Scroll();
                    var lastChange = Environment.TickCount64;
                    void Changed(object? sender, ScrollViewerViewChangedEventArgs args) => lastChange = Environment.TickCount64;
                    scroll.ViewChanged += Changed;
                    try { await Until(() => Environment.TickCount64 - lastChange >= 250 && !gallery.HasPendingNativeNavigation && !gallery.IsEntryPending); }
                    finally { scroll.ViewChanged -= Changed; }
                }
                async Task Enter(int index)
                {
                    View().ScrollIntoView(View().Items[index]);
                    await Until(() => Row(index) is { Lease.IsCurrent: true } && Container(index) is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 });
                    var key = Row(index)!.Item.Key;
                    Check(favoriteIds!.Contains(key), "Indexed target belongs to the isolated copied-metadata fixture");
                    Check(gallery.Enter(new(id, Definition().SourceId, Definition().QueryGeneration, key, index)), "Current scoped gallery target admits native entry");
                    await Until(() => gallery.CaptureFocusedItem()?.ItemKey == key && !gallery.HasPendingNativeNavigation && !gallery.IsEntryPending);
                    await NativeFrame();
                }
                async Task ContextFavorite(bool keyboard = false)
                {
                    var target = gallery.CaptureContextRow() ?? throw new InvalidOperationException("No current native context row.");
                    Check(target.Row.Item.Root.ContextActions is { Count: 1 } actions && actions[0].ActionId == "capture-library.item.favorite" && !actions[0].IsDisabled,
                        "The native row menu contains only the authorized Favorite action");
                    if (keyboard) Validation.NativeContextProbeInput.Keyboard(shiftF10: true);
                    else await Validation.NativeContextProbeInput.ClickWindowElementAsync((nint)hostWindow, target.Anchor, right: true);
                    await Until(() => surface!.HasTransientControl && FocusId().EndsWith(".Context.capture-library.item.favorite", StringComparison.Ordinal));
                    Check(true, keyboard ? "Shift+F10 opens Favorite on the focused card." : "Right click opens Favorite on the exact card.");
                    await Button(ControllerButton.A);
                    await Until(() => !surface!.HasTransientControl);
                }

                Check(Definition().Count == favoriteIds!.Length, "The real broker exposes exactly the staged fixture records");
                if (cacheReturn)
                {
                    var index = Definition().Count - 2;
                    step = "cache return from a scrolled capture";
                    await Enter(index);
                    await WaitForRestingViewport();
                    var key = Row(index)!.Item.Key;
                    var savedOffset = Scroll().VerticalOffset;
                    var original = Star(index);
                    bool Painted() => Container(index) is { } card && Walk(card).OfType<WidgetArtworkView>().Any(image => image.Source is not null);
                    await Until(Painted);
                    Check(savedOffset > 1, "The selected screenshot and its decoded thumbnail are below the first viewport");
                    for (var pass = 0; pass < 3; pass++)
                    {
                        step = "detail and Back pass " + pass;
                        await Button(ControllerButton.A);
                        await Until(() => Node("capture-library.preview")?.MediaPlayer?.Source.Attachment is not null &&
                            Node("capture-library.favorite") is { IsBusy: not true });
                        if (pass > 0)
                        {
                            await Button(ControllerButton.Y);
                            var expected = pass == 1 ? !original : original;
                            await Until(() => Node("capture-library.favorite") is { IsBusy: not true } favorite &&
                                (favorite.IsSelected == true) == expected);
                        }
                        if (pass == 1)
                        {
                            Check(surface!.CachedPageCount > 0, "Capture detail retains its gallery before cache pressure");
                            await EvictGallery();
                            Check(surface.CachedPageCount == 0, "Other presenters evict the gallery through the shared host budget");
                        }
                        await Button(ControllerButton.B);
                        await Until(() => Node(id) is not null && Node("capture-library.back") is null);
                        await Until(() =>
                        {
                            var mounted = Walk(surface!).OfType<WidgetIndexedCollectionView>().FirstOrDefault(view =>
                                view.IsLoaded && view.IsHitTestVisible && AutomationProperties.GetAutomationId(view) == "Widget." + id);
                            if (mounted is null) return false;
                            gallery = mounted;
                            return true;
                        });
                        await Until(() => gallery.CaptureFocusedItem()?.ItemKey == key && Row(index)?.Lease.IsCurrent == true && Painted());
                        await WaitForRestingViewport();
                        Check(Math.Abs(savedOffset - Scroll().VerticalOffset) < 1 && Star(index) == (pass == 1 ? !original : original),
                            "Back restores the scrolled screenshot, current favorite state and decoded thumbnail on pass " + pass);
                    }
                    return;
                }
                step = "favorite current scrolled card";
                var firstIndex = Definition().Count - 2;
                await Enter(firstIndex);
                Check(!Star(firstIndex), "The staged card starts without a favorite star");
                var firstKey = Row(firstIndex)!.Item.Key;
                await WaitForRestingViewport();
                var before = Definition(); var retainedContainer = Container(firstIndex); var offset = Scroll().VerticalOffset;
                Check(Scroll().ScrollableHeight <= 1 || offset > 1, "Favorite checks use a scrolled row whenever the gallery has scrollable content");
                Observe("ordinary-before");
                await Button(ControllerButton.Menu);
                await Until(() => surface!.HasTransientControl && FocusId().StartsWith("Widget.capture-library.more.Option.", StringComparison.Ordinal));
                await Button(ControllerButton.B);
                await Until(() => !surface!.HasTransientControl && gallery.CaptureFocusedItem()?.ItemKey == firstKey);
                await WaitForRestingViewport();
                Check(Math.Abs(Scroll().VerticalOffset - offset) < 1 && !Star(firstIndex),
                    "Menu opens toolbar commands and returns to the same scrolled card without favoriting it");
                await ContextFavorite(keyboard: true);
                await Until(() => Definition().ContentRevision > before.ContentRevision && Star(firstIndex) && gallery.CaptureFocusedItem()?.ItemKey == firstKey);
                await NativeFrame();
                Check(Definition().QueryGeneration == before.QueryGeneration && ReferenceEquals(Container(firstIndex), retainedContainer),
                    "Favorite changes update the visible star without replacing query generation or native card container");
                Check(Math.Abs(Scroll().VerticalOffset - offset) < 1 && gallery.CaptureFocusedItem()?.ItemKey == firstKey,
                    "Favorite changes retain the exact native row focus and scroll offset");
                Observe("ordinary-after");

                step = "favorite inside entered screenshot preview";
                var secondIndex = firstIndex + 1;
                await Enter(secondIndex);
                var secondKey = Row(secondIndex)!.Item.Key;
                await Until(() => surface!.FocusPreviewChrome is { } chrome && Walk(chrome).OfType<MediaPlayerView>().Any(media =>
                    media.Definition?.Source.SavedCapture?.Id == secondKey && media.HasPlaybackLeaseForValidation));
                testedMedia = Walk(surface!.FocusPreviewChrome!).OfType<MediaPlayerView>().Single();
                await Button(ControllerButton.RightStick);
                await Until(() => surface.IsPreviewEnteredForValidation);
                var previewNode = Nodes(Row(secondIndex)!.Item.Root.FocusPresentation!).Single(node => node.Kind == ViewNodeKind.Button && node.ActionId == "capture-library.item.favorite");
                await Until(() => PreviewControl(previewNode.Id) is Button { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 });
                var favorite = (Button)PreviewControl(previewNode.Id)!;
                Check(favorite.Focus(FocusState.Keyboard), "Entered preview Favorite accepts actual native focus");
                await Until(() => ReferenceEquals(FocusManager.GetFocusedElement(favorite.XamlRoot), favorite));
                var chromeBefore = surface.FocusPreviewChrome; var mediaBefore = testedMedia; before = Definition();
                Observe("preview-before");
                ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(favorite).GetPattern(PatternInterface.Invoke)).Invoke();
                await Until(() => Definition().ContentRevision > before.ContentRevision && Star(secondIndex) &&
                    PreviewControl(previewNode.Id) is Button && surface.IsPreviewEnteredForValidation);
                await NativeFrame();
                Check(Definition().QueryGeneration == before.QueryGeneration && ReferenceEquals(chromeBefore, surface.FocusPreviewChrome) &&
                    ReferenceEquals(mediaBefore, Walk(surface.FocusPreviewChrome!).OfType<MediaPlayerView>().Single()),
                    "Entered preview favorite refresh retains its query, chrome and native media control");
                Check(mediaBefore.HasPlaybackLeaseForValidation && mediaBefore.Definition?.Source.SavedCapture?.Id == secondKey &&
                    ReferenceEquals(PreviewControl(previewNode.Id), favorite) && ReferenceEquals(FocusManager.GetFocusedElement(favorite.XamlRoot), favorite),
                    "Entered preview favorite refresh keeps the current media lease and exact action focus");
                Observe("preview-after");
                await Button(ControllerButton.B);
                await Until(() => !surface.IsPreviewEnteredForValidation && gallery.CaptureFocusedItem()?.ItemKey == secondKey);

                step = "FavoritesOnly removal retains nearest survivor";
                Check(surface.FocusHostTarget("capture-library.filters.toggle"), "The native Filters control admits FavoritesOnly selection");
                await Until(() => FocusId() == "Widget.capture-library.filters.toggle");
                await Button(ControllerButton.A);
                await Until(() => surface.IsPreviewEnteredForValidation && PreviewControl("capture-library.filter") is Button { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 });
                var type = (Button)PreviewControl("capture-library.filter")!;
                ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(type).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                await Until(() => surface.PreviewMenuItemsForValidation.Any(item => item.IsLoaded && AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.favorites"));
                var option = surface.PreviewMenuItemsForValidation.Single(item => AutomationProperties.GetAutomationId(item) == "Widget.capture-library.filter.Option.favorites");
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(option).GetPattern(PatternInterface.Toggle)).Toggle();
                appliedFilter = true;
                await Until(() => Definition().Count == 2 && Node("capture-library.active.type")?.Text == "Favorites ×");
                if (surface.IsPreviewEnteredForValidation) await Button(ControllerButton.B);
                Check(surface.FocusHostTarget("capture-library.search"), "Favorites filter can leave its entered preview");
                await Until(() => !surface.IsFocusPreviewOpen);
                await Enter(0);
                View().ScrollIntoView(View().Items[1]);
                await Until(() => Row(1) is { Lease.IsCurrent: true });
                var survivor = Row(1)!.Item.Key;
                await Enter(0); before = Definition(); Observe("removal-before");
                await ContextFavorite();
                await Until(() => Definition().Count == 1 && Definition().QueryGeneration > before.QueryGeneration &&
                    gallery.CaptureFocusedItem()?.ItemKey == survivor && !gallery.IsEntryPending && !gallery.HasPendingNativeNavigation);
                Check(Definition().RefreshFromQuery is { } origin && origin <= before.QueryGeneration &&
                    gallery.CaptureFocusedItem()?.Index == 0 && FocusId() != "Widget.capture-library.search",
                    "Removing the focused favorite uses proved refresh and focuses the nearest remaining card instead of Search");
                Check(Row(0)?.Lease.IsCurrent == true && Star(0), "The surviving favorite owns a current row lease and visible star");
                Observe("removal-after");
                Check(validationFailure is null, "Favorite continuity completes without host recovery or stale-action dispatch");
            }

            async Task EvictGallery()
            {
                var pages = new List<WidgetViewPresenter>();
                var template = surface!.CurrentBinding!.Frame;
                try
                {
                    for (var index = 0; index < 3; index++)
                    {
                        var pressure = new WidgetViewPresenter { Width = 32, Height = 24, Opacity = 0, IsHitTestVisible = false };
                        pressure.SetAutomaticFocusEnabled(false);
                        pages.Add(pressure);
                        WidgetSurfaces.Children.Add(pressure);
                        Show("one", 1);
                        await Until(() => pressure.IsLoaded && pressure.ActualHeight > 0 && Walk(pressure).OfType<TextBlock>().Any(text => text.ActualHeight > 0));
                        Show("two", 2);
                        Check(pressure.CachedPageCount == 1, "A separate presenter occupies one native cache slot");

                        void Show(string key, long sequence)
                        {
                            const string scope = "pressure";
                            var root = new ViewNode { Id = scope, Kind = ViewNodeKind.Stack,
                                Transition = new("pressure.pages", key, 0, WidgetTransitionKind.Page, WidgetNavigationOperation.Replace),
                                Children = new[] { new ViewNode { Id = key, Kind = ViewNodeKind.Text, Text = key } } };
                            var snapshot = new ViewSnapshot { Root = root, ActiveInputScopeId = scope, Sequence = sequence,
                                WidgetInstanceId = template.Authority.WidgetInstanceId };
                            pressure.Apply(new(template.Authority with { SnapshotSequence = sequence, ActiveInputScopeId = scope },
                                template.Descriptor, snapshot, new Dictionary<string, WidgetRail.WidgetBridge.BridgeNodeRenderStyles>()));
                        }
                    }
                }
                finally
                {
                    foreach (var pressure in pages) { WidgetSurfaces.Children.Remove(pressure); await pressure.DisposeAsync(); }
                }
            }
            async Task Until(Func<bool> ready)
            {
                var deadline = Environment.TickCount64 + 20000;
                while (!ready())
                {
                    if (validationFailure is not null || retired || Environment.TickCount64 > deadline)
                        throw new InvalidOperationException("Capture gallery smoke did not settle: " + step + "; focus=" + FocusId(), validationFailure);
                    await Task.Delay(25, lifetime.Token);
                }
            }
            async Task Pixels(string phase, Windows.Foundation.Rect? explicitBounds = null)
            {
                // XAML property writes precede compositor presentation. Observe
                // the next actual frame before asking the external pixel reader.
                await NativeFrame();
                var presentationClock = System.Diagnostics.Stopwatch.StartNew();
                // Rendering is a pre-presentation event. Flush only this test
                // process's queued surfaces before the external desktop read.
                await Task.Run(() => System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(FlushGalleryComposition()))
                    .WaitAsync(TimeSpan.FromSeconds(3), lifetime.Token);
                await Until(() => (explicitBounds ?? testedMedia!.PreviewVideoBoundsForValidation) is { Width: > 0, Height: > 0 });
                var rect = explicitBounds ?? testedMedia!.PreviewVideoBoundsForValidation;
                var factor = XamlRoot.RasterizationScale;
                var phasePath = Path.Combine(directory, phase + ".phase.json");
                await File.WriteAllTextAsync(phasePath + ".pending", JsonSerializer.Serialize(new { phase, processId = Environment.ProcessId,
                    window = WinRT.Interop.WindowNative.GetWindowHandle(App.Window).ToInt64(),
                    x = rect.X * factor, y = rect.Y * factor, width = rect.Width * factor, height = rect.Height * factor,
                    currentMediaPlane = testedMedia.PreviewVideoForValidation?.Visibility.ToString(),
                    sameMediaPlane = ReferenceEquals(testedPlane, testedMedia.PreviewVideoForValidation),
                    startupPresentationPending, startupShowing = startupIndicator?.IsShowing,
                    startupStageOpacity = StartupContentStage.Opacity,
                    startupNativeOpacity = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(StartupContentStage).Opacity,
                    productionOpacity = ProductionLayout.Opacity,
                    productionNativeOpacity = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ProductionLayout).Opacity,
                    presentationFlushMilliseconds = presentationClock.ElapsedMilliseconds }));
                File.Move(phasePath + ".pending", phasePath);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (!File.Exists(phasePath + ".captured")) await Task.Delay(25, deadline.Token);
                using var acknowledgement = JsonDocument.Parse(await File.ReadAllTextAsync(phasePath + ".captured"));
                Check(acknowledgement.RootElement.GetProperty("passed").GetBoolean(), "Actual gallery pixel capture: " + phase);
            }
            async Task NativeFrame()
            {
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Rendered(object? sender, object args) => completion.TrySetResult();
                CompositionTarget.Rendering += Rendered;
                try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(3), lifetime.Token); }
                finally { CompositionTarget.Rendering -= Rendered; }
            }
        };
        static IEnumerable<ViewNode> Nodes(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));
        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        { yield return node; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); ++index) foreach (var child in Walk(VisualTreeHelper.GetChild(node, index))) yield return child; }
    }
    [System.Runtime.InteropServices.LibraryImport("dwmapi.dll", EntryPoint = "DwmFlush")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static partial int FlushGalleryComposition();
}
