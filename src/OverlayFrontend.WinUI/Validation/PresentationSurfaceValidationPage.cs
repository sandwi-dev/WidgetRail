using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

/// <summary>Native presentation-policy checks without keyboard injection or controller ownership.</summary>
internal sealed partial class PresentationSurfaceValidationPage : Page, IAsyncDisposable
{
    private readonly WidgetViewPresenter presenter = new();
    private readonly TextBlock status = new() { Text = "pending" };
    private readonly TaskCompletionSource releaseSlow = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource enteredSlow = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? running;
    private long sequence;
    private int checks;
    private string? failure;
    private int revisionArtworkCalls;
    private readonly TaskCompletionSource releaseRevision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource enteredRevision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool rejectRevision;
    private readonly TaskCompletionSource enteredRetired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource releaseRetired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal PresentationSurfaceValidationPage()
    {
        AutomationProperties.SetAutomationId(status, "Surfaces.Result");
        Content = new StackPanel { Spacing = 8, Children = { status, presenter } };
        presenter.Failed = error => failure = error.Message;
        presenter.ResolveArtworkAsync = async (handle, _) =>
        {
            if (handle == "missing") return null;
            if (handle == "retired") { enteredRetired.TrySetResult(); await releaseRetired.Task; return null; }
            if (handle == "revision")
            {
                ++revisionArtworkCalls;
                if (revisionArtworkCalls == 1) { enteredRevision.TrySetResult(); await releaseRevision.Task; }
                if (rejectRevision) { rejectRevision = false; throw new WidgetPresentationSessionException("presentation_stale", "Replaced fixture snapshot."); }
            }
            if (handle == "slow") { enteredSlow.TrySetResult(); await releaseSlow.Task; }
            return new WidgetEncodedArtwork(WidgetArtworkContentType.Png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jq1sAAAAASUVORK5CYII="));
        };
        Loaded += (_, _) => running ??= RunAsync();
    }
    private async Task RunAsync()
    {
        try
        {
            Apply();
            await Focus("a");
            await Until(() => Text() == "A" && BackgroundSurface()?.ArtworkSource is not null);
            ++checks;
            var wallpaper = BackgroundSurface()!;
            var decoded = wallpaper.ArtworkSource;
            try
            {
                WidgetViewPresenter.SetHighContrastStyleOverride(true);
                await Until(() => wallpaper.ContentPanel.Background is SolidColorBrush brush &&
                    brush.Color == Shell.ShellChromePalette.WindowColors().Background);
                WidgetViewPresenter.SetHighContrastStyleOverride(false);
                await Until(() => wallpaper.ContentPanel.Background is null);
                Check(ReferenceEquals(decoded, wallpaper.ArtworkSource) && Text() == "A",
                    "changing contrast preserves the focused artwork and its presentation");
            }
            finally { WidgetViewPresenter.SetHighContrastStyleOverride(null); }
            await Focus("outside");
            Check(Text() == "A", "focus leaving surface lost retained fragment");
            Apply(label: "A updated");
            await Until(() => Text() == "A updated"); ++checks;
            Apply(removeA: true);
            await Until(() => Text() == "Default"); ++checks;
            Apply(retain: false);
            await Focus("a"); await Until(() => Text() == "A");
            await Focus("outside"); await Until(() => Text() == "Default"); ++checks;
            Apply(); await Focus("a"); await Until(() => Text() == "A");
            Apply(alternate: true); await Focus("other");
            Check(Text() == "A", "inactive parent lost retained presentation");
            Apply(); await Focus("slow");
            await enteredSlow.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Focus("b"); await Until(() => Text() == "B");
            await Task.Delay(100);
            var selected = BackgroundSurface()?.ArtworkSource;
            releaseSlow.TrySetResult(); await Task.Delay(100);
            Check(ReferenceEquals(selected, BackgroundSurface()?.ArtworkSource), "late artwork replaced current source");
            await Focus("missing"); await Until(() => BackgroundSurface()?.ArtworkSource is null);
            Check(Text() == "No artwork", "missing artwork left the previous item's presentation");
            Apply(nested: true); await Focus("a");
            await Until(() => Text() == "A");
            var outer = BackgroundSurface()?.ArtworkSource;
            await Focus("b"); await Task.Delay(100);
            Check(ReferenceEquals(outer, BackgroundSurface()?.ArtworkSource), "nested opt-out leaked contribution to outer background");
            Apply(); await Focus("missing"); await Until(() => BackgroundSurface()?.ArtworkSource is null);
            await Focus("revision");
            await enteredRevision.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Apply(label: "Updated while ordinary artwork was pending");
            await Task.Delay(100);
            Check(revisionArtworkCalls == 1, "compatible snapshot restarted pending artwork");
            releaseRevision.TrySetResult();
            await Until(() => revisionArtworkCalls == 1 && BackgroundSurface()?.ArtworkSource is not null);
            var fresh = BackgroundSurface()!.ArtworkSource;
            Apply(label: "Decoded artwork stays retained"); await Task.Delay(100);
            Check(revisionArtworkCalls == 1 && ReferenceEquals(fresh, BackgroundSurface()?.ArtworkSource), "decoded artwork was refetched on an unrelated snapshot");
            await Focus("missing"); rejectRevision = true; await Focus("revision");
            await Until(() => revisionArtworkCalls == 2);
            Apply(label: "Recover stale admission");
            await Until(() => revisionArtworkCalls == 3 && BackgroundSurface()?.ArtworkSource is not null);
            Check(failure is null, "normal snapshot replacement became a widget error");
            var retainedBackground = BackgroundSurface()!.ArtworkSource;
            var sourceEpoch = 1;
            presenter.ArtworkAuthorityCurrent = () => sourceEpoch == 1;
            await Focus("retired");
            await enteredRetired.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(ReferenceEquals(retainedBackground, BackgroundSurface()!.ArtworkSource), "pending background demand cleared retained pixels");
            sourceEpoch = 2;
            releaseRetired.TrySetResult();
            await Task.Delay(100);
            Check(ReferenceEquals(retainedBackground, BackgroundSurface()!.ArtworkSource), "retired source's null completion cleared retained background pixels");
            presenter.ArtworkAuthorityCurrent = null;
            await Focus("missing");
            await Until(() => BackgroundSurface()!.ArtworkSource is null);
            Check(failure is null, "retired background demand became a widget failure");
            Check(failure is null, failure ?? "unknown presenter error");
            await BackgroundRetentionAsync();
            await ArtworkMotionAsync();
            await NestedScopeArtworkMotionAsync();
            await FocusSurfaceLayoutAsync();
            await FocusSelectionMotionAsync();
            status.Text = $"passed:{checks}";
        }
        catch (Exception error) { releaseSlow.TrySetResult(); releaseRevision.TrySetResult(); releaseRetired.TrySetResult(); status.Text = "failed:" + error.Message; }
    }
    private async Task FocusSelectionMotionAsync()
    {
        var full = WidgetRail.PlatformSettings.AppearanceSettings.Default with { Motion = WidgetRail.PlatformSettings.MotionPreference.Full };
        presenter.ApplyAppearance(full, true);
        Apply(selectionMotion: true);
        await Focus("a");
        var surface = Descendants(presenter).OfType<WidgetPresentationSurface>().Single(s => s.Fragment is not null);
        await Until(() => Text() == "A" && surface.FragmentPlayback != null);
        var first = surface.FragmentPlayback!;
        Apply(label: "Updated", selectionMotion: true);
        await Until(() => Text() == "Updated");
        Check(ReferenceEquals(surface.FragmentPlayback, first), "same-source refresh replayed the summary entrance");
        await Focus("b");
        await Until(() => Text() == "B" && !ReferenceEquals(surface.FragmentPlayback, first));
        var second = surface.FragmentPlayback!;
        await Focus("a");
        await Until(() => Text() == "Updated" && !ReferenceEquals(surface.FragmentPlayback, second));
        Check(await second == Motion.WidgetMotionOutcome.Superseded, "rapid selection did not replace the previous entrance");
        var latest = surface.FragmentPlayback!;
        Check(await latest == Motion.WidgetMotionOutcome.Completed, "latest summary failed to settle");
        presenter.ApplyAppearance(full with { Motion = WidgetRail.PlatformSettings.MotionPreference.Reduced }, true);
        await Focus("b");
        Check(Text() == "B" && ReferenceEquals(surface.FragmentPlayback, latest), "reduced motion animated a selection");
        presenter.ApplyAppearance(full, true);
    }

    private void Apply(bool retain = true, bool removeA = false, string label = "A", bool alternate = false, bool nested = false, bool selectionMotion = false)
    {
        ViewNode Item(string id, string text) => new() { Id = id, Kind = ViewNodeKind.Button, Text = text, ActionId = id,
            FocusBackgroundArtworkHandle = id, FocusPresentation = new() { Id = id + ".summary", Kind = ViewNodeKind.Text, Text = text } };
        var items = new List<ViewNode> { Item("b", "B"), Item("slow", "Slow"), Item("missing", "No artwork"), Item("revision", "Snapshot artwork"), Item("retired", "Retired artwork") };
        if (!removeA) items.Insert(0, Item("a", label));
        ViewNode content = new() { Id = "items", Kind = ViewNodeKind.Row, Children = items };
        if (nested) content = new() { Id = "nested", Kind = ViewNodeKind.BackgroundSurface, Children = (ViewNode[])[content] };
        var snapshot = new ViewSnapshot
        {
            WidgetInstanceId = "surface.instance", Sequence = ++sequence, ActiveInputScopeId = alternate ? "other-scope" : "root", InitialFocusId = alternate ? "other" : "b",
            Root = new() { Id = "root", Kind = ViewNodeKind.Stack, Children = (ViewNode[])[
                new() { Id = "background", Kind = ViewNodeKind.BackgroundSurface, RetainLastPresentation = false, ArtworkHandle = "fallback", ImageFit = ImageFit.Cover, UsesFocusedDescendantArtwork = true, Children = (ViewNode[])[
                    new() { Id = "fragment", Kind = ViewNodeKind.FocusPresentationSurface, RetainLastPresentation = retain,
                        FocusSelectionMotion = selectionMotion ? "summary" : null,
                        DefaultFocusPresentation = new() { Id = "fallback-summary", Kind = ViewNodeKind.Text, Text = "Default" }, Children = (ViewNode[])[content] }] },
                new() { Id = "outside", Kind = ViewNodeKind.Button, Text = "Outside", ActionId = "outside" },
                new() { Id = "other-scope", Kind = ViewNodeKind.Stack, InputScopeId = "other-scope", Children = (ViewNode[])[
                    new() { Id = "other", Kind = ViewNodeKind.Button, Text = "Other scope", ActionId = "other" }] }] },
        };
        if (selectionMotion)
        {
            var package = WidgetRail.WidgetStyling.WrssParser.Parse("@motion summary { duration: 450ms; 0% { offset-y: 6px; opacity: .85; } 100% { opacity: 1; } }", "motion.wrss");
            var theme = WidgetRail.WidgetStyling.WrssThemeCompiler.Compile(new[] { package.Document }).Theme!;
            Present(snapshot, styles: BridgeRenderStyleResolver.Resolve(snapshot, theme));
        }
        else Present(snapshot);
    }
    private void Present(ViewSnapshot snapshot, string runtime = "runtime", IReadOnlyDictionary<string, BridgeNodeRenderStyles>? styles = null)
    {
        var descriptor = new BridgeWidgetDescriptor { Id = "surface", Name = "Surface", InstanceId = snapshot.WidgetInstanceId,
            RuntimeGeneration = runtime, PresentationGeneration = "presentation", Icon = WidgetGlyph.Connection, PackageContentDigest = "" };
        var errors = ViewSnapshotValidator.Validate(snapshot);
        if (errors.Count != 0) throw new InvalidOperationException(string.Join("; ", errors.Select(error => error.Path + ":" + error.Message)));
        presenter.Apply(new(new(descriptor.Id, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, 1,
            snapshot.WidgetInstanceId, sequence, snapshot.ActiveInputScopeId), descriptor,
            SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot)), styles ?? new Dictionary<string, BridgeNodeRenderStyles>()));
    }
    private async Task Focus(string id)
    {
        await Until(() => Descendants(presenter).OfType<Button>().Any(button => AutomationProperties.GetAutomationId(button) == "Widget." + id && button.IsLoaded));
        // Let the presenter's queued initial/group entry finish before the test
        // sends its own navigation intent; otherwise it can overwrite this focus.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => entered.SetResult()))
            throw new InvalidOperationException("Surface fixture dispatcher stopped.");
        await entered.Task;
        var target = Descendants(presenter).OfType<Button>().Single(button => button.IsHitTestVisible &&
            AutomationProperties.GetAutomationId(button) == "Widget." + id);
        if (!target.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Surface fixture could not focus " + id);
        await Task.Delay(50);
    }
    private string? Text() => Descendants(presenter).OfType<WidgetPresentationSurface>().SingleOrDefault(surface => surface.Fragment is not null) is { Fragment: { } fragment }
        ? Descendants(fragment).OfType<TextBlock>().FirstOrDefault()?.Text : null;
    private WidgetPresentationSurface? BackgroundSurface() => Descendants(presenter).OfType<WidgetPresentationSurface>().FirstOrDefault(surface => AutomationProperties.GetAutomationId(surface) == "Widget.background");
    private void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); ++checks; }
    private static async Task Until(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? waiting = null)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition()) { if (Environment.TickCount64 > deadline) throw new TimeoutException("Surface condition did not settle: " + waiting); await Task.Delay(20); }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); ++index)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    public async ValueTask DisposeAsync() { releaseSlow.TrySetResult(); releaseRevision.TrySetResult(); releaseRetired.TrySetResult(); if (running is not null) await running; await presenter.DisposeAsync(); }
}
