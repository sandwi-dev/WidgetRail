using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly ShellControllerGuide trayGuide = new();
    private ShellChromeStyles? chromeStyles;
    private readonly NativePopupTheme popupTheme = new();

    private void InitializeTrayGuide()
    {
        TrayHelp.Content = trayGuide;
        trayGuide.Changed += () => Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(Tray, trayGuide.HelpText);
    }

    internal void InitializeShellChrome()
    {
        chromeStyles = new();
        popupTheme.Attach(this);
        chromeStyles.Register(this, "body");
        chromeStyles.Register(StatusChrome, "panel");
        chromeStyles.Register(Status, "status");
        chromeStyles.Register(Retry, "body");
        fullscreenView.RegisterChrome(chromeStyles);
        // Horizontal icon rails use the established bottom selection mark in
        // their content; retain native item controls without a second left bar.
        Tray.Resources["ListViewItemSelectionIndicatorVisualEnabled"] = false;
        // The item owns input only. The dock paints the themed selection
        // and focus on its moving artwork, never on the stationary hit box.
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Selected", "SelectedPointerOver", "SelectedPressed" })
            Tray.Resources["ListViewItemBackground" + state] = clear;
        chromeStyles.Register(TrayPrevious, "tray-item");
        chromeStyles.Register(TrayNext, "tray-item");
        foreach (var element in trayGuide.Typography) chromeStyles.Register(element, element is FontIcon ? "controller-glyph" : "hint");
        RefreshShellChrome();
    }

    internal void RefreshShellChrome()
    {
        chromeStyles?.Update(ShellPalette, Appearance, systemUi.AnimationsEnabled);
        popupTheme.Update(ShellPalette, Appearance);
        fullscreenLayer.ApplyMotion(Appearance, systemUi.AnimationsEnabled);
        trayGuide.ApplyAppearance(ShellPalette, Appearance, systemUi.AnimationsEnabled);
        PaintDock();
        RefreshSystemStatusAppearance();
        RefreshPinnedAdjustmentToolbar();
        openingIndicator?.ApplyAppearance(ShellPalette, Appearance, systemUi.AnimationsEnabled);
        RefreshStartupPresentation();
        QueueWidgetStatusRefresh();
        RefreshRadialChooser();
    }

    internal void DisposeShellChrome() { StopDockMotion(); DockSurface.Retire(); returnPointerMonitor?.Dispose();returnPointerMonitor=null;RetirePinnedAdjustmentToolbar(false);WaitForGuideLayout(null); chromeStyles?.Dispose(); chromeStyles = null; trayGuide.Dispose(); radialView?.Dispose(); }
}
