using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using static WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockEdge;

namespace WidgetRail.OverlayFrontend.WinUI
{
    // The panel fixture uses installed packages. The standalone switch
    // fixture below still supplies its own short route names.
    file static class DockPanelIds
    {
        internal const string Mixer = "widgetrail.firstparty.audio-mixer";
        internal const string Network = "widgetrail.firstparty.network-controls";
    }

    public sealed partial class MainWindow
    {
        internal DesktopDockPreview? DesktopPeerForValidation => desktopDock;

        private void EnableDesktopDockValidation(OverlayShellPage page, string path, bool interactive)
        {
            bool coverRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-cover");
            bool preparedRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-prepared-icons");
            if (coverRun || preparedRun)
            {
                desktopPaused = true;
                DispatcherQueue.TryEnqueue(() => Run(page, null!));
            }
            else page.Loaded += Run;
            async void Run(object sender, RoutedEventArgs args)
            {
                page.Loaded -= Run;
                var checks = new List<string>();
                var readings = new Dictionary<string, object>();
                string? error = null;
                Point? restorePointer = null;
                DesktopDockPreview? dock = null;
                PinnedWidgetWindow? bench = null;
                void Cleanup(object sender, WindowEventArgs args)
                {
                    dock?.Dispose();
                    bench?.Dispose();
                    bench = null;
                }
                Closed += Cleanup;
                try
                {
                    await page.WaitForNativeStartupAsync().WaitAsync(TimeSpan.FromSeconds(40));
                    if (preparedRun)
                    {
                        var original = GetForegroundWindow();
                        using var rail = new PinnedWidgetWindow("Prepared icon source");
                        rail.Place(new(-20000, -20000, 320, 96));
                        var source = page.CreatePowerTileForTest();
                        rail.SetContent(source);
                        rail.PrepareContent();
                        await Until(() => page.PowerIconForTest?.CapturePreparation.Ready == true, "prepared Power mask");
                        var warm = page.PowerIconForTest!;
                        Check(warm.Content is ImageIcon, "Source holds a tinted package icon");
                        using var strip = page.CreateDesktopStrip(1200, _ => { });
                        var mode = FrontendArguments.Value(Environment.GetCommandLineArgs(), "--desktop-dock-display-test");
                        if (mode is "HighContrast" or "LargeText")
                        {
                            readings["cardHint"] = page.TestCardHint ?? "";
                            Check(strip.Height == 76 && page.TestCardHint?.Contains(mode == "HighContrast" ?
                                "High contrast" : "text size", StringComparison.Ordinal) == true,
                                "The settings explanation matches the effective one-row layout");
                        }
                        var flyout = new Flyout();
                        var frame = new DesktopAcrylicSurface { Child = new StackPanel { Width = 408 } };
                        using var panelWindow = new PinnedWidgetWindow("Panel material");
                        panelWindow.Place(new(-20000, -20000, 500, 240));
                        using (strip.PopupTheme.Panel(flyout, frame, new TextBlock(), new ContentControl()))
                        {
                            panelWindow.SetContent(frame);
                            panelWindow.PrepareContent();
                            await Until(() => frame.IsLoaded, "material attached");
                            readings["acrylic"] = frame.HasDesktopAcrylic;
                            Check(frame.Paint.BorderBrush is SolidColorBrush stroke &&
                                (page.TestDockPalette.HighContrast
                                    ? stroke.Color == page.TestDockPalette.Focus && frame.Paint.BorderThickness.Top == 2
                                    : stroke.Color.A <= 64 && frame.Paint.BorderThickness.Top == 1),
                                "Panel edge stays subtle except for the stronger system contrast outline");
                            Check(strip.TestPanelMaterial(frame) && frame.HasDesktopAcrylic ==
                                (frame.Paint.Background is SolidColorBrush { Color.A: 0 }), "Panel material follows contrast and transparency");
                        }
                        Check(!frame.HasDesktopAcrylic, "Panel dismissal releases material");
                        var tile = strip.Tiles.Single(t => t.Descriptor?.PackageId == "widgetrail.firstparty.power");
                        var copy = tile.CatalogIcon!;
                        Check(!tile.IsLoaded && copy.CapturePreparation is { Ready: true, Pending: false } &&
                            copy.Content is ImageIcon && !ReferenceEquals(copy.Content, warm.Content),
                            "Destination owns its own prepared Power icon before loading");
                        Check(page.RejectsOtherPowerGeneration, "Different descriptors cannot inherit prepared paint");
                        bench = new("Prepared icon receiver");
                        bench.Place(new(-20000, -20000, 1600, 260));
                        bench.SetContent(strip.Panel);
                        bench.PrepareContent();
                        strip.PrepareReturn();
                        var expectFade = strip.AnimateActions && strip.UseAcrylic && mode is not ("HighContrast" or "Solid" or "ReducedMotion") &&
                            Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported();
                        Check(strip.HasReturnFill == expectFade && !strip.RevealingMaterial, "Cover waits for window handoff");
                        await Until(() => tile.IsLoaded && tile.ActualWidth > 0, "mounted Power icon");
                        await OverlayShellPage.CaptureDesktopDockAsync(tile, path, "power-first");
                        warm.Dispose();
                        strip.RevealReturnMaterial();
                        Check(strip.RevealingMaterial == expectFade, "Material follows animation and contrast policy");
                        await Until(() => !strip.HasReturnFill, "release transfer color");
                        await Task.Delay(50);
                        Check(copy.CapturePreparation.Ready && copy.Content is ImageIcon glyph &&
                            NativePackageIconTint.For(glyph)?.CurrentColor.A > 0,
                            "Retiring the source keeps the destination mask and tint");
                        await OverlayShellPage.CaptureDesktopDockAsync(tile, path, "power-settled");
                        strip.PrepareReturn();
                        strip.RevealReturnMaterial();
                        strip.SetShown(false);
                        Check(!strip.RevealingMaterial && !strip.HasReturnFill, "Hide during fade drops temporary material");
                        var provider = tile.Descriptor!;
                        var offers = new DesktopDockCommands(page.TestDockPalette, () => true, false, true, _ => { });
                        var resolves = 0;
                        offers.ResolveIcon = (asset, token) =>
                        {
                            resolves++;
                            return strip.ResolveIcon!(provider, asset.AssetId, token);
                        };
                        var sample = new DesktopDockCommand("sample", "Sample", new(WidgetGlyph.Headphones, 0),
                            WidgetGlyph.Headphones, () => Task.FromResult(TrayActionResult.Success), provider.PackageIcon);
                        offers.Update([sample]);
                        var entry = strip.MenuIconForTest(provider);
                        var controls = new StackPanel { Width = 180, Children = { offers.Host, entry } };
                        bench.SetContent(controls);
                        bench.PrepareContent();
                        var actionIcon = (WidgetPackageIconView)offers.ActionForTest("sample")!.Content;
                        await Until(() => actionIcon.CapturePreparation.Ready && entry.Icon is ImageIcon, "SVG command and menu");
                        offers.Update([sample with { Invoke = null }]);
                        var disabled = offers.ActionForTest("sample")!;
                        Check(!disabled.IsEnabled && (page.TestDockPalette.HighContrast ? disabled.Opacity == 1 :
                            disabled.Opacity is > 0 and < 1), "Unavailable SVG action uses disabled appearance");
                        offers.Update([sample with { Name = "Changed" }]);
                        Check(disabled.IsEnabled && disabled.Opacity == 1, "SVG action restores enabled appearance");
                        Check(resolves == 1 && ReferenceEquals(actionIcon, offers.ActionForTest("sample")!.Content) &&
                            actionIcon.CapturePreparation is { Ready: true, Label: "Changed" },
                            "Action and menu share the package resolver and label refresh preserves paint");
                        await OverlayShellPage.CaptureDesktopDockAsync(controls, path, "dock-svg");
                        offers.Update([sample with { PackageIcon = null }]);
                        Check(offers.ActionForTest("sample")!.Content is FontIcon { Glyph: "\uE7F6" }, "Switching back restores the headphones glyph");
                        var late = new TaskCompletionSource<WidgetPresentationPackageIcon>(TaskCreationOptions.RunContinuationsAsynchronously);
                        CancellationToken canceled = default;
                        offers.ResolveIcon = (_, token) => { canceled = token; return late.Task; };
                        offers.Update([sample]);
                        offers.Clear();
                        late.SetCanceled();
                        Check(canceled.IsCancellationRequested && offers.ActionForTest("sample") == null, "Retiring a control cancels outstanding paint");
                        Check(!AppWindow.IsVisible && !bench.IsVisible && !rail.IsVisible && GetForegroundWindow() == original,
                            "Neither test island took focus");
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--desktop-dock-wave"))
                    {
                        var directory = Environment.GetEnvironmentVariable("WRAIL_DOCK_CARD_FIXTURES")!;
                        page.SetVisible(true);
                        page.AddAdaptiveSamples(directory);
                        var monitor = DisplayArea.Primary;
                        var area = monitor.WorkArea;
                        var scaleFactor = PinnedDisplayAreas.Read().Single(m => m.WorkArea ==
                            new PinnedBounds(area.X, area.Y, area.Width, area.Height)).Scale;
                        var cards = page.CreateDesktopStrip(900, _ => { });
                        page.SetVisible(false, retainExitPresentation: true);
                        page.CompleteExitPresentation();
                        // Exercise the clipped slide even on a free, unshared monitor edge.
                        DesktopDockEdge.ReservedForTest = 108;
                        dock = new(monitor, scaleFactor, page.Appearance.RailAtTop, true, () => false, cards, false);
                        var track = cards.Tiles.Single(t => t.Descriptor?.Id == "replay-approval");
                        readings["clearance"] = dock.Clearance;
                        object? firstCover = null;
                        for (int cycle = 0; cycle < 5; cycle++)
                        {
                            dock.Transition(true, animate: cycle != 1);
                            if (cycle > 0)
                                Check(ReferenceEquals(firstCover, track.CoverForValidation), "Same pixels before first reveal frame");
                            if (dock.Moving)
                                Check(cards.Panel.RenderTransform is Microsoft.UI.Xaml.Media.TranslateTransform start &&
                                    start.Y * (page.Appearance.RailAtTop ? -1 : 1) > 0, "Slide starts at the requested edge");
                            await Until(() => dock.Ready, "dock slide");
                            Check(cards.Panel.RenderTransform is Microsoft.UI.Xaml.Media.TranslateTransform { Y: 0 },
                                "Slide reaches its final position");
                            await Task.Delay(150);
                            await Until(() => track.CoverForValidation != null, "music artwork");
                            firstCover ??= track.CoverForValidation;
                            var presenter = track.LivePresenter;
                            readings["wave" + cycle] = new { presenter?.ElementStarts, presenter?.RunningAnimations, track.HasLiveFragment };
                            Check(presenter?.RunningAnimations == 4, "Waveform starts on reveal " + cycle);
                            var starts = presenter!.ElementStarts;
                            cards.Refresh?.Invoke();
                            await Task.Delay(80);
                            Check(ReferenceEquals(presenter, track.LivePresenter) && presenter.RunningAnimations == 4 &&
                                presenter.ElementStarts == starts, "Repaint preserves motion");
                            dock.Transition(false);
                            await Until(() => !dock.Visible, "physical hide");
                            Check(presenter.RunningAnimations == 0 && !track.ClockRunning && !track.HasLiveFragment,
                                "Hide stops all motion and retires the presenter");
                            Check(ReferenceEquals(firstCover, track.TestRetainedCover), "Hide retains only the decoded cover");
                        }
                        readings["musicReads"] = page.FixtureCoverReads;
                        Check(page.FixtureCoverReads == 1, "One artwork read across all reveals");
                        page.ChangeMusicWorkerForTest();
                        cards.RequiresLayout!.Invoke();
                        Check(track.TestRetainedCover == null, "Replaced worker retires hidden artwork");
                        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        track.ValidationCoverGate = gate.Task;
                        dock.Transition(true, false);
                        Check(track.CoverForValidation == null && track.AwaitingLiveVisual, "New worker cannot display old artwork");
                        await Task.Delay(120);
                        dock.Transition(false, false);
                        gate.SetResult();
                        await Task.Delay(140);
                        Check(track.TestRetainedCover == null && !track.AwaitingLiveVisual && page.FixtureCoverReads == 1,
                            "A cancelled decode cannot populate a hidden tile");
                        dock.Transition(true, false);
                        await Until(() => track.CoverForValidation != null, "replacement worker artwork");
                        dock.Transition(false, false);
                        Check(track.TestRetainedCover != null, "Replacement artwork retained on hide");
                        dock.Dispose();
                        dock = null;
                        Check(track.TestRetainedCover == null, "Destroying the strip releases its last pixels");
                        return;
                    }
                    if (coverRun)
                    {
                        var directory = Environment.GetEnvironmentVariable("WRAIL_DOCK_CARD_FIXTURES")!;
                        // Run the production rail lifecycle in a hidden window.
                        // Prepare the desktop peer in the same turn as logical hide.
                        var original = GetForegroundWindow();
                        page.SetVisible(true);
                        page.AddCoverSamples(directory);
                        await Until(() => page.CoverSourcesReady, "source artwork on the overlay rail");
                        await page.TestDesktopAppearanceAsync(path);
                        var outgoing = page.CoverSource;
                        var pixels = outgoing.CoverForValidation;
                        Check(page.CheckCoverIdentity(outgoing), "Updated status retains pixels only for the same source and worker");
                        var reads = page.FixtureCoverReads;
                        using var strip = page.CreateDesktopStrip(900, _ => { });
                        bench = new("Cover validation");
                        bench.Place(new(-20000, -20000, 800, 220));
                        bench.SetContent(strip.Panel);
                        bench.PrepareContent();
                        var game = strip.Tiles.Single(t => t.Descriptor?.Id == "capture-replay-fixture");
                        readings["attachedBeforePreparation"] = game.IsLoaded;
                        page.SetVisible(false, retainExitPresentation: true);
                        var start = System.Diagnostics.Stopwatch.GetTimestamp();
                        var memory = GC.GetAllocatedBytesForCurrentThread();
                        strip.PrepareReturn();
                        readings["prepareMs"] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        readings["managedAllocation"] = GC.GetAllocatedBytesForCurrentThread() - memory;
                        readings["preparedCover"] = game.TestCoverLoaded;
                        readings["preparedPixels"] = ReferenceEquals(pixels, game.CoverForValidation);
                        readings["tall"] = game.DesktopCard;
                        readings["height"] = game.DesktopBody;
                        readings["preparedSummary"] = strip.Tiles.All(t => t.HasLiveFragment);
                        game.SetReplayRing(1);
                        readings["preparedRing"] = game.TestRingLoaded;
                        game.SetReplayRing(null);
                        Check(game.TestCoverLoaded && ReferenceEquals(pixels, game.CoverForValidation),
                            "The first return frame uses the outgoing game cover");
                        Check(strip.Tiles.All(t => t.HasLiveFragment), "Live content is ready for both slot heights");
                        Check((bool)readings["preparedRing"], "Replay paint is ready before the first return frame");
                        page.CompleteExitPresentation();
                        await Until(() => strip.Panel.IsLoaded && game.ActualWidth > 0, "cover attached");
                        await OverlayShellPage.CaptureDesktopDockAsync(strip.Panel, path, "cover-first");
                        strip.SetShown(true);
                        strip.Refresh?.Invoke();
                        await Task.Delay(350);
                        Check(page.FixtureCoverReads == reads && ReferenceEquals(pixels, game.CoverForValidation),
                            "Handoff and subsequent repaint reuse the same decoded pixels");
                        await OverlayShellPage.CaptureDesktopDockAsync(strip.Panel, path, "cover");
                        Check(outgoing.CoverForValidation == null, "Overlay retired its copy of the artwork");
                        Check(pixels is Microsoft.UI.Xaml.Media.Imaging.BitmapSource { PixelWidth: >= 256 },
                            "The full-bleed game card uses the cover resolution rather than a rail thumbnail");
                        game.ClearCaptionForValidation();
                        strip.Refresh?.Invoke();
                        await Until(() => game.TestCoverLoaded && game.HasLiveFragment, "reopened card");
                        Check(game.CaptionAboveCover && ReferenceEquals(pixels, game.CoverForValidation),
                            "Reopening the dock paints the caption above the retained full-size image");
                        await OverlayShellPage.CaptureDesktopDockAsync(strip.Panel, path, "cover-reopened");
                        Check(!AppWindow.IsVisible && !bench.IsVisible && GetForegroundWindow() == original,
                            "Hidden test kept foreground untouched");
                        var shortSlot = strip.Layout.Slots.Single(s => s.Id == "replay-approval");
                        Check(shortSlot is { Height: 64, Width: > 64 } && shortSlot.MidY == strip.Layout.Height / 2,
                            "Ordinary wide card stays centered at its own height");
                        Check(strip.Tiles.All(t => t.HasLiveFragment), "Both fragments visible");
                        strip.SetShown(false);
                        Check(!strip.Tiles.Any(t => t.TestCoverLoaded), "Hiding the dock detaches the cover visual");
                        strip.SetShown(true);
                        Check(ReferenceEquals(pixels, game.CoverForValidation) && game.CaptionAboveCover,
                            "Revealed game card reuses its own decoded cover without the overlay");
                        strip.SetShown(false);
                        page.SetFixtureActivity(false);
                        strip.RequiresLayout!.Invoke();
                        Check(strip.Tiles.Single(t => t.Descriptor?.Id == "replay-approval").TestRetainedCover == null,
                            "Withdrawn activity releases its hidden artwork");
                        var hints = new WidgetSurfaceHints { MinimumWidth = 640, PreferredWidth = 760 };
                        Check(DesktopDockStrip.PanelWidth(1200, hints) == 760 &&
                            DesktopDockStrip.PanelWidth(740, hints) == 700 &&
                            DesktopDockStrip.PanelWidth(540, hints) == 500 &&
                            DesktopDockStrip.PanelWidth(1200, null) == 408, "Panel observes the layout width and work area");
                        Check(await strip.TestOfferLossAsync(), "Withdrawn controls disable in place and recover with a fresh offer");
                        return;
                    }
                    await Until(() => page.NativeStartupHasContent, "fixture startup");
                    var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
                    var screen = display.OuterBounds;
                    var work = display.WorkArea;
                    var top = page.Appearance.RailAtTop;
                    if (Environment.GetCommandLineArgs().Contains("--desktop-dock-reserved"))
                        DesktopDockEdge.ReservedForTest = 108;
                    var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
                    readings["display"] = new { screen.Width, screen.Height, dpi, top };
                    await Until(() => input?.IsForeground == true, "foreground test shell");
                    var panelRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-panels");
                    // Settings can render while package discovery is still running.
                    // Panel tests require the installed Audio Mixer descriptor.
                    if (panelRun) await page.WaitForNativeStartupAsync().WaitAsync(TimeSpan.FromSeconds(40));
                    bool displayRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-displays");
                    bool layoutRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-layout");
                    bool discordRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-discord");
                    if (discordRun || panelRun || displayRun || layoutRun || Environment.GetCommandLineArgs().Contains("--desktop-dock-actions"))
                    {
                        var cardFixtures = Environment.GetCommandLineArgs().Contains("--desktop-dock-actions") ?
                            Environment.GetEnvironmentVariable("WRAIL_DOCK_CARD_FIXTURES") : null;
                        if (cardFixtures != null) page.AddAdaptiveSamples(cardFixtures);
                        bool contextRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-context");
                        if (contextRun) page.SetFixtureActivity(true);
                        await page.EnableDesktopForTestAsync();
                        await Until(() => desktopSessionRegistered, "enabled profile");
                        int outsideClicks = 0;
                        var outsideButton = new Button { Content = "Desktop command validation", HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch };
                        outsideButton.Click += (_, _) => outsideClicks++;
                        bench = new("Command test target");
                        bench.Place(new(screen.X + 40, screen.Y + 200, 400, 100));
                        if (contextRun)
                        {
                            // A known field of alternating colors exposes an opaque
                            // flyout or a missing desktop blur in screen recordings.
                            var bars = new Grid();
                            for (var n = 0; n < 12; n++)
                            {
                                bars.ColumnDefinitions.Add(new ColumnDefinition());
                                var band = new Border { Background = new SolidColorBrush(n % 2 == 0 ?
                                    Windows.UI.Color.FromArgb(255, 10, 78, 165) : Windows.UI.Color.FromArgb(255, 245, 145, 48)) };
                                Grid.SetColumn(band, n);
                                bars.Children.Add(band);
                            }
                            bench.Place(new(screen.X, top ? screen.Y : screen.Y + screen.Height - 720, screen.Width, 720));
                            bench.SetContent(bars);
                        }
                        else bench.SetContent(outsideButton);
                        bench.SetInteraction(true);
                        bench.Show();
                        bench.Activate();
                        await Until(() => GetForegroundWindow() == bench.Handle, "foreground command target");
                        foregroundReturnTarget = null;
                        HideOverlayImmediately();
                        if (Environment.GetCommandLineArgs().Contains("--desktop-dock-click-through") ||
                            Environment.GetCommandLineArgs().Contains("--desktop-dock-no-shortcut"))
                            await Until(() => desktopDock is { ShortcutAvailable: false }, "dock with keyboard shortcut off");
                        else await Until(() => desktopDock?.ShortcutAvailable == true, "keyboard registration");
                        dock = desktopDock!;
                        if (displayRun)
                        {
                            Check(GetCursorPos(out var previous) != 0 && !MouseDown, "Pointer available for display checks");
                            var screens = DisplayArea.FindAll();
                            var targetsByDisplay = new List<Point>();
                            var expectedEdges = new Dictionary<Point, bool>();
                            var suppressed = new List<Point>();
                            for (int n = 0; n < screens.Count; n++)
                            {
                                var edgeTop = top;
                                if (page.HasDisplayLayouts)
                                {
                                    var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(screens[n].DisplayId);
                                    var context = await Task.Run(() => WindowsDisplayProvider.WindowDisplayContext.ReadMonitor(monitor));
                                    var key = await Task.Run(() => WindowsDisplayProvider.DisplayScaleIdentity.Resolve(context.DevicePaths));
                                    if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("Missing physical monitor identity");
                                    edgeTop = page.DockEdgeForDisplay(key);
                                }
                                var bounds = screens[n].OuterBounds;
                                var area = screens[n].WorkArea;
                                var middle = area.X + area.Width / 2;
                                suppressed.Add(new(middle, edgeTop ? bounds.Y + bounds.Height - 1 : bounds.Y));
                                if (page.DesktopPrimaryOnly && screens[n].DisplayId != DisplayArea.Primary.DisplayId)
                                {
                                    suppressed.Add(new(middle, edgeTop ? bounds.Y : bounds.Y + bounds.Height - 1));
                                    continue;
                                }
                                using var probe = new DesktopDockEdge(0, bounds, edgeTop);
                                if (!probe.Available(probe.UsableArea(area))) continue;
                                var neighbors = new List<DesktopDockLayout.Screen>();
                                for (int j = 0; j < screens.Count; j++)
                                {
                                    if (j == n) continue;
                                    var r = screens[j].OuterBounds;
                                    neighbors.Add(new(r.X, r.Y, r.Width, r.Height));
                                }
                                var spans = DesktopDockLayout.ExposedEdges(new(bounds.X, bounds.Y, bounds.Width, bounds.Height),
                                    neighbors.ToArray(), edgeTop, area.X, area.Width);
                                void AddPoint(Point p) { targetsByDisplay.Add(p); expectedEdges.Add(p, edgeTop); }
                                var end = edgeTop ? bounds.Y : bounds.Y + bounds.Height - 1;
                                if (spans.Length == 0)
                                    AddPoint(new(area.X + area.Width / 2, end + (edgeTop ? 3 : -3)));
                                foreach (var span in spans)
                                {
                                    AddPoint(new(span.Start + Math.Min(span.Width / 2, 58), end));
                                    if (span.Width > 580) AddPoint(new(span.Start + span.Width - 58, end));
                                }
                            }
                            Check(targetsByDisplay.Count >= 2, "Found usable physical display edges");
                            try
                            {
                                var last = previous;
                                void Move(Point destination)
                                {
                                    if (GetForegroundWindow() != bench.Handle || MouseDown || GetCursorPos(out var actual) == 0)
                                        throw new InvalidOperationException("Lost the guarded test foreground or pointer");
                                    if (Math.Abs(actual.X - last.X) > 2 || Math.Abs(actual.Y - last.Y) > 2)
                                        throw new InvalidOperationException($"Pointer moved from {last.X},{last.Y} to {actual.X},{actual.Y}");
                                    NativeContextProbeInput.MoveOnDockBench(destination);
                                    last = destination;
                                }
                                Move(new(previous.X, work.Y + work.Height / 2));
                                await Task.Delay(400);
                                var resting = desktopDock!;
                                int baseline = resting.Samples;
                                await Task.Delay(420);
                                Check(resting == desktopDock && !resting.TimerActive && baseline == resting.Samples,
                                    "A final movement check leaves no hidden timer or polling");
                                if (Environment.GetCommandLineArgs().Contains("--desktop-dock-seam"))
                                {
                                    // Start on the lower monitor and arrive inside the UPPER
                                    // monitor's bottom band in one move, before it has a peer.
                                    var seam = targetsByDisplay.Single(p => !expectedEdges[p] &&
                                        DisplayArea.GetFromPoint(new(p.X, p.Y), DisplayAreaFallback.Nearest)?.DisplayId !=
                                        DisplayArea.GetFromPoint(new(p.X, p.Y + 5), DisplayAreaFallback.Nearest)?.DisplayId);
                                    var below = new Point(seam.X, seam.Y + 180);
                                    var above = new Point(seam.X, seam.Y - 180);
                                    Move(below);
                                    await Task.Delay(250);
                                    var clock = Stopwatch.StartNew();
                                    Move(seam);
                                    await Task.Delay(155);
                                    Check(desktopDock?.Visible != true, "First arrival does not reveal immediately");
                                    await Until(() => desktopDock is { Ready: true } peer &&
                                        peer.Bounds.Y < seam.Y && peer.Bounds.Y + peer.Bounds.Height > seam.Y - peer.Clearance,
                                        "first shared edge dwell");
                                    Check(clock.ElapsedMilliseconds >= 400,
                                        $"First dwell on upper bottom edge at {seam.X},{seam.Y} reached ready in {clock.ElapsedMilliseconds} ms");
                                    Move(above);
                                    await Until(() => desktopDock?.Visible == false, "leave the upper edge");
                                    Move(seam);
                                    await Task.Delay(60);
                                    Move(below);
                                    await Task.Delay(750);
                                    Check(desktopDock is { Visible: false } && GetCursorPos(out var parked) != 0 &&
                                        Math.Abs(parked.Y - below.Y) <= 2, "Crossing down leaves the pointer free and the dock hidden");
                                    Move(seam);
                                    await Task.Delay(60);
                                    Move(above);
                                    await Task.Delay(750);
                                    Check(desktopDock is { Visible: false } && GetCursorPos(out parked) != 0 &&
                                        Math.Abs(parked.Y - above.Y) <= 2, "Crossing up leaves the pointer free and the dock hidden");
                                    return;
                                }
                                foreach (var rejected in suppressed)
                                {
                                    Move(rejected);
                                    await Task.Delay(850);
                                    Check(desktopDock is { Visible:false },
                                        $"Noneligible edge {rejected.X},{rejected.Y} stays hidden");
                                }
                                var collisions = new List<string>();
                                foreach (var point in targetsByDisplay)
                                {
                                    var edgeTop = expectedEdges[point];
                                    // Keep the single-jump probe available separately. Windows
                                    // can omit the only OBJID_CURSOR notification on a warp.
                                    if (Environment.GetCommandLineArgs().Contains("--desktop-dock-pointer"))
                                    {
                                        foreach (int insetPx in new[] { 140, 70, 24, 12 })
                                        {
                                            Move(new(point.X, point.Y + (edgeTop ? insetPx : -insetPx)));
                                            await Task.Delay(22);
                                        }
                                    }
                                    Move(point);
                                    await Until(() => desktopDock is { Ready:true } peer && peer.Bounds.X <= point.X &&
                                        peer.Bounds.X + peer.Bounds.Width > point.X &&
                                        Math.Abs((edgeTop ? peer.Bounds.Y - peer.Clearance : peer.Bounds.Y + peer.Bounds.Height - 1 + peer.Clearance) - point.Y) <= 4, $"reveal at {point.X},{point.Y}");
                                    var revealed = desktopDock!;
                                    bool dockHit = GetAncestor(WindowFromPoint(point), 2) == revealed.Handle;
                                    Check(GetForegroundWindow() == bench.Handle && dockHit == (revealed.Clearance == 0),
                                        $"Reveal at {point.X},{point.Y} respects {revealed.Clearance}px clearance and foreground");
                                    if (revealed.Clearance > 0)
                                    {
                                        Move(new(point.X, point.Y + (edgeTop ? 1 : -1) * revealed.Clearance / 2));
                                        await Task.Delay(410);
                                        Check(revealed.Ready, "Crossing taskbar retains revealed dock beyond leave grace");
                                    }
                                    var inside = new Point(revealed.Bounds.X + revealed.Bounds.Width / 2,
                                        revealed.Bounds.Y + revealed.Bounds.Height / 2);
                                    Move(inside);
                                    await Task.Delay(380);
                                    var hit = GetAncestor(WindowFromPoint(inside), 2);
                                    if (revealed.Visible && hit != revealed.Handle &&
                                        NativeContextProbeInput.DockHitProcess(hit) is uint pid && pid != 0 && pid != Environment.ProcessId)
                                        collisions.Add($"External window pid {pid} at {inside.X},{inside.Y}");
                                    else
                                        Check(revealed.Visible && hit == revealed.Handle,
                                            $"Inside {inside.X},{inside.Y} visible={revealed.Visible} ownership={hit == revealed.Handle}");
                                    // Cross monitors directly on the next iteration, from this open dock.
                                    if (point != targetsByDisplay[^1] &&
                                        Math.Abs(point.Y - targetsByDisplay[targetsByDisplay.IndexOf(point) + 1].Y) < 8)
                                    {
                                        Move(new(inside.X, point.Y + (edgeTop ? 3 : -3) * revealed.Bounds.Height));
                                        await Until(() => !revealed.Visible, "pointer leave");
                                    }
                                }
                                Check(collisions.Count == 0, collisions.Count == 0 ? "All dock targets clear" : string.Join(", ", collisions));
                            }
                            finally { NativeContextProbeInput.RestoreDockPointer(previous); }
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        if (Environment.GetCommandLineArgs().Contains("--desktop-dock-dismiss"))
                        {
                            if (GetCursorPos(out var originalPoint) == 0 || MouseDown) throw new InvalidOperationException("Pointer unavailable");
                            try
                            {
                                foreach (var menu in new[]{false, true})
                                {
                                    await Until(() => GetForegroundWindow() == bench.Handle, "outside foreground before reveal");
                                    NativeContextProbeInput.MoveOnDockBench(new(screen.X + 100, screen.Y + 270));
                                    await Task.Delay(180);
                                    // A completed panel can invalidate the strip on hide.
                                    await Until(() => desktopDock?.Listening == true, "passive dock listening");
                                    dock = desktopDock!;
                                    NativeContextProbeInput.MoveOnDockBench(new(dock.TestDwellX, top ? screen.Y : screen.Y + screen.Height - 1));
                                    await Until(() => desktopDock?.Ready == true, "passive pointer reveal");
                                    dock = desktopDock!;
                                    Check(GetForegroundWindow() == bench.Handle, "Pointer reveal leaves the other window in front");
                                    var target = menu ? dock.Strip.Buttons.First() : dock.Strip.PanelForTest("mixer.levels")!;
                                    await NativeContextProbeInput.ClickWindowElementAsync(dock.Handle, target, right:menu);
                                    await Until(() => dock.Strip.HasPopup && (menu ? dock.Strip.GroupPresenterForTest?.IsLoaded == true :
                                        page.TestPanelReady && page.TestMixerPresenter?.IsLoaded == true), "mouse popup");
                                    Check(GetForegroundWindow() == dock.Handle, "Explicit popup takes foreground");
                                    await Task.Delay(360);
                                    Check(dock.Strip.HasPopup, "Pointer movement alone leaves the popup open");
                                    if (!menu)
                                    {
                                        await NativeContextProbeInput.ClickWindowElementAsync(dock.Handle, target);
                                        await Task.Delay(300);
                                        await Until(() => !dock.Strip.HasPopup && page.TestPanelReleased, "Second press closes and releases the same shortcut");
                                        Check(target.IsHitTestVisible && target.IsEnabled, "Released shortcut is available again");
                                        if (!dock.Ready)
                                        {
                                            bench.Activate();
                                            await Until(() => GetForegroundWindow() == bench.Handle, "restore test app");
                                            NativeContextProbeInput.MoveOnDockBench(new(screen.X + 100, screen.Y + 270));
                                            await Task.Delay(200);
                                            NativeContextProbeInput.MoveOnDockBench(new(desktopDock!.TestDwellX, top ? screen.Y : screen.Y + screen.Height - 1));
                                            await Until(() => desktopDock?.Ready == true, "reveal after toggle");
                                            dock = desktopDock!;
                                            target = dock.Strip.PanelForTest("mixer.levels")!;
                                        }
                                        await NativeContextProbeInput.ClickWindowElementAsync(dock.Handle, target);
                                        await Until(() => dock.Strip.HasPopup && page.TestPanelReady, "reopen after toggle");
                                        Check(GetForegroundWindow() == dock.Handle, "Reopened popup owns foreground");
                                    }
                                    var before = outsideClicks;
                                    if (Environment.GetCommandLineArgs().Contains("--desktop-dock-external"))
                                    {
                                        File.WriteAllText(path+".external", "ready");
                                        await Until(() => !dock.Strip.HasPopup && !dock.Visible && page.TestPanelReleased, "external application click");
                                        Check(GetForegroundWindow() != dock.Handle && !AppWindow.IsVisible, "Outside application retains foreground");
                                        break;
                                    }
                                    await NativeContextProbeInput.ClickWindowElementAsync(bench.Handle, outsideButton);
                                    await Until(() => !dock.Strip.HasPopup && !dock.Visible && page.TestPanelReleased, "outside dismissal");
                                    Check(outsideClicks == before+1 && GetForegroundWindow() == bench.Handle && !AppWindow.IsVisible,
                                        (menu ? "Menu" : "Panel") + " releases on one outside click and the other window receives it exactly once");
                                }
                            }
                            finally { NativeContextProbeInput.RestoreDockPointer(originalPoint); }
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        dock.OpenKeyboardForTest();
                        await Until(() => dock.KeyboardReady, "focus on command fixture");
                        if (discordRun)
                        {
                            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-discord-toggle"))
                            {
                                var mic = dock.Strip.ActionForTest("mute")!;
                                var headphones = dock.Strip.ActionForTest("deafen")!;
                                async Task VerifyVoice(bool muted, bool deafened, string screenshot)
                                {
                                    await Until(() => mic.IsEnabled && headphones.IsEnabled &&
                                        (mic.Content as WidgetPackageIconView)?.PreparedAssetForTest == (muted ? "discord.muted" : "discord.microphone") &&
                                        (headphones.Content as WidgetPackageIconView)?.PreparedAssetForTest == (deafened ? "discord.deafened" : "discord.voice"),
                                        "voice icons " + screenshot);
                                    Check(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(mic) == (muted ? "Unmute" : "Mute") &&
                                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(headphones) == (deafened ? "Undeafen" : "Deafen"),
                                        "Action labels and state icons agree " + screenshot);
                                    await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, screenshot);
                                }
                                async Task ToggleVoice(Button button) => await NativeContextProbeInput.LeftClickAsync(button,
                                    new(button.ActualWidth/2,button.ActualHeight/2));
                                await VerifyVoice(true, true, "both");
                                await ToggleVoice(headphones);
                                await VerifyVoice(true, false, "muted");
                                await ToggleVoice(mic);
                                await VerifyVoice(false, false, "clear");
                                await ToggleVoice(headphones);
                                await VerifyVoice(false, true, "deafened");
                                await ToggleVoice(mic);
                                await VerifyVoice(true, true, "restored");
                            }
                            await Task.Delay(300);
                            await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, "controls");
                            var voiceSlot = dock.Strip.Layout.Slots.Single(s => s.Id == "widgetrail.tests.discord-ui");
                            Check(voiceSlot is { Actions:true, Panels:2 } && dock.Strip.ShortcutsForTest.Length == 2 &&
                                dock.Strip.Buttons.Count == dock.Strip.Tiles.Count, "Voice transport and both panels share one tile");
                            foreach (var (index, layout) in new[] { (1, "discord.people"), (0, "discord.call"), (1, "discord.people") })
                            {
                                var shortcut = dock.Strip.ShortcutsForTest[index];
                                Check(shortcut.IsEnabled && shortcut.Focus(FocusState.Keyboard), layout + " available");
                                Press(0x0D, dock.Handle);
                                await Until(() => page.TestPanelReady && page.TestMixerPresenter?.IsLoaded == true &&
                                    dock.Strip.FlyoutForTest?.IsLoaded == true, layout);
                                await Task.Delay(300);
                                var popup = dock.Strip.FlyoutForTest!;
                                Check(page.OpenMixerLayout == layout && page.TestMixerPresenter!.IsHitTestVisible == (index == 0),
                                    layout + " retains selection and interaction");
                                readings[layout] = new { popup.ActualWidth, popup.ActualHeight };
                                await OverlayShellPage.CaptureDesktopDockAsync((FrameworkElement)popup.Content, path, layout);
                                Check(popup.ActualWidth < 430 && popup.ActualHeight <= 630, layout + " uses dock constraints");
                                var shell = (DesktopAcrylicSurface)popup.Content;
                                var stack = (StackPanel)shell.Child;
                                Check(stack.Children.OfType<TextBlock>().All(t => t.Visibility == Visibility.Collapsed) &&
                                    dock.Strip.ThemedFlyoutForTest, layout + " has one authored heading on host material");
                                var scroll = stack.Children.OfType<ScrollViewer>().Single();
                                if (scroll.ScrollableHeight > 0)
                                {
                                    scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                                    await Until(() => scroll.VerticalOffset >= scroll.ScrollableHeight - 1, "last participant");
                                    Check(scroll.VerticalOffset > 0, layout + " reaches the bottom");
                                }
                                if (index == 0)
                                {
                                    var voice = page.TestMixerPresenter!;
                                    var mute = (Button)voice.DiscordMuteForTest!;
                                    var before = voice.DiscordMutedForTest;
                                    var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(mute);
                                    ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                                        Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                                    await Until(() => voice.DiscordMutedForTest == !before, "confirmed voice command");
                                    Check(page.TestPanelReady && page.OpenMixerLayout == layout, "Mute keeps this selection open");
                                }
                                dock.Strip.ClosePanelForTest();
                                await Until(() => !dock.Strip.HasPopup && !page.TestPanelReady, "close " + layout);
                            }
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        if (contextRun)
                        {
                            await Task.Delay(240);
                            await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, "controls");
                            var shortcuts = dock.Strip.ShortcutsForTest;
                            Check(shortcuts.Length == 2, "Both declared fixture panels available");
                            var passive = shortcuts[1];
                            Check(passive.IsEnabled && passive.Focus(FocusState.Keyboard), "Participant panel available");
                            Press(0x0D, dock.Handle);
                            await Until(() => page.TestPanelReady && page.TestMixerPresenter?.IsLoaded == true, "passive view");
                            Check(!page.TestMixerPresenter!.IsHitTestVisible, "Passive panel grants no input");
                            dock.Strip.ClosePanelForTest();
                            await Until(() => !dock.Strip.HasPopup && !page.TestPanelReady, "close participant panel");
                            var extra = shortcuts[0];
                            Check(extra.IsEnabled && extra.Focus(FocusState.Keyboard), "Contextual panel is available");
                            Press(0x0D, dock.Handle);
                            await Until(() => page.TestPanelReady && page.TestMixerPresenter?.TestVolume?.IsLoaded == true,
                                "fixture volume");
                            await Until(() => page.TestMixerPresenter!.ActualWidth >= 640, "wide layout");
                            readings["panelWidth"] = page.TestMixerPresenter!.ActualWidth;
                            Check(dock.Strip.ThemedFlyoutForTest, "Wide panel uses the current theme without a launch footer");
                            readings["panelMotion"] = dock.Strip.TestPanelAnimating;
                            await Until(() => !dock.Strip.TestPanelAnimating, "panel entrance settled");
                            File.WriteAllText(path + ".panel", "ready");
                            await Task.Delay(850);
                            var slider = page.TestMixerPresenter!.TestVolume!;
                            slider.Value = 55;
                            await Until(() => page.FixtureVolumeApplied, "scoped volume command");
                            Check(!AppWindow.IsVisible, "Slider command reaches only its panel while the overlay stays closed");
                            page.SetFixtureActivity(false);
                            await Task.Delay(300);
                            Check(extra.IsEnabled && page.TestPanelReady && dock.Strip.HasPopup, "Pause preserves the selected panel");
                            slider.Value = 60;
                            await Until(() => !extra.IsEnabled && page.FixturePanelReleased, "disable expired control");
                            Check(dock.Strip.ShortcutsForTest.Contains(extra) && dock.Strip.HasPopup, "Widget withdrawal preserves geometry and revokes selection");
                            slider.Value = 70;
                            await Task.Delay(360);
                            Check(page.FixtureWithdrawalApplied, "Expired slider cannot issue another action");
                            dock.Strip.ClosePanelForTest();
                            await Until(() => !dock.Strip.HasPopup, "close inactive panel");
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        if (layoutRun)
                        {
                            await Until(() => dock.Strip.Tiles.Count >= 5, "widget catalog loaded");
                            var row = dock.Strip;
                            await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, "layout");
                            var slots = row.Layout.Slots;
                            Check(row.Tiles.Select(t => t.Descriptor?.Id).SequenceEqual(page.SharedRailIds),
                                "Desktop widgets, groups and order match the overlay");
                            Check(row.Layout.Dividers.Length == page.SharedRailDividerCount,
                                "One column divider per shared boundary");
                            Check(slots.Zip(slots.Skip(1)).All(pair =>
                                pair.Second.Column == pair.First.Column ||
                                Math.Abs(pair.Second.X - pair.First.X - pair.First.Width - page.SharedRailGap) < .01),
                                "Spacing never stretches to monitor width");
                            Check(Math.Abs(row.Width - slots[^1].X - slots[^1].Width - page.SharedRailGap * .5 - 24) < .5,
                                "Surface hugs the final icon");
                            readings["columns"] = slots[^1].Column + 1;
                            readings["width"] = row.Width;
                            readings["height"] = row.Height;
                            readings["widgets"] = row.Tiles.Count;
                            readings["dividers"] = row.Layout.Dividers.Length;
                            Check(row.Buttons.All(b => b.ActualWidth > 0 && b.ActualHeight > 0),
                                "Every tile has a non-empty hit target");
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        if (cardFixtures != null)
                        {
                            await Until(() => dock.Strip.Tiles.All(t => t.HasLiveFragment), "mounted card presentations");
                            Check(dock.Strip.Height == 144, "Tallest active widget sets dock height");
                            await Task.Delay(400);
                        }
                        await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, "actions");
                        if (panelRun)
                        {
                            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-compact"))
                            {
                                var split = dock.Strip.Layout.Slots.Single(s => s.Id == DockPanelIds.Mixer);
                                var arrow = dock.Strip.ShortcutsForTest.Single();
                                Check(split.Split && split.Panels == 2 && arrow.ActualWidth >= 36,
                                    "Short dock keeps the mixer body and one separate arrow");
                                await NativeContextProbeInput.LeftClickAsync(arrow, new(arrow.ActualWidth/2, arrow.ActualHeight/2));
                                await Until(() => dock.Strip.PanelMenuForTest("mixer.output")?.IsLoaded == true, "compact menu");
                                Check(dock.Strip.PanelMenuForTest("mixer.levels") != null, "Both choices are present");
                                Check(dock.Strip.PanelMenuForTest("mixer.output")!.Focus(FocusState.Keyboard), "Focus the second choice");
                                Press(0x0D, dock.Handle);
                                await Until(() => page.OpenMixerLayout == "mixer.output" && page.TestPanelReady, "compact selection");
                                Check(!AppWindow.IsVisible, "The second choice opens its own panel without the overlay");
                                dock.Strip.ClosePanelForTest();
                                await Until(() => page.TestPanelReleased && !dock.Strip.HasPopup, "release compact panel");
                                await page.DisableDesktopDockAsync();
                                return;
                            }
                            var grouped = Environment.GetCommandLineArgs().Contains("--desktop-dock-group");
                            if (grouped)
                            {
                                var groupIndex = Array.FindIndex(dock.Strip.Layout.Slots, s => s.Id is DockPanelIds.Mixer or DockPanelIds.Network or "controller-mapper" or "marketplace");
                                Check(groupIndex >= 0 && dock.Strip.Layout.Slots[groupIndex+1].Id == "member:" + DockPanelIds.Mixer,
                                    "One branded Mixer card sits beside its group");
                                Check(page.TestMappingPreview(), "A return profile never creates a desktop companion or stale width during handoff");
                                Check(page.TestDesktopCompanions(), "A live sibling joins and leaves without changing the group or duplicating Mixer");
                            }
                            var button = grouped ? dock.Strip.Buttons[Array.FindIndex(dock.Strip.Layout.Slots,
                                s => s.Id is DockPanelIds.Mixer or DockPanelIds.Network or "controller-mapper" or "marketplace")] :
                                dock.Strip.PanelForTest("mixer.levels") ?? throw new InvalidOperationException("Missing mixer controls");
                            await NativeContextProbeInput.LeftClickAsync(button, new(button.ActualWidth / 2, button.ActualHeight / 2));
                            if (grouped)
                            {
                                await Until(() => dock.Strip.PanelMenuForTest("mixer.levels")?.IsLoaded == true, "group menu");
                                var row = dock.Strip.PanelMenuForTest("mixer.levels")!;
                                await Task.Delay(230);
                                var menu = dock.Strip.GroupPresenterForTest!;
                                readings["menuHeight"] = menu.ActualHeight;
                                Check(menu.ActualHeight >= 6 * row.ActualHeight, "Four members and two mixer entries fit without scrolling");
                                await OverlayShellPage.CaptureDesktopDockAsync(menu, path, "group");
                                NativeContextProbeInput.Escape();
                                await Until(() => !dock.Strip.HasPopup, "dismiss picker");
                                await Task.Delay(180);
                                var passes = dock.Strip.PopupTheme.MenuPasses;
                                await NativeContextProbeInput.RightClickAsync(button);
                                await Until(() => dock.Strip.MemberBranchForTest(DockPanelIds.Network)?.IsLoaded == true, "tiered desktop commands");
                                await Task.Delay(220);
                                var network = dock.Strip.MemberBranchForTest(DockPanelIds.Network)!;
                                var mixerBranch = dock.Strip.MemberBranchForTest(DockPanelIds.Mixer)!;
                                Point Center(FrameworkElement entry)
                                {
                                    var point = entry.TransformToVisual(null).TransformPoint(new(entry.ActualWidth / 2, entry.ActualHeight / 2));
                                    var scale = entry.XamlRoot.RasterizationScale;
                                    return new(dock.Bounds.X + (int)Math.Round(point.X * scale),
                                        dock.Bounds.Y + (int)Math.Round(point.Y * scale));
                                }
                                if (GetCursorPos(out var beforeHover) == 0) throw new InvalidOperationException("Pointer unavailable");
                                try
                                {
                                    foreach (var id in new[] { "marketplace", "controller-mapper" })
                                    {
                                        var branch = dock.Strip.MemberBranchForTest(id) ??
                                            throw new InvalidOperationException("Missing desktop member " + id);
                                        NativeContextProbeInput.MoveOnDockBench(Center(branch));
                                        await Until(() => branch.Items[0].IsLoaded, "hover " + id);
                                        Check(branch.IsLoaded && Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(branch.Items[0])
                                            == "DesktopDock.Open." + id, "Open targets " + id);
                                    }
                                    NativeContextProbeInput.MoveOnDockBench(Center(network));
                                    await Until(() => network.Items[0].IsLoaded, "hover Network branch");
                                    Check(network.IsLoaded && network.Items.OfType<MenuFlyoutItem>().All(i => !Equals(i.Tag, "mixer.levels")) &&
                                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(network.Items[0]) == "DesktopDock.Open." + DockPanelIds.Network,
                                        "Network options target only Network with parent still open");
                                    NativeContextProbeInput.MoveOnDockBench(Center(mixerBranch));
                                    row = mixerBranch.Items.OfType<MenuFlyoutItem>().Single(i => Equals(i.Tag, "mixer.levels"));
                                    await Until(() => row.IsLoaded && !network.Items[0].IsLoaded, "hover Mixer branch");
                                    await Task.Delay(250);
                                    Check(dock.Strip.PopupTheme.MenuPasses == passes + 1 && !AppWindow.IsVisible,
                                        "Visiting four desktop branches themes once and leaves the overlay hidden");
                                    var point = Center(row);
                                    await NativeContextProbeInput.ClickWindowElementAsync(GetAncestor(WindowFromPoint(point), 2), row,
                                        screenPoint: new(point.X, point.Y));
                                }
                                finally { NativeContextProbeInput.RestoreDockPointer(beforeHover); }
                                Check(!AppWindow.IsVisible, "Group menu routes panel choice without opening the overlay");
                            }
                            await Until(() => dock.Strip.FlyoutForTest is { IsLoaded: true }, "mixer placement");
                            await Until(() => page.TestPanelReady, "mixer selection");
                            await Task.Delay(480);
                            Check(dock.Strip.ThemedFlyoutForTest, "Panel surface and heading match the theme without a footer");
                            var panelFrame = (DesktopAcrylicSurface)dock.Strip.FlyoutForTest!.Content;
                            var edgeColor = ((SolidColorBrush)panelFrame.Paint.BorderBrush).Color;
                            readings["panelBorder"] = edgeColor.ToString();
                            if (page.Appearance.ThemeId == "widgetrail.builtin.arcade-rush" && !page.TestDockPalette.HighContrast)
                                Check(edgeColor == Windows.UI.Color.FromArgb(36, 255, 226, 245),
                                    "Arcade Rush flyout inherits its warm panel border at 14% opacity");
                            // The popup root is a separate HWND. RenderTargetBitmap
                            // can capture its content but returns zero pixels on
                            // the native FlyoutPresenter. Verify chrome above.
                            await OverlayShellPage.CaptureDesktopDockAsync((FrameworkElement)dock.Strip.FlyoutForTest!.Content, path, "mixer");
                            Check(page.TestPanelReady && !AppWindow.IsVisible, "Dock mixer owns an independent selection with no overlay");
                            if (page.TestMixerPresenter is { } mixer && mixer.FirstDesktopSelect is { } select)
                            {
                                select.ExpandRequested?.Invoke();
                                await Until(() => mixer.DesktopSelectMenu?.ActualHeight > 0, "nested output menu");
                                await Task.Delay(280);
                                var devices = mixer.DesktopSelectMenu!;
                                readings["devicesHeight"] = devices.ActualHeight;
                                readings["deviceCount"] = devices.Items.Count;
                                Check(devices.Items.Count <= 2 || devices.ActualHeight > 2.5 * ((Control)devices.Items[0]).ActualHeight,
                                    "Nested device menu uses monitor height");
                                await OverlayShellPage.CaptureDesktopDockAsync(devices, path, "devices");
                                select.CollapseRequested?.Invoke();
                                await Task.Delay(220);
                                Check(page.TestPanelReady && dock.Strip.HasPopup, "Nested menu dismissal keeps mixer open");
                            }
                            var worker = page.MixerWorkerForTest;
                            dock.Strip.ClosePanelForTest();
                            await Until(() => page.TestPanelReleased && !dock.Strip.HasPopup, "release temporary selection");
                            Check(dock.Strip.ThemeReleasedForTest, "Dismissing the panel releases selection and theme demand");
                            if (grouped)
                            {
                                var extras = dock.Strip.ShortcutsForTest;
                                Check(extras.Length == 2 && dock.Strip.Layout.Dividers.Length == page.SharedRailDividerCount,
                                    "Two integrated controls keep only the configured dividers");
                                await page.TestPinMixerAsync(true);
                                await Until(() => !extras[0].IsEnabled && extras[1].IsEnabled, "disable only the pinned layout");
                                Check(dock.Strip.PanelHintForTest(0)?.Contains("Already pinned") == true, "Disabled shortcut explains the conflict");
                                await NativeContextProbeInput.LeftClickAsync(button, new(button.ActualWidth / 2, button.ActualHeight / 2));
                                await Until(() => dock.Strip.PanelMenuForTest("mixer.output")?.IsLoaded == true, "independent layout stays available");
                                Check(dock.Strip.PanelMenuForTest("mixer.levels") == null, "Pinned layout omitted from menu");
                                dock.Strip.ClosePanelForTest();
                                await Until(() => !dock.Strip.HasPopup, "dismiss filtered menu");
                                await page.TestPinMixerAsync(false);
                                await Until(() => extras[0].IsEnabled && page.TestPanelReleased, "unpin restores shortcut");
                                if (Environment.GetCommandLineArgs().Contains("--desktop-dock-click-through"))
                                {
                                    async Task ClickOnce(Button control) => await NativeContextProbeInput.LeftClickAsync(control,
                                        new(control.ActualWidth / 2, control.ActualHeight / 2));
                                    var reopen = new List<Dictionary<string, double>>();
                                    readings["mixerReopenMs"] = reopen;
                                    for (var attempt = 0; attempt < 6; attempt++)
                                    {
                                        var sample = new Dictionary<string, double>();
                                        reopen.Add(sample);
                                        var clock = new Stopwatch();
                                        page.TrackPanelStage = stage =>
                                        {
                                            if (stage == "request") clock.Restart();
                                            sample.TryAdd(stage, clock.Elapsed.TotalMilliseconds);
                                            if (stage == "applied" && page.TestMixerPresenter is { } presenter)
                                                presenter.Loaded += (_, _) => sample.TryAdd("loaded", clock.Elapsed.TotalMilliseconds);
                                        };
                                        await ClickOnce(extras[0]);
                                        await Until(() => page.OpenMixerLayout == "mixer.levels" && page.TestMixerPresenter?.TestVolume?.IsLoaded == true,
                                            "open mixer repeatedly");
                                        page.TrackPanelStage = null;
                                        sample["reservedHeight"] = dock.Strip.TestReservedHeight;
                                        sample["bodyHeight"] = page.TestMixerPresenter!.ActualHeight;
                                        if (attempt > 0 && reopen[attempt - 1]["bodyHeight"] > 181)
                                            Check(dock.Strip.TestReservedHeight > 180, "Reopening reserves measured height without old controls");
                                        Check(worker == page.MixerWorkerForTest && sample.ContainsKey("applied"), "Reopen uses current mixer worker");
                                        if (attempt == 5) break;
                                        await Task.Delay(190);
                                        dock.Strip.ClosePanelForTest();
                                        await Until(() => page.TestPanelReleased && !dock.Strip.HasPopup, "release mixer before reopen");
                                        await Task.Delay(240);
                                    }
                                    await Task.Delay(250);
                                    await ClickOnce(extras[1]);
                                    await Until(() => page.OpenMixerLayout == "mixer.output", "one click switches panels");
                                    await Task.Delay(250);
                                    await ClickOnce(button);
                                    await Until(() => page.TestPanelReleased && dock.Strip.PanelMenuForTest("mixer.levels")?.IsLoaded == true,
                                        "one click opens the group and releases the panel");
                                    await Task.Delay(250);
                                    await ClickOnce(extras[0]);
                                    await Until(() => page.OpenMixerLayout == "mixer.levels", "one click switches from group to panel");
                                    Check(!AppWindow.IsVisible && page.MixerWorkerForTest == worker, "One click changes dock targets without opening the overlay");
                                    dock.Strip.ClosePanelForTest();
                                    await Until(() => page.TestPanelReleased && !dock.Strip.HasPopup, "release switched panel");
                                }
                                foreach (var (extra, layout) in extras.Zip(new[] { "mixer.levels", "mixer.output" }))
                                {
                                    Check(extra.Focus(FocusState.Keyboard), "Extra control can receive focus");
                                    await Task.Delay(140);
                                    Press(0x0D, dock.Handle);
                                    await Until(() => page.TestPanelReady && dock.Strip.FlyoutForTest?.IsLoaded == true, layout);
                                    Check(page.OpenMixerLayout == layout && worker != null && page.MixerWorkerForTest == worker &&
                                        !AppWindow.IsVisible, $"{layout} uses the same worker with its own selection");
                                    await Task.Delay(220);
                                    await OverlayShellPage.CaptureDesktopDockAsync((FrameworkElement)dock.Strip.FlyoutForTest!.Content, path, layout);
                                    dock.Strip.ClosePanelForTest();
                                    await Until(() => page.TestPanelReleased && !dock.Strip.HasPopup, "release " + layout);
                                }
                            }
                            await page.DisableDesktopDockAsync();
                            return;
                        }
                        var command = dock.Strip.ActionForTest("mark") ?? throw new InvalidOperationException("Missing mark button");
                        if (cardFixtures != null && GetCursorPos(out var oldPoint) != 0 && !MouseDown)
                        {
                            var rect = dock.Bounds;
                            File.WriteAllText(path + ".ready", JsonSerializer.Serialize(new { rect.X, rect.Y, rect.Width, rect.Height }));
                            try
                            {
                                await Task.Delay(250);
                                foreach (var key in new[] { "reject", "mark", "warm", "reject", "warm", "mark" })
                                {
                                    var control = dock.Strip.ActionForTest(key)!;
                                    var pt = control.TransformToVisual(null).TransformPoint(new(control.ActualWidth / 2, control.ActualHeight / 2));
                                    var dest = new Point(rect.X + (int)(pt.X * control.XamlRoot.RasterizationScale),
                                        rect.Y + (int)(pt.Y * control.XamlRoot.RasterizationScale));
                                    if (MouseDown || GetForegroundWindow() != dock.Handle || GetAncestor(WindowFromPoint(dest), 2) != dock.Handle)
                                        throw new InvalidOperationException("Hover probe lost dock");
                                    NativeContextProbeInput.MoveOnDockBench(dest);
                                    await Task.Delay(200);
                                }
                                Check(command.IsPointerOver, "Pointer sweep finishes over the intended command");
                            }
                            finally { NativeContextProbeInput.RestoreDockPointer(oldPoint); }
                        }
                        await NativeContextProbeInput.LeftClickAsync(command, new(command.ActualWidth / 2, command.ActualHeight / 2));
                        var bar = dock.Strip.BarForTest("mark");
                        await Until(() => bar.ShowingProgress, "delayed action progress");
                        Check(command.IsLoaded && command.ActualWidth > 0, "Pending action preserves its layout");
                        await Until(() => page.FixtureMarked(1) && bar.Completed >= bar.Started, "mark receipt");
                        await Task.Delay(450);
                        Check(page.FixtureMarked(1) && dock.Visible && !AppWindow.IsVisible,
                            "Subcontrol invokes one background command without opening the overlay");
                        readings["delayedDispatchMs"] = Stopwatch.GetElapsedTime(bar.Started, page.FixtureEntered).TotalMilliseconds;
                        readings["delayedTotalMs"] = Stopwatch.GetElapsedTime(bar.Started, bar.Completed).TotalMilliseconds;
                        var times = new List<double>();
                        var totals = new List<double>();
                        for (int i = 0; i < 5; i++)
                        {
                            var warm = dock.Strip.ActionForTest("warm") ?? throw new InvalidOperationException("Missing warm action");
                            var before = bar.Started;
                            await NativeContextProbeInput.LeftClickAsync(warm, new(warm.ActualWidth / 2, warm.ActualHeight / 2));
                            await Until(() => bar.Started > before && page.FixtureEntered >= bar.Started && bar.Completed >= bar.Started, "worker timing");
                            times.Add(Stopwatch.GetElapsedTime(bar.Started, page.FixtureEntered).TotalMilliseconds);
                            totals.Add(Stopwatch.GetElapsedTime(bar.Started, bar.Completed).TotalMilliseconds);
                        }
                        readings["dispatchMs"] = times;
                        readings["roundTripMs"] = totals;
                        Check(!bar.ShowingProgress && !AppWindow.IsVisible, "Warm worker actions finish in place");
                        var reject = dock.Strip.ActionForTest("reject")!;
                        await NativeContextProbeInput.LeftClickAsync(reject, new(reject.ActualWidth / 2, reject.ActualHeight / 2));
                        await Until(() => dock.Strip.ReceiptForTest == "The fixture player disconnected.", "action rejection");
                        await Until(() => dock.Strip.ReceiptForTest == null, "action recovery");
                        Check(!bar.ShowingProgress && reject.IsLoaded, "Rejection restores the control row");
                        await page.DisableDesktopDockAsync();
                        return;
                    }
                    var transferRun = Environment.GetCommandLineArgs().Contains("--desktop-dock-transfer");
                    var bundled = Environment.GetCommandLineArgs().Contains("--desktop-dock-bundled");
                    string[] targets = bundled ? ["performance-monitor", "settings", "controller-mapper"] :
                        ["audio-mixer", "now-playing", "games-apps"];
                    Task<bool>? handoff = null;
                    void Open(string id)
                    {
                        if (AppWindow.IsVisible || cleanupStarted) return;
                        OpenOverlayCore(id, dock!.Handle);
                        handoff = WaitForSelection(id);
                    }
                    async Task<bool> WaitForSelection(string id)
                    {
                        await Until(() => page.NativeStartupHasContent && page.DesktopDockSelection == id, "requested selection");
                        return true;
                    }
                    bool shortcutExpected = !Environment.GetCommandLineArgs().Contains("--desktop-dock-no-shortcut");
                    dock = new(display, dpi / 96d, top, page.Appearance.Motion != MotionPreference.Reduced,
                        () => AppWindow.IsVisible || cleanupStarted,
                        page.CreateDesktopStrip(display.WorkArea.Width * 96d / dpi - 40, item =>
                        {
                            if (dock?.Visible == true && page.CanOpenDesktopTile(item))
                            {
                                dock.Hide(false);
                                Open(item.Id);
                            }
                        }, targets), shortcutExpected);
                    readings["bundled"] = bundled;
                    readings["edgeAvailable"] = dock.EdgeAvailable;
                    readings["shortcutAvailable"] = dock.ShortcutAvailable;
                    if (interactive)
                    {
                        Check(dock.EdgeAvailable || dock.ShortcutAvailable, "At least one reveal path is available");
                        HideOverlayImmediately();
                        dock.Start();
                        await Task.Delay(TimeSpan.FromMinutes(3));
                        return;
                    }

                    var b = dock.Bounds;
                    var edge = new Point(dock.TestDwellX, top ? screen.Y : screen.Y + screen.Height - 1);
                    var outside = new Point(edge.X, edge.Y + (top ? 2 : -2) * b.Height);
                    bench = new("Dock hit test");
                    bench.Place(new(b.X - 30, b.Y, b.Width + 60, b.Height));
                    int clicks = 0;
                    var underlying = new Button { Content = "Desktop dock · click target",
                        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
                    underlying.Click += (_, _) => clicks++;
                    if (transferRun)
                    {
                        bench.Place(new(screen.X, top ? screen.Y : screen.Y + screen.Height - 360, screen.Width, 360));
                        bench.SetContent(new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                            Windows.UI.Color.FromArgb(255, 235, 126, 40)) });
                    }
                    else bench.SetContent(underlying);
                    bench.SetInteraction(true);
                    bench.Show();
                    bench.Activate();
                    await Until(() => GetForegroundWindow() == bench.Handle, "foreground bench");
                    // Hand off to our own target before the overlay gives up foreground.
                    foregroundReturnTarget = null;
                    HideOverlayImmediately();
                    await Until(() => !AppWindow.IsVisible && GetForegroundWindow() == bench.Handle, "foreground after hide");
                    nint Hit() => GetAncestor(WindowFromPoint(new(edge.X,
                        edge.Y + (top ? 1 : -1) * dock.Clearance)), 2);
                    var other = new DesktopDockEdge(bench.Handle, screen, top);
                    using var opposite = new DesktopDockEdge(bench.Handle, screen, !top);
                    var originalOwner = other.Owner;
                    var previousOwner = opposite.Owner;
                    readings["oppositeOccupied"] = previousOwner != 0;
                    if (previousOwner != 0)
                        Check(!opposite.TryRegister(work) && opposite.Owner == previousOwner, "Other auto-hide bar retained its edge");
                    Check(dock.ShortcutAvailable == shortcutExpected, shortcutExpected
                        ? "Ctrl+Alt+F8 registered separately" : "Validation did not claim the global shortcut");
                    if (dock.EdgeAvailable && !transferRun)
                    {
                        if (dock.Clearance == 0 && originalOwner == 0)
                        {
                            // Simulate turning on taskbar auto-hide after the dock is armed.
                            // Abort if a real app claimed the edge in the meantime.
                            using (other)
                            {
                                Check(other.TryRegister(work) && !dock.EdgeAvailable, "A later auto-hide owner can take the edge");
                                dock.Observe(outside, 0);
                                dock.Observe(edge, 1);
                                dock.Observe(edge, 500);
                                Check(!dock.Visible && other.OwnsEdge && Hit() == bench.Handle,
                                    "Dock yields without displacing the new owner or taking clicks");
                            }
                            Check(dock.EdgeAvailable && other.Owner == 0, "Free edge works again after owner leaves");
                        }
                        else Check(other.Owner == originalOwner, "Leave real taskbars untouched");
                        Check(display.WorkArea.Equals(work), "Registration preserved work area");
                        Check(Hit() == bench.Handle, "Hidden dock passes edge hit to underlying control");
                        int lookups = 0;
                        dock.Excluded = hwnd => { lookups++; return hwnd == bench.Handle; };
                        dock.Observe(outside, 0);
                        dock.Observe(edge, 1);
                        dock.Observe(edge, 150);
                        Check(lookups == 0, "No application lookup during a quick pass");
                        dock.Observe(edge, 300);
                        dock.Observe(edge, 800);
                        Check(lookups == 1 && !dock.Visible && Hit() == bench.Handle,
                            "Excluded app has one identity check after dwell and retains the edge");
                        dock.Excluded = null;
                        Check(AllowsReveal(bench.Handle, screen), "Pointer is on the normal desktop");
                        var restored = bench.Bounds;
                        bench.Place(new(screen.X, screen.Y, screen.Width, screen.Height));
                        try
                        {
                            dock.Observe(outside, 0);
                            dock.Observe(edge, 1);
                            dock.Observe(edge, 500);
                            Check(!dock.Visible && !AllowsReveal(bench.Handle, screen), "Fullscreen test window suppressed reveal");
                            Check(!AllowsWindow(bench.Handle, screen), "Fullscreen destination rejects the return animation");
                        }
                        finally { bench.Place(restored); }
                        await Until(() => AllowsReveal(bench.Handle, screen), "desktop after fullscreen");
                        for (int i = 0; i < 50; i++)
                        {
                            dock.Observe(outside, 0);
                            dock.Observe(edge, 1);
                            dock.Observe(outside, 140);
                            if (dock.Visible || Hit() != bench.Handle) throw new InvalidOperationException("Fast pass stole the edge");
                        }
                        Check(!dock.Visible, "50 brief crossings kept the underlying button reachable");
                        var timer = Stopwatch.StartNew();
                        dock.Observe(edge, 200);
                        dock.Observe(edge, 200 + DesktopDockGesture.DwellMs);
                        await Until(() => dock.Ready, "reveal");
                        readings["firstRevealAfterDwellMs"] = timer.ElapsedMilliseconds;
                        readings["renderFrames"] = dock.Frames;
                        Check(GetForegroundWindow() == bench.Handle && Hit() == dock.Handle, "Visible dock accepts a pointer without taking focus");
                        await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path);
                        dock.Observe(outside, 500);
                        dock.Observe(outside, 801);
                        await Task.Delay(42);
                        dock.Observe(new(edge.X, edge.Y + (top ? 1 : -1) * dock.Clearance), 901);
                        if (dock.Moving || dock.Visible)
                        {
                            await Until(() => dock.Ready, "reversal");
                            Check(true, "Re-entering during exit reversed the motion");
                        }
                        dock.Hide(false);
                        dock.Observe(edge, 2000);
                        dock.Observe(edge, 3000);
                        Check(!dock.Visible, "Closing with a parked pointer requires a new approach");
                        for (int i = 0; i < 50; i++)
                        {
                            dock.Observe(outside, 0);
                            dock.Observe(edge, 1);
                            dock.Observe(edge, 241);
                            await Until(() => dock.Ready, "deliberate reveal");
                            if (GetForegroundWindow() != bench.Handle || Hit() != dock.Handle)
                                throw new InvalidOperationException($"Focus or hit target changed at cycle {i}");
                            dock.Observe(outside, 250);
                            dock.Observe(outside, 550);
                            await Until(() => !dock.Visible, "leave");
                        }
                        Check(Hit() == bench.Handle, "50 complete animated reveals retained focus and restored the underlying target");
                        using var process = Process.GetCurrentProcess();
                        var counts = new List<int>();
                        readings["glass"] = dock.Strip.Panel.HasDesktopAcrylic;
                        for (int i = 0; i <= 500; i++)
                        {
                            if (i % 100 == 0) { await Task.Delay(100); process.Refresh(); counts.Add(process.HandleCount); }
                            if (i == 500) break;
                            dock.Transition(true, false);
                            dock.Transition(false, false);
                            if (i % 10 == 0) await Task.Delay(10);
                        }
                        readings["handlesPer100"] = counts;
                        Check(counts[^1] - counts[0] < 50, "Repeated shows do not accumulate composition handles");
                        int before = dock.Frames;
                        await Task.Delay(350);
                        Check(!dock.Visible && !dock.Moving && dock.Frames == before && GetForegroundWindow() == bench.Handle,
                            "500 immediate show/hide cycles left no active animation or stolen focus");
                    }
                    else if (!dock.EdgeAvailable)
                    {
                        dock.Observe(outside, 0);
                        dock.Observe(edge, 1);
                        dock.Observe(edge, 400);
                        Check(!dock.Visible, "Occupied edge did not reveal a dock");
                    }

                    void Press(ushort key, nint hwnd)
                    {
                        if (GetForegroundWindow() != hwnd) throw new InvalidOperationException("Focus left validation window");
                        InjectKey(key, false);
                        InjectKey(key, true);
                    }
                    async Task ActivateShortcut()
                    {
                        if (GetForegroundWindow() != bench.Handle || dock.ShortcutAvailable != shortcutExpected)
                            throw new InvalidOperationException("Shortcut test lost its owned target");
                        if (shortcutExpected)
                        {
                            InjectKey(0x11, false);
                            InjectKey(0x12, false);
                            try { Press(0x77, bench.Handle); }
                            finally { InjectKey(0x12, true); InjectKey(0x11, true); }
                        }
                        else dock.OpenKeyboardForTest();
                        await Until(() => dock.Ready && dock.KeyboardReady && GetForegroundWindow() == dock.Handle, "keyboard focus");
                    }
                    await ActivateShortcut();
                    Press(0x27, dock.Handle);
                    await Until(() => dock.Selection == 1, "Right");
                    Press(0x1B, dock.Handle);
                    await Until(() => !dock.Visible && GetForegroundWindow() == bench.Handle, "Escape");
                    Check(true, "Keyboard reveal took focus, Right navigated and Escape restored the target");
                    await ActivateShortcut();
                    Press(0x23, dock.Handle);
                    await Until(() => dock.Selection == 2, "End");
                    Press(0x0D, dock.Handle);
                    await Until(() => handoff is { IsCompleted: true }, "widget activation");
                    Check(await handoff! && page.DesktopDockSelection == targets[2] && !dock.Visible && AppWindow.IsVisible,
                        "Enter went to the requested widget in the full overlay");
                    if (!transferRun && dock.EdgeAvailable && Environment.GetCommandLineArgs().Contains("--desktop-dock-pointer"))
                    {
                        bench.Activate();
                        await Until(() => GetForegroundWindow() == bench.Handle, "pointer test target");
                        foregroundReturnTarget = null;
                        HideOverlayImmediately();
                        handoff = null;
                        await Task.Delay(250);
                        await ProbeDesktopPointerAsync(bench.Handle, dock, edge, readings);
                        Check(clicks == 2, "Each quick pass delivered one native click to the underlying button");
                        await Until(() => handoff is { IsCompleted: true }, "pointer handoff");
                        Check(await handoff! && page.DesktopDockSelection == targets[1] && !dock.Visible && AppWindow.IsVisible,
                            "A click on the revealed dock opened " + targets[1]);
                    }
                    Check(!dock.Listening && !dock.TimerActive, "No detector remains after pointer test");
                    bool owned = dock.EdgeAvailable;
                    dock.Dispose();
                    Check(other.Owner == originalOwner, "Dock did not change the original edge registration");
                    var reserved = work;
                    reserved.Height -= 40;
                    if (top) reserved.Y += 40;
                    using var inset = new DesktopDockEdge(bench.Handle, screen, top);
                    Check(!inset.TryRegister(reserved), "A reserved work area cannot be taken exclusively");
                    var safe = inset.UsableArea(reserved);
                    Check(top ? safe.Y >= reserved.Y : safe.Y + safe.Height <= reserved.Y + reserved.Height,
                        "Reserved bars reduce the usable dock area");
                    Check(opposite.Owner == previousOwner && display.WorkArea.Equals(work), "Opposite edge and work area unchanged");

                    // Now use the real profile, lifecycle and full catalog instead of
                    // the controlled three-item fixture. No second shell or worker.
                    await Until(() => AppWindow.IsVisible && page.NativeStartupHasContent, "integration startup");
                    await page.EnableDesktopForTestAsync();
                    await Until(() => desktopSessionRegistered && desktopDock == null, "profile enable while open");
                    var destination = DisplayArea.Primary;
                    if (transferRun)
                    {
                        if (Environment.GetCommandLineArgs().Contains("--desktop-dock-secondary"))
                        {
                            var candidates = DisplayArea.FindAll();
                            for (int i = 0; i < candidates.Count; i++)
                                if (candidates[i].DisplayId != DisplayArea.Primary.DisplayId) { destination = candidates[i]; break; }
                            Check(destination.DisplayId != DisplayArea.Primary.DisplayId, "A second monitor is present");
                        }
                        var region = destination.OuterBounds;
                        Check(GetCursorPos(out var original) != 0 && !MouseDown, "Pointer available for transfer");
                        restorePointer = original;
                        NativeContextProbeInput.MoveOnDockBench(new(region.X + region.Width / 2, region.Y + region.Height / 2));
                    }
                    bench.Activate();
                    foregroundReturnTarget = null;
                    HideOverlayImmediately();
                    bool PeerReady() => desktopDock is { Listening: true } peer && peer.ShortcutAvailable == shortcutExpected;
                    await Until(PeerReady, "host desktop peer");
                    for (int cycle = 0; cycle < 3; cycle++)
                    {
                        var old = desktopDock!;
                        desktopPaused = true;
                        QueueDesktopDock();
                        await Until(() => desktopDock == null, "pause");
                        Check(!old.Listening && !old.TimerActive && !old.ShortcutAvailable, $"Pause {cycle} released hook, timer and shortcut");
                        desktopPaused = false;
                        QueueDesktopDock();
                        await Until(PeerReady, "resume");
                    }
                    dock = desktopDock!;
                    if (transferRun)
                    {
                        var region = destination.OuterBounds;
                        readings["transferDisplay"] = new { region.X, region.Y, region.Width, region.Height, dock.Clearance };
                        if (DesktopDockEdge.ReservedForTest > 0)
                            Check(dock.Clearance >= DesktopDockEdge.ReservedForTest, "Reserved work-area inset respected");
                        Check(dock.EdgeAvailable && dock.Bounds.X >= region.X && dock.Bounds.X + dock.Bounds.Width <= region.X + region.Width &&
                            (top ? dock.Bounds.Y - region.Y : region.Y + region.Height - dock.Bounds.Y - dock.Bounds.Height) == dock.Clearance,
                            "Transfer starts on the requested screen inside reserved bars");
                        owned = true;
                    }
                    else Check(dock.EdgeAvailable == owned, "Display following preserves Windows edge availability");
                    if (!owned && dock.CanFollowPointer)
                    {
                        Check(dock.Listening && !dock.TimerActive, "Blocked edge only watches for a move to another display");
                        dock.Observe(outside, 0);
                        dock.Observe(edge, 1);
                        dock.Observe(edge, 500);
                        Check(!dock.Visible && !dock.TimerActive, "Blocked edge cannot reveal on dwell");
                    }
                    else Check(dock.Listening == owned, "Only an available edge arms the event detector");
                    bool clickTransfer = transferRun && Environment.GetCommandLineArgs().Contains("--desktop-dock-pointer");
                    if (clickTransfer)
                    {
                        var r = destination.OuterBounds;
                        // Exercise the outer part of the widened shared band.
                        // Leave room for SendInput rounding on exposed edges.
                        int midX = r.X + r.Width / 2;
                        int dwellInset = dock.TestDwellInset(midX);
                        var start = new Point(midX, top ? r.Y + dwellInset : r.Y + r.Height - dwellInset);
                        await Until(() => GetForegroundWindow() == bench.Handle && dock.Listening, "pointer bench");
                        NativeContextProbeInput.MoveOnDockBench(new(start.X, start.Y + (top ? 200 : -200)));
                        await Task.Delay(100);
                        NativeContextProbeInput.MoveOnDockBench(start);
                        await Task.Delay(80);
                        if (GetCursorPos(out var actualPoint) != 0)
                            readings["inward"] = top ? actualPoint.Y - r.Y : r.Y + r.Height - 1 - actualPoint.Y;
                        try { await Until(() => dock.Ready, "pointer dwell before transfer"); }
                        finally
                        {
                            readings["listener"] = new { dock.Samples, dock.Signals, dock.Listening, dock.TimerActive,
                                dock.EdgeAvailable, current = desktopDock == dock, allowed = AllowsReveal(GetForegroundWindow(), r) };
                        }
                        if (dwellInset > 1)
                            Check(Math.Abs((int)readings["inward"] - dwellInset) <= 1, "Dwell well inside the shared monitor band");
                        Check(GetForegroundWindow() == bench.Handle, "Dwell kept foreground before click");
                        if (dock.Clearance > 0)
                            Check(GetAncestor(WindowFromPoint(start), 2) != dock.Handle, "Physical edge remains available to the taskbar");
                    }
                    else
                    {
                        await ActivateShortcut();
                        Press(0x24, dock.Handle);
                        await Until(() => dock.Selection == 0 && dock.KeyboardReady, "Home");
                    }
                    await OverlayShellPage.CaptureDesktopDockAsync(dock.Panel, path, "catalog");
                    var first = page.DesktopDockFirst;
                    if (Environment.GetCommandLineArgs().Contains("--desktop-dock-preferences"))
                    {
                        InjectKey(0x10, false);
                        try { Press(0x79, dock.Handle); }
                        finally { InjectKey(0x10, true); }
                        await Until(() => dock.Strip.SettingsForTest is { IsLoaded: true }, "Shift+F10 dock commands");
                        var configure = dock.Strip.SettingsForTest!;
                        Check(configure.Focus(FocusState.Keyboard), "Desktop settings can take keyboard focus");
                        await Task.Delay(250);
                        await OverlayShellPage.CaptureDesktopDockAsync(dock.Strip.GroupPresenterForTest!, path, "commands");
                        Press(0x0D, dock.Handle);
                        await Until(() => desktopDock == null && AppWindow.IsVisible && page.TestDockPreferences != null, "desktop preferences handoff");
                        await Task.Delay(350);
                        Check(page.DesktopDockSelection == "settings" && !page.TestUtilityFocused,
                            "Direct dock settings open once over Settings");
                        await OverlayShellPage.CaptureDesktopDockAsync(page.TestDockPreferences!, path, "preferences");
                        await page.TestExclusionsAsync();
                        Check(!page.HasDesktopExclusions, "Added and removed an excluded app through the dock preferences");
                        page.TestDockPreferences!.Hide();
                        await Until(() => page.TestDockPreferences == null, "dismiss preferences");
                        await page.DisableDesktopDockAsync();
                        return;
                    }
                    if (transferRun)
                    {
                        File.WriteAllText(path + ".ready", top ? "top" : "bottom");
                        await Task.Delay(650);
                    }
                    if (clickTransfer)
                    {
                        var entry = dock.Strip.Buttons[0];
                        await NativeContextProbeInput.ClickWindowElementAsync(dock.Handle, entry, right: false);
                    }
                    else Press(0x0D, dock.Handle);
                    if (transferRun)
                    {
                        await Until(() => activeTransfer?.Count > 0, "opening composition");
                        readings["openingTiles"] = activeTransfer!.Count;
                        await Until(() => activeTransfer == null, "opening paint cleanup");
                        Check(DockTransferLayer.Children.Count == 0, "Opening removes temporary rail paint");
                        Check(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).DisplayId == destination.DisplayId,
                            "Overlay opens on the dock display");
                    }
                    await Until(() => desktopDock == null && AppWindow.IsVisible && page.NativeStartupHasContent &&
                        page.DesktopDockSelection == first, "production handoff");
                    Check(!dock.Listening && !dock.TimerActive && !dock.ShortcutAvailable, "Opening the selected widget retired the desktop peer");
                    if (transferRun)
                    {
                        await Task.Delay(410);
                        Check(!page.TestUtilityFocused, "Opening from desktop does not divert focus to a utility");
                        // Occupied auto-hide edges can exercise the same composition with an
                        // explicit test destination. Never replace the existing Windows owner.
                        if (!owned)
                            page.ReturnToDesktop = () =>
                            {
                                RefreshDesktopDock(page, returning: true);
                                desktopReturn = desktopDock;
                                HideOverlay();
                                return true;
                            };
                        var target = page.ActiveDesktopTestTile;
                        await NativeContextProbeInput.LeftClickAsync(target, new(target.ActualWidth / 2, target.ActualHeight / 2));
                        readings["dockClick"] = page.LastDockClick ?? "no-click";
                        Check(!overlayRequestedVisible, "Clicking the active root tile returns to the dock");
                        await Until(() => activeTransfer?.Count > 0, "closing composition");
                        readings["closingTiles"] = activeTransfer!.Count;
                        Check(activeTransfer.HasDestination, "Closing blends the prepared desktop before the rail retires");
                        await Until(() => activeTransfer == null && !AppWindow.IsVisible, "closing paint cleanup");
                        Check(DockTransferLayer.Children.Count == 0, "Closing removes temporary rail paint");
                        if (!owned) desktopDock?.Transition(true, false);
                        else
                        {
                            await Until(() => desktopDock?.Listening == true, "resume after physical hide");
                            Check(desktopDock!.Ready, "The painted peer remains visible when input resumes");
                            Check(desktopDock.Clearance == dock.Clearance && desktopDock.Bounds.Y == dock.Bounds.Y,
                                "Returning dock preserves vertical placement");
                        }
                        readings["materialFade"] = desktopDock?.Strip.RevealingMaterial == true;
                        if (desktopDock?.Strip.Panel.HasDesktopAcrylic == true && desktopDock.Strip.AnimateActions)
                            Check(desktopDock.Strip.RevealingMaterial, "Input resumes during the material fade");
                        // The pointer can be outside the smaller dock. Keep the
                        // original readiness assertion inside the 300 ms leave
                        // grace period instead of adding the fade time to it.
                        await Task.Delay(130);
                        Check(desktopDock?.Ready == true, "No second reveal animation or gap on return");
                        await Until(() => desktopDock?.Strip.HasReturnFill == false, "return material cleanup");
                        await OverlayShellPage.CaptureDesktopDockAsync(desktopDock!.Panel, path, "returned");
                        await Task.Delay(50);
                        File.WriteAllText(path + ".done", "complete");
                        // Let a pending frame read finish before disabling the test surface.
                        await Task.Delay(140);
                    }
                    else HideOverlayImmediately();
                    await Until(PeerReady, "rearm after overlay");
                    await page.DisableDesktopDockAsync();
                    await Until(() => desktopDock == null && !desktopSessionRegistered, "turn off");
                    Check(!page.DesktopDockEnabled && other.Owner == originalOwner, "Turn off preserved the original edge owner");
                }
                catch (Exception ex)
                {
                    error = ex.ToString();
                    readings["desktop"] = page.DesktopDockStatus ?? "disabled";
                    if (dock?.Visible == true) readings["focus"] = dock.FocusDetails;
                }
                finally
                {
                    if (restorePointer is { } saved) NativeContextProbeInput.RestoreDockPointer(saved);
                    NativeArtworkStream.ValidationPublicImage = null;
                    Closed -= Cleanup;
                    dock?.Dispose();
                    bench?.Dispose();
                    File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new { passed = error is null, checks, readings, error }));
                    File.Move(path + ".tmp", path, true);
                }

                static async Task Until(Func<bool> condition, string stage)
                {
                    var deadline = Environment.TickCount64 + 5000;
                    while (!condition())
                    {
                        if (Environment.TickCount64 > deadline) throw new TimeoutException(stage);
                        await Task.Delay(12);
                    }
                }
                void Check(bool ok, string label)
                {
                    if (!ok) throw new InvalidOperationException(label);
                    checks.Add(label);
                }
            }
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Shell
{
    internal sealed partial class WidgetCatalogItemContent
    {
        internal object? TestRetainedCover => cover?.Pixels;
        internal bool TestRingLoaded => replayRing != null;
        internal bool TestCoverLoaded => artworkBackground && coverImage?.Source != null && coverShade?.Visibility == Visibility.Visible;
        internal bool CaptionAboveCover => clip != null && coverFrame != null &&
            art.Children.IndexOf(clip) > art.Children.IndexOf(coverFrame);
        internal void ClearCaptionForValidation() => ClearLiveIcon();
    }

    internal sealed partial class OverlayShellPage
    {
        internal string? TestCardHint => DesktopCardHint();
        private BridgeWidgetDescriptor PowerForTest => catalogItems.Single(item => item.PackageId == "widgetrail.firstparty.power");
        internal WidgetPackageIconView? PowerIconForTest => PreparedRailIcon(PowerForTest);
        internal bool RejectsOtherPowerGeneration => PreparedRailIcon(PowerForTest with
            { RuntimeGeneration = PowerForTest.RuntimeGeneration + 1 }) == null;
        internal ContentControl CreatePowerTileForTest()
        {
            var host = new ContentControl { DataContext = PowerForTest };
            TrayItemContentLoaded(host, null!);
            return host;
        }

        internal async Task TestDesktopAppearanceAsync(string path)
        {
            var descriptor = CoverSource.Descriptor!;
            var sample = descriptor with
            {
                Icon = WidgetGlyph.Music,
                TrayActions = (TrayActionDefinition[])[
                    new("previous", "Previous") { Dock = new(WidgetGlyph.Previous, 0) },
                    new("toggle", "Play") { Dock = new(WidgetGlyph.Play, 1) { PlayingGlyph = WidgetGlyph.Pause } },
                    new("next", "Next") { Dock = new(WidgetGlyph.Next, 2) }]
            };
            var rows = DesktopAppearanceChoices(sample);
            if (!rows.Select(r => r.Id).SequenceEqual(new[] { "Automatic", "App icon", "Compact", "Wide", "Interactive" }) ||
                DesktopAppearanceChoices(sample with { TrayActions = null }).Any(r => r.Id == "Interactive"))
                throw new InvalidOperationException("Only declared dock controls offer interactive cards.");
            using var bench = new PinnedWidgetWindow("Desktop appearance validation");
            bench.Place(new(-20000, -20000, 1050, 960));
            var root = new Grid { RequestedTheme = ElementTheme.Dark };
            bench.SetContent(root);
            bench.PrepareContent();
            var dialog = new HostChoiceDialog("Now Playing", DesktopAppearanceHint, rows) { XamlRoot = root.XamlRoot };
            dialog.ConfigurePreferenceList("Automatic");
            dialog.SetListHeight(360);
            var result = dialog.ShowAsync();
            try { await CaptureDesktopDockAsync(dialog, path, "appearance"); }
            finally { dialog.Hide(); }
            await result;
        }

        internal bool CheckCoverIdentity(WidgetCatalogItemContent tile)
        {
            var report = reportedActivities[tile.Descriptor!.Id];
            var next = report with { Sequence = report.Sequence + 1 };
            var icon = report.Activity.Icon!;
            var changed = icon with { Root = icon.Root with { ImageSource = "https://example.com/other.jpg" } };
            reportedActivities[tile.Descriptor.Id] = next;
            return tile.BorrowLiveCover(next) != null &&
                tile.BorrowLiveCover(next with { WorkerRun = new BridgeWorkerRun(2, 2) }) == null &&
                tile.BorrowLiveCover(next with { CanLoadPublicIcon = false }) == null &&
                tile.BorrowLiveCover(next with { Activity = report.Activity with { Icon = changed } }) == null;
        }
        internal WidgetCatalogItemContent CoverSource =>
            statusTiles.Single(t => t.Descriptor?.Id == "capture-replay-fixture");
        internal bool CoverSourcesReady => statusTiles.Count(t => t.CoverForValidation != null) == 2;
        internal int FixtureCoverReads;
        internal void AddCoverSamples(string directory)
        {
            QueueWidgetStatusRefresh();
            NativeArtworkStream.ValidationPublicImage = _ =>
            {
                Interlocked.Increment(ref FixtureCoverReads);
                return File.ReadAllBytes(Path.Combine(directory, "cover.jpg"));
            };
            var (template, styles) = ReadDockFixture(Path.Combine(directory, "game.json"), false);
            foreach (var id in new[] { "replay-approval", "capture-replay-fixture" })
            {
                var game = id == "capture-replay-fixture";
                var card = template with
                {
                    Root = template.Root with { ArtworkHandle = null, ImageSource = "https://example.com/cover.jpg", ImageIsPublicMedia = true },
                    WideWidth = 182, TallRoot = game ? template.TallRoot : null,
                    MinimumHeight = game ? 92 : 0, PreferredHeight = game ? 112 : 0, TallArtworkBackground = game
                };
                if (!card.IsValid()) throw new InvalidDataException("Invalid cover fixture");
                var item = owner!.Session.GetTarget(id).Descriptor;
                var authority = new WidgetHostEffectAuthority(id, item.InstanceId, item.RuntimeGeneration, 1);
                reportedActivities[id] = new WidgetPresentationActivity(authority, new WidgetActivity { Icon = card })
                {
                    IconStyles = styles, Sequence = 1, CanLoadPublicIcon = true, WorkerRun = new BridgeWorkerRun(1, 1)
                };
            }
        }

        internal void ChangeMusicWorkerForTest()
        {
            const string id = "replay-approval";
            reportedActivities[id] = reportedActivities[id] with { WorkerRun = new BridgeWorkerRun(9, 9) };
        }
        internal void AddAdaptiveSamples(string directory)
        {
            NativeArtworkStream.ValidationPublicImage = _ =>
            {
                Interlocked.Increment(ref FixtureCoverReads);
                return File.ReadAllBytes(Path.Combine(directory, "cover.png"));
            };
            foreach (var id in new[] { "replay-approval", "capture-replay-fixture" })
            {
                var music = id == "replay-approval";
                var (card, styles) = ReadDockFixture(Path.Combine(directory, music ? "music.json" : "perf.json"), music);
                var item = owner!.Session.GetTarget(id).Descriptor;
                var frame = owner.Session.GetState(id)?.LastGood;
                var authority = new WidgetHostEffectAuthority(id, item.InstanceId, item.RuntimeGeneration, frame?.Authority.SessionGeneration ?? 1);
                reportedActivities[id] = new WidgetPresentationActivity(authority, new WidgetActivity(LocalAudio: music) { Icon = card })
                {
                    IconStyles = styles, Sequence = 1, CanLoadPublicIcon = true, WorkerRun = frame?.Authority.WorkerRun ?? new BridgeWorkerRun(1, 1)
                };
            }
        }
        internal bool FixtureWithdrawalApplied => owner?.Session.GetState("replay-approval")?.LastGood?.Snapshot.Root.Children
            .Any(node => node.Text == "Level 60 writes 2") == true;
        internal bool FixtureVolumeApplied => owner?.Session.GetState("replay-approval")?.LastGood?.Snapshot.Root.Children
            .Any(node => node.Text == "Level 55 writes 1") == true;
        internal bool FixturePanelReleased => PanelReleasedForTest("replay-approval", "fixture.level");

        internal void SetFixtureActivity(bool active)
        {
            const string id = "replay-approval";
            var frame = owner!.Session.GetState(id)!.LastGood!;
            if (active)
                reportedActivities[id] = new WidgetPresentationActivity(new WidgetHostEffectAuthority(id,
                    frame.Descriptor.InstanceId, frame.Descriptor.RuntimeGeneration, frame.Authority.SessionGeneration),
                    new WidgetActivity(LocalAudio: true)) { Sequence = 1, WorkerRun = frame.Authority.WorkerRun };
            else reportedActivities.Remove(id);
            QueueWidgetStatusRefresh();
        }

        internal string? DesktopDockSelection => activeWidget;
        internal HostChoiceDialog? TestDockPreferences => hostChoiceDialog is { IsOpenForValidation: true } ? hostChoiceDialog : null;
        internal async Task TestExclusionsAsync()
        {
            var original = ForegroundApplication;
            var app = new WindowsWindowActivation.ControllerApplicationIdentity(new string('B', 64), "Fixture");
            ForegroundApplication = () => app;
            try
            {
                async Task Choose(string id, string next)
                {
                    TestDockPreferences!.CompleteChoice(id);
                    for (int i = 0; i < 150; i++)
                    {
                        if (TestDockPreferences?.ChoiceIdsForValidation.Contains(next) == true) return;
                        await Task.Delay(20);
                    }
                    throw new InvalidOperationException($"Missing preference {next} after {id}.");
                }
                await Choose("exclude", "add");
                await Choose("add", app.Key);
                if (!ExcludesDesktopApplication(app.Key)) throw new InvalidOperationException("Exclusion did not apply.");
                await Choose(app.Key, "add");
            }
            finally { ForegroundApplication = original; }
        }

        internal Task TestPinMixerAsync(bool pin) => pin ? PinAsync(DockPanelIds.Mixer, "mixer.levels") :
            UnpinAsync(false, pins.Single(p => p.WidgetId == DockPanelIds.Mixer && p.LayoutId == "mixer.levels"));
        internal ShellChromePalette TestDockPalette => ShellChromePalette.Resolve(ShellPalette, Appearance);
        internal Action<string>? TrackPanelStage;
        partial void ObservePanelStage(string stage) => TrackPanelStage?.Invoke(stage);
        internal bool TestUtilityFocused => utilityPanel != null || UtilityIconFocused;
        internal WidgetViewPresenter? TestMixerPresenter => desktopPanel?.Presenter;
        internal bool TestPanelReady => desktopPanel is { Presenter: not null, Selection.IsCurrent: true };
        internal BridgeWorkerRun? MixerWorkerForTest => owner?.Session.GetState(DockPanelIds.Mixer)?.LastGood?.Authority.WorkerRun;
        internal string? OpenMixerLayout => desktopPanel?.Selection is { Independent: true } selection ? selection.LayoutId : null;
        internal bool TestPanelReleased => PanelReleasedForTest(DockPanelIds.Mixer, "mixer.levels", "mixer.output");

        private bool PanelReleasedForTest(string widget, string layout, string? other = null)
        {
            if (desktopPanel != null || closingPanels.ContainsKey(widget)) return false;
            // A plain context menu need never start Mixer. A level change can
            // also publish a newer frame between the two selection lookups.
            if (owner?.Session.GetState(widget)?.LastGood is not { } frame) return widget == DockPanelIds.Mixer;
            try
            {
                return owner.Session.GetPinnedSelection(frame, layout) == null &&
                    (other == null || owner.Session.GetPinnedSelection(frame, other) == null);
            }
            catch (WidgetPresentationSessionException error) when (error.Code == "pinned_input_stale")
            {
                return false; // Recheck the current frame on the next poll.
            }
        }
        internal string? LastDockClick { get; private set; }
        internal FrameworkElement ActiveDesktopTestTile => statusTiles.First(tile =>
            tile.IsLoaded && tile.Descriptor?.Id == activeWidget && tile.ActualWidth > 0);
        internal IEnumerable<string> SharedRailIds => RailItems.Select(x => x.Id);
        internal int SharedRailDividerCount => RailItems.Skip(1).Count(x => dock.Dividers.Contains(x.Id));
        internal double SharedRailGap => dock.Gap;
        internal string DesktopDockFirst => RailItems[0].Id;
        internal bool TestMappingPreview()
        {
            const string id = "controller-mapper";
            if (dock.FolderFor(id) == null || !catalogItems.Any(item => item.Id == id)) return false;
            var mapper = catalogItems.Single(item => item.Id == id);
            try
            {
                ShowControllerProfile("Desk controls", "Test app");
                using var returning = CreateDesktopStrip(1600, _ => { });
                if (HostCaptionFor(id, desktop: false).Title != "Desk controls" ||
                    HostCaptionFor(id, desktop: true).Title != null ||
                    SlotFor(mapper, "Inherit", individual: true).Width != 0 ||
                    returning.Layout.Slots.Any(slot => slot.Id == "member:" + id)) return false;
                ShowControllerProfile(null, null);
                return returning.RequiresLayout?.Invoke() == false;
            }
            finally { ShowControllerProfile(null, null); }
        }

        internal bool TestDesktopCompanions()
        {
            var saved = dock;
            var before = SharedRailIds.ToArray();
            const string id = DockPanelIds.Network;
            var prior = hostDockDetails.GetValueOrDefault(id);
            try
            {
                using var idle = CreateDesktopStrip(1600, _ => { });
                if (idle.Layout.Slots.Any(s => s.Id == "member:" + id)) return false;
                hostDockDetails[id] = new("Network", "Connected");
                if (idle.RequiresLayout?.Invoke() != true) return false;
                using var live = CreateDesktopStrip(1600, _ => { });
                hostDockDetails.Remove(id);
                using var narrow = CreateDesktopStrip(260, _ => { });
                return live.Layout.Slots.Count(s => s.Id == "member:" + id) == 1 &&
                    live.Layout.Slots.Count(s => s.Id == "member:" + DockPanelIds.Mixer) == 1 &&
                    live.RequiresLayout?.Invoke() == true &&
                    narrow.Layout.Slots.Single(s => s.Id == "member:" + DockPanelIds.Mixer).Split &&
                    narrow.ShortcutsForTest.Length == 1 && ReferenceEquals(dock, saved) && before.SequenceEqual(SharedRailIds);
            }
            finally { if (prior.Title != null) hostDockDetails[id] = prior; else hostDockDetails.Remove(id); }
        }
        internal Task EnableDesktopForTestAsync()
        {
            var next = dock with { DesktopDock = true,
                DesktopPrimaryOnly = dock.DesktopPrimaryOnly || Environment.GetCommandLineArgs().Contains("--desktop-dock-primary-only"),
                DesktopShortcut = !Environment.GetCommandLineArgs().Any(a => a is "--desktop-dock-click-through" or "--desktop-dock-no-shortcut") };
            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-transfer") && catalogItems.Count >= 6)
                next = next.Assign(catalogItems[2].Id, "Tools").Assign(catalogItems[3].Id, "Tools")
                    with { Dividers = [catalogItems[5].Id] };
            // A group and divider alone are compact. Exercise the actual
            // wide destination surface on both legs of the transfer.
            if ((Environment.GetCommandLineArgs().Contains("--desktop-dock-panels") ||
                Environment.GetCommandLineArgs().Contains("--desktop-dock-transfer")) &&
                !Environment.GetCommandLineArgs().Contains("--desktop-dock-group"))
            {
                var mixer = catalogItems.Single(item => item.Id == DockPanelIds.Mixer);
                // Leave Mixer levels at the author default. Opt in to just the
                // second panel, so the two-shortcut checks exercise both paths.
                if (ConfiguredPanels().Where(p => p.Item == mixer).Single().Panel.LayoutId != "mixer.levels")
                    throw new InvalidOperationException("Unexpected Audio Mixer defaults");
                next = next with { DesktopPanels = mixer.DockPanels!.Where(panel => panel.LayoutId == "mixer.output")
                    .Select(panel => PanelKey(mixer, panel)).ToArray() };
            }
            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-group"))
            {
                var mixer = catalogItems.Single(item => item.Id == DockPanelIds.Mixer);
                next = next.Assign(DockPanelIds.Mixer, "Controls").Assign(DockPanelIds.Network, "Controls")
                    .Assign("controller-mapper", "Controls").Assign("marketplace", "Controls") with
                {
                    DesktopPanels = mixer.DockPanels!.Select(panel => PanelKey(mixer, panel)).ToArray()
                };
            }
            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-discord"))
            {
                var discord = catalogItems.Single(item => item.Id == "widgetrail.tests.discord-ui");
                next = next with { DesktopPanels = discord.DockPanels!.Select(panel => PanelKey(discord, panel)).ToArray() };
            }
            if (Environment.GetCommandLineArgs().Contains("--desktop-dock-context"))
            {
                var probe = catalogItems.Single(item => item.Id == "replay-approval");
                next = next with { DesktopPanels = probe.DockPanels!.Select(panel => PanelKey(probe, panel) with { DuringActivity = true }).ToArray() };
            }
            return ChangeDockAsync(next);
        }
        internal static Task CaptureDesktopDockAsync(FrameworkElement panel, string path, string name = "desktop-dock") =>
            CapturePopupDecisionAsync(panel, name, path);
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Presentation
{
    internal sealed partial class WidgetViewPresenter
    {
        internal FrameworkElement? DiscordMuteForTest => bindings.GetValueOrDefault("discord.pin.mute")?.Element;
        internal bool DiscordMutedForTest => declarations.GetValueOrDefault("discord.pin.mute")?.Node.IsSelected == true;
        internal WidgetSlider? TestVolume => bindings.Values.Select(b => b.Element).OfType<WidgetSlider>().FirstOrDefault();
        internal WidgetValueButton? FirstDesktopSelect => bindings.Values.Select(b => b.Element)
            .OfType<WidgetValueButton>().FirstOrDefault(b => b.IsLoaded && b.ExpandRequested != null);
        internal MenuFlyoutPresenter? DesktopSelectMenu
        {
            get
            {
                for (DependencyObject? node = selectPopup?.Items.FirstOrDefault(); node != null;
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                    if (node is MenuFlyoutPresenter menu) return menu;
                return null;
            }
        }
    }
}
