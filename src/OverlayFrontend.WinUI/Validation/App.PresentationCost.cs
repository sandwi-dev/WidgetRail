using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation
{
    internal sealed partial class NativePopupTheme
    {
        internal int MenuPasses { get; private set; }
        internal int StyledControls { get; private set; }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI
{
    public partial class App
    {
        partial void TryLaunchValidation(ref bool handled)
        {
            if (!arguments.Contains("--measure-hidden-presentation"))
            {
                TryLaunchMediaPrototype(ref handled);
                return;
            }
            handled = true;
            DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            Window = new Window();
            DispatcherQueue.TryEnqueue(MeasurePresentation);
        }

        // An isolated, unactivated XAML tree. No profile, input or bridge.
        // This measures construction and item loading, never visible paint.
        private async void MeasurePresentation()
        {
            var results = new List<object>();
            try
            {
                if (Shell.FrontendArguments.Value(arguments, "--startup-case") is { } scenario)
                {
                    var installation = Shell.FrontendArguments.Value(arguments, "--installation-root")
                        ?? throw new ArgumentException("An isolated bridge installation is required.");
                    if (scenario == "returns")
                        await Shell.OverlayShellPage.MeasureReturnsAsync(Window, installation, results,
                            arguments.Contains("--measure-settled"), Shell.FrontendArguments.Value(arguments, "--fixture-library"));
                    else results.Add(await Shell.OverlayShellPage.CheckStartupAsync(Window, installation, scenario));
                    return;
                }
                var root = new Grid();
                Window.Content = root;
                await Task.Delay(100);
                foreach (var desktop in new[] { false, true })
                foreach (var members in new[] { 1, 4 })
                for (var run = 0; run < 4; ++run)
                {
                    var theme = new NativePopupTheme();
                    theme.Attach(root);
                    if (desktop) theme.DesktopRoom = new Windows.Foundation.Size(1280, 720);
                    theme.Update(null, AppearanceSettings.Default);
                    var menu = new MenuFlyout();
                    for (var i = 0; i < members; ++i)
                    {
                        var branch = new MenuFlyoutSubItem { Text = $"Member {i}" };
                        if (members > 1) menu.Items.Add(branch);
                        var commands = members > 1 ? branch.Items : menu.Items;
                        for (var j = 0; j < 8; ++j)
                            commands.Add(new MenuFlyoutItem { Text = $"Command {j}" });
                    }
                    var visible = new StackPanel();
                    var loaded = 0;
                    long loadStart = 0;
                    var loadMs = 0d;
                    foreach (var item in menu.Items)
                        item.Loaded += (_, _) => loadStart = Stopwatch.GetTimestamp();
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    using var lease = NativePopupTheme.Menu(menu, root);
                    var attachMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    foreach (var item in menu.Items)
                    {
                        item.Loaded += (_, _) =>
                        {
                            loadMs += Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
                            ++loaded;
                        };
                        visible.Children.Add(item);
                    }
                    root.Children.Add(visible);
                    visible.Measure(new(500, 800));
                    visible.Arrange(new(0, 0, 500, 800));
                    await Task.Delay(80);
                    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    var initialPasses = theme.MenuPasses;
                    var initialControls = theme.StyledControls;
                    if (loaded != menu.Items.Count || Window.AppWindow.IsVisible)
                        throw new InvalidOperationException("Expected root items in a hidden tree.");
                    var nested = 0;
                    foreach (var branch in menu.Items.OfType<MenuFlyoutSubItem>())
                    {
                        var panel = new StackPanel();
                        foreach (var child in branch.Items)
                        {
                            child.Loaded += (_, _) => ++nested;
                            panel.Children.Add(child);
                        }
                        root.Children.Add(panel);
                        await Task.Delay(50);
                        root.Children.Remove(panel);
                        panel.Children.Clear();
                    }
                    var passesAfterBranches = theme.MenuPasses;
                    if (initialPasses != 1 || initialControls != (members == 1 ? 8 : members * 9) ||
                        passesAfterBranches != 1)
                        throw new InvalidOperationException($"Repeated theme work: {initialPasses} passes, " +
                            $"{initialControls} controls, {passesAfterBranches} passes after all submenus.");
                    theme.Update(null, AppearanceSettings.Default with { TextScale = 1.25, Contrast = ContrastPreference.High });
                    var targets = members == 1 ? menu.Items.OfType<Control>()
                        : menu.Items.OfType<MenuFlyoutSubItem>().SelectMany(branch => branch.Items.OfType<Control>());
                    if (targets.Any(item => item.MinHeight <= 48 || !item.UseSystemFocusVisuals ||
                            !item.Resources.ContainsKey("MenuFlyoutItemForeground")) ||
                        theme.MenuPasses != passesAfterBranches + 1 || nested != (members == 1 ? 0 : members * 8))
                        throw new InvalidOperationException("Menu placement or theme refresh failed.");
                    results.Add(new { desktop, members, run, loaded, nested, initialPasses, initialControls,
                        passesAfterBranches, attachMs, loadMs, allocated });
                    root.Children.Remove(visible);
                    visible.Children.Clear();
                }

                await CheckMenuPresenterAsync(root);
                var hosts = new List<WidgetMotionHost>();
                var started = Stopwatch.GetTimestamp();
                for (var i = 0; i < 532; ++i)
                    hosts.Add(new WidgetMotionHost(new Border(), selection: i < 4, animated: i < 8));
                results.Add(new { hosts = hosts.Count, grids = hosts.Count(h => h.SurfaceLayer != h.Layer),
                    ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds, visible = Window.AppWindow.IsVisible });
                GC.KeepAlive(hosts);
                if (hosts.Count(h => h.SurfaceLayer != h.Layer) != 4)
                    throw new InvalidOperationException("Non-selection hosts allocated spare paint grids.");
                await using var styles = new Validation.WidgetStylesValidationPage();
                results.Add(new { checks = await styles.CheckHiddenPresentationAsync(Window) });
            }
            catch (Exception error) { results.Add(new { error = error.ToString() }); }
            finally
            {
                using (var file = File.Open("presentation-cost.json", FileMode.CreateNew, FileAccess.Write))
                    JsonSerializer.Serialize(file, results);
                Window.Close();
                Exit();
            }
        }

        private static async Task CheckMenuPresenterAsync(Grid root)
        {
            var theme = new NativePopupTheme { DesktopRoom = new Windows.Foundation.Size(1200, 450) };
            theme.Attach(root);
            theme.Update(null, AppearanceSettings.Default);
            var menu = new MenuFlyout();
            var branch = new MenuFlyoutSubItem { Text = "Nested" };
            var command = new MenuFlyoutItem { Text = "Open" };
            menu.Items.Add(branch);
            branch.Items.Add(command);
            using var lease = NativePopupTheme.Menu(menu, root);
            var presenter = new MenuFlyoutPresenter();
            presenter.Items.Add(command);
            root.Children.Add(presenter);
            try
            {
                await Task.Delay(100);
                if (!command.IsLoaded || !ReferenceEquals(presenter.Style, menu.MenuFlyoutPresenterStyle) ||
                    presenter.MaxHeight != 450 || theme.MenuPasses != 1)
                    throw new InvalidOperationException("Nested presenter did not receive its style and height on load.");
                theme.Update(null, AppearanceSettings.Default with { Contrast = ContrastPreference.High });
                if (!command.UseSystemFocusVisuals || !ReferenceEquals(presenter.Style, menu.MenuFlyoutPresenterStyle))
                    throw new InvalidOperationException("A loaded nested presenter missed the contrast change.");
            }
            finally
            {
                root.Children.Remove(presenter);
                presenter.Items.Clear();
            }
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Validation
{
    internal sealed partial class WidgetStylesValidationPage
    {
        internal async Task<string[]> CheckHiddenPresentationAsync(Window window)
        {
            // Suppress the general Loaded driver. These checks use no system
            // input, foreground activation or pointer/keyboard injection.
            started = true;
            window.Content = this;
            await Wait(() => IsLoaded);
            await NativeIndexedBoxAsync();
            await NativeScopedSectionCacheAsync();
            await NativePageCacheBudgetAsync();
            await NativeNestedSectionReturnAsync();
            Check(!window.AppWindow.IsVisible, "The fixture stayed hidden");
            return checks.ToArray();
        }
    }
}
