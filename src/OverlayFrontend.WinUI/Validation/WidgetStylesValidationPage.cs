using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;
using Windows.UI;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

/// <summary>Autonomous native style checks; no controller owner, launch or OS-theme changes.</summary>
internal sealed partial class WidgetStylesValidationPage : Page, IAsyncDisposable
{
    private readonly TextBlock status = new() { Text = "Style checks pending", TextWrapping = TextWrapping.Wrap,
        MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel host = new() { Spacing = 10 };
    private readonly WidgetViewPresenter presenter = new();
    private readonly Button outside = new() { Content = "Outside widget" };
    private long sequence;
    private bool started;
    private int actions;
    private readonly List<string> checks = [];
    internal WidgetStylesValidationPage()
    {
        AutomationProperties.SetAutomationId(status, "Styles.Status");
        AutomationProperties.SetAutomationId(outside, "Styles.Outside");
        host.Children.Add(status); host.Children.Add(outside); host.Children.Add(presenter); Content = host;
        presenter.DispatchActionAsync = _ => { ++actions; return Task.CompletedTask; };
        Loaded += async (_, _) =>
        {
            if (started) return; started = true;
            try
            {
                if (Environment.GetCommandLineArgs().Contains("--await-validation-foreground"))
                {
                    status.Text = "Waiting for validation window activation";
                    using var activationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (App.Window is not MainWindow { ValidationOwnsForeground: true })
                        await Task.Delay(25, activationDeadline.Token);
                }
                await RunAsync(); status.Text = $"PASS: {checks.Count} native style checks\n" + string.Join("\n", checks);
            }
            catch (Exception error) { status.Text = "FAIL: " + error; }
            finally { WidgetViewPresenter.SetHighContrastStyleOverride(null); }
        };
    }

    private async Task RunAsync()
    {
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--player-panels") is { } players)
        { await PlayerPanelsAsync(players); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--toast-checks") is { } toastPath)
        { await ToastChecksAsync(toastPath); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--discord-shelf-fixtures") is { } shelfPath)
        { await DiscordShelfAsync(shelfPath); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--native-chat-scroll-output") is { } nativeChatOutput)
        { await NativeChatScrollAsync(nativeChatOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gif-resource-output") is { } gifResourceOutput)
        {
            var terminalText = Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gif-resource-terminal-ms");
            var terminalMilliseconds = terminalText is null ? 0 : int.Parse(terminalText, System.Globalization.CultureInfo.InvariantCulture);
            if (terminalMilliseconds is < 0 or > 180_000) throw new ArgumentOutOfRangeException(nameof(terminalMilliseconds));
            await GifResourcesAsync(gifResourceOutput, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gif-resource-input")
                ?? throw new ArgumentException("Generated GIF resource fixture required."), terminalMilliseconds);
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--media-retirement-output") is { } retirementOutput)
        { await MediaRetirementAsync(retirementOutput,Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--capture-mp4")??throw new ArgumentException("Synthetic MP4 required."));return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--inline-video-output") is { } inlineOutput)
        {
            var clip = Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4") ?? throw new ArgumentException("Synthetic MP4 required.");
            if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--inline-video-pipe") is { } pipe)
                await IndexedInlineVideoAsync(inlineOutput,pipe,clip);
            else await InlineVideoAsync(inlineOutput,clip);
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--text-provider-lifetime-output") is { } textLifetimeOutput)
        { await TextProviderLifetimeAsync(textLifetimeOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--opacity-interop-output") is { } opacityOutput)
        { await OpacityInteropAsync(opacityOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--image-format-output") is { } imageFormatOutput)
        { await ImageFormatsAsync(imageFormatOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--public-media-stream-output") is { } publicMediaOutput)
        { await PublicMediaStreamAsync(publicMediaOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--public-inline-timing") is { } timingOutput)
        { await PublicInlineTimingAsync(timingOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--rich-text-layout-output") is { } richTextOutput)
        { await RichTextLayoutAsync(richTextOutput); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--reading-groups-output") is {} readingOutput)
        {await ReadingGroupsAsync(readingOutput,Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--reading-groups-pipe")??throw new ArgumentException("Reading fixture pipe required."));return;}
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--playnite-header-fixture") is { } headerFixture)
        { await PlayniteHeaderAsync(headerFixture); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--playnite-award-fixture") is { } awardFixture)
        { await PlayniteAwardAsync(awardFixture); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-selection-fixtures") is { } selectionFixtures)
        { await CaptureSelectionAsync(selectionFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--remote-image-output") is { } remoteImageOutput)
        { await RemoteImageAsync(remoteImageOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--media-gallery-output") is { } galleryOutput)
        { await MediaGalleryAsync(galleryOutput, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4")
            ?? throw new ArgumentException("A synthetic clip is required.")); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--anchored-shelf-output") is { } shelfOutput)
        { await AnchoredShelfAsync(shelfOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--media-audio-output") is { } audioOutput)
        { await MediaAudioAsync(audioOutput, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4")
            ?? throw new ArgumentException("A synthetic clip is required.")); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gallery-preview-output") is { } galleryPreviewOutput)
        { await GalleryPreviewAsync(galleryPreviewOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--short-preview-output") is { } shortPreviewOutput)
        { await ShortPreviewsAsync(shortPreviewOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--video-animation-output") is { } animationOutput)
        { await VideoAnimationAsync(animationOutput, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4")
            ?? throw new ArgumentException("Synthetic MP4 required.")); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--static-artwork-paint-output") is {} staticPaintOutput)
        { await StaticArtworkPaintAsync(staticPaintOutput); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--animated-artwork-output") is {} animatedOutput)
        {await AnimatedArtworkProbeAsync(animatedOutput);return;}
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--preview-parts-output") is { } previewParts)
        { await PreviewPartsAsync(previewParts, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4")
            ?? throw new ArgumentException("An owned16:9 clip is required.")); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--page-cache-output") is { } pageCacheOutput)
        {
            Exception? failure = null;
            try { await NativePageCacheAsync(); await NativeSectionCacheAsync(); await NativeScopedSectionCacheAsync(); await NativeNestedSectionReturnAsync(); await NativePageCacheBudgetAsync(); await NativeCachedDragAsync(); await NativePresentationMemoryAsync(); await NativeSectionTransitionsAsync(); }
            catch (Exception error) { failure = error; }
            Directory.CreateDirectory(pageCacheOutput);
            await File.WriteAllTextAsync(Path.Combine(pageCacheOutput, "result.json"), System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() }));
            if (failure is not null) throw failure;
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--button-paint-output") is { } buttonPaintOutput)
        {
            Exception? failure = null;
            try { await NativeButtonPaintAsync(); await NativeBusyFocusAsync(); }
            catch (Exception error) { failure = error; }
            Directory.CreateDirectory(buttonPaintOutput);
            await File.WriteAllTextAsync(Path.Combine(buttonPaintOutput, "result.json"), System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() }));
            if (failure is not null) throw failure;
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-editor-output") is { } editorOutput)
        { await CaptureEditorAsync(editorOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--playnite-capture-settings-fixture") is { } captureSettings)
        { await PlayniteCaptureSettingsAsync(captureSettings); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--disclosure-output") is { } disclosureOutput)
        { await DisclosuresAsync(disclosureOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--resize-navigation-output") is { } resizeOutput)
        {
            Exception? failure = null;
            try { await ResizeNavigationAsync(); }
            catch (Exception error) { failure = error; }
            await File.WriteAllTextAsync(resizeOutput, System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() }));
            if (failure is not null) throw failure;
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-delete-fixtures") is { } captureDeleteFixtures)
        { await CaptureDeleteAsync(captureDeleteFixtures); return; }
        if (Environment.GetCommandLineArgs().Contains("--high-contrast-palette-only"))
        { await HighContrastPaletteAsync(); return; }
        if (Environment.GetCommandLineArgs().Contains("--acrylic-panels-only"))
        { await AcrylicPanelsAsync(); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--indexed-publication-output") is {} publicationOutput)
        {
            var count=0;Exception? failure=null;
            try
            {
                count+=await IndexedSourcePublicationScenarios.RunAsync(DispatcherQueue);
                count+=await IndexedSourceReentrancyScenarios.RunAsync(DispatcherQueue);
                count+=await IndexedSourceLifetimeScenarios.RunAsync(DispatcherQueue);
                count+=await IndexedSourceRetentionScenarios.RunAsync(DispatcherQueue);
                count+=await GuideRetirementAsync();
            }
            catch(Exception error){failure=error;}
            await File.WriteAllTextAsync(publicationOutput,System.Text.Json.JsonSerializer.Serialize(new{passed=failure is null,checks=count,error=failure?.ToString()}));
            if(failure is not null)throw failure;
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--acrylic-previews-output") is { } acrylicOutput)
        { await AcrylicPreviewsAsync(acrylicOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--interactive-previews-output") is { } interactivePreviewsOutput)
        { await InteractivePreviewsAsync(interactivePreviewsOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--media-previews-output") is { } mediaPreviewsOutput)
        { await MediaPreviewsAsync(mediaPreviewsOutput, Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--capture-mp4") ?? throw new ArgumentException("Synthetic MP4 required.")); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--pob-workflow-fixtures") is { } workflowFixtures)
        { await PobWorkflowsAsync(workflowFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--pob-readonly-preview-fixtures") is { } readonlyFixtures)
        { await PobReadonlyPreviewsAsync(readonlyFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--pob-gem-effects-fixtures") is { } gemEffectsFixtures)
        { await PobPreviewMatrixAsync(gemEffectsFixtures, ["gem1", "gem2"]); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--pob-item-inspection-fixtures") is { } itemFixtures)
        { await PobItemInspectionAsync(itemFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--permission-layout-fixtures") is { } permissionFixtures)
        { await PermissionLayoutsAsync(permissionFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--display-controls-fixtures") is { } displayFixtures)
        { await DisplayControlsAsync(displayFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--pob-gem-inspection-fixtures") is { } gemFixtures)
        { await PobGemInspectionAsync(gemFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--focus-previews-output") is { } previewsOutput)
        { await FocusPreviewsAsync(previewsOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--scroll-edge-cues-output") is { } scrollCuesOutput)
        { await ScrollEdgeCuesAsync(scrollCuesOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--anchored-validation-output") is { } anchoredOutput)
        { await AnchoredPresentationsAsync(anchoredOutput); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--widget-status-fixtures") is { } statusFixtures)
        { await WidgetStatusAsync(statusFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--marketplace-fixtures") is { } marketplaceFixtures)
        { await MarketplaceAsync(marketplaceFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--catalogue-theme-preview") is { } previewDirectory)
        { await CatalogueThemePreviewAsync(previewDirectory); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--render-catalogue-theme") is { } renderDirectory)
        { await RenderCatalogueThemeAsync(renderDirectory); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--presentation-layer-fixtures") is { } layerFixtures)
        { await PresentationLayersAsync(layerFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--page-navigation-fixtures") is { } pageFixtures)
        { await PageNavigationAsync(pageFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gallery-scroll-fixtures") is { } galleryFixtures)
        { await GalleryScrollRevealAsync(galleryFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gamehelp-citation-fixtures") is { } citationFixtures)
        { await GameHelpCitationsAsync(citationFixtures); return; }
        if (Environment.GetCommandLineArgs().Contains("--directional-navigation-only"))
        {
            Exception? failure = null;
            try { await DirectionalNavigationAsync(); }
            catch (Exception error) { failure = error; throw; }
            finally
            {
                if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--directional-navigation-result") is { } result)
                    System.IO.File.WriteAllText(result, System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() }));
            }
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--local-install-only"))
        { await LocalInstallDialogAsync(); return; }
        await AuthoringAdmissionAsync();
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--scroll-focus-result") is { } scrollResult)
        {
            Exception? failure = null;
            try { await NativeScrollFocusAsync(); }
            catch (Exception error) { failure = error; throw; }
            finally { System.IO.File.WriteAllText(scrollResult, System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() })); }
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--switch-commands-only"))
        { await SwitchCommandsAsync(); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--settings-layout-fixtures") is { } settingsFixtures)
        { await SettingsProductionLayoutAsync(settingsFixtures); return; }
        if (Environment.GetCommandLineArgs().Contains("--playnite-layout-only") && App.ValidationFixturePath is { } playniteFixture)
        { await PlayniteProductionLayoutAsync(playniteFixture); return; }
        if (Environment.GetCommandLineArgs().Contains("--artwork-fit-only"))
        { await NativeArtworkFitAsync(); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--focus-decoration-result") is {} focusDecorationResult)
        {
            Exception? failure=null;
            try{await NativeFocusDecorationAsync(); await PosterSheenAsync();}
            catch(Exception error){failure=error;}
            await File.WriteAllTextAsync(focusDecorationResult,System.Text.Json.JsonSerializer.Serialize(new{passed=failure is null,checks,error=failure?.ToString()}));
            if(failure is not null)throw failure;
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--flow-layout-only"))
        { await FlowSpacingAndJustificationAsync(); await GrowingControlsAndGroupHeadersAsync(); return; }
        if (Environment.GetCommandLineArgs().Contains("--explicit-grid-only"))
        { await ExplicitGridAsync(); return; }
        if(Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(),"--explicit-grid-result") is {} gridResult)
        {
            Exception? failure=null;
            try{await ExplicitGridAsync();}catch(Exception error){failure=error;}
            await File.WriteAllTextAsync(gridResult,System.Text.Json.JsonSerializer.Serialize(new{passed=failure is null,checks,error=failure?.ToString()}));
            if(failure is not null)throw failure;
            return;
        }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--youtube-slider-fixture") is { } youtubeSlider)
        { await YouTubeSliderSpacingAsync(youtubeSlider); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--content-sizing-result") is { } sizingResult)
        {
            Exception? failure = null;
            try { await ContentSizingAsync(); }
            catch (Exception error) { failure = error; throw; }
            finally { System.IO.File.WriteAllText(sizingResult, System.Text.Json.JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString() })); }
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--context-indicator-only"))
        { await NativeContextIndicatorAsync(); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--media-layout-fixtures") is { } mediaFixtures)
        { await NativeMediaLayoutsAsync(mediaFixtures); return; }
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--spotify-busy-fixtures") is { } spotifyFixtures)
        { await NativeSpotifyBusyAsync(spotifyFixtures); return; }
        if (Environment.GetCommandLineArgs().Contains("--artwork-only")) { await NativeArtworkAsync(); return; }
        await ExplicitGridAsync();
        await NativeToolTipsAsync();
        WidgetViewPresenter.SetHighContrastStyleOverride(false);
        await FocusAndSelectionThemesAsync();
        var styles = Styles();
        Apply(styles);
        await Wait(() => Find<Button>("Widget.button") is not null);
        var button = Find<Button>("Widget.button")!;
        var root = Find<Grid>("Widget.root")!;
        var text = Find<TextBlock>("Widget.text")!;
        outside.Focus(FocusState.Programmatic);
        await Wait(() => button.FocusState == FocusState.Unfocused && ColorOf(button.Background) == Color.FromArgb(255, 16, 32, 48));
        Check(root.Padding == new Thickness(8, 2, 4, 6) && root.CornerRadius == new CornerRadius(7), "panel padding and corner radius use native properties");
        Check(root.BorderThickness == new Thickness(1, 3, 1, 1) && ColorOf(root.BorderBrush) == Color.FromArgb(255, 68, 85, 102), "uniform border color and per-edge widths apply");
        Check(ColorOf(root.Background) == Color.FromArgb(68, 17, 34, 51) && Near(root.Opacity, .8),
            $"CSS RGBA order and subtree opacity remain distinct (color={ColorOf(root.Background)}, opacity={root.Opacity:R})");
        Check(ColorOf(text.Foreground) == Color.FromArgb(128, 255, 0, 0) && text.FontSize == 20 && text.FontWeight.Weight == 700 &&
            text.FontFamily.Source == "Consolas" && text.CharacterSpacing == 100 && text.TextAlignment == TextAlignment.Right,
            "text color typography and em letter spacing apply");
        Check(button.UseSystemFocusVisuals, "native focus visuals remain enabled");
        button.Focus(FocusState.Programmatic);
        await Wait(() => ColorOf(button.Background) == Color.FromArgb(255, 64, 96, 128));
        Check(ColorOf(button.Foreground) == Color.FromArgb(255, 255, 238, 0), "native focus selects the complete focused style");
        await presenter.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
        Check(ColorOf(button.Background) == Color.FromArgb(255, 171, 205, 239) && actions == 1, "controller press shares styles without duplicating action admission");
        await presenter.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Repeated);
        Check(ColorOf(button.Background) == Color.FromArgb(255, 171, 205, 239) && actions == 1, "repeat preserves pressed presentation without reactivation");
        Apply(styles);
        Check(ReferenceEquals(button, Find<Button>("Widget.button")) && ColorOf(button.Background) == Color.FromArgb(255, 171, 205, 239),
            "ordinary snapshots preserve the native control and held presentation");
        await presenter.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
        Check(ColorOf(button.Background) == Color.FromArgb(255, 64, 96, 128), "release restores focused presentation");

        WidgetViewPresenter.SetHighContrastStyleOverride(true);
        await Wait(() => root.Opacity == 1);
        Check(ColorOf(root.Background).A == 255 && ColorOf(button.Foreground) != ColorOf(button.Background), "high contrast uses opaque system colors with readable foreground");
        WidgetViewPresenter.SetHighContrastStyleOverride(false);
        await Wait(() => Near(root.Opacity, .8));
        Check(ColorOf(root.Background) == Color.FromArgb(68, 17, 34, 51), "leaving high contrast restores authored colors");
        Apply(new Dictionary<string, BridgeNodeRenderStyles>());
        Check(ReferenceEquals(root.ReadLocalValue(Panel.BackgroundProperty), DependencyProperty.UnsetValue) &&
            ReferenceEquals(button.ReadLocalValue(Control.PaddingProperty), DependencyProperty.UnsetValue) &&
            ReferenceEquals(text.ReadLocalValue(TextBlock.FontFamilyProperty), DependencyProperty.UnsetValue),
            "removed styles clear owned local values instead of installing transparent defaults");
        Check(root.Opacity == 1 && button.UseSystemFocusVisuals, "removal restores opacity and keeps native focus policy");

        var nativeButton = new Button { Content = "Resource restoration" };
        var originalResources = nativeButton.Resources;
        originalResources["Sentinel"] = "retained";
        host.Children.Add(nativeButton);
        using (var adapter = new NativeComputedStyleAdapter(nativeButton))
        {
            adapter.Update(styles["button"]);
            Check((string)nativeButton.Resources["Sentinel"] == "retained" && !ReferenceEquals(nativeButton.Resources, originalResources),
                "native Button resource wrapping preserves existing resource lookup");
            adapter.Update(null);
            Check(ReferenceEquals(nativeButton.Resources, originalResources) && (string)originalResources["Sentinel"] == "retained",
                "native Button resources restore by identity");
        }
        host.Children.Remove(nativeButton);
        await ModalDefaultsAsync();
        await IndexedRootAsync(styles["button"]);
        var glyph = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 18, Glyph = "\uE10F" };
        using (var adapter = new NativeComputedStyleAdapter(glyph, false))
        {
            adapter.Update(styles["text"]);
            Check(glyph.FontFamily.Source == "Segoe Fluent Icons" && glyph.FontSize == 20, "glyph font size and color do not replace its explicit font family");
            adapter.Update(null);
            Check(glyph.FontSize == 18, "glyph style removal restores its original local size");
        }
        var retired = button;
        presenter.ResetPressedStyles();
        Apply(styles, includeButton: false);
        Check(Find<Button>("Widget.button") is null && NativeComputedStyleAdapter.For(retired) is null,
            "removed controls retire their shared style owner");
        await ResponsiveAndPostersAsync();
        await NativeScrollThemeAsync();
        await NativeGridMeasureAsync();
        await NativeScaleAsync();
        await PosterSheenAsync();
        await LoadingIndicatorGeometryAsync();
        await AccessibilityPreferencesAsync();
        await HighContrastPaletteAsync();
        await NativeFocusDecorationAsync();
        await NativeSectionTransitionsAsync();
        await NativeIndexedBoxAsync();
        await NativeActionSurfaceMeasureAsync();
        await NativeDepthAsync();
        await NativeTypographyAsync();
        await NativeAppearancePublicationAsync();
        await NativeBusyFocusAsync();
        await NativeButtonPaintAsync();
        await NativeScrollFocusAsync();
        await NativeWidgetRevealAsync();
        await NativeTrayContentAsync();
        await NativeStyleParityAsync();
        await NativeArtworkAsync();
        await PosterArtworkRevealAsync();
        if (App.ValidationFixturePath is { } fixture) await PlayniteProductionLayoutAsync(fixture);
    }

    private async Task ModalDefaultsAsync()
    {
        var panel = new WidgetModalPanel { Height = 60 };
        panel.Children.Add(new TextBlock { Text = "Modal background style" }); host.Children.Add(panel);
        panel.UpdateLayout();
        using var adapter = new NativeComputedStyleAdapter(panel, false);
        var styles = Compute("#modal { background: rgba(12, 24, 36, 0.8); padding: 4px; }", "modal", "stack");
        adapter.Update(styles);
        Check(ColorOf(panel.Background) == Color.FromArgb(204, 12, 24, 36) && panel.Opacity == 1,
            "modal background alpha does not fade child text or scrim");
        adapter.Update(null);
        Check(ReferenceEquals(panel.ReadLocalValue(Panel.BackgroundProperty), DependencyProperty.UnsetValue) && ColorOf(panel.Background).A == 255 && panel.Padding == new Thickness(20),
            "modal removal restores its native ThemeResource-backed defaults");
        panel.RequestedTheme = ElementTheme.Light;
        await Task.Delay(40);
        var light = ColorOf(panel.Background);
        panel.RequestedTheme = ElementTheme.Dark;
        await Wait(() => ColorOf(panel.Background) != light);
        Check(ColorOf(panel.Background).A == 255, "restored modal defaults still follow native theme changes");
        host.Children.Remove(panel);
    }

    private async Task IndexedRootAsync(BridgeNodeRenderStyles styles)
    {
        var container = new ListViewItem { IsTabStop = true, Height = 52 };
        var fragment = new WidgetViewPresenter(presentationOnly: true);
        fragment.UseIndexedContainerStyles();
        var node = new ViewNode { Id = "row", Kind = ViewNodeKind.Button, Text = "Indexed row", ActionId = "row" };
        var rowStyles = styles with
        {
            Base = styles.Base.Concat(new[] { new KeyValuePair<string, BridgeComputedStyleValue>("opacity", new() { Kind = WrssValueKind.Number, Text = "0.6", Number = .6 }) }).ToDictionary(pair => pair.Key, pair => pair.Value),
        };
        var frame = CreateFrame(node, new Dictionary<string, BridgeNodeRenderStyles> { ["row"] = rowStyles });
        fragment.ApplyFragment(frame, node, "row");
        container.Content = fragment; host.Children.Add(container);
        using var adapter = new NativeComputedStyleAdapter(container);
        adapter.InteractionChanged += fragment.SetIndexedRootInteraction;
        adapter.Update(rowStyles);
        try
        {
            Check(Near(container.Opacity, .6) && ((FrameworkElement)fragment.Content).Opacity == 1,
                "indexed container owns root opacity once; row fragment owns only root typography");
            container.Focus(FocusState.Programmatic);
            await Wait(() => ColorOf(container.Foreground) == Color.FromArgb(255, 255, 238, 0));
            Check(ColorOf(((TextBlock)fragment.Content).Foreground) == ColorOf(container.Foreground),
                "indexed focused typography receives the native container state");
            var label = new ViewNode { Id = "hint", Kind = ViewNodeKind.Text, Text = "Link" };
            var content = new ViewNode { Id = "game", Kind = ViewNodeKind.Row, Children = new[] { label } };
            var css = "#hint { interaction-state-source: indexed-item; opacity: 0; } #hint:focused { opacity: 1; }";
            var hintStyles = new Dictionary<string, BridgeNodeRenderStyles> { ["hint"] = Compute(css, "hint", "text") };
            fragment.ApplyFragment(CreateFrame(content, hintStyles), content, content.Id);
            fragment.SetIndexedRootInteraction(false, false);
            await Wait(() => Descendants(fragment).OfType<TextBlock>().Any(text => AutomationProperties.GetAutomationId(text) == "Widget.hint"));
            var hint = Descendants(fragment).OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "Widget.hint");
            Check(hint.Opacity == 0, "an unfocused indexed row hides its optional link hint");
            fragment.SetIndexedRootInteraction(true, false);
            Check(hint.Opacity == 1, "a focused indexed row shows its optional link hint");
            hintStyles["hint"] = Compute("#hint { opacity: .5; }", "hint", "text");
            fragment.ApplyFragment(CreateFrame(content, hintStyles), content, content.Id);
            fragment.SetIndexedRootInteraction(false, false);
            Check(Near(hint.Opacity, .5), "a retained descendant returns to its own style when the opt-in is removed");
        }
        finally { adapter.Dispose(); host.Children.Remove(container); await fragment.DisposeAsync(); }
    }

    private void Apply(IReadOnlyDictionary<string, BridgeNodeRenderStyles> styles, bool includeButton = true)
    {
        var children = new List<ViewNode> { new() { Id = "text", Kind = ViewNodeKind.Text, Text = "Computed native text" } };
        if (includeButton) children.Add(new() { Id = "button", Kind = ViewNodeKind.Button, Text = "Native styled button", ActionId = "activate" });
        presenter.Apply(CreateFrame(new() { Id = "root", Kind = ViewNodeKind.Stack, Children = children }, styles));
    }
    private WidgetPresentationFrame CreateFrame(ViewNode root, IReadOnlyDictionary<string, BridgeNodeRenderStyles> styles, string? scope = null)
    {
        var snapshot = new ViewSnapshot { WidgetInstanceId = "styles.instance", Sequence = ++sequence, ActiveInputScopeId = scope ?? root.Id, Root = root };
        var errors = ViewSnapshotValidator.Validate(snapshot);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors));
        var descriptor = new BridgeWidgetDescriptor { Id = "styles", Name = "Styles", InstanceId = snapshot.WidgetInstanceId,
            RuntimeGeneration = "runtime", PresentationGeneration = "presentation", Icon = WidgetGlyph.Connection, PackageContentDigest = "" };
        return new(new(descriptor.Id, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, 1, descriptor.InstanceId,
            snapshot.Sequence, snapshot.ActiveInputScopeId), descriptor, SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot)), styles);
    }
    private static Dictionary<string, BridgeNodeRenderStyles> Styles()
    {
        const string css = """
            #root { background: #1234; border-color: #445566; border-width: 1px; border-top-width: 3px; padding: 2px 4px 6px 8px; corner-radius: 7px; opacity: 0.8; }
            #text { color: rgba(100%, 0%, 0%, 50%); font-size: 20px; font-weight: 700; font-family: Consolas; letter-spacing: 0.1em; text-align: end; }
            #button { background: #102030; color: #fff; border-color: #ffffff20; border-width: 2px; padding: 6px; }
            #button:focused { background: #406080; color: #fe0; }
            #button:pressed { background: #abcdef; color: #fff; }
            """;
        return new() { ["root"] = Compute(css, "root", "stack"), ["text"] = Compute(css, "text", "text"), ["button"] = Compute(css, "button", "button") };
    }
    private static BridgeNodeRenderStyles Compute(string css, string id, string role)
    {
        var result = WrssThemeCompiler.Compile(new[] { WrssParser.Parse(css, "native-style-check.wrss").Document });
        var theme = result.Theme ?? throw new InvalidOperationException("Style fixture failed compilation.");
        return Compute(theme, id, role, []);
    }
    private static BridgeNodeRenderStyles Compute(WrssTheme theme, ViewNode node)
    {
        // Match bridge role spelling and semantic states; lowercasing textEntry
        // or actionSurface silently bypasses the theme's standard control rules.
        var role = node.Kind switch
        {
            ViewNodeKind.RichText => "text",
            ViewNodeKind.IndexedCollection => "scroll",
            _ => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(node.Kind.ToString()),
        };
        var states = new List<WrssPseudoState>();
        if (node.IsSelected is true) states.Add(WrssPseudoState.Selected);
        if (node.IsDisabled is true) states.Add(WrssPseudoState.Disabled);
        if (node.IsBusy is true) states.Add(WrssPseudoState.Busy);
        return Compute(theme, node.Id, role, node.StyleClasses.ToArray(), states.ToArray());
    }
    private static BridgeNodeRenderStyles Compute(WrssTheme theme, string id, string role, string[] classes,
        params WrssPseudoState[] persistent)
    {
        IReadOnlyDictionary<string, BridgeComputedStyleValue> Resolve(params WrssPseudoState[] states) =>
            theme.Resolve(new(role, id, classes.ToHashSet(), persistent.Concat(states).ToHashSet())).Properties.ToDictionary(pair => pair.Key,
                pair => new BridgeComputedStyleValue { Kind = pair.Value.Kind, Text = pair.Value.Text, Number = pair.Value.Number, Unit = pair.Value.Unit });
        return new() { Base = Resolve(), Focused = Resolve(WrssPseudoState.Focused), Pressed = Resolve(WrssPseudoState.Focused, WrssPseudoState.Pressed) };
    }
    private T? Find<T>(string id, DependencyObject? root = null) where T : FrameworkElement
    {
        var pending = new Stack<DependencyObject>(); pending.Push(root ?? presenter);
        while (pending.TryPop(out var node))
        {
            if (node is T element && AutomationProperties.GetAutomationId(element) == id) return element;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); ++i) pending.Push(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }
    private static Color ColorOf(Brush? brush) => brush is SolidColorBrush solid ? solid.Color : default;
    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.000001;
    private void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
    private static async Task Wait(Func<bool> predicate,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(predicate))] string? condition = null)
    {
        var end = Environment.TickCount64 + 5000;
        while (!predicate()) { if (Environment.TickCount64 > end) throw new TimeoutException("Native style state did not settle: " + condition); await Task.Delay(16); }
    }
    public ValueTask DisposeAsync()
    {
        foreach (var specimen in depthSpecimens) specimen.Dispose();
        depthSpecimens.Clear();
        return presenter.DisposeAsync();
    }
}
