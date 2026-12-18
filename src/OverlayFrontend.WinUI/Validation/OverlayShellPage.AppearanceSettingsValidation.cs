using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Actual Settings controls and broker; only an isolated WidgetRail profile is
    // writable. No power, network, driver, startup or Windows-display actions.
    internal void EnableAppearanceSettingsValidation(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var profile = Path.GetFullPath(options.SettingsRoot);
        if (!profile.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            profile.Equals(PlatformSettingsPaths.CreateDefault().RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Appearance validation requires an isolated SettingsRoot below its result directory.");
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return; started = true;
            var checks = new List<string>();
            var store = new PlatformSettingsStore(new(profile));
            PlatformSettingsDocument? original = null;
            string? failure = null;
            var phase = "startup";
            try
            {
                original = await store.LoadAsync();
                if (startup is not null) await startup;
                await SelectAsync("settings", true);
                await Invoke("category.appearance");
                if (Environment.GetCommandLineArgs().Contains("--verify-settings-rows"))
                {
                    phase = "wait for Appearance rows";
                    await VerifySettingsRows();
                    return;
                }
                await Wait(() => Ready("interface.stepper.increment") && activeDisplayId.Length > 0);
                Check(WidgetSurface.HasDesktopAcrylic, "Settings uses desktop acrylic as its base");
                await Change("appearance.acrylic-effects", value => !value.AcrylicEffects,
                    () => !Appearance.AcrylicEffects && !WidgetSurface.HasDesktopAcrylic &&
                        SurfaceBackground.Background is SolidColorBrush { Color.A: 255 },
                    "Acrylic effects disables the live base material through the real Settings control");
                await Change("appearance.acrylic-effects", value => value.AcrylicEffects,
                    () => Appearance.AcrylicEffects && WidgetSurface.HasDesktopAcrylic,
                    "Acrylic effects reconnects the live base without restarting the widget");
                if (Environment.GetCommandLineArgs().Contains("--acrylic-settings-only"))
                {
                    Check(System.Text.Json.Nodes.JsonNode.DeepEquals(JsonSerializer.SerializeToNode((await store.LoadAsync()).Appearance),
                        JsonSerializer.SerializeToNode(original.Appearance)), "Acrylic roundtrip preserves every other appearance preference");
                    return;
                }
                foreach (var top in new[] { !original.Appearance.RailAtTop, original.Appearance.RailAtTop })
                {
                    await Choose("appearance.rail-position", top ? "top" : "bottom",
                        value => value.RailAtTop == top, () => Appearance.RailAtTop == top);
                    await Wait(() => Grid.GetRow(RailRegion) == (top ? 0 : 4) && !this.switching);
                    await Task.Delay(150);
                    var rail = RailRegion.TransformToVisual(ProductionRoot).TransformPoint(new(0, 0)).Y;
                    var guide = GuideRegion.TransformToVisual(ProductionRoot).TransformPoint(new(0, 0)).Y;
                    var widget = WidgetSurface.TransformToVisual(ProductionRoot).TransformPoint(new(0, 0)).Y;
                    Check(top ? rail < guide && guide < widget : widget < guide && guide < rail,
                        $"Layout order at {(top ? "top" : "bottom")} matches the selected edge");
                }
                var scale = Appearance.InterfaceScale;
                var textScale = Appearance.TextScale;
                var document = await store.LoadAsync();
                await Invoke("interface.stepper.increment");
                await Settled(value => DisplayScalePolicy.Resolve(value, activeDisplayId).InterfaceScale > scale,
                    () => Appearance.InterfaceScale > scale && SizingDiagnostics?["scale"]?.GetValue<double>() == Appearance.InterfaceScale);
                Check(Appearance.TextScale == textScale && (await store.LoadAsync()).Appearance.InterfaceScale == document.Appearance.InterfaceScale,
                    "native interface stepper changes this display's overlay scale while preserving text and global fallback");
                await Invoke("interface.stepper.decrement");
                await Settled(value => DisplayScalePolicy.Resolve(value, activeDisplayId).InterfaceScale == scale,
                    () => Appearance.InterfaceScale == scale);
                Check(true, "native interface decrement returns the live shell to its original scale");

                var darkness = Appearance.BackdropOpacity;
                await Change("opacity.stepper.decrement", value => value.BackdropOpacity < darkness, () => Appearance.BackdropOpacity < darkness,
                    "backdrop darkness reaches persisted preferences and live shell appearance");
                await Change("opacity.stepper.increment", value => value.BackdropOpacity == darkness, () => Appearance.BackdropOpacity == darkness,
                    "backdrop increment restores the previous value");
                foreach (var option in new[] { ("settle", WidgetFocusAnimation.Settle), ("none", WidgetFocusAnimation.None), ("fade", WidgetFocusAnimation.Fade) })
                    await Choose("overlay.focus-animation", option.Item1, value => value.FocusAnimation == option.Item2,
                        () => Appearance.FocusAnimation == option.Item2);
                foreach (var option in new[] { ("paging", WidgetSectionAnimation.Paging),
                    ("verticalslide", WidgetSectionAnimation.VerticalSlide), ("reveal", WidgetSectionAnimation.Reveal),
                    ("coverslide", WidgetSectionAnimation.CoverSlide), ("none", WidgetSectionAnimation.None), ("slide", WidgetSectionAnimation.Slide) })
                    await Choose("overlay.section-animation", option.Item1, value => value.SectionAnimation == option.Item2,
                        () => Appearance.SectionAnimation == option.Item2);
                foreach (var option in new[] { ("lift", WidgetModalAnimation.Lift), ("zoom", WidgetModalAnimation.Zoom) })
                    await Choose("overlay.modal-animation", option.Item1, value => value.ModalAnimation == option.Item2,
                        () => Appearance.ModalAnimation == option.Item2);
                var dialogs = Appearance.AnimateWidgetModals;
                await Change("overlay.animate-dialogs", value => value.AnimateWidgetModals != dialogs, () => Appearance.AnimateWidgetModals != dialogs,
                    "dialog animation toggle reaches the live motion policy");
                var speed = Appearance.WidgetAnimationSpeed;
                await Change("overlay.animation-speed.increment", value => value.WidgetAnimationSpeed > speed, () => Appearance.WidgetAnimationSpeed > speed,
                    "animation speed stepper reaches the live motion policy");

                await Back("category.overlay");
                await Invoke("category.overlay");
                await Wait(() => Ready("overlay.position"));
                // The shell advertises registration in all configurations. Only
                // a worker under the registered installation root can change it.
                Check(Node(surface?.CurrentBinding?.View.Root, "overlay.startup") is { IsDisabled: true } &&
                    Find("overlay.startup") is Control { IsEnabled: false },
                    "Isolated Settings exposes startup status but cannot change Windows startup registration");
                foreach (var option in new[] { ("left", OverlayPosition.BottomLeft), ("right", OverlayPosition.BottomRight), ("center", OverlayPosition.Center) })
                {
                    await Choose("overlay.position", option.Item1, value => value.OverlayPosition == option.Item2, () => Appearance.OverlayPosition == option.Item2);
                    await Wait(() => WidgetSurface.HorizontalAlignment == (Appearance.OverlayPosition switch
                    { OverlayPosition.BottomLeft => HorizontalAlignment.Left, OverlayPosition.BottomRight => HorizontalAlignment.Right, _ => HorizontalAlignment.Center }));
                }
                await Back("category.accessibility");
                await Invoke("category.accessibility");
                await Wait(() => Ready("text.stepper.increment"));
                var text = Appearance.TextScale;
                var heading = Find("accessibility.heading") as TextBlock ?? throw new InvalidOperationException("Missing Settings heading");
                var fontSize = heading.FontSize;
                await Change("text.stepper.increment", value => DisplayScalePolicy.Resolve(value, activeDisplayId).TextScale > text,
                    () => Appearance.TextScale > text, "text size stepper updates this display's text scale");
                await Wait(() => (Find("accessibility.heading") as TextBlock)?.FontSize > fontSize);
                Check(true, "text-size update changes actual native heading typography");
                await Wait(() => Ready("bold-text.toggle"));
                var bold = Appearance.BoldText;
                await Change("bold-text.toggle", value => value.BoldText != bold, () => Appearance.BoldText != bold,
                    "bold-text control persists and updates the live accessibility policy");
                await Change("bold-text.toggle", value => value.BoldText == bold, () => Appearance.BoldText == bold,
                    "bold-text control restores its original value");
                var transparency = Appearance.Transparency;
                await Change("transparency.reduced", value => value.Transparency != transparency, () => Appearance.Transparency != transparency,
                    "reduced transparency reaches the live surface policy");
                await Choose("contrast.preference", "high", value => value.Contrast == ContrastPreference.High, () => Appearance.Contrast == ContrastPreference.High);
                await Choose("motion.preference", "reduced", value => value.Motion == MotionPreference.Reduced, () => Appearance.Motion == MotionPreference.Reduced);
                await Back("category.appearance");
                await Invoke("category.appearance");
                var switching = Appearance.AnimateWidgetSwitching;
                await Change("appearance.animate-widget-switching", value => value.AnimateWidgetSwitching != switching,
                    () => Appearance.AnimateWidgetSwitching != switching, "widget-switch animation toggle updates the live shell");
                var saved = (await store.LoadAsync()).Appearance;
                await SelectAsync("settings", false);
                SetVisible(false); await Task.Delay(100); SetVisible(true);
                await Wait(() => visible && !this.switching);
                Check(System.Text.Json.Nodes.JsonNode.DeepEquals(JsonSerializer.SerializeToNode((await new PlatformSettingsStore(new(profile)).LoadAsync()).Appearance),
                    JsonSerializer.SerializeToNode(saved)),
                    "fresh preference reader retains changes after shell hide/reopen");
                Check((await store.LoadAsync()).Controllers == original.Controllers,
                    "appearance actions leave controller and exclusive-control settings unchanged");
            }
            catch (Exception error) { failure = error.ToString(); }
            finally
            {
                if (original is not null)
                    try { await store.UpdateAsync(_ => original); }
                    catch (Exception error) { failure ??= "Isolated profile restoration failed: " + error; }
                Directory.CreateDirectory(directory);
                File.WriteAllText(path, JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure,
                    profile, physicalInput = false, systemSettingsChanged = false }, new JsonSerializerOptions { WriteIndented = true }));
            }

            void Check(bool condition, string message)
            { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
            async Task VerifySettingsRows()
            {
                await Wait(() => Ready("appearance.acrylic-effects") && Ready("appearance.rail-position"));
                var viewport = (ScrollViewer)Find("appearance.page")!;
                var sequence = new[] { "appearance.acrylic-effects", "appearance.rail-position", "appearance.dock", "appearance.desktop-dock",
                    "appearance.animate-overlay-visibility", "appearance.animate-widget-switching",
                    "overlay.focus-animation", "overlay.section-animation" };
                Check(((Control)Find(sequence[0])!).Focus(FocusState.Keyboard), "Start on the acrylic control");
                await Task.Delay(300);
                var clipped = new List<string>();
                foreach (var down in new[] { true, false })
                {
                    foreach (var id in (down ? sequence.AsEnumerable() : sequence.Reverse()).Skip(1))
                    {
                        phase = "navigate to " + id;
                        var input = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                        input.Connected = 1;
                        input.DpadNavigation = new()
                        {
                            Direction = down ? WidgetRail.OverlayPlatformClient.NavigationDirection.Down : WidgetRail.OverlayPlatformClient.NavigationDirection.Up,
                            Phase = WidgetRail.OverlayPlatformClient.NavigationPhase.Pressed
                        };
                        Receive(input);
                        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Find(id)));
                        await Task.Delay(200);
                        var field = Find(id + ".row")!;
                        var rect = field.TransformToVisual(viewport).TransformBounds(new(0, 0, field.ActualWidth, field.ActualHeight));
                        var visible = Presentation.WidgetScrollViewport.ContentBounds(viewport);
                        var message = $"{id} {(down ? "down" : "up")} row {rect.Top:F1}..{rect.Bottom:F1} viewport {visible.Top:F1}..{visible.Bottom:F1}";
                        if (rect.Height <= visible.Height && (rect.Top < visible.Top - 1 || rect.Bottom > visible.Bottom + 1))
                            clipped.Add(message);
                        else checks.Add(message);
                        if (id == "appearance.rail-position" || id == "appearance.animate-widget-switching")
                            await CapturePopupDecisionAsync(surface!, id + (down ? "-down" : "-up"), path);
                    }
                }
                if (clipped.Count > 0) throw new InvalidOperationException("Clipped rows: " + string.Join(", ", clipped));
                checks.Add("All focused rows fit inside the content viewport in both directions");
            }
            async Task Change(string id, Func<AppearanceSettings, bool> saved, Func<bool> applied, string message)
            { await Invoke(id); await Settled(saved, applied); Check(true, message); }
            async Task Choose(string id, string option, Func<AppearanceSettings, bool> saved, Func<bool> applied)
            {
                await Invoke(id);
                var optionId = "Widget." + id + ".Option." + option;
                phase = "open " + optionId;
                await Wait(() => Popup(optionId) is { IsLoaded: true, IsEnabled: true } &&
                    FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused &&
                    AutomationProperties.GetAutomationId(focused).StartsWith("Widget." + id + ".Option.", StringComparison.Ordinal));
                phase = "apply " + optionId;
                var item = (ToggleMenuFlyoutItem)Popup(optionId)!;
                var clicked = false;
                item.Click += (_, _) => clicked = true;
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
                try { await Settled(saved, applied); }
                catch (TimeoutException error)
                {
                    var stored = saved((await store.LoadAsync()).Appearance);
                    throw new InvalidOperationException($"Selection {optionId}: clicked={clicked}, checked={item.IsChecked}, saved={stored}, " +
                        $"applied={applied()}, popup={surface?.HasTransientControl}, ready={Ready(id)}", error);
                }
                await Wait(() => Node(surface?.CurrentBinding?.View.Root, id) is { IsBusy: not true } node &&
                    node.SelectOptions.Any(value => value.Id == option && value.IsSelected));
                phase = "close " + optionId;
                await Wait(() => !surface!.HasTransientControl && Popup(optionId) is null);
                Check(true, id + " option " + option + " reaches storage and live policy");
            }
            async Task Back(string next)
            {
                phase = "back to " + next;
                if (surface is null || !await surface.HandleControllerButtonAsync(ControllerButton.B,
                    origin: WidgetRail.WidgetSdk.ControllerInputOrigin.AccessibilityAutomation))
                    throw new InvalidOperationException("Settings did not handle Back");
                await Wait(() => Ready(next));
            }
            async Task Invoke(string id)
            {
                phase = "invoke " + id;
                await Wait(() => Ready(id));
                var control = (Control)Find(id)!;
                if (!control.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Cannot focus Settings control " + id);
                control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await Wait(() =>
                {
                    var bounds = control.TransformToVisual(surface).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
                    return bounds.Top >= -1 && bounds.Bottom <= surface!.ActualHeight + 1;
                });
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(control);
                if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
                else ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            }
            async Task Settled(Func<AppearanceSettings, bool> saved, Func<bool> applied) =>
                await WaitAsync(async () => saved((await store.LoadAsync()).Appearance) && applied());
            bool Ready(string id) => MainFocusEnabled && Find(id) is Control { IsLoaded: true, IsEnabled: true, IsHitTestVisible: true } &&
                Node(surface?.CurrentBinding?.View.Root, id) is { IsBusy: not true, IsDisabled: not true };
            FrameworkElement? Find(string id) => surface is null ? null : Walk(surface).OfType<FrameworkElement>()
                .FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == "Widget." + id);
            Control? Popup(string id) => VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).SelectMany(popup => Walk(popup.Child))
                .OfType<Control>().FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == id);
            Task Wait(Func<bool> predicate) => WaitAsync(() => Task.FromResult(predicate()));
            async Task WaitAsync(Func<Task<bool>> predicate)
            {
                var deadline = Environment.TickCount64 + 15000;
                while (!await predicate())
                {
                    if (RecoveryVisible || validationFailure is not null) throw new InvalidOperationException("Settings entered recovery", validationFailure);
                    if (Environment.TickCount64 > deadline) throw new TimeoutException("Appearance setting did not settle: " + phase + "; scope=" + surface?.CurrentBinding?.View.ActiveInputScopeId);
                    await Task.Delay(25);
                }
            }
        };
        static ViewNode? Node(ViewNode? node, string id) => node is null || node.Id == id ? node : node.Children.Select(child => Node(child, id)).FirstOrDefault(value => value is not null);
        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        {
            yield return root;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); ++index)
                foreach (var child in Walk(VisualTreeHelper.GetChild(root, index))) yield return child;
        }
    }
}
