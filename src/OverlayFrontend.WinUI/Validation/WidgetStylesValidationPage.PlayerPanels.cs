using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class WidgetStylesValidationPage
{
    // Service controls only. Persistent native players require the real shell
    // with a session owner, exercised by --native-envelope --native-panel-sizes.
    private async Task PlayerPanelsAsync(string directory)
    {
        var results = new List<object>();
        var output = Path.Combine(directory, "panel-results.json");
        try
        {
            host.Children.Remove(presenter);
            if (Environment.GetCommandLineArgs().Contains("--check-queue-changes"))
            {
                await CheckQueueChangesAsync(directory, results);
                File.WriteAllText(output, JsonSerializer.Serialize(new { results }));
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--measure-queue-previews"))
            {
                await MeasureQueuePreviewsAsync(directory, results);
                File.WriteAllText(output, JsonSerializer.Serialize(new { results }));
                return;
            }
            // Supply the exact same embedded PNG as the local player fixture.
            // Only the fixture URL is substituted. No remote artwork requests.
            var matched = Environment.GetCommandLineArgs().Contains("--compare-mono-ink");
            if (matched)
            {
                var file = new FileInfo(Path.Combine(directory, "cover.png"));
                if (file.Length > 1024 * 1024) throw new InvalidDataException("Fixture artwork too large");
                var cover = new WidgetEncodedArtwork(WidgetArtworkContentType.Png, File.ReadAllBytes(file.FullName));
                presenter.ResolveArtworkAsync = (handle, _) =>
                    Task.FromResult<WidgetArtworkSource?>(handle == "comparison-cover" ? cover : null);
            }
            var backdrop = new Border { Child = presenter, HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(matched ? Microsoft.UI.ColorHelper.FromArgb(255, 28, 28, 28) :
                    Microsoft.UI.ColorHelper.FromArgb(255, 32, 27, 42)) };
            host.Children.Add(backdrop);
            presenter.ApplyAppearance(PlatformSettings.AppearanceSettings.Default, true);
            foreach (var file in Directory.EnumerateFiles(directory, "*.renderer.json").Order())
            {
                var name = Path.GetFileName(file).Replace(".renderer.json", "");
                var unavailable = Environment.GetCommandLineArgs().Contains("--panel-unavailable");
                if (name.StartsWith("music.", StringComparison.Ordinal) != unavailable) continue;
                var fixture = ReadPlayerFixture(file);
                var view = fixture.Snapshot;
                if (matched)
                {
                    static ViewNode LocalCover(ViewNode node) => node.ImageSource == "https://example.invalid/comparison.png"
                        ? node with { ImageSource = null, ArtworkHandle = "comparison-cover" }
                        : node.Children.Count == 0 ? node : node with { Children = node.Children.Select(LocalCover).ToArray() };
                    view = view with { Root = LocalCover(view.Root) };
                }
                var surface = view.Surface!;
                var dockWidth = name == "ytmusic-dock" ? 380 : 0;
                foreach (var variant in new[] { "preferred", "minimum", "larger" })
                {
                    var small = variant == "minimum";
                    var scale = variant == "larger" ? 1.25 : 1d;
                    NativeTextScaleScope.Set(presenter, scale);
                    presenter.Width = dockWidth > 0 ? (small ? 320 : dockWidth) : (small ? surface.MinimumWidth : surface.PreferredWidth) ?? 360;
                    presenter.Height = dockWidth > 0 ? double.NaN : (small ? surface.MinimumHeight : surface.PreferredHeight) ?? 440;
                    presenter.MaxHeight = 680;
                    var model = view with { Sequence = ++sequence };
                    var widget = new BridgeWidgetDescriptor { Id = "player-panel", Name = "Player panel", InstanceId = model.WidgetInstanceId,
                        RuntimeGeneration = "fixture-runtime", PresentationGeneration = "fixture-presentation",
                        Icon = WidgetGlyph.Music, PackageContentDigest = "" };
                    var frame = new WidgetPresentationFrame(new(widget.Id, widget.RuntimeGeneration, widget.PresentationGeneration, 1,
                        model.WidgetInstanceId, model.Sequence, model.ActiveInputScopeId), widget, model, fixture.Styles);
                    presenter.Apply(frame);
                    presenter.UpdateLayout();
                    await Task.Delay(180);
                    if (matched && !presenter.HasCoverForValidation)
                        throw new InvalidOperationException("Missing comparison artwork for " + name);
                    var entry = Find<Control>("Widget." + model.InitialFocusId);
                    var id = name + "-" + variant + (unavailable ? "-unavailable" : "");
                    await CaptureEditorBitmapAsync(backdrop, Path.Combine(directory, id + ".png"));
                    var scrollers = PanelChildren(presenter).OfType<ScrollViewer>().Where(s => s.ScrollableHeight > 1).ToArray();
                    var scrollChecks = new List<bool>();
                    foreach (var list in scrollers)
                    {
                        list.ChangeView(null, list.ScrollableHeight, null, true);
                        await Task.Delay(80);
                        scrollChecks.Add(Math.Abs(list.VerticalOffset - list.ScrollableHeight) < 2);
                        list.ChangeView(null, 0, null, true);
                    }
                    results.Add(new { id, presenter.ActualWidth, presenter.ActualHeight, entry = entry?.ActualWidth,
                        scrollChecks });
                }
            }
            File.WriteAllText(output, JsonSerializer.Serialize(new { results }));
        }
        catch (Exception error)
        {
            File.WriteAllText(output, JsonSerializer.Serialize(new { results, error = error.ToString() }));
            throw;
        }
    }

    // Republish real widget snapshots into the same presenter after scrolling
    // to the end. Fresh mounts would miss stale bindings and invalid offsets.
    private async Task CheckQueueChangesAsync(string directory, List<object> results)
    {
        foreach (var (name, list, empty) in new[]
        {
            ("spotify-queue", "spotify.pinned-up-next.scroll", "spotify.pinned-up-next.empty"),
            ("spotify-dock", "spotify.pinned-up-next.scroll", "spotify.pinned-up-next.empty"),
            ("ytmusic-dock", "music.dock.queue", "music.dock.end"),
            ("music.upcoming-pin", "music.upcoming.preview", "music.upcoming.end"),
            ("music.upcoming-dock", "music.upcoming.preview", "music.upcoming.end"),
        })
        foreach (var scale in new[] { 1.0, 1.25 })
        {
            var surface = ReadPlayerFixture(Path.Combine(directory, "50", name + ".renderer.json")).Snapshot.Surface!;
            await using var view = new WidgetViewPresenter
            {
                Width = surface.MinimumWidth ?? 360,
                Height = name.EndsWith("-dock", StringComparison.Ordinal) ? double.NaN : surface.MinimumHeight ?? 420,
                MaxHeight = 680
            };
            NativeTextScaleScope.Set(view, scale);
            view.ApplyAppearance(PlatformSettings.AppearanceSettings.Default, true);
            host.Children.Add(view);
            try
            {
                string[] previous = [];
                foreach (var size in new[] { 50, 11, 10, 3, 1, 0, 1, 50 })
                {
                    var fixture = ReadPlayerFixture(Path.Combine(directory, size.ToString(), name + ".renderer.json"));
                    var model = fixture.Snapshot with { Sequence = ++sequence };
                    var widget = new BridgeWidgetDescriptor { Id = "queue-changes", Name = name, InstanceId = model.WidgetInstanceId,
                        RuntimeGeneration = "fixture-runtime", PresentationGeneration = "fixture-presentation",
                        Icon = WidgetGlyph.Music, PackageContentDigest = "" };
                    view.Apply(new WidgetPresentationFrame(new(widget.Id, widget.RuntimeGeneration, widget.PresentationGeneration,
                        1, model.WidgetInstanceId, model.Sequence, model.ActiveInputScopeId), widget, model, fixture.Styles));
                    view.UpdateLayout();
                    await Task.Delay(180);
                    var queue = Nodes(model.Root).SingleOrDefault(n => n.Id == list);
                    var ids = queue?.Children.Select(n => n.Id).ToArray() ?? [];
                    var label = $"{name} scale {scale} with {size} upcoming";
                    if (ids.Length != Math.Min(size, 10) || previous.Except(ids).Any(id => view.PlayerElementForValidation(id) != null))
                        throw new InvalidOperationException(label + " has missing or stale rows");
                    previous = ids;
                    var scroll = view.PlayerElementForValidation(list) as ScrollViewer;
                    if (size == 0)
                    {
                        var marker = PanelChildren(view).OfType<FrameworkElement>().FirstOrDefault(e =>
                            Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(e) == "Widget." + empty);
                        // Passive text can be painted without reporting IsLoaded.
                        // Inspect its actual position inside this presenter's visual tree.
                        view.UpdateLayout();
                        if (scroll != null || marker is not { Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 })
                            throw new InvalidOperationException($"{label} missing end marker or retained the list");
                        var bounds = marker.TransformToVisual(view).TransformBounds(new(0, 0, marker.ActualWidth, marker.ActualHeight));
                        if (bounds.Top < -1 || bounds.Bottom > view.ActualHeight + 1)
                            throw new InvalidOperationException($"{label} cropped end marker {bounds}");
                        await CaptureEditorBitmapAsync(view, Path.Combine(directory, $"{name}-empty-{scale}.png"));
                    }
                    else
                    {
                        if (scroll == null || view.PlayerElementForValidation(empty) != null ||
                            scroll.VerticalOffset > scroll.ScrollableHeight + 1 || scroll.ViewportHeight <= 0)
                            throw new InvalidOperationException(label + " has an invalid viewport");
                        if (size >= 10 && scroll.ScrollableHeight <= 0)
                            throw new InvalidOperationException(label + " expected scrollable rows");
                        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                        await Task.Delay(80);
                        var last = view.PlayerElementForValidation(ids[^1]) ?? throw new InvalidOperationException(label + " missing last row");
                        var rect = last.TransformToVisual(scroll).TransformBounds(new(0, 0, last.ActualWidth, last.ActualHeight));
                        var clip = WidgetScrollViewport.ContentBounds(scroll);
                        if (rect.Top < clip.Top - 1 || rect.Bottom > clip.Bottom + 1 ||
                            rect.Left < -1 || rect.Right > scroll.ActualWidth + 1)
                            throw new InvalidOperationException($"{label} clipped last row {rect} in {clip}");
                    }
                    results.Add(new { name, scale, size, count = ids.Length, view.ActualWidth, view.ActualHeight,
                        offset = scroll?.VerticalOffset, height = scroll?.ViewportHeight });
                }
            }
            finally { host.Children.Remove(view); }
        }
    }

    // Compare real exported ten-row trees at a common viewport. This isolates
    // XAML layout and scrolling from the player, broker and network.
    private async Task MeasureQueuePreviewsAsync(string directory, List<object> results)
    {
        static async Task NextFrame()
        {
            var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Tick(object? sender, object args) => frame.TrySetResult();
            CompositionTarget.Rendering += Tick;
            try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
            finally { CompositionTarget.Rendering -= Tick; }
        }
        using var process = Process.GetCurrentProcess();
        foreach (var name in new[] { "spotify-queue", "ytmusic-dock", "music.upcoming-dock", "music.upcoming-pin" })
        {
            var fixture = ReadPlayerFixture(Path.Combine(directory, name + ".renderer.json"));
            var model = fixture.Snapshot;
            var queue = Nodes(model.Root).Single(n => n.Kind == ViewNodeKind.Scroll && n.Children.Count == 10);
            var descriptor = new BridgeWidgetDescriptor { Id = "player-panel", Name = "Player panel", InstanceId = model.WidgetInstanceId,
                RuntimeGeneration = "fixture-runtime", PresentationGeneration = "fixture-presentation",
                Icon = WidgetGlyph.Music, PackageContentDigest = "" };
            var frame = new WidgetPresentationFrame(new(descriptor.Id, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, 1,
                model.WidgetInstanceId, model.Sequence, model.ActiveInputScopeId), descriptor, model, fixture.Styles);
            foreach (var scale in new[] { 1.0, 1.25 })
            {
                for (var trial = 0; trial < 6; trial++)
                {
                    await using var view = new WidgetViewPresenter { Width = 360, Height = 420 };
                    NativeTextScaleScope.Set(view, scale);
                    view.ApplyAppearance(PlatformSettings.AppearanceSettings.Default, true);
                    var allocated = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    host.Children.Add(view);
                    try
                    {
                        view.Apply(frame);
                        view.UpdateLayout();
                        var layoutMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                        await NextFrame();
                        var firstFrameMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        var scroll = view.PlayerElementForValidation(queue.Id) as ScrollViewer
                            ?? throw new InvalidOperationException(name + " has no visible queue viewport");
                        if (scroll.ScrollableHeight <= 0) throw new InvalidOperationException(name + " did not overflow");
                        process.Refresh();
                        var bytes = process.PrivateMemorySize64;
                        List<double> scrollMs = [];
                        for (var step = 1; step <= 4; step++)
                        {
                            var offset = scroll.ScrollableHeight * step / 4;
                            var move = Stopwatch.GetTimestamp();
                            scroll.ChangeView(null, offset, null, true);
                            await NextFrame();
                            if (Math.Abs(scroll.VerticalOffset - offset) > 1)
                                throw new InvalidOperationException($"{name} wanted {offset}, got {scroll.VerticalOffset}");
                            scrollMs.Add(Stopwatch.GetElapsedTime(move).TotalMilliseconds);
                        }
                        var last = view.PlayerElementForValidation(queue.Children[^1].Id)
                            ?? throw new InvalidOperationException(name + " missing tenth row");
                        var bounds = last.TransformToVisual(scroll).TransformBounds(new(0, 0, last.ActualWidth, last.ActualHeight));
                        var clip = WidgetScrollViewport.ContentBounds(scroll);
                        if (bounds.Top < clip.Top - 1 || bounds.Bottom > clip.Bottom + 1)
                            throw new InvalidOperationException($"{name} clipped last row {bounds} in {clip}");
                        results.Add(new { name, scale, trial, layoutMs, firstFrameMs, allocated, bytes, scrollMs,
                            viewport = scroll.ViewportHeight, height = scroll.ExtentHeight });
                    }
                    finally { host.Children.Remove(view); }
                }
            }
        }
    }

    internal static IEnumerable<DependencyObject> PanelChildren(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var node in PanelChildren(child)) yield return node;
        }
    }

    private static (ViewSnapshot Snapshot, Dictionary<string, BridgeNodeRenderStyles> Styles) ReadPlayerFixture(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Renderer fixture exceeds its bound.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var snapshot = SnapshotJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(document.RootElement.GetProperty("snapshot").GetRawText()));
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var styles = document.RootElement.GetProperty("renderStyles").Deserialize<Dictionary<string, BridgeNodeRenderStyles>>(options)
            ?? throw new InvalidDataException("Renderer fixture has no styles.");
        return (snapshot, styles);
    }
}
