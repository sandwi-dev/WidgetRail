using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class WidgetStylesValidationPage
{
    private async Task NativeMediaLayoutsAsync(string directory)
    {
        Exception? failure = null;
        var shutdownAudit = Environment.GetCommandLineArgs().Contains("--media-shutdown-audit");
        var iconCache = shutdownAudit ? NativePackageIconTintCache.For(XamlRoot) : null;
        var nativeStages = new List<string>();
        if (iconCache is not null)
            iconCache.NativeOperationStartedForTesting = (stage, pending) => nativeStages.Add(stage + ":" + pending);
        var queueAudit = Environment.GetCommandLineArgs().Contains("--media-queue-audit") ||
            Environment.GetCommandLineArgs().Contains("--media-queues-only");
        try
        {
            if (!Environment.GetCommandLineArgs().Contains("--media-queues-only")) await RunNativeMediaLayoutsAsync(directory);
            if (queueAudit) await NativeMediaQueuesAsync(directory);
        }
        catch (Exception error) { failure = error; }
        finally { WidgetViewPresenter.SetHighContrastStyleOverride(null); }
        await File.WriteAllTextAsync(Path.Combine(directory, "native-result.json"),
            JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString(),
                themeAudit = Environment.GetCommandLineArgs().Contains("--media-theme-audit"),
                queueAudit,
                scope = "Native renderer with offline artwork; opt-in queue rows are actual widget exports materialized for layout/context dispatch only. Indexed virtualization/lease admission, services and physical controller acceptance are separate. High contrast is a host override." }));
        if (failure is not null) throw failure;
        if (iconCache is not null)
        {
            var before = new { iconCache.PendingPreparations, iconCache.PendingNativeOperations };
            string phase = "hide";
            Exception? shutdownFailure = null;
            App.Window.AppWindow.Hide();
            try
            {
                phase = "presenter";
                await DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                phase = "icons";
                await NativePackageIconTintCache.ShutdownAsync(DispatcherQueue).WaitAsync(TimeSpan.FromSeconds(10));
                phase = "complete";
            }
            catch (Exception error) { shutdownFailure = error; }
            finally
            {
                iconCache.NativeOperationStartedForTesting = null;
                await File.WriteAllTextAsync(Path.Combine(directory, "shutdown-result.json"),
                    JsonSerializer.Serialize(new { passed = shutdownFailure is null, phase, before,
                        iconCache.PendingPreparations, iconCache.PendingNativeOperations, nativeStages,
                        error = shutdownFailure?.ToString() }));
            }
        }
    }

    private async Task RunNativeMediaLayoutsAsync(string directory)
    {
        var files = Directory.GetFiles(directory, "*.renderer.json");
        var signals = Environment.GetCommandLineArgs().Contains("--network-signals");
        var mixerSessions = Environment.GetCommandLineArgs().Contains("--mixer-sessions");
        var sessionPlayers = Environment.GetCommandLineArgs().Contains("--session-players");
        var spotifyPins = Environment.GetCommandLineArgs().Contains("--spotify-pins-only");
        if (spotifyPins)
        {
            files = new[] { "Spotify-Compact-Pin", "Spotify-UpNext-Pin" }
                .Select(name => Path.Combine(directory, name + ".renderer.json")).ToArray();
        }
        else if (mixerSessions || signals)
        {
            if (files.Length != 1) throw new InvalidDataException("Provide the shared mixer fixture.");
        }
        else if (sessionPlayers)
        {
            if (files.Length != 6) throw new InvalidDataException("Provide six Now Playing fixtures.");
        }
        else if (files.Length != 4) throw new InvalidDataException("Provide the four main/compact music renderer fixtures.");
        var scale = XamlRoot.RasterizationScale;
        App.Window.AppWindow.Resize(new((int)(1040 * scale), (int)(840 * scale)));
        presenter.ApplyAppearance(AppearanceSettings.Default with { Motion = MotionPreference.Reduced }, false);
        var artwork = await ArtworkPngAsync(128, 128);
        presenter.ResolveArtworkAsync = (_, _) => Task.FromResult<WidgetArtworkSource?>(new WidgetEncodedArtwork(WidgetArtworkContentType.Png, artwork));
        presenter.ResolvePackageIconAsync = (icon, _) =>
        {
            var filename = icon.AssetId switch {
                "spotify.saved.outline" or "ytmusic.liked.outline" => "heart-outline.svg", "spotify.saved.filled" or "ytmusic.liked.filled" => "heart-filled.svg",
                "spotify.brand.full-green" => "spotify-full-green.svg", _ => null };
            if (filename is null) throw new IOException("No local icon fixture");
            var bytes = File.ReadAllBytes(Path.Combine(directory, filename));
            return Task.FromResult(new WidgetPresentationPackageIcon(icon.AssetId,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes));
        };
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var fullMotion = Environment.GetCommandLineArgs().Contains("--music-seek-motion");
        var themeAudit = Environment.GetCommandLineArgs().Contains("--media-theme-audit");
        var themes = themeAudit ? new[] { "original", "light", "high-contrast-large" } : new[] { "original" };
        var catalog = themeAudit ? new ThemeCatalog(new PlatformSettingsPaths(directory)) : null;
        var baselineFonts = new Dictionary<string, (string Id, double Size)>(StringComparer.Ordinal);
        foreach (var themeCase in themes)
        {
            var highContrast = themeCase == "high-contrast-large";
            WidgetViewPresenter.SetHighContrastStyleOverride(highContrast);
            presenter.ApplyAppearance(AppearanceSettings.Default with { Motion = fullMotion ? MotionPreference.Full : MotionPreference.Reduced, TextScale = highContrast ? 1.25 : 1 }, false);
            foreach (var path in files.Order(StringComparer.Ordinal))
            {
                using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
                var snapshot = SnapshotJson.Deserialize(Encoding.UTF8.GetBytes(document.RootElement.GetProperty("snapshot").GetRawText()));
                // Preserve every authored layout/style; substitute only the external
                // image transport with a deterministic decoded fixture image.
                snapshot = snapshot with { Root = OfflineImages(snapshot.Root) };
                var originalStyles = document.RootElement.GetProperty("renderStyles").Deserialize<Dictionary<string, BridgeNodeRenderStyles>>(options)!;
                var fixtureName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
                var name = themeCase == "original" ? fixtureName : fixtureName + "-" + themeCase;
                IReadOnlyDictionary<string, BridgeNodeRenderStyles> styles = originalStyles;
                if (themeCase != "original")
                {
                    // Compile the real package, platform defaults and selected user theme.
                    // Recoloring the page behind precomputed styles would not test the widget theme.
                    var entry = fixtureName.StartsWith("Spotify-", StringComparison.Ordinal) ? "spotify.wrss" : "ytmusic.wrss";
                    var package = WrssPackageLoader.LoadFile(Path.Combine(directory, entry), directory);
                    var compiled = ThemeLayerCompiler.Compile(catalog!.BuiltInDefault.Package, package,
                        catalog.Load(highContrast ? ThemeIdentity.BuiltInMonoInk : ThemeIdentity.BuiltInMineralLight, "1.0.0").Package);
                    if (!compiled.IsValid) throw new InvalidDataException(string.Join("; ", compiled.Diagnostics));
                    var resolved = new Dictionary<string, BridgeNodeRenderStyles>(StringComparer.Ordinal);
                    void Visit(ViewNode node, string prefix = "")
                    {
                        resolved[prefix + node.Id] = Compute(compiled.Theme!, node);
                        foreach (var child in node.Children) Visit(child, prefix);
                        if (node.FocusPresentation is { } fragment) Visit(fragment, prefix);
                        if (node.DefaultFocusPresentation is { } fallback) Visit(fallback, prefix);
                    }
                    Visit(snapshot.Root);
                    foreach (var layout in snapshot.PinnedLayouts)
                        if (layout.Root is { } pinnedRoot) Visit(pinnedRoot, layout.Id + "/");
                    styles = resolved;
                    Check(Walk(snapshot.Root).All(node => styles.ContainsKey(node.Id)), name + " resolves real layered styles for every rendered node");
                    if (!highContrast) Check(
                        JsonSerializer.Serialize(styles[snapshot.Root.Id]) != JsonSerializer.Serialize(originalStyles[snapshot.Root.Id]),
                        name + " applies a different widget-root palette rather than reusing default render styles");
                }
                var descriptor = new BridgeWidgetDescriptor { Id = name, Name = name, InstanceId = snapshot.WidgetInstanceId,
                    RuntimeGeneration = name, PresentationGeneration = name, Icon = WidgetGlyph.Music, PackageContentDigest = "" };
                var frame = new WidgetPresentationFrame(new(descriptor.Id, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, 1,
                    descriptor.InstanceId, snapshot.Sequence, snapshot.ActiveInputScopeId), descriptor, snapshot, styles);
                presenter.Width = snapshot.Surface!.PreferredWidth!.Value;
                presenter.Height = snapshot.Surface.PreferredHeight!.Value;
                presenter.Apply(frame);
                if (signals)
                {
                    var indicators = Walk(snapshot.Root).Where(node => node.Id.EndsWith(".bars", StringComparison.Ordinal) &&
                        node.Id != "network.signal.bars").ToArray();
                    Check(indicators.Length == 128, "Full scan");
                    var buttons = Walk(snapshot.Root).Where(node => node.ActionId == "wifi.connect.item").ToArray();
                    await Wait(() => Find<Button>("Widget." + buttons[0].Id)?.IsLoaded == true);
                    presenter.UpdateLayout();
                    await Task.Delay(180);
                    Check(Find<WidgetDrawing>("Widget." + indicators[0].Id)!.LayerCount > 0, "Visible signal realized");
                    Check(Find<WidgetDrawing>("Widget." + indicators[^1].Id)!.LayerCount == 0, "Offscreen signal deferred");
                    await SaveImage(path, "signals");
                    Check(Find<Button>("Widget." + buttons[0].Id)!.Focus(FocusState.Keyboard), "Network row focus");
                    for (var i = 1; i < 12; i++)
                    {
                        Check(presenter.MoveFocus(FocusNavigationDirection.Down), "Move through Wi-Fi rows");
                        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find<Button>("Widget." + buttons[i].Id)));
                    }
                    await Task.Delay(280);
                    await SaveImage(path, "signals-scroll");
                    var scroller = Find<ScrollViewer>("Widget.network.wifi.body.scroll")!;
                    var focusedSignal = Find<WidgetDrawing>("Widget." + indicators[11].Id)!;
                    var finalY = focusedSignal.TransformToVisual(scroller).TransformPoint(new()).Y;
                    Check(focusedSignal.LayerCount > 0 && finalY >= 0 && finalY < scroller.ActualHeight,
                        $"Focused signal visible at {finalY}, scroll {scroller.VerticalOffset}/{scroller.ScrollableHeight}, viewport {scroller.ActualHeight}, {focusedSignal.ViewportEvidence}");
                    continue;
                }
                if (mixerSessions)
                {
                    var sliders = document.RootElement.GetProperty("sessionSliders").EnumerateArray()
                        .Select(id => "Widget." + id.GetString()).ToArray();
                    Check(sliders.Length == 4, "Shared WebView, two players and external session");
                    foreach (var width in new[] { 320, 520 })
                    {
                        presenter.Width = width;
                        presenter.UpdateLayout();
                        await Wait(() => Find<Slider>(sliders[0]) is { IsLoaded: true });
                        var first = Find<Slider>(sliders[0])!;
                        Check(first.Focus(FocusState.Keyboard), "Shared slider accepts focus at " + width);
                        for (int i = 0; i < sliders.Length; i++)
                        {
                            if (i > 0) Check(presenter.MoveFocus(FocusNavigationDirection.Down), $"Move to session {i}");
                            var current = Find<Slider>(sliders[i])!;
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), current));
                            await Task.Delay(220);
                            var bounds = current.TransformToVisual(presenter).TransformBounds(new(0, 0, current.ActualWidth, current.ActualHeight));
                            Check(bounds.Left >= -1 && bounds.Right <= width + 1 && bounds.Top >= -1 &&
                                bounds.Bottom <= presenter.ActualHeight + 1, $"Session {i} is visible at {width}");
                            var label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(current);
                            Check(label.Contains("Shared volume", StringComparison.Ordinal) == (i == 0),
                                $"Only the verified shared volume has a shared label at {width} ({i})");
                        }
                        await SaveImage(path, name + "-" + width);
                    }
                    continue;
                }
                if (sessionPlayers)
                {
                    await Wait(() => Find<Button>("Widget.media.play-toggle") != null);
                    foreach (var width in new[] { 360, 580 })
                    {
                        presenter.Width = width;
                        presenter.Height = double.NaN;
                        presenter.UpdateLayout();
                        await Task.Delay(160);
                        var toggle = Find<Button>("Widget.media.play-toggle")!;
                        Check(toggle.Focus(FocusState.Keyboard), name + " keyboard transport focus at " + width);
                        var firstTab = Walk(snapshot.Root).FirstOrDefault(item => item.ActionId == "media.select" && item.IsSelected == true);
                        if (firstTab != null)
                        {
                            Check(presenter.MoveFocus(FocusNavigationDirection.Up), name + " Up to the selected session");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find<Button>("Widget." + firstTab.Id)));
                            Check(presenter.MoveFocus(FocusNavigationDirection.Down), name + " Down to Play");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), toggle));
                        }
                        if (name == "Many")
                        {
                            Check(presenter.MoveFocus(FocusNavigationDirection.Up), name + " return to session strip");
                            var scroll = Find<ScrollViewer>("Widget.media.session-scroll")!;
                            Check(scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden &&
                                scroll.HorizontalScrollMode == ScrollMode.Enabled && scroll.ScrollableWidth > 0,
                                "Session strip scrolls without overlaying the focus target at " + width);
                            var all = Walk(snapshot.Root).Where(n => n.ActionId == "media.select").ToArray();
                            for (var i = 1; i < all.Length; ++i)
                                Check(presenter.MoveFocus(FocusNavigationDirection.Right), "Reach session " + i);
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),
                                Find<Button>("Widget." + all[^1].Id)) && scroll.HorizontalOffset > 0);
                            for (var i = 1; i < all.Length; ++i) presenter.MoveFocus(FocusNavigationDirection.Left);
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot),
                                Find<Button>("Widget." + all[0].Id)) && scroll.HorizontalOffset < 1);
                        }
                        if (name == "Windows-current")
                            Check(firstTab?.Text == "Browser audio" && Walk(snapshot.Root).First(item => item.ActionId == "media.select").Text == "Music",
                                "Windows selection keeps widget players first");
                        if (name == "Widget-and-Windows")
                        {
                            var tabs = Walk(snapshot.Root).Where(item => item.ActionId == "media.select").ToArray();
                            Check(tabs.Length == 2 && firstTab == tabs[0], "Widget first in shared strip");
                            Check(presenter.MoveFocus(FocusNavigationDirection.Up), "Move to widget player");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find<Button>("Widget." + tabs[0].Id)));
                            Check(presenter.MoveFocus(FocusNavigationDirection.Right), "Move to Windows player");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find<Button>("Widget." + tabs[1].Id)));
                            Check(presenter.MoveFocus(FocusNavigationDirection.Left), "Move back to widget player");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find<Button>("Widget." + tabs[0].Id)));
                            Check(presenter.MoveFocus(FocusNavigationDirection.Down), "Return to Play");
                            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), toggle));
                        }
                        foreach (var id in new[] { "previous", "play-toggle", "next" })
                        {
                            var button = Find<Button>("Widget.media." + id)!;
                            var bounds = button.TransformToVisual(presenter).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                            Check(bounds.Left >= -1 && bounds.Right <= width + 1 && bounds.Bottom <= presenter.ActualHeight + 1,
                                name + " " + id + " inside " + width);
                        }
                        await SaveImage(path, name + "-" + width);
                    }
                    continue;
                }
                var artId = Walk(snapshot.Root).First(node => node.Kind == ViewNodeKind.Image && node.Id.Contains("artwork", StringComparison.Ordinal)).Id;
                await Wait(() => Find<WidgetArtworkView>("Widget." + artId) is { Source: BitmapSource { PixelWidth: > 0 } });
                presenter.UpdateLayout();
                if (themeCase == "original")
                {
                    var text = Walk(snapshot.Root).Where(node => node.Kind == ViewNodeKind.Text)
                        .Select(node => (node.Id, Element: Find<TextBlock>("Widget." + node.Id)))
                        .FirstOrDefault(item => item.Element is { ActualHeight: > 0, FontSize: > 0 });
                    if (text.Element is not null) baselineFonts[fixtureName] = (text.Id, text.Element.FontSize);
                }
                if (highContrast && baselineFonts.TryGetValue(fixtureName, out var baseline))
                    Check(Find<TextBlock>("Widget." + baseline.Id) is { } enlarged && enlarged.FontSize >= baseline.Size * 1.24,
                        name + " applies enlarged text to native content rather than only recording the setting");
                Check(Descendants(presenter).OfType<ScrollViewer>().All(scroll => scroll.ExtentWidth <= scroll.ViewportWidth + 1),
                    name + " avoids horizontal scrolling at its authored viewport and text scale");
                if (fixtureName.StartsWith("Spotify-", StringComparison.Ordinal))
                {
                    var prefix = fixtureName == "Spotify-UpNext-Pin" ? "spotify.player.pinned-up-next" :
                        fixtureName.Contains("Pin", StringComparison.Ordinal) ? "spotify.player.pinned-compact" : "spotify";
                    var titleId = Walk(snapshot.Root).Single(node => node.StyleClasses.Contains("spotify-track-title")).Id;
                    var title = Find<TextBlock>("Widget." + titleId)!;
                    var heading = Find<FrameworkElement>("Widget." + prefix + ".track-heading")!;
                    // TextBlock.ActualWidth reports its text extent, not the stretched layout slot.
                    var slot = Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(title);
                    var bounds = ((UIElement)VisualTreeHelper.GetParent(title)).TransformToVisual(heading).TransformBounds(slot);
                    Check(title.HorizontalAlignment == HorizontalAlignment.Stretch && title.TextAlignment == TextAlignment.Center && Math.Abs(bounds.Left + bounds.Width / 2 - heading.ActualWidth / 2) <= 1,
                        name + $" centers the song title across the player independently of the saved-song button (alignment={title.TextAlignment}, left={bounds.Left}, width={bounds.Width}, heading={heading.ActualWidth})");
                }
                if(fixtureName.StartsWith("YouTubeMusic-",StringComparison.Ordinal)&&!highContrast)
                {
                    var playerScroll=Find<ScrollViewer>("Widget."+(fixtureName.Contains("Pin",StringComparison.Ordinal)?"player.pinned.scroll":"player.main.scroll"))!;
                    Check(playerScroll.ExtentHeight<=playerScroll.ViewportHeight+1,
                        name+" fits the normal player without a tiny vertical scroll range");
                    foreach(var buttonId in new[]{"shuffle","previous","toggle","next","repeat","like"})
                    {
                        var prefix=fixtureName.Contains("Pin",StringComparison.Ordinal)?"player.pinned.":"player.main.";
                        if(Find<Button>("Widget."+prefix+buttonId) is not {} transport)continue;
                        var bounds=transport.TransformToVisual(playerScroll).TransformBounds(new(0,0,transport.ActualWidth,transport.ActualHeight));
                        var viewport=WidgetScrollViewport.ContentBounds(playerScroll);
                        Check(bounds.Left>=viewport.Left-1&&bounds.Right<=viewport.Right+1,name+" keeps transport inside its own player viewport: "+buttonId);
                    }
                }
                var art = Find<WidgetArtworkView>("Widget." + artId)!;
                var authoredWidth = styles[artId].Base.GetValueOrDefault("width")?.Number ?? 96;
                var authoredHeight = styles[artId].Base.GetValueOrDefault("height")?.Number ?? 96;
                Check(art.ActualWidth >= authoredWidth - 1 && art.ActualHeight >= authoredHeight - 1,
                    name + " paints decoded player artwork at its authored size");
                foreach (var height in new[] { presenter.Height, snapshot.Surface.MinimumHeight ?? presenter.Height }.Distinct())
                {
                    presenter.Height = height;
                    presenter.UpdateLayout();
                    foreach (var node in Walk(snapshot.Root).Where(node => node.Kind == ViewNodeKind.Button))
                    {
                        if (Find<Button>("Widget." + node.Id) is not { IsLoaded: true, Visibility: Visibility.Visible } button || button.ActualWidth == 0) continue;
                        var bounds = button.TransformToVisual(presenter).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                        var inScroll = false;
                        for (DependencyObject? parent = VisualTreeHelper.GetParent(button); parent is not null && !ReferenceEquals(parent, presenter); parent = VisualTreeHelper.GetParent(parent))
                            if (parent is ScrollViewer) { inScroll = true; break; }
                        if (!inScroll) Check(bounds.Top >= -1 && bounds.Bottom <= presenter.ActualHeight + 1,
                            name + " keeps " + node.Id + " inside the vertical viewport at height " + height);
                        Check(bounds.Left >= -1 && bounds.Right <= presenter.ActualWidth + 1,
                            name + " keeps " + node.Id + " inside the horizontal viewport at height " + height);
                    }
                    foreach (var node in Walk(snapshot.Root).Where(node => node.Kind == ViewNodeKind.Button &&
                        (node.Id.EndsWith(".play-toggle", StringComparison.Ordinal) || node.Id.EndsWith(".toggle", StringComparison.Ordinal))))
                    {
                        var button = Find<Button>("Widget." + node.Id);
                        if (button is not { IsEnabled: true, IsLoaded: true }) continue;
                        Check(button.Focus(FocusState.Keyboard), name + " accepts focus on transport at height " + height);
                        // Match controller navigation's explicit bring-into-view step.
                        // Direct native Focus alone does not exercise that host path.
                        button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                        await Wait(() =>
                        {
                            var current = button.TransformToVisual(presenter).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                            return current.Top >= -1 && current.Bottom <= presenter.ActualHeight + 1;
                        });
                        var bounds = button.TransformToVisual(presenter).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                        Check(bounds.Top >= -1 && bounds.Bottom <= presenter.ActualHeight + 1,
                            name + " reveals focused transport within the viewport at height " + height);
                    }
                }
                presenter.Height = snapshot.Surface.PreferredHeight.Value;
                presenter.UpdateLayout();
                var saveNode = Walk(snapshot.Root).FirstOrDefault(node => node.Id.EndsWith(".saved", StringComparison.Ordinal) || node.Id.EndsWith(".like", StringComparison.Ordinal));
                if (saveNode is not null && Find<Button>("Widget." + saveNode.Id) is { } save)
                {
                    save.Focus(FocusState.Keyboard);
                    save.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    foreach (var busy in new[] { true, false })
                    {
                        var next = snapshot with { Sequence = snapshot.Sequence + (busy ? 1 : 2), Root = BusyNode(snapshot.Root) };
                        presenter.Apply(frame with { Authority = frame.Authority with { SnapshotSequence = next.Sequence }, Snapshot = next });
                        presenter.UpdateLayout();
                        Check(ReferenceEquals(save, Find<Button>("Widget." + saveNode.Id)) && save.IsEnabled && save.IsTabStop &&
                            ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), save),
                            name + " preserves the same focused save control when busy=" + busy);
                        ViewNode BusyNode(ViewNode node) => node with { IsBusy = node.Id == saveNode.Id ? busy : node.IsBusy,
                            Children = node.Children.Select(BusyNode).ToArray() };
                    }
                }
                await Task.Delay(80);
                presenter.WriteLayoutDiagnostics(Path.Combine(directory, name + ".layout.json"));
                var tracks = Walk(snapshot.Root).Where(n => n.Drawing?.SliderTrack != null).ToArray();
                if (!spotifyPins && themeCase != "original" && fixtureName != "Spotify-Player" && tracks.Length == 0) continue;
                await SaveImage(path, name);
                if (tracks.Length != 0)
                {
                    var id = tracks.First().Drawing!.SliderTrack!.SliderId;
                    var control = Walk(snapshot.Root).Single(n => n.Id == id);
                    var seek = Find<WidgetSlider>("Widget." + id)!;
                    var played = Find<WidgetDrawing>("Widget." + tracks.First(n => !n.Drawing!.SliderTrack!.Remaining).Id)!;
                    var remaining = Find<WidgetDrawing>("Widget." + tracks.First(n => n.Drawing!.SliderTrack!.Remaining).Id)!;
                    Check(!played.IsHitTestVisible && !remaining.IsHitTestVisible && seek.IsHitTestVisible &&
                        seek.ActualHeight >= 32 && Math.Abs(seek.ActualWidth - played.ActualWidth) < 1,
                        name + " only the full-size native slider accepts input");
                    if (highContrast)
                    {
                        Check(seek.TrackRange() == null && played.Bounds.Width == 0 && remaining.Bounds.Width == 0,
                            name + " restores native track in high contrast");
                        continue;
                    }
                    var original = seek.Value;
                    var handle = Descendants(seek).OfType<Microsoft.UI.Xaml.Controls.Primitives.Thumb>().Single(t => t.Name == "HorizontalThumb");
                    Check(handle.Opacity == 0 && handle.IsHitTestVisible, name + " thumb retains pointer input without duplicate paint");
                    Check(seek.Focus(FocusState.Keyboard), name + " keyboard focus on waveform");
                    if (control.SliderInteractionMode == SliderInteractionMode.ActivateToAdjust)
                        await presenter.HandleControllerButtonAsync(ControllerButton.A);
                    var before = played.Bounds.Width;
                    Check(presenter.MoveFocus(FocusNavigationDirection.Right) && played.Bounds.Width > before &&
                        ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), seek),
                        name + " controller seeks immediately without a snapshot");
                    if (fullMotion)
                    {
                        await Task.Delay(280);
                        await SaveImage(path, name + "-adjusting");
                    }
                    foreach (double fraction in new[] { 0, .25, .75, 1 })
                    {
                        double span = seek.Maximum - seek.Minimum;
                        // Pointer-style values can fall between the five-second steps.
                        // The host immediately reconciles them to the actual seek target.
                        seek.Value = seek.Minimum + fraction * span;
                        double actual = (seek.Value - seek.Minimum) / span;
                        double width = played.Bounds.Width + remaining.Bounds.Width;
                        Check(Math.Abs(actual - fraction) <= seek.StepFrequency / span && width > seek.ActualWidth - 64 &&
                            Math.Abs(played.Bounds.Right - remaining.Bounds.Left) < .1 &&
                            Math.Abs(played.Bounds.Width - actual * width) < .1,
                            $"{name} continuous track at {fraction} (native {actual}, {played.Bounds}, {remaining.Bounds})");
                    }
                    // Compare pixel geometry on exact native steps. For arbitrary
                    // values WinUI can retain the pre-snap thumb until the next layout.
                    foreach (var target in new[] { seek.Minimum, seek.Minimum + 2 * seek.StepFrequency,
                        seek.Maximum - (seek.Maximum - seek.Minimum) % seek.StepFrequency, seek.Maximum })
                    {
                        seek.Value = target;
                        seek.UpdateLayout();
                        var center = handle.TransformToVisual(seek).TransformPoint(new(handle.ActualWidth / 2, 0));
                        Check(Math.Abs(center.X - played.Bounds.Right) < 1.5 && Math.Abs(seek.Value - target) < .01,
                            $"{name} native thumb at {center.X}, painted to {played.Bounds.Right} at {seek.Value}/{seek.Maximum}");
                    }
                    seek.Value = original;
                    var nativeRail = Descendants(seek).OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
                        .Single(rect => rect.Name == "HorizontalTrackRect");
                    seek.TrackContrast(true);
                    Check(nativeRail.Stroke is SolidColorBrush outline && outline.Color == Shell.ShellChromePalette.WindowColors().Foreground &&
                        handle.Opacity == 1 && played.Bounds.Width == 0 && remaining.Bounds.Width == 0,
                        name + " restores native paint on contrast change");
                    seek.TrackContrast(false);
                    Check(nativeRail.Stroke == null && handle.Opacity == 0 && played.Bounds.Width > 0 && remaining.Bounds.Width > 0,
                        name + " restores split at current value without rebinding");
                    var drawings = tracks.Select(n => Find<WidgetDrawing>("Widget." + n.Id)!).ToArray();
                    foreach (var wave in drawings) wave.Visibility = Visibility.Collapsed;
                    presenter.UpdateLayout();
                    Check(handle.Opacity == 1 && seek.TrackRange() == null, name + " collapsed art restores the standard slider");
                    foreach (var wave in drawings) wave.Visibility = Visibility.Visible;
                    presenter.UpdateLayout();
                    await Wait(() => handle.Opacity == 0 && played.Bounds.Width > 0 && remaining.Bounds.Width > 0);
                    Check(Math.Abs(played.Bounds.Right - remaining.Bounds.Left) < .1, name + " restores waveform after reveal");
                    if (control.SliderInteractionMode == SliderInteractionMode.ActivateToAdjust)
                        await presenter.HandleControllerButtonAsync(ControllerButton.A);
                }
            }
        }
        async Task SaveImage(string path, string name)
        {
            var raster = new RenderTargetBitmap();
            await raster.RenderAsync(presenter);
            var output = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            var folder = await output.GetParentAsync();
            var png = await folder.CreateFileAsync(name + ".png", CreationCollisionOption.ReplaceExisting);
            using var stream = await png.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)raster.PixelWidth, (uint)raster.PixelHeight,
                96, 96, (await raster.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
        }

        static IEnumerable<ViewNode> Walk(ViewNode node)
        { yield return node; foreach (var child in node.Children) foreach (var item in Walk(child)) yield return item; }
        static ViewNode OfflineImages(ViewNode node)
        {
            // Collection contents are independent of player/chrome geometry.
            // Preserve the viewport's style/visibility without its worker lease.
            if (node.Kind == ViewNodeKind.IndexedCollection)
                return new() { Id = node.Id, Kind = ViewNodeKind.Scroll, ScrollAxis = WidgetProtocol.ScrollAxis.Vertical,
                    StyleClasses = node.StyleClasses, InputScopeId = node.InputScopeId, VisibleWhen = node.VisibleWhen };
            return node with { Children = node.Children.Select(OfflineImages).ToArray(),
                ImageSource = node.Kind == ViewNodeKind.Image ? null : node.ImageSource,
                ArtworkHandle = node.Kind == ViewNodeKind.Image ? "fixture-artwork" : node.ArtworkHandle };
        }
    }
}
