using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow : Window
{
    private readonly Microsoft.UI.System.ThemeSettings themeSettings;
    private Input.PlatformInputPump? input;
    private Input.NativeBrowserDialogController? nativeBrowserDialog;
    private Input.OverlayKeyboardShortcut? keyboardShortcut;
    private Input.OverlayMouseSession? mouseSession;
    private SystemTrayIcon? systemTray;
    private int keyboardSettingsVersion;
    private readonly Input.ControllerInputTrace? controllerTrace;
    private readonly Input.GamepadKeyBoundary? gamepadKeys;
    private bool closingAfterCleanup;
    private bool cleanupStarted;
    private bool startHidden;

    internal string? CaptureFailureLayout() => (RootFrame.Content as Shell.OverlayShellPage)?.CaptureFailureLayout();

    internal MainWindow(IReadOnlyList<string> arguments, Shell.OverlayShellOptions? launchOptions, Exception? configurationError)
    {
        Diagnostics.StartupTiming.Mark("window-constructor");
        InitializeComponent();
        Diagnostics.StartupTiming.Mark("window-xaml");
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        themeSettings = Microsoft.UI.System.ThemeSettings.CreateForWindowId(AppWindow.Id);
        Presentation.WidgetViewPresenter.SetSystemHighContrast(themeSettings.HighContrast);
        themeSettings.Changed += SystemThemeChanged;
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new Shell.TransparentWindowBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            // IsResizable=false installs WS_DLGFRAME; remove chrome last.
            presenter.SetBorderAndTitleBar(false, false);
        }
        Shell.OverlayWindowFrame.SuppressBorder(WinRT.Interop.WindowNative.GetWindowHandle(this));
        // Initial validation window uses physical pixels. Production placement
        // will come from the existing platform adapter's monitor/DPI policy.
        AppWindow.ResizeClient(new SizeInt32(960, 640));
        var configured = false;
        ConfigureValidation(arguments, ref configured);
        if (!configured) ConfigureProduction(arguments, launchOptions, configurationError);
        InitializeReplayPower();
        if (input is not null && Environment.GetCommandLineArgs().Contains("--trace-controller-input"))
            controllerTrace = new(ShellRoot, input.TraceInput);
        if (input is not null)
        {
            gamepadKeys = new(ShellRoot, () => !cleanupStarted && input is { IsActive: true, IsForeground: true } && AppWindow.IsVisible);
            input.Failed += _ => gamepadKeys.Dispose();
            if (RootFrame.Content is Shell.OverlayShellPage browserShell)
            {
                nativeBrowserDialog = new(DispatcherQueue, browserShell.SetNativeBrowserPickerActive,
                    () => { if (!cleanupStarted && AppWindow.IsVisible) { Activate(); input?.AcquireForeground(); browserShell.RestoreNativeBrowserPickerFocus(); } }, browserShell.SetNativeBrowserPickerStatus, input.TraceInput);
                browserShell.PrepareBrowserPicker = nativeBrowserDialog.Begin;
                AppWindow.Changed += (_, args) => { if (args.DidVisibilityChange) nativeBrowserDialog?.SetHostVisibility(AppWindow.IsVisible); };
                input.DeferExternalForegroundDismissal = nativeBrowserDialog.DeferExternalDismissal;
                if (!arguments.Contains("--shell-no-controller"))
                {
                    input.OwnsAuxiliaryControllerWindow = nativeBrowserDialog.OwnsControllerWindow;
                    input.AuxiliaryFrameReceived = nativeBrowserDialog.Receive;
                }
#if ENABLE_WIDGET_VALIDATION
                browserShell.NativePickerFrameForValidation = nativeBrowserDialog.Receive;
                browserShell.NativePickerReadyForValidation = () => nativeBrowserDialog.HasForeground;
                browserShell.NativePickerStatusForValidation = () => nativeBrowserDialog.PointerStatus;
                browserShell.NativePickerPositionForValidation = () => nativeBrowserDialog.PointerPosition;
                browserShell.NativePickerWindowForValidation = () => nativeBrowserDialog.DialogWindow;
                browserShell.NativePickerBlockCloseForValidation = value => nativeBrowserDialog.BlockCloseForValidation = value;
                browserShell.NativePickerVisibilityForValidation = value => { if (value) ShowOverlay(); else HideOverlay(); };
#endif
                input.OwnsAuxiliaryProcess = browserShell.OwnsBrowserUiProcess;
                input.ExternalForegroundObserved += DismissForExternalForeground;
            }
        }
        AppWindow.Closing += (sender, args) =>
        {
            if (closingAfterCleanup || RootFrame.Content is not IAsyncDisposable resource) return;
            args.Cancel = true;
            _ = CloseWithCleanupAsync();
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                Shell.OverlayWindowFrame.SuppressBorder(WinRT.Interop.WindowNative.GetWindowHandle(this));
                QueueValidationEntryFocus();
                (RootFrame.Content as Shell.OverlayShellPage)?.SetForeground(true);
                (RootFrame.Content as Shell.OverlayShellPage)?.QueueEntryFocus();
            }
            else
            {
                ResetValidationInput();
                // The keyboard can activate an owned PopupHost even without a
                // controller pump (including hardware-free validation).
                var ownsForeground = Input.PlatformInputPump.IsForegroundProcess();
                (RootFrame.Content as Shell.OverlayShellPage)?.SetForeground(ownsForeground);
                if (!ownsForeground)
                {
                    mouseSession?.End();
                    (RootFrame.Content as Shell.OverlayShellPage)?.ResetInputPresentation();
                }
            }
        };
        Closed += (_, _) =>
        {
            ReleaseBackgroundHook();
            RetireDesktopSession();
            replayPowerMessages?.Dispose(); replayPowerMessages = null;
            systemTray?.Dispose(); systemTray = null;
            mouseSession?.Dispose(); mouseSession = null;
            themeSettings.Changed -= SystemThemeChanged;
            RetireOverlaySizing();
            controllerTrace?.Dispose();
            gamepadKeys?.Dispose();
            keyboardShortcut?.Dispose(); keyboardShortcut = null;
            replaySaveShortcut?.Dispose(); replaySaveShortcut = null; replaySaveCommand=null; DisposeTrayShortcuts();
            input?.Dispose();
            RetireValidation();
        };
    }

    private void ConfigureProduction(IReadOnlyList<string> arguments, Shell.OverlayShellOptions? launchOptions, Exception? configurationError)
    {
        // The overlay is summoned by its controller/keyboard shortcut, like
        // the original tool window. Use AppWindow policy rather than native
        // extended-style mutations that can conflict with WinUI ownership.
        AppWindow.IsShownInSwitchers = false;
        Shell.OverlayShellOptions options;
        try
        {
            if (configurationError is not null) throw configurationError;
            options = launchOptions ?? throw new InvalidDataException("The frontend launch configuration is missing.");
            if (!Shell.OverlayLaunchConfiguration.HasInstallationFiles(options))
                throw new InvalidDataException("The frontend installation is incomplete.");
        }
        catch (Exception error) when (Shell.OverlayLaunchConfiguration.IsConfigurationError(error))
        {
            var recovery = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = "WidgetRail could not open its installation. Repair or reinstall WidgetRail, then try again.",
                TextWrapping = TextWrapping.Wrap,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(recovery, "Overlay.InstallationError");
            RootFrame.Content = recovery;
            System.Diagnostics.Trace.TraceError("WinUI launch configuration: {0}", error);
            return;
        }
        if (options.Development?.ProbeOnly == true)
        {
            startHidden = true;
            var probe = new DevelopmentProbePage(options);
            probe.Failed += () => _ = CloseWithCleanupAsync();
            RootFrame.Content = probe;
            return;
        }
        var shellNoController = arguments.Contains("--shell-no-controller");
        startHidden = arguments.Contains("--hidden");
        // Share exactly one initial read, overlapping XAML construction. Runtime
        // reloads after the shortcut editor or Xbox mode still read fresh preferences.
        var startupSettings = Task.Run(() => ReadShortcutsAsync(options.SettingsRoot));
        Diagnostics.StartupTiming.Mark("shell-start");
        var page = new Shell.OverlayShellPage(options,
            unchecked((ulong)WinRT.Interop.WindowNative.GetWindowHandle(this)), initiallyVisible: !startHidden);
        Diagnostics.StartupTiming.Mark("shell-built");
        RootFrame.Content = page;
        mouseSession = new(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue);
        page.DialogMouseSession = mouseSession;
        AppWindow.Changed += (_, args) => { if (args.DidVisibilityChange && !AppWindow.IsVisible) mouseSession?.End(); };
        ConfigureDevelopment(page, options);
        ConfigureProductionValidation(page, arguments);
        // Production has no validation title/card/Close row. Keep one native
        // scale root, while fixtures retain their independent test wrapper.
        ShellLayout.Children.Remove(RootFrame);
        ScaleRoot.Children.Clear();
        ScaleRoot.Children.Add(RootFrame);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(RootFrame, 0);
        Diagnostics.StartupTiming.Mark("shell-attached");
        InitializeShellAppearance(page);
        Diagnostics.StartupTiming.Mark("appearance");
        if (options.Development is null) InitializeDesktopDock(page);
        // Confirmed launch effects must hand foreground off without waiting for
        // decorative exit motion. Guide, keyboard and gap dismissal animate.
        page.HideRequested += HideOverlay;
        page.HideForCaptureRequested = token => HideForCaptureAsync(page, token);
        page.CurrentExternalCaptureTarget = () => new WidgetRail.WindowsWindowActivation.WindowsTaskWindowActivation().CaptureForegroundTarget() is { } target &&
            !page.OwnsBrowserUiProcess(target.ProcessId)
            ? new(target.Handle.ToString("X"), target.ProcessId, target.ProcessCreated.ToString("X16"), target.ClassName) : null;
        page.ForegroundBeforeOverlay = () => Volatile.Read(ref foregroundReturnTarget) is { } target
            ? new(target.Handle.ToString("X"), target.ProcessId, target.ProcessCreated.ToString("X16"), target.ClassName) : null;
        page.ImmediateHideRequested += HideOverlayImmediately;
        page.MotionPolicyChanged += RefreshOverlayMotionPolicy;
        page.WindowActivationDiagnostic = message =>
        {
            if (input is not null) input.TraceForegroundState(message);
            else Diagnostics.FrontendFailureLog.Current.Write("window-activation", null, message);
        };
        page.ApplicationControlRequested += action => RequestApplicationExit(action switch
        {
            WidgetRail.WidgetPresentationSession.WidgetApplicationControl.Restart => ApplicationRestartMode.Visible,
            WidgetRail.WidgetPresentationSession.WidgetApplicationControl.RestartSilently => ApplicationRestartMode.Hidden,
            _ => null,
        });
        // Probe/validation windows do not register a notification-area icon.
        // Interactive development sessions retain their own launch contract.
        if (options.Development is null)
        {
            try
            {
                Diagnostics.StartupTiming.Mark("tray-start");
                systemTray = new(WinRT.Interop.WindowNative.GetWindowHandle(this), options.SettingsRoot,
                    invocation => DispatcherQueue.TryEnqueue(() =>
                    {
                        var command=invocation.Command;
                        if (command == SystemTrayCommand.Open) ShowOverlay();
                        else if (command == SystemTrayCommand.ToggleDockPause)
                        {
                            desktopPaused = !desktopPaused;
                            QueueDesktopDock();
                        }
                        else if (command == SystemTrayCommand.DisableDock)
                        {
                            desktopPaused = true;
                            QueueDesktopDock();
                            _ = page.DisableDesktopDockAsync();
                        }
                        else if(command==SystemTrayCommand.SaveReplay)_=page.SaveReplayFromHostAsync(invocation.ReplaySessionId);
                        else if(command==SystemTrayCommand.StopReplay)_=page.StopReplayFromHostAsync(invocation.ReplaySessionId);
                        else RequestApplicationExit(command switch
                        {
                            SystemTrayCommand.Restart => ApplicationRestartMode.Visible,
                            SystemTrayCommand.RestartSilently => ApplicationRestartMode.Hidden,
                            _ => null,
                        });
                    }),()=>page.ReplayStatusForHost);
                Diagnostics.StartupTiming.Mark("tray-ready");
                systemTray.DesktopDockState = () => (page.DesktopDockEnabled, desktopPaused);
                systemTray.ExplorerRestarted = QueueDesktopDock;
            }
            catch (Exception error) { Diagnostics.FrontendFailureLog.Current.Write("system-tray", error); }
        }
        page.ReturnFromPinnedRequested += () => { Activate(); input?.AcquireForeground(); page.QueueEntryFocus(); };
        page.HostTaskActivationRequested = request => RunHostTaskHandoffAsync(page, request);
        page.GameKeyboardRequested = configure => OpenGameKeyboardAsync(page, configure);
        page.ForegroundApplication = () => foregroundReturnTarget is { } target && !page.OwnsBrowserUiProcess(target.ProcessId)
            ? mappingWindows.ResolveControllerApplication(target) : null;
        page.SystemTaskViewRequested = () => OpenSystemTaskViewAsync(page);
        page.OpenExternalWebPageRequested = (uri, token) => OpenExternalWebPageAsync(page, uri, token);
        page.OpenCaptureFolderRequested = (path, fileName, current, token) => OpenCaptureFolderAsync(page,path,fileName,current,token);
        page.AppearanceLoaded += ApplyOverlayPlacement;
        page.MediaPresentationChanged += () =>
        {
            QueueOverlayPlacement();
        };
        // Register the keyboard path before potentially slow device recovery.
        // WM_HOTKEY delivery still depends on the dispatcher becoming responsive.
        var keyboardReady = LoadKeyboardShortcutSettingsAsync(options.SettingsRoot, startupSettings);
        async Task<WidgetRail.PlatformSettings.ControllerSettings> InitialControllersAsync()
        {
            // The shared read can finish while the native input owner is being
            // created, before the pending keyboard continuation has run.
            await keyboardReady;
            return await startupSettings;
        }
        if (!shellNoController)
        {
            try
            {
                Diagnostics.StartupTiming.Mark("input-start");
                input = new(DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this),
                    diagnosticsPath: Path.Combine(options.SettingsRoot, "WinUI", "diagnostics", "controller.log"));
                page.ControllerSettingsLoaded += input.ApplyControllerSettings;
                page.ControllerControlStatusRequested = input.ReadControllerControlAsync;
                input.ExclusiveControlActivated += page.NotifyExclusiveControlActive;
                input.ControllerSwitchRequested += ticket => _ = OfferControllerSwitchAsync(page, ticket);
                input.ExclusiveControlPaused += page.NotifyExclusiveControlPaused;
                page.ControllerControlPreferenceReceived += input.ApplyControllerControlPreference;
                input.FrameReceived += page.Receive;
                input.Failed += error => ReportInputFailure(page, error);
                input.ToggleRequested += ToggleOverlay;
                Diagnostics.StartupTiming.Mark("input-owner");
                InitializeMapping(page, options.SettingsRoot);
                Diagnostics.StartupTiming.Mark("mapping-initialized");
                input.InitializeControllerSettings(() => ReadShortcutsAsync(options.SettingsRoot), InitialControllersAsync());
                if (!startHidden) input.PrepareShow();
            }
            catch (Exception error) { ReportInputFailure(page, error); }
        }
        InitializeOverlaySizing(page);
        page.ControllerSettingsLoaded += ApplyKeyboardShortcutSettings;
        page.KeyboardShortcutEditorVisibilityChanged = open =>
        {
            SetKeyboardEditorOpen(open);
            if (!open) _ = LoadKeyboardShortcutSettingsAsync(options.SettingsRoot);
        };
        page.KeyboardShortcutCaptureChanged = callback => keyboardCapture = callback;
        trayShortcutCommand = kind => _ = page.InvokeKeyboardFavoriteAsync(kind);
        replaySaveCommand=()=>_ = page.SaveReplayFromHostAsync();
        page.KeyboardShortcutAvailable = (kind,shortcut) => KeyboardRegistration(kind) is { IsRegistered: true } current &&
            current.Shortcut.Key == shortcut.Key && current.Shortcut.Modifiers == shortcut.Modifiers;
        page.SaveKeyboardShortcutRequested = (kind,expected, requested, token) => SaveKeyboardShortcutAsync(options.SettingsRoot, expected, requested, token,kind);
    }

    private static async Task<WidgetRail.PlatformSettings.ControllerSettings> ReadShortcutsAsync(string root)
    {
        var document = await new WidgetRail.PlatformSettings.PlatformSettingsStore(new(root)).LoadAsync().ConfigureAwait(false);
        Diagnostics.StartupTiming.Mark("preferences-loaded");
        return document.Controllers;
    }

    private async Task LoadKeyboardShortcutSettingsAsync(string root,
        Task<WidgetRail.PlatformSettings.ControllerSettings>? initial = null)
    {
        var version = keyboardSettingsVersion;
        try
        {
            // A hidden startup can defer the shell; its saved shortcut
            // must still be registered without opening the overlay or a widget.
            var settings = await (initial ?? ReadShortcutsAsync(root));
            if (!cleanupStarted && version == keyboardSettingsVersion)
                ApplyKeyboardShortcutSettings(settings);
        }
        catch (Exception error) { Diagnostics.FrontendFailureLog.Current.Write("keyboard-shortcut-settings", error); }
    }

    private void ApplyKeyboardShortcutSettings(WidgetRail.PlatformSettings.ControllerSettings settings)
    {
        ++keyboardSettingsVersion;
        if (cleanupStarted || keyboardEditorOpen) return;
        foreach(var kind in Enum.GetValues<WidgetRail.PlatformSettings.HostKeyboardShortcutKind>())Apply(kind);
        if (keyboardShortcut?.IsRegistered == true) Diagnostics.StartupTiming.Mark("keyboard-registered");
        void Apply(WidgetRail.PlatformSettings.HostKeyboardShortcutKind kind)
        {
        var shortcut = settings.GetShortcut(kind);
        if (!shortcut.IsWellFormed()) return;
        if (!shortcut.Enabled)
        {
            KeyboardRegistration(kind)?.Dispose();
            SetKeyboardRegistration(kind,null);
        }
        else if (KeyboardRegistration(kind) is not {IsRegistered:true} current || current.Shortcut.Key != shortcut.Key || current.Shortcut.Modifiers != shortcut.Modifiers)
        {
            var candidate = CreateKeyboardShortcut(shortcut,kind);
            if (candidate.IsRegistered)
            {
                var previous = KeyboardRegistration(kind);
                SetKeyboardRegistration(kind,candidate);
                previous?.Dispose();
            }
            else candidate.Dispose();
        }
        }
    }

    partial void ConfigureValidation(IReadOnlyList<string> arguments, ref bool handled);
    partial void ConfigureProductionValidation(Shell.OverlayShellPage page, IReadOnlyList<string> arguments);
    partial void QueueValidationEntryFocus();
    partial void ResetValidationInput();
    partial void StartValidationReplay();
    partial void RetireValidation();

    private void ReportInputFailure(Shell.OverlayShellPage page, Exception error)
    {
        CloseGameKeyboard();
        SetMappingControl(false);
        input?.Dispose();
        input = null;
        page.ReportFailure(error);
        // A resident with no Guide listener must not remain unreachable.
        startHidden = false;
        DispatcherQueue.TryEnqueue(() => { if (!cleanupStarted && !AppWindow.IsVisible) ShowOverlay(); });
    }

    internal void StartPresentation()
    {
        if (RootFrame.Content is DevelopmentProbePage probe) { probe.Start(); return; }
        // Never activate and then hide at sign-in. A saved desktop dock is
        // independent of the first overlay show and needs a catalog to arm.
        if (startHidden && RootFrame.Content is Shell.OverlayShellPage page)
        {
            input?.SetVisible(false);
            _ = page.StartHiddenDesktopDockAsync();
            return;
        }
        if (RootFrame.Content is Shell.OverlayShellPage) { ShowOverlay(); return; }
        Activate();
        StartInput();
    }

    public void StartInput()
    {
        input?.SetVisible(true);
        QueueValidationEntryFocus();
        (RootFrame.Content as Shell.OverlayShellPage)?.QueueEntryFocus();
    }

    public void StartReplay() => StartValidationReplay();

    private void SystemThemeChanged(Microsoft.UI.System.ThemeSettings sender, object args)
    {
        Presentation.WidgetViewPresenter.SetSystemHighContrast(sender.HighContrast);
        DispatcherQueue.TryEnqueue(RefreshShellAppearance);
    }

    private async void CloseClicked(object sender, RoutedEventArgs e) => await CloseWithCleanupAsync();

    private void RequestApplicationExit(ApplicationRestartMode? restartMode)
    {
        if (cleanupStarted) return;
        App.RestartMode = restartMode;
        _ = CloseWithCleanupAsync();
    }

    private async Task CloseWithCleanupAsync()
    {
        if (cleanupStarted) return;
        cleanupStarted = true;
        RetireDesktopSession();
        CloseGameKeyboard();
        unsentDraft = null;
        StopMappingObservation();
        systemTray?.Dispose(); systemTray = null;
        mouseSession?.Dispose(); mouseSession = null;
        nativeBrowserDialog?.Dispose(); nativeBrowserDialog = null;
        RetireDevelopment();
        CancelTaskHandoff();
        keyboardShortcut?.Dispose(); keyboardShortcut = null;
        replaySaveShortcut?.Dispose(); replaySaveShortcut = null; replaySaveCommand=null; DisposeTrayShortcuts();
        input?.SetVisible(false);
        (RootFrame.Content as Shell.OverlayShellPage)?.PrepareNativeShutdown();
        AppWindow.Hide();
        RetireOverlayMotion();
        desktopBackdrop?.Dispose();
        try { if (RootFrame.Content is IAsyncDisposable resource) await resource.DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("WinUI page shutdown failed: {0}", error); }
        finally
        {
            await Presentation.NativePackageIconTintCache.ShutdownAsync(DispatcherQueue);
            closingAfterCleanup = true;
            Close();
        }
    }
}
