using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    internal bool ValidationOwnsForeground => input?.IsForeground == true;
    private Validation.ControllerReplayScenario? replay;
    private bool validationPlatformActivation;
    private string? hiddenStartupResult;
    private string? hiddenStartupShortcut;
    private Input.PlatformInputPump? exclusiveControlValidationInput;

    partial void ConfigureValidation(IReadOnlyList<string> arguments, ref bool handled)
    {
        var validateExternalSurface = arguments.Contains("--validate-external-surface");
        var validateController = arguments.Contains("--validate-controller");
        var replayController = arguments.Contains("--replay-controller");
        var validateCollection = arguments.Contains("--validate-collection");
        var validateGridView = arguments.Contains("--validate-gridview");
        var validateControls = arguments.Contains("--validate-controls");
        var validateIndexed = arguments.Contains("--validate-indexed");
        var validateFocusPolicy = arguments.Contains("--validate-focus-policy");
        var validateGrouped = arguments.Contains("--validate-grouped");
        var validateGroupedFlat = arguments.Contains("--validate-grouped-flat");
        var validateGroupedAdapted = arguments.Contains("--validate-grouped-adapted");
        var validateSurfaces = arguments.Contains("--validate-surfaces");
        var validateSelect = arguments.Contains("--validate-select");
        var validateMotion = arguments.Contains("--validate-motion");
        var validateModals = arguments.Contains("--validate-modals");
        var validateGlyphs = arguments.Contains("--validate-glyphs");
        var validateStyles = arguments.Contains("--validate-styles");
        var validateTextEntry = arguments.Contains("--validate-text-entry");
        var validateContextMenu = arguments.Contains("--validate-context-menu");
        var validateSlider = arguments.Contains("--validate-slider");
        var validatePackageIcons = arguments.Contains("--validate-package-icons");
        var validateShellSizing = arguments.Contains("--validate-shell-sizing");
        var crossRootMediaProbe = arguments.Contains("--validate-embedded-media-cross-root");
        var validateEmbeddedMedia = arguments.Contains("--validate-embedded-media") || crossRootMediaProbe;
        var validateWindowPreview = arguments.Contains("--validate-window-preview");
        var shellConfiguration = Shell.FrontendArguments.Value(arguments, "--shell-config");
        var widgetConfiguration = Shell.FrontendArguments.Value(arguments, "--widget-config");
        var indexedValidationPipe = Shell.FrontendArguments.Value(arguments, "--indexed-validation-pipe");
        // Text entry explicitly tests both a full-width editor and a
        // 300-DIP narrow presenter. A fixed pixel window conflates those
        // cases above 200% display scaling.
        if (validateEmbeddedMedia || validateTextEntry)
        {
            var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
            AppWindow.ResizeClient(new SizeInt32((int)Math.Ceiling(880 * scale), (int)Math.Ceiling(680 * scale)));
        }
        if (Shell.FrontendArguments.Value(arguments, "--validate-overlay-mouse") is { } mouseResult)
        {
            AppWindow.ResizeClient(new(1100, 950));
            RootFrame.Content = new Validation.OverlayMouseValidationPage(mouseResult);
        }
        else if (validateController || replayController)
        {
            var page = new Validation.ControllerValidationPage();
            RootFrame.Content = page;
            try
            {
                var backend = replayController ? new Validation.ReplayNativePlatform() : null;
                input = new(DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this), backend);
                if (backend is not null) replay = new(this, page, backend);
                input.FrameReceived += page.Receive;
                input.Failed += page.ReportFailure;
                input.ToggleRequested += () =>
                {
                    if (AppWindow.IsVisible && input.IsForeground) { page.ResetInputPresentation(); input.SetVisible(false); AppWindow.Hide(); }
                    else
                    {
                        input.PrepareShow();
                        AppWindow.Show();
                        Activate();
                        input.AcquireForeground();
                        StartInput();
                    }
                };
                input.PrepareShow();
            }
            catch (Exception error) { input?.Dispose(); page.ReportFailure(error); }
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-capture-reveal") is { } captureRevealResult)
            EnableCaptureRevealValidation(captureRevealResult);
        else if (Shell.FrontendArguments.Value(arguments, "--validate-line-graph") is { } graphResult)
        {
            AppWindow.Resize(new(900, 600));
            RootFrame.Content = new Validation.LineGraphValidationPage(graphResult);
        }
        else if (arguments.Contains("--validate-dialog-input"))
        {
            AppWindow.Resize(new(1000, 900));
            RootFrame.Content = new Validation.DialogInputValidationPage();
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-permission-dialog") is { } permissionResult)
        {
            AppWindow.Resize(new(1000, 1000));
            RootFrame.Content = new Validation.PermissionDialogValidationPage(permissionResult);
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-provider-document") is { } documentResult)
        {
            AppWindow.Resize(new(1100, 900));
            RootFrame.Content = new Validation.ProviderDocumentValidationPage(documentResult);
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp") is { } webappResult)
            RootFrame.Content = new Validation.WebAppValidationPage(webappResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."),
                arguments.Contains("--verify-webapp-profile"), arguments.Contains("--webapp-permissions"));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-spatial") is { } spatialResult)
        {
            var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
            AppWindow.ResizeClient(new((int)Math.Ceiling(1000 * scale), (int)Math.Ceiling(800 * scale)));
            RootFrame.Content = new Validation.WebAppSpatialValidationPage(spatialResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? Path.Combine(Path.GetTempPath(), "WidgetRailSpatial", Guid.NewGuid().ToString("N")));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-editing") is { } editingResult)
        {
            AppWindow.Resize(new(1700, 1400));
            RootFrame.Content = new Validation.WebAppEditingValidationPage(editingResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-capture-discovery") is { } discoveryResult)
            RootFrame.Content = new Validation.CaptureDiscoveryValidationPage(discoveryResult, arguments.Contains("--full-discovery"));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-files") is { } filesResult)
            RootFrame.Content = new Validation.WebAppFilesValidationPage(filesResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."), arguments.Contains("--webapp-native-pickers"));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-site") is { } siteResult)
        {
            AppWindow.Resize(new(1700, 1500));
            RootFrame.Content = new Validation.WebAppSiteValidationPage(siteResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."),
                Shell.FrontendArguments.Value(arguments, "--webapp-site") ?? throw new ArgumentException("A test URL is required."),
                Shell.FrontendArguments.Value(arguments, "--webapp-registration"));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-sharing") is { } sharingResult)
        {
            AppWindow.Resize(new(2000, 2200));
            RootFrame.Content = new Validation.WebAppSharingValidationPage(sharingResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."),
                Shell.FrontendArguments.Value(arguments, "--webapp-sharing-source") ?? throw new ArgumentException("A synthetic sharing source is required."), Activate);
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-dialogs") is { } dialogResult)
        {
            AppWindow.Resize(new(1700, 1400));
            RootFrame.Content = new Validation.WebAppDialogsValidationPage(dialogResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-capabilities") is { } capabilityResult)
            RootFrame.Content = new Validation.WebAppCapabilitiesValidationPage(capabilityResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-popups") is { } popupResult)
            RootFrame.Content = new Validation.WebAppPopupValidationPage(popupResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-background") is { } backgroundResult)
            RootFrame.Content = new Validation.WebAppBackgroundValidationPage(backgroundResult,
                Shell.FrontendArguments.Value(arguments, "--webapp-profile") ?? throw new ArgumentException("A test profile is required."));
        else if (Shell.FrontendArguments.Value(arguments, "--validate-capture-delete-playback") is { } deletePlayback)
        {
            AppWindow.Resize(new(1400, 900));
            RootFrame.Content = new Validation.CaptureLibraryDeleteValidationPage(deletePlayback,
                Shell.FrontendArguments.Value(arguments, "--capture-mp4") ?? throw new ArgumentException("Missing synthetic MP4."),
                Shell.FrontendArguments.Value(arguments, "--capture-style") ?? throw new ArgumentException("Missing capture style."));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-library-media") is { } libraryMediaResult)
        {
            AppWindow.Resize(new(1400, 900));
            RootFrame.Content = new Validation.LibraryMediaValidationPage(libraryMediaResult,
                Shell.FrontendArguments.Value(arguments, "--capture-mp4") ?? throw new ArgumentException("Missing synthetic MP4."));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-captured-media") is { } mediaResult)
        {
            AppWindow.Resize(new(1400, 1050));
            if (arguments.Contains("--record-media-transitions"))
            {
                ShellCard.Margin = ShellCard.Padding = new(0);
                ShellHeader.Visibility = Visibility.Collapsed;
                ShellLayout.RowSpacing = 0;
                AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
            }
            RootFrame.Content = new Validation.CapturedMediaValidationPage(mediaResult,
                Shell.FrontendArguments.Value(arguments, "--capture-png") ?? throw new ArgumentException("Missing synthetic PNG."),
                Shell.FrontendArguments.Value(arguments, "--capture-mp4") ?? throw new ArgumentException("Missing synthetic MP4."));
        }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-context-capture") is { } captureResult)
            RootFrame.Content = new Validation.ContextCaptureValidationPage(captureResult);
        else if (validateWindowPreview) RootFrame.Content = new Validation.WindowPreviewValidationPage();
        else if (arguments.Contains("--validate-shell-status")) RootFrame.Content = new Validation.ShellStatusValidationPage();
        else if (Shell.FrontendArguments.Value(arguments, "--validate-desktop-acrylic") is { } acrylicResult)
        { AppWindow.Resize(new(1500, 1100)); RootFrame.Content = new Validation.DesktopAcrylicValidationPage(this,acrylicResult); }
        else if (Shell.FrontendArguments.Value(arguments, "--validate-banner-style") is { } bannerStyleResult)
        { AppWindow.Resize(new(1500, 1100)); RootFrame.Content = new Validation.NotificationBannerStyleValidationPage(bannerStyleResult); }
        else if (arguments.Contains("--validate-production-shell"))
        { AppWindow.Resize(new(1600, 1100)); RootFrame.Content = new Validation.ProductionShellValidationPage(); }
        else if (arguments.Contains("--validate-gamepad-boundary")) RootFrame.Content = new Validation.GamepadKeyBoundaryValidationPage();
        else if (arguments.Contains("--validate-web-sessions")) RootFrame.Content = new Validation.HostedWebSessionValidationPage();
        else if (Shell.FrontendArguments.Value(arguments, "--tree-artwork-validation-output") is { } treeArtworkOutput)
        {
            var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
            AppWindow.ResizeClient(new((int)Math.Ceiling(1120*scale),(int)Math.Ceiling(820*scale)));
            ShellCard.Margin = ShellCard.Padding = new(0); ShellHeader.Visibility = Visibility.Collapsed; ShellLayout.RowSpacing = 0;
            RootFrame.Content = new Validation.TreeArtworkValidationPage(treeArtworkOutput,
                Shell.FrontendArguments.Value(arguments, "--tree-artwork-source") ?? throw new ArgumentException("Missing tree source directory."),
                Shell.FrontendArguments.Value(arguments, "--tree-artwork-assets") ?? throw new ArgumentException("Missing tree artwork directory."),
                Shell.FrontendArguments.Value(arguments, "--tree-artwork-fixture") ?? throw new ArgumentException("Missing tree fixture."));
        }
        else if (arguments.Contains("--validate-extensions")) RootFrame.Content = new Validation.BrowserExtensionValidationPage();
        else if (validateEmbeddedMedia) RootFrame.Content = new Validation.EmbeddedMediaValidationPage(crossRootMediaProbe);
        else if (validatePackageIcons) RootFrame.Content = new Validation.PackageIconValidationPage();
        else if (validateShellSizing) RootFrame.Content = new Validation.ShellSizingValidationPage();
        else if (arguments.Contains("--validate-shell-appearance")) RootFrame.Content = new Validation.ShellAppearanceValidationPage(this);
        else if (arguments.Contains("--validate-shell-chrome"))
        { AppWindow.Resize(new(1100, 1000)); RootFrame.Content = new Validation.ShellChromeValidationPage(); }
        else if (arguments.Contains("--validate-pinned-window")) RootFrame.Content = new Validation.PinnedWindowValidationPage(this);
        else if (validateSlider) RootFrame.Content = new Validation.SliderControlValidationPage();
        else if (validateContextMenu) RootFrame.Content = new Validation.ContextMenuControlValidationPage();
        else if (shellConfiguration is not null) return;
        else if (validateTextEntry) RootFrame.Content = new Validation.TextEntryValidationPage();
        else if (validateStyles) {
            if (Shell.FrontendArguments.Value(arguments, "--widget-status-fixtures") is not null)
            {
                var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
                AppWindow.ResizeClient(new((int)Math.Ceiling(1400 * scale), (int)Math.Ceiling(1100 * scale)));
                ShellCard.Margin = ShellCard.Padding = new(0); ShellHeader.Visibility = Visibility.Collapsed; ShellLayout.RowSpacing = 0;
            }
            if (Shell.FrontendArguments.Value(arguments, "--page-navigation-fixtures") is not null ||
                Shell.FrontendArguments.Value(arguments, "--presentation-layer-fixtures") is not null)
            {
                ShellCard.Margin = ShellCard.Padding = new(0); ShellHeader.Visibility = Visibility.Collapsed;
                ShellLayout.RowSpacing = 0; AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
            }
            RootFrame.Content = new Validation.WidgetStylesValidationPage();
        }
        else if (validateGlyphs) RootFrame.Content = new Validation.GlyphValidationPage();
        else if (validateModals) RootFrame.Content = new Validation.ModalValidationPage();
        else if (validateMotion) RootFrame.Content = new Validation.WidgetMotionValidationPage(Shell.FrontendArguments.Value(arguments,"--motion-result"));
        else if (validateSelect) RootFrame.Content = new Validation.SelectControlValidationPage();
        else if (validateSurfaces) RootFrame.Content = new Validation.PresentationSurfaceValidationPage();
        else if (validateGrouped || validateGroupedFlat || validateGroupedAdapted)
            RootFrame.Content = new Validation.GroupedCollectionValidationPage(flatBaseline: validateGroupedFlat, useRangeAdapter: validateGroupedAdapted);
        else if (indexedValidationPipe is not null)
        {
            if (Shell.FrontendArguments.Value(arguments, "--ytm-navigation-output") is not null ||
                Shell.FrontendArguments.Value(arguments, "--ytm-performance-output") is not null ||
                Shell.FrontendArguments.Value(arguments, "--collection-return-output") is not null ||
                Shell.FrontendArguments.Value(arguments, "--inline-preview-validation") is not null ||
                arguments.Contains("--indexed-authoring-regression"))
            {
                var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
                // The legacy indexed regression's fixed realization bound assumes
                // a smaller viewport than the shipping YTM/return fixture.
                var height = arguments.Contains("--indexed-authoring-regression") ? 600 : 720;
                AppWindow.ResizeClient(new SizeInt32((int)Math.Ceiling(960 * scale), (int)Math.Ceiling(height * scale)));
            }
            if (Shell.FrontendArguments.Value(arguments,"--playnite-performance-output") is {} performanceOutput)
                RootFrame.Content = new Validation.PlaynitePerformanceValidationPage(indexedValidationPipe,performanceOutput);
            else if (indexedValidationPipe.StartsWith("pinned-validation-", StringComparison.Ordinal))
                RootFrame.Content = new Validation.PinnedWidgetValidationPage(indexedValidationPipe);
            else if (indexedValidationPipe.StartsWith("discovered-validation-", StringComparison.Ordinal))
            {
                var discovery = new Validation.DiscoveredCollectionValidationPage(indexedValidationPipe);
                discovery.Initialize(); RootFrame.Content = discovery;
            }
            else RootFrame.Content = new Validation.IndexedWidgetValidationPage(indexedValidationPipe);
        }
        else if (widgetConfiguration is not null)
            RootFrame.Content = new Validation.BridgeWidgetValidationPage(widgetConfiguration);
        else if (validateControls)
            RootFrame.Content = new Validation.WidgetControlsValidationPage();
        else if (validateFocusPolicy)
            RootFrame.Content = new Validation.FocusPolicyValidationPage();
        else if (validateIndexed)
            RootFrame.Content = new Validation.IndexedCollectionValidationPage();
        else if (validateExternalSurface || validateCollection || validateGridView || arguments.Contains("--gallery"))
            RootFrame.Navigate(validateExternalSurface ? typeof(Validation.ExternalSurfacePage) :
            validateCollection ? typeof(Validation.CollectionValidationPage) :
            validateGridView ? typeof(Validation.GridViewValidationPage) : typeof(MainPage));
        else return; // Debug and Release use the same production launch by default.
        ConfigureValidationActivation(arguments);
        handled = true;
    }

    private void ConfigureValidationActivation(IReadOnlyList<string> arguments)
    {
        if (input is not null || !arguments.Contains("--validation-platform-activation")) return;
        // Native fixture entry must acquire actual foreground through the same
        // adapter as production. No FrameReceived/ToggleRequested subscription:
        // physical controller input cannot drive fixture widget actions.
        var trial = Shell.FrontendArguments.Value(arguments, "--validate-exclusive-control");
        input = new(DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this),
            diagnosticsPath: trial is null ? null : trial + ".foreground.log");
        input.PrepareShow();
        validationPlatformActivation = true;
    }

    partial void ConfigureProductionValidation(Shell.OverlayShellPage page, IReadOnlyList<string> arguments)
    {
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-system-task-view") is { } systemTaskView)
            EnableSystemTaskViewValidation(page, systemTaskView);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-controller-tools") is { } toolsPath)
            page.ValidateControllerTools(toolsPath, () => TestGameKeyboardAsync(page, toolsPath));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-app-mapping") is { } mappingPath)
            ValidateForegroundMapping(page, mappingPath);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-task-cycle") is { } taskCycle &&
            Shell.FrontendArguments.Value(arguments, "--task-cycle-targets") is { } cycleTargets)
            EnableTaskCycleValidation(page, taskCycle, cycleTargets);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-banner-stack") is { } bannerResult)
            page.EnableBannerStackValidation(bannerResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-host-utilities") is { } utilitiesResult)
            page.EnableHostUtilitiesValidation(utilitiesResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-home-notification") is { } homeNotificationResult)
            page.EnableHomeNotificationValidation(homeNotificationResult);
        if (Shell.FrontendArguments.Value(arguments, "--capture-interaction-diagnostics") is { } captureDiagnostics)
            page.EnableCaptureInteractionDiagnostics(captureDiagnostics);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-capture-gallery") is { } captureGallery)
            page.EnableCaptureGalleryValidation(captureGallery);
        if (Shell.FrontendArguments.Value(arguments, "--discord-messaging-probe") is { } messagingProbe)
            page.EnableDiscordMessagingProbe(messagingProbe);
        if (Shell.FrontendArguments.Value(arguments, "--discord-poster-probe") is { } posterProbe)
            page.EnableDiscordPosterProbe(posterProbe);
        if (Shell.FrontendArguments.Value(arguments, "--navigation-cache-memory-output") is { } cacheMemoryOutput)
            page.EnableCacheMemoryValidation(cacheMemoryOutput);
        if(arguments.Contains("--shell-no-controller")&&Shell.FrontendArguments.Value(arguments,"--validate-pob-tree") is {} treeProbe)
            page.EnablePobTreeValidation(treeProbe);
        if(arguments.Contains("--shell-no-controller")&&Shell.FrontendArguments.Value(arguments,"--validate-pob-quick-controls") is {} quickProbe)
            page.EnablePobQuickControlsValidation(quickProbe);
        if(arguments.Contains("--shell-no-controller")&&Shell.FrontendArguments.Value(arguments,"--validate-pob-notes") is {} notesProbe)
            page.EnablePobNotesValidation(notesProbe);
        if(arguments.Contains("--shell-no-controller")&&Shell.FrontendArguments.Value(arguments,"--validate-pob-skill-edits") is {} skillProbe)
            page.EnablePobSkillEditsValidation(skillProbe);
        if(arguments.Contains("--shell-no-controller")&&Shell.FrontendArguments.Value(arguments,"--validate-browser-guide") is {} guideProbe)
            page.EnableBrowserGuideValidation(guideProbe);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments,"--validation-viewport-dips") is { } viewport)
        {
            var dimensions=viewport.Split('x');
            if(dimensions.Length!=2 || !int.TryParse(dimensions[0],out var width) || !int.TryParse(dimensions[1],out var height) ||
                width is <320 or >5000 || height is <320 or >5000) throw new ArgumentException("Use a bounded WIDTHxHEIGHT validation viewport.");
            page.ValidationViewport=new(width,height);
        }
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-hosted-session") is { } sessionResult)
            page.EnableHostedSessionValidation(sessionResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pob-website") is { } pobWebsiteResult)
            page.EnablePobWebsiteValidation(pobWebsiteResult,async verifyHidden=>
            { HideOverlay(); await Task.Delay(600); verifyHidden(); ShowOverlay(); await Task.Delay(700); });
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pob-trade-actions") is { } tradeActionsResult)
            page.EnablePobTradeActionsValidation(tradeActionsResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-settings-navigation") is { } navigationResult)
            page.EnableSettingsNavigationValidation(navigationResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-webapp-shell") is { } webappResult)
            page.EnableWebAppValidation(webappResult, Shell.FrontendArguments.Value(arguments, "--webapp-sharing-source"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-ytm-wave") is { } wave)
            page.EnableWaveformValidation(wave);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-service-dock") is { } serviceDock)
            page.EnableServiceDockValidation(serviceDock);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-game-help") is { } helpResult)
            page.EnableGameHelpValidation(helpResult, ShowOverlay, () => !AppWindow.IsVisible && taskHandoff is null);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-browser") is { } browserResult)
            page.EnableBrowserValidation(browserResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-browser-desktop") is { } desktopResult)
            page.EnableBrowserDesktopValidation(desktopResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-intents") is { } intentResult)
            page.EnableIntentValidation(intentResult, () => ValidateWebIntentHandoffAsync(page));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-introduction") is { } introductionResult)
            page.EnableIntroductionValidation(introductionResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-capture-folders") is { } foldersResult)
            page.EnableCaptureFoldersValidation(foldersResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-capture-copy") is { } captureCopyResult)
            page.EnableCaptureCopyValidation(captureCopyResult, arguments.Contains("--capture-picker-source"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-capture-confirmations") is { } captureConfirmationsResult)
            page.EnableCaptureConfirmationValidation(captureConfirmationsResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-acrylic-bases") is { } acrylicBasesResult)
            page.EnableAcrylicBasesValidation(acrylicBasesResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-gallery-image") is { } galleryImage)
            page.EnableGalleryImageValidation(galleryImage);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-appearance-settings") is { } appearanceResult)
            page.EnableAppearanceSettingsValidation(appearanceResult);
        if (arguments.Contains("--shell-no-controller")) ConfigureValidationActivation(arguments);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-exclusive-control") is { } exclusiveResult)
        {
            var backend = new Validation.ReplayNativePlatform { ControllerPrerequisiteFlags = 7, ExclusiveControlResult = OverlayPlatformClient.PlatformStatus.Ok };
            exclusiveControlValidationInput = new(DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this), backend,
                exclusiveResult + ".controller.log");
            page.ControllerControlStatusRequested = exclusiveControlValidationInput.ReadControllerControlAsync;
            page.ControllerControlPreferenceReceived += exclusiveControlValidationInput.ApplyControllerControlPreference;
            page.EnableExclusiveControlValidation(exclusiveResult, exclusiveControlValidationInput, backend);
        }
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-hidden-slots") is { } slotResult)
            EnableHiddenSlotValidation(page, slotResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-f1") is { } f1Result)
            EnableKeyboardShortcutValidation(page, f1Result);
        if (arguments.Contains("--shell-no-controller") &&
            Shell.FrontendArguments.Value(arguments, "--replay-fixture-target") is { } replayTarget)
            EnableReplayUiValidation(page, Shell.FrontendArguments.Value(arguments, "--validate-replay-ui"), replayTarget);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-overlay-motion") is { } overlayMotionResult)
            EnableOverlayMotionValidation(page, overlayMotionResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-task-activation") is { } taskResult &&
            Shell.FrontendArguments.Value(arguments, "--activation-task-peer") is { } taskPeer)
            EnableReleaseTaskActivationValidation(page, taskResult, taskPeer, arguments.Contains("--handoff-reduced"),
                Shell.FrontendArguments.Value(arguments, "--handoff-cancel"), arguments.Contains("--handoff-prime-input"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-foreground-dismissal") is { } foregroundResult &&
            long.TryParse(Shell.FrontendArguments.Value(arguments, "--foreground-test-peer"), out var peer))
            EnableForegroundDismissalValidation(page, foregroundResult, (nint)peer);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-media-collapse") is { } mediaCollapseResult)
            page.EnableMediaCollapseValidation(mediaCollapseResult,
                Shell.FrontendArguments.Value(arguments, "--media-collapse-png") ?? throw new ArgumentException("Synthetic PNG required."),
                Shell.FrontendArguments.Value(arguments, "--media-collapse-mp4") ?? throw new ArgumentException("Synthetic MP4 required."));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-youtube-volume") is { } volumeResult)
            page.EnableYouTubeVolumeValidation(volumeResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-youtube-fullscreen") is { } fullscreenResult)
            page.EnableYouTubeFullscreenValidation(fullscreenResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pinned-foreground") is { } pinForegroundResult &&
            long.TryParse(Shell.FrontendArguments.Value(arguments, "--foreground-test-peer"), out var pinPeer) &&
            long.TryParse(Shell.FrontendArguments.Value(arguments, "--foreground-other-peer"), out var otherPeer))
            EnablePinnedForegroundValidation(page, pinForegroundResult, (nint)pinPeer, (nint)otherPeer, arguments.Contains("--foreground-live-target"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-task-fallback") is { } fallbackResult &&
            Shell.FrontendArguments.Value(arguments, "--activation-task-peer") is { } fallbackPeer &&
            Shell.FrontendArguments.Value(arguments, "--fallback-other-peer") is { } fallbackOther)
            EnableTaskFallbackValidation(page, fallbackResult, fallbackPeer, fallbackOther, Shell.FrontendArguments.Value(arguments, "--task-fallback-case"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-native-file-picker") is { } pickerResult)
            page.EnableNativeFilePickerValidation(pickerResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-native-player") is { } nativeResult)
            page.EnableNativePlayerValidation(nativeResult, arguments.Contains("--native-player-soak"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-native-queue") is { } queueResult)
            page.EnableNativeQueueValidation(queueResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-native-comparison") is { } comparison)
            page.EnableNativeComparison(comparison);
        hiddenStartupResult = Shell.FrontendArguments.Value(arguments, "--validate-hidden-startup");
        if (arguments.Contains("--shell-no-controller"))
            hiddenStartupShortcut = Shell.FrontendArguments.Value(arguments, "--verify-opening-shortcut");
        validationPlatformActivation = arguments.Contains("--validation-platform-activation");
        if ((arguments.Contains("--shell-no-controller") || arguments.Contains("--validate-production-controller")) &&
            Shell.FrontendArguments.Value(arguments, "--validate-embedded-sample") is { } embeddedResult)
            page.EnableEmbeddedSampleValidation(embeddedResult, arguments.Contains("--validate-embedded-fullscreen-only"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-widget-switches") is { } switchResult)
            page.EnableSwitchValidation(switchResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-desktop-dock") is { } dockResult)
            EnableDesktopDockValidation(page, dockResult, arguments.Contains("--desktop-dock-interactive"));
        if (arguments.Contains("--shell-no-controller") && arguments.Contains("--validate-summary-microphone"))
            Browser.BrowserSurface.FixturePage = _ => "<!doctype html><title>Local voice consent test</title>";
        if (arguments.Contains("--shell-no-controller") && arguments.Contains("--replay-shell-input"))
            page.EnableValidationInputReplay();
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-shared-ux") is { } uxResult)
            page.EnableSharedUxValidation(uxResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-audio-return") is { } audioResult)
            page.EnableAudioReturnValidation(audioResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-radial-return") is { } radialReturnResult)
            page.EnableRadialReturnValidation(radialReturnResult, () => input?.IsForeground == true);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-guide-handoff") is { } guideHandoffResult)
            page.EnableGuideHandoffValidation(guideHandoffResult, () => input?.IsForeground == true);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-settings-refresh-focus") is { } settingsFocusResult)
            page.EnableSettingsRefreshFocusValidation(settingsFocusResult, () => input?.IsForeground == true);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-settings-uninstall") is { } settingsUninstallResult)
            page.EnableSettingsUninstallValidation(settingsUninstallResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-widget-opening") is { } openingResult)
            page.EnableOpeningValidation(openingResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pin-menu") is { } pinMenuResult)
            page.EnablePinnedMenuValidation(pinMenuResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pin-keyboard") is { } pinKeyboardResult)
            page.EnablePinnedKeyboardValidation(pinKeyboardResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-adjust-pin") is { } adjustPinResult)
            page.EnableUnifiedPinAdjustmentValidation(adjustPinResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-desktop-pin") is { } desktopPinResult)
            page.EnableDesktopPinValidation(desktopPinResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pin-requests") is { } pinRequestResult)
            page.EnablePinRequestValidation(pinRequestResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-direct-video") is { } directVideo)
            page.EnableDiscordDirectVideoValidation(directVideo);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-voice-pin-memory") is { } voiceMemory)
            page.EnableVoicePinMemoryValidation(voiceMemory,arguments.Contains("--voice-pin-memory-resume"));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-navigation") is { } discordNavigationResult)
            page.EnableDiscordNavigationValidation(discordNavigationResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-messages") is { } discordMessagesResult)
            page.EnableDiscordMessagesValidation(discordMessagesResult,arguments.Contains("--discord-messages-composer-only",StringComparer.Ordinal));
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--measure-xaml") is { } xamlResult)
            page.MeasureXaml(xamlResult, HideOverlay, ShowOverlay, () => AppWindow.IsVisible,
                () => !overlayOpenPending && overlayMotion?.Playback is not { IsCompleted: false });
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--measure-playnite-library") is { } playniteResult)
            page.EnablePlayniteLibraryMeasurement(playniteResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--measure-playnite-tabs") is { } tabsResult)
            page.EnablePlayniteTabsMeasurement(tabsResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-capture-batch-share") is { } captureBatchShareResult)
            page.EnableCaptureBatchShareValidation(captureBatchShareResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-audio") is { } discordAudioResult)
            page.EnableDiscordAudioValidation(discordAudioResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-voice-pin") is { } discordVoicePinResult)
            page.EnableDiscordVoicePinValidation(discordVoicePinResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-participant-preview") is { } participantPreviewResult)
            page.EnableDiscordParticipantPreviewValidation(participantPreviewResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-discord-voice-controls") is { } discordVoiceControlsResult)
            page.EnableDiscordVoiceControlsValidation(discordVoiceControlsResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-dialog-admission") is { } admissionResult)
            page.EnableDialogAdmissionValidation(admissionResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pinned-placement") is { } pinPlacementResult)
            page.EnablePinnedPlacementValidation(pinPlacementResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-reference-workflows") is { } referenceResult)
            page.EnableReferenceWorkflowValidation(referenceResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-pinned-restore") is { } pinRestoreResult)
            page.EnablePinnedRestoreValidation(pinRestoreResult);
        if (arguments.Contains("--shell-no-controller") && Shell.FrontendArguments.Value(arguments, "--validate-popup-cycle") is { } popupCycleResult)
            page.EnablePopupCycleValidation(popupCycleResult);
    }
    partial void QueueValidationEntryFocus() => (RootFrame.Content as Validation.ControllerValidationPage)?.QueueEntryFocus();
    partial void ResetValidationInput() => (RootFrame.Content as Validation.ControllerValidationPage)?.ResetInputPresentation();
    partial void StartValidationReplay()
    {
        if (hiddenStartupResult is not null) _ = ValidateHiddenStartupAsync(hiddenStartupResult);
        if (validationPlatformActivation) input?.AcquireForeground();
        replay?.Start();
    }
    partial void RetireValidation()
    {
        replay?.Dispose();
        exclusiveControlValidationInput?.Dispose();
        (RootFrame.Content as Validation.ExternalSurfacePage)?.Retire();
        (RootFrame.Content as Validation.GamepadKeyBoundaryValidationPage)?.Dispose();
    }
}
