using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class WidgetStylesValidationPage
{
    // Offline snapshots from the permission tests. Never run a worker or attach
    // a broker. Controller input ends at the presenter dispatch boundary.
    private async Task PermissionLayoutsAsync(string directory)
    {
        var catalog = new ThemeCatalog(new PlatformSettingsPaths(directory));
        var errors = new List<string>();
        var results = new List<object>();
        var scale = XamlRoot.RasterizationScale;
        App.Window.AppWindow.ResizeClient(new((int)(1380 * scale), (int)(1020 * scale)));
        presenter.Visibility = Visibility.Collapsed;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Directory.Build.props"))) root = root.Parent;
        if (root is null) throw new InvalidDataException("Run the validation frontend from a development checkout.");
        var cases = new (string File, string Widget, string? Button)[]
        {
            ("power", "PowerWidget", "power.check"), ("power-retry", "PowerWidget", "power.check"),
            ("display", "DisplayProfilesWidget", "display.retry"),
            ("games", "GamesAppsWidget", "games.state.action"), ("running", "GamesAppsWidget", "games.state.action"),
            ("network", "NetworkControlsWidget", "network.retry"), ("bluetooth", "NetworkControlsWidget", "network.bluetooth.retry"),
            ("details", "NetworkControlsWidget", "network.details.retry"),
            ("monitor", "PerformanceMonitorWidget", "performance.access"), ("mixer", "AudioMixerWidget", "audio.retry"),
            ("capture", "CaptureLibraryWidget", "capture-library.allow"), ("gamehelp", "GameHelpWidget", "help.library.refresh"),
            ("spotify", "SpotifyWidget", "spotify.retry"), ("window", "PlayniteLibraryWidget", null),
        };
        foreach (var (file, widget, target) in cases)
        foreach (var mode in new[] { "dark", "light-small", "contrast" })
        {
            var name = file + "-" + mode;
            var light = mode == "light-small";
            var contrast = mode == "contrast";
            var stage = new Grid { RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark,
                Background = new SolidColorBrush(contrast ? Shell.ShellChromePalette.WindowColors().Background :
                    light ? Microsoft.UI.Colors.WhiteSmoke : Windows.UI.Color.FromArgb(255, 28, 28, 30)) };
            var page = new WidgetViewPresenter();
            stage.Children.Add(page);
            PresentationLayers.Attach(stage);
            host.Children.Add(stage);
            try
            {
                var source = Path.Combine(root.FullName, widget is "DisplayProfilesWidget" or "SpotifyWidget" or "GameHelpWidget" or "PlayniteLibraryWidget"
                    ? "samples" : "src/FirstPartyWidgets", widget);
                var package = WrssPackageLoader.LoadFile(Path.Combine(source, "styles", "default.wrss"), Path.Combine(source, "styles"));
                var compiled = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, package,
                    catalog.Load(light ? ThemeIdentity.BuiltInMineralLight : ThemeIdentity.BuiltInMonoInk, "1.0.0").Package);
                if (compiled.Theme is not { } theme) throw new InvalidDataException(string.Join(" ", compiled.Diagnostics));
                var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(source, "manifest.json")));
                page.ResolvePackageIconAsync = (icon, _) =>
                {
                    var path = Path.GetFullPath(manifest.IconAssets[icon.AssetId].Path, source);
                    if (!path.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(path) != ".svg" || new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException();
                    var bytes = File.ReadAllBytes(path);
                    return Task.FromResult(new WidgetPresentationPackageIcon(icon.AssetId,
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes));
                };
                WidgetViewPresenter.SetHighContrastStyleOverride(contrast);
                page.ApplyAppearance(AppearanceSettings.Default with { Motion = MotionPreference.Reduced, TextScale = contrast ? 1.25 : 1 }, false);
                var events = new List<(string Action, string Source)>();
                page.DispatchActionAsync = request =>
                {
                    events.Add((request.Action.ActionId, request.Action.SourceElementId));
                    return Task.CompletedTask;
                };
                var blocked = Read(file);
                var id = target ?? Walk(blocked.Root).Single(n => n.ActionId?.EndsWith(".allow", StringComparison.Ordinal) == true).Id;
                var node = Walk(blocked.Root).Single(n => n.Id == id);
                var descriptor = new BridgeWidgetDescriptor { Id = name, Name = widget, InstanceId = blocked.WidgetInstanceId,
                    RuntimeGeneration = name, PresentationGeneration = name, Icon = WidgetGlyph.Settings, PackageContentDigest = "" };
                var size = blocked.Surface;
                stage.Width = page.Width = (light ? size?.MinimumWidth : null) ?? size?.PreferredWidth ?? 800;
                stage.Height = page.Height = (light ? size?.MinimumHeight : null) ?? size?.PreferredHeight ?? 620;

                void Publish(ViewSnapshot view)
                {
                    var snapshot = view with { Sequence = ++sequence };
                    page.Apply(new(new(descriptor.Id, name, name, 1, snapshot.WidgetInstanceId,
                        snapshot.Sequence, snapshot.ActiveInputScopeId ?? snapshot.Root.Id), descriptor, snapshot,
                        BridgeRenderStyleResolver.Resolve(snapshot, theme)));
                    page.UpdateLayout();
                }

                string Focus() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
                    ? AutomationProperties.GetAutomationId(focused) : "";
                string Geometry() => string.Join("|", Descendants(stage).OfType<Control>()
                    .Where(c => c.IsTabStop && c.IsEnabled && c.ActualWidth > 0 && c.Visibility == Visibility.Visible)
                    .Select(c => (Id: AutomationProperties.GetAutomationId(c), Name: AutomationProperties.GetName(c),
                        Bounds: c.TransformToVisual(stage).TransformBounds(new(0, 0, c.ActualWidth, c.ActualHeight))))
                    .Where(c => c.Id.StartsWith("Widget.", StringComparison.Ordinal))
                    .Select(c => $"{c.Id}/{c.Name}/{c.Bounds}"));
                string? normal = null;
                if (file is "power" or "display")
                {
                    var ready = Read(file + "-ready");
                    Publish(ready);
                    await Wait(() => Focus() == "Widget." + ready.InitialFocusId);
                    await CaptureEditorBitmapAsync(stage, Path.Combine(directory, name + "-ready.png"));
                    normal = Geometry();
                    Check(normal.Length > 0, name + " has healthy native controls");
                }
                Publish(blocked);
                await Wait(() => Find<Button>("Widget." + id, stage) is { IsLoaded: true, ActualWidth: > 0 });
                var button = Find<Button>("Widget." + id, stage)!;
                await Task.Delay(140);
                var entry = Focus();
                if (!ReferenceEquals(button, FocusManager.GetFocusedElement(XamlRoot)))
                {
                    button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    Check(button.Focus(FocusState.Keyboard), name + " accepts direct keyboard focus");
                }
                await CaptureEditorBitmapAsync(stage, Path.Combine(directory, name + ".png"));
                var bounds = button.TransformToVisual(stage).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                var label = AutomationProperties.GetName(button);
                results.Add(new { name, stage.Width, stage.Height, id, node.Text, label, entry, bounds = bounds.ToString(),
                    clipped = Descendants(button).OfType<TextBlock>().Any(t => t.IsTextTrimmed) });
                Check(entry == "Widget." + id, name + " enters recovery focus, actual " + entry);
                Check(button.IsEnabled && button.IsTabStop && label.Length > 0, name + " has an enabled named control");
                if (file == "running")
                    Check(Find<TextBlock>("Widget.games.title", stage) is { IsTextTrimmed: false }, name + " keeps the title visible");
                Check(bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= stage.Width + 1 && bounds.Bottom <= stage.Height + 1,
                    name + " button fits " + bounds);
                Check(!Descendants(button).OfType<TextBlock>().Any(t => t.IsTextTrimmed), name + " button text fits");
                await page.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                await page.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Repeated);
                await page.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                await Wait(() => events.Count > 0);
                Check(events.Count == 1 && events[0] == (node.ActionId, id), name + " single A activation " + node.ActionId);
                if (file == "power" && mode == "dark" && Environment.GetCommandLineArgs().Contains("--permission-external-input"))
                {
                    foreach (var step in new[] { "keyboard", "pointer" })
                    {
                        var count = events.Count;
                        await File.WriteAllTextAsync(Path.Combine(directory, step + ".ready"), id);
                        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                        while (events.Count == count) await Task.Delay(20, wait.Token);
                        await Task.Delay(120);
                        Check(events.Count == count + 1 && events[^1] == (node.ActionId, id), name + " single " + step + " activation");
                    }
                }
                if (normal is not null)
                {
                    var granted = Read(file + "-granted");
                    Publish(granted);
                    await CaptureEditorBitmapAsync(stage, Path.Combine(directory, name + "-granted.png"));
                    Check(Focus() == "Widget." + granted.InitialFocusId, name + " grant focus " + Focus());
                    Check(Find<Button>("Widget." + id, stage) is null && Geometry() == normal, name + " same granted control bounds and names");
                }
            }
            catch (Exception error)
            {
                errors.Add(name + " " + error);
                try { await CaptureEditorBitmapAsync(stage, Path.Combine(directory, name + "-failure.png")); } catch (Exception) { }
            }
            finally { await page.DisposeAsync(); host.Children.Remove(stage); }
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "native-result.json"),
            JsonSerializer.Serialize(new { passed = errors.Count == 0, scale, results, errors, checks }));
        if (errors.Count > 0) throw new InvalidOperationException(errors[0]);

        ViewSnapshot Read(string key)
        {
            var path = Path.Combine(directory, key + ".json");
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Permission fixture exceeds bound.");
            var snapshot = SnapshotJson.Deserialize(File.ReadAllBytes(path));
            return snapshot with { Root = Offline(snapshot.Root) };
        }
        static ViewNode Offline(ViewNode node) => node.Kind == ViewNodeKind.IndexedCollection
            ? new() { Id = node.Id, Kind = ViewNodeKind.Stack }
            : node with { Children = node.Children.Select(Offline).ToArray() };
        static IEnumerable<ViewNode> Walk(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Walk));
    }
}
