using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetStatusBadges
{
    internal WidgetStatus CurrentPaint => rendered?.Status ?? default;
}

internal sealed partial class WidgetCatalogItemContent
{
    internal Task? ValidationCoverGate;
    internal long FallbackDeadline => cover?.FallbackAt ?? 0;
    internal WidgetStatus BadgePaint => badges.CurrentPaint;
    internal ImageSource? CoverForValidation => decoration?.DockArtwork;
    internal bool IsWideForValidation => wideFragment && clip is { ActualWidth: > 30 } && coverFrame?.Visibility == Microsoft.UI.Xaml.Visibility.Visible;
    internal bool BadgeHasRoom => clip != null && clip.ActualWidth + clip.Margin.Left + badges.TrailingInset() <= slotWidth + 1;
    internal double RenderedLensScale => lens.Scale.X;
    internal bool HasLiveFragment => decoration != null;
    internal WidgetViewPresenter? LivePresenter => decoration;
    internal bool ClockRunning => clock?.IsRunning == true;
}

internal sealed partial class OverlayShellPage
{
    private async Task ValidateLiveArtworkAsync(string path, List<string> checks)
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lK3Q7wAAAABJRU5ErkJggg==";
        var reads = new List<string>();
        var label = "settings";
        WidgetCatalogItemContent? Tile() => statusTiles.FirstOrDefault(t => t.IsLoaded && t.Descriptor?.Id == label);
        async Task Until(Func<bool> condition, string name)
        {
            var limit = Environment.TickCount64 + 6000;
            while (!condition())
            {
                if (Environment.TickCount64 > limit) throw new TimeoutException($"{name} reads {reads.Count} width {Tile()?.ActualWidth} requested {dockMeasures.GetValueOrDefault(label)?.Requested}");
                await Task.Delay(10);
            }
            checks.Add(name);
        }
        await Until(() => Tile() != null && owner?.Session.GetState(label)?.LastGood != null, "Native rail ready");
        var frame = owner!.Session.GetState(label)!.LastGood!;
        var item = Tile()!.Descriptor!;
        var effect = new WidgetHostEffectAuthority(item.Id, item.InstanceId, item.RuntimeGeneration, frame.Authority.SessionGeneration);
        var empty = new Dictionary<string, BridgeComputedStyleValue>();
        var run = frame.Authority.WorkerRun ?? new BridgeWorkerRun(1, 1);
        var styles = new Dictionary<string, BridgeNodeRenderStyles> { ["image"] = new() { Base = empty, Focused = empty, Pressed = empty } };
        long sequence = 0;
        void Publish(string? url, bool trusted = true, bool wide = false, string track = "Night Drive", string artist = "After Hours",
            bool leadingSymbol = false, int elapsed = 40, int minimum = 0, bool graph = false)
        {
            var icon = url == null ? null : new RailIcon(new() { Id = "image", Kind = ViewNodeKind.Image, ImageSource = url, ImageFit = ImageFit.Cover,
                ImageIsPublicMedia = url.StartsWith("https:"), AccessibilityLabel = "Cover" }, "Playing");
            if (wide && icon != null)
            {
                var details = new ViewNode { Id = "wide", Kind = ViewNodeKind.Grid,
                    GridLayout = new() { Rows = (GridTrackDefinition[])[new(), new(), new(GridTrackSizing.Pixel, 5)], Columns = (GridTrackDefinition[])[new()] },
                    Children = (ViewNode[])[new() { Id = "song", Kind = ViewNodeKind.Text, Text = track },
                        new() { Id = "artist", Kind = ViewNodeKind.Text, Text = artist, GridCell = new(1) },
                        new() { Id = "time", Kind = ViewNodeKind.Progress, Value = elapsed, Maximum = 60,
                            AccessibilityLabel = "Elapsed", GridCell = new(2) }] };
                if (leadingSymbol)
                {
                    icon = new RailIcon(new() { Id = "image", Kind = ViewNodeKind.Text, Text = "1" }, "Voice");
                    details = details with
                    {
                        GridLayout = new() { Rows = (GridTrackDefinition[])[new(), new()], Columns = (GridTrackDefinition[])[new(GridTrackSizing.Pixel, 32), new()] },
                        Children = (ViewNode[])[new() { Id = "symbol", Kind = ViewNodeKind.Icon, Glyph = WidgetGlyph.Volume,
                                GridCell = new(0, 0, 2, 1), AccessibilityLabel = "Voice" },
                            new() { Id = "song", Kind = ViewNodeKind.Text, Text = track, GridCell = new(0, 1) },
                            new() { Id = "artist", Kind = ViewNodeKind.Text, Text = artist, GridCell = new(1, 1) }]
                    };
                }
                if (graph)
                    details = details with { Children = (ViewNode[])[details.Children[0], new() { Id = "artist", Kind = ViewNodeKind.LineGraph,
                        GridCell = new(1), AccessibilityLabel = "Usage",
                        Graph = new((GraphPoint[])[new(-2, 15), new(-1, 86), new(0, 63)], -2, 0, 0, 100) }] };
                icon = icon with { WideWidth = graph ? 152 : leadingSymbol ? 182 : 172, WideRoot = details,
                    ProgressTimestamp = leadingSymbol || graph ? null : Environment.TickCount64,
                    AccessibleName = $"{track} by {artist}", ToolTip = $"{track} — {artist}" };
                foreach (var id in new[] { "wide", "song", "artist", "time", "symbol" })
                {
                    var props = new Dictionary<string, BridgeComputedStyleValue>();
                    if (id is "song" or "artist")
                        props["font-size"] = new() { Kind = WidgetRail.WidgetStyling.WrssValueKind.Length, Unit = "px",
                            Text = id == "song" ? "13px" : "12px", Number = id == "song" ? 13 : 12 };
                    if (id is "song" or "artist")
                    {
                        props["max-lines"] = new() { Kind = WidgetRail.WidgetStyling.WrssValueKind.Integer, Text = "1", Number = 1 };
                        if (id == "song") props["text-overflow"] = new() { Kind = WidgetRail.WidgetStyling.WrssValueKind.Keyword, Text = "ellipsis" };
                    }
                    if (id == "wide" && minimum > 0)
                        props["min-width"] = new() { Kind = WidgetRail.WidgetStyling.WrssValueKind.Length,
                            Unit = "px", Text = minimum + "px", Number = minimum };
                    styles[id] = new() { Base = props, Focused = props, Pressed = props };
                }
            }
            if (icon?.IsValid() == false) throw new InvalidOperationException("Invalid artwork fixture " + string.Join(", ", ViewSnapshotValidator.Validate(icon.ToSnapshot())));
            ReceiveWidgetActivity(this, new(new(effect, new WidgetActivity(LocalAudio: wide && !leadingSymbol && !graph) { Icon = icon })
                { WorkerRun = run, Sequence = ++sequence, IconStyles = new Dictionary<string, BridgeNodeRenderStyles>(styles), CanLoadPublicIcon = trusted }));
        }
        async Task ValidateHandoffAsync()
        {
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            var tile = Tile()!;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            tile.ValidationCoverGate = gate.Task;
            try
            {
                Publish("https://example.org/slow", wide: true);
                await Until(() => tile.AwaitingLiveVisual, "Admitted cover begins one bounded handoff");
                var deadline = tile.FallbackDeadline;
                if (tile.BadgePaint.Audio || !StatusFor(item).Audio)
                    throw new InvalidOperationException("Audio state was delayed or redundant badge was painted");
                tile.SetStatus(new(Pending: 5, Recording: true, Audio: true), palette, true);
                if (tile.BadgePaint is not { Pending: 5, Recording: true, Audio: false })
                    throw new InvalidOperationException("Notification or recording delayed");
                tile.SetStatus(new(RemotePlayback: true), palette);
                if (!tile.BadgePaint.RemotePlayback) throw new InvalidOperationException("Remote status delayed");
                Publish("https://example.org/replaced", wide: true);
                await Until(() => reportedActivities[label].Activity.Icon?.ImageNode()?.ImageSource?.EndsWith("/replaced") == true,
                    "Rapid replacement delivered");
                if (tile.FallbackDeadline != 0 && tile.FallbackDeadline != deadline)
                    throw new InvalidOperationException("Replacement extended grace");
                await Until(() => !tile.AwaitingLiveVisual && tile.BadgePaint.Audio, "Slow cover falls back without another publication");
                gate.SetResult();
                await Until(() => tile.CoverForValidation != null && !tile.BadgePaint.Audio, "Late cover replaces fallback");
                Publish(null);
                await Until(() => !tile.HasLiveFragment && !tile.BadgePaint.Audio && dockRun == null, "Atomic pause clears the visual");
                tile.ValidationCoverGate = null;
                Publish("https://example.org/failed", wide: true);
                await Until(() => reads.Contains("/failed") && tile.BadgePaint.Audio, "Failed cover restores fallback");
                Publish(null);
                await Until(() => !tile.HasLiveFragment && !tile.BadgePaint.Audio && dockRun == null, "Failed publication retired");
                tile.ValidationCoverGate = new TaskCompletionSource().Task;
                Publish("https://example.org/canceled", wide: true);
                await Until(() => tile.AwaitingLiveVisual, "New handoff after failure");
                Publish(null);
                await Until(() => !tile.AwaitingLiveVisual && !tile.HasLiveFragment, "Clear cancels handoff");
                await Task.Delay(230);
                if (tile.BadgePaint.Audio || tile.HasLiveFragment || reads.Contains("/canceled"))
                    throw new InvalidOperationException("A retired handoff resurfaced");
                await Until(() => dockRun == null && !reportedActivities.ContainsKey(label), "Visual retirement settled");
            }
            finally { tile.ValidationCoverGate = null; gate.TrySetResult(); }
        }
        NativeArtworkStream.ValidationPublicImage = uri =>
        {
            reads.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == "/failed") throw new InvalidDataException();
            return Convert.FromBase64String(png);
        };
        try
        {
            await ValidateHandoffAsync();
            reads.Clear();
            Publish("https://example.org/denied", false);
            await Task.Delay(200);
            if (reads.Count != 0 || Tile()!.HasLiveFragment) throw new InvalidOperationException("Unapproved network access");
            var barAppearance = Appearance;
            Appearance = barAppearance with { Motion = WidgetRail.PlatformSettings.MotionPreference.Full };
            var music = MusicMotionForValidation();
            var waves = music.Icon.ProgressTimestamp == null;
            int expectedLoops = waves ? 4 : 3;
            void Animate() => ReceiveWidgetActivity(this, new(new(effect, new WidgetActivity(LocalAudio: true) { Icon = music.Icon })
                { WorkerRun = run, Sequence = ++sequence, IconStyles = music.Styles, CanLoadPublicIcon = true }));
            Animate();
            await Until(() => Tile()?.LivePresenter?.RunningAnimations == expectedLoops && Tile()!.ClockRunning == !waves,
                "Visible music motion respects the playback clock declaration");
            if (waves)
            {
                // The compact and wide variants are different fragments. Wait for
                // the cover and initial expansion before testing a same-size update.
                await Until(() => dockRun == null && Tile()?.IsWideForValidation == true &&
                    Tile()!.CoverForValidation != null && Tile()!.LivePresenter?.RunningAnimations == expectedLoops,
                    "Music cover and wide fragment ready");
            }
            var live = Tile()!.LivePresenter!;
            var starts = live.ElementStarts;
            Animate();
            await Task.Delay(200);
            if (live.ElementStarts != starts) throw new InvalidOperationException("Motion restarted on a status report");
            await File.WriteAllTextAsync(path + ".bars.ready", "visible");
            await Task.Delay(waves ? 4000 : 1800);
            if (live.RunningAnimations != expectedLoops || live.ElementStarts != starts)
                throw new InvalidOperationException("Loop lost after two periods");
            await CaptureSettingsListAsync(RailRegion, path + ".bars.png");
            Appearance = Appearance with { Motion = WidgetRail.PlatformSettings.MotionPreference.Reduced };
            QueueWidgetStatusRefresh();
            await Until(() => live.RunningAnimations == 0, "Reduced motion stops existing loops");
            await CaptureSettingsListAsync(RailRegion, path + ".reduced.png");
            Appearance = Appearance with { Motion = WidgetRail.PlatformSettings.MotionPreference.Full };
            QueueWidgetStatusRefresh();
            await Until(() => live.RunningAnimations == expectedLoops, "Full motion resumes loops");
            if (waves)
            {
                var originalMusicDock = dock;
                await ChangeDockAsync(dock.WithIconWidth(label, "Compact"), label);
                await Until(() => dockRun == null && !Tile()!.IsWideForValidation &&
                    live.RunningAnimations == expectedLoops && !Tile()!.ClockRunning, "Compact waves replace wide waves without extra loops");
                await CaptureSettingsListAsync(RailRegion, path + ".compact.png");
                await ChangeDockAsync(originalMusicDock, label);
                await Until(() => dockRun == null && Tile()!.IsWideForValidation &&
                    live.RunningAnimations == expectedLoops, "Wide waves return after compact mode");
            }
            SetVisible(false, retainExitPresentation: true);
            if (live.RunningAnimations != 0 || Tile()?.ClockRunning == true)
                throw new InvalidOperationException("Hidden rail still animating");
            await Task.Delay(350);
            if (live.RunningAnimations != 0) throw new InvalidOperationException("Hidden animation restarted");
            CompleteExitPresentation();
            await Until(() => Tile()?.HasLiveFragment == false, "Hidden rail releases animation targets");
            SetVisible(true);
            await Until(() => Tile()?.LivePresenter?.RunningAnimations == expectedLoops, "Reopen starts only the visible animations");
            Publish(null);
            await Until(() => Tile()?.HasLiveFragment == false, "Clearing live report retires motion");
            Appearance = barAppearance;
            if (waves)
            {
                var requested = new Uri(music.Icon.ImageNode()!.ImageSource!).AbsolutePath;
                if (reads.Count == 0 || reads.Any(p => p != requested)) throw new InvalidOperationException("Unexpected music artwork request");
                reads.Clear();
            }
            await Until(() => dockRun == null, "After animation test");
            Publish("https://example.org/first");
            await Until(() => Tile()?.CoverForValidation != null, "Independent cover without a page image");
            var initial = Tile()!.CoverForValidation;
            Publish("https://example.org/first");
            await Task.Delay(140);
            if (reads.Count != 1 || Tile()!.CoverForValidation != initial) throw new InvalidOperationException("Repeated download");
            Publish("https://example.org/skip");
            await Task.Delay(25);
            if (Tile()!.CoverForValidation != initial) throw new InvalidOperationException("Fallback flash during replacement");
            Publish("https://example.org/next");
            await Until(() => Tile()?.CoverForValidation is { } pixels && pixels != initial, "Skipped song cancelled and new cover replaced in place");
            if (!reads.SequenceEqual(new[] { "/first", "/next" })) throw new InvalidOperationException("Stale fetch");
            Publish("https://example.org/failed");
            await Until(() => Tile()?.HasLiveFragment == false, "Failed cover restores app icon");
            Publish("data:image/png;base64," + png, false);
            await Until(() => Tile()?.CoverForValidation != null, "Inline PNG works without network authorization");
            var retained = Tile()!.CoverForValidation;
            SetVisible(false, retainExitPresentation: true);
            Publish(null);
            await Task.Delay(80);
            if (Tile()?.CoverForValidation != retained) throw new InvalidOperationException("Exit flash");
            checks.Add("Outgoing icon stayed painted through logical hide and clear");
            CompleteExitPresentation();
            await Until(() => Tile()?.HasLiveFragment == false, "Physical hide retires visual");
            Publish("https://example.org/hidden");
            await Task.Delay(200);
            if (reads.Count != 3) throw new InvalidOperationException("Hidden cover was requested");
            SetVisible(true);
            await Until(() => Tile()?.CoverForValidation != null && reads.Last() == "/hidden", "Reopen uses newest publication");
            Publish(null);
            await Until(() => Tile()?.HasLiveFragment == false, "Explicit clear releases pixels");
            var original = dock;
            lensPointer = 26;
            Publish("https://example.org/wide", wide: true);
            await Until(() => Tile()?.CoverForValidation != null, "Artwork loads under a stationary pointer");
            if (Tile()!.ActualWidth > 64) throw new InvalidOperationException("Pointer target moved");
            lensPointer = null;
            QueueWidgetStatusRefresh();
            await Until(() => Tile()?.IsWideForValidation == true && Tray.ContainerFromItem(item) is Microsoft.UI.Xaml.FrameworkElement { ActualWidth: >= 128 and <= 172 },
                "Automatic expands on pointer exit with one live layout");
            var pixels = Tile()!.CoverForValidation;
            var naturalWidth = Tile()!.ActualWidth;
            checks.Add($"Music width {naturalWidth} of 172");
            if (naturalWidth >= 172) throw new InvalidOperationException("Short title did not release any width");
            var measures = dockMeasures[label].Measurements;
            for (var step = 1; step <= 5; ++step)
            {
                Publish("https://example.org/wide", wide: true, elapsed: 40 + step);
                await Task.Delay(50);
            }
            if (dockMeasures[label].Measurements != measures || Tile()!.ActualWidth != naturalWidth)
                throw new InvalidOperationException("Progress ticks caused measurements or geometry changes");
            checks.Add("Five progress reports reuse the same measurements");
            await Task.Delay(250);
            var sample = statusTiles.Single(t => t.Descriptor?.Id == "capture-library");
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            var replay = new WidgetStatus(Recording: true);
            var slot = (Microsoft.UI.Xaml.Controls.ListViewItem)Tray.ContainerFromItem(sample.Descriptor);
            var compactTrayWidth = Tray.Width;
            Tray.Width += 64;
            slot.Width = 128;
            sample.SetSlotWidth(128);
            sample.SetReplayRing(1);
            sample.SetWideCaption(1, 60, palette, replay, false);
            sample.SetStatus(replay, palette);
            await Task.Delay(170);
            await CaptureSettingsListAsync(RailRegion, path + ".wide.png");
            if (!sample.ReplayReady(1)) throw new InvalidOperationException("Replay ring absent");
            Tray.Width = compactTrayWidth;
            slot.Width = 64;
            sample.SetSlotWidth(64);
            sample.SetReplayRing(null);
            checks.Add("Mixed replay readiness and track details");
            static bool Advanced(Microsoft.UI.Xaml.DependencyObject node)
            {
                if (node is Microsoft.UI.Xaml.Controls.ProgressBar { Value: > 40.5 }) return true;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (Advanced(VisualTreeHelper.GetChild(node, i))) return true;
                return false;
            }
            await Until(() => Advanced(Tile()!), "Local wide progress");
            foreach (var position in new[] { WidgetRail.PlatformSettings.OverlayPosition.BottomLeft, WidgetRail.PlatformSettings.OverlayPosition.Center })
            {
                Appearance = Appearance with { OverlayPosition = position };
                ConfigureRail(railAvailable);
                await Task.Delay(150);
                var x = RailStatusGroup.TransformToVisual(DockSurface).TransformPoint(default).X;
                var inset = position == WidgetRail.PlatformSettings.OverlayPosition.BottomLeft ? x :
                    DockSurface.ActualWidth - x - RailStatusGroup.ActualWidth;
                if (inset < 15 || inset > 17) throw new InvalidOperationException($"Missing dock inset {position} {inset}");
            }
            checks.Add("System controls inset on both sides");
            string? Hint() => (Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(
                Tray.ContainerFromItem(item)) as Microsoft.UI.Xaml.Controls.ToolTip)?.Content as string;
            string Spoken() => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Tray.ContainerFromItem(item));
            await Until(() => Hint() == item.Name && Spoken() == $"{item.Name}. Playing audio. Night Drive by After Hours",
                "Fitting track uses only the name visually and retains full spoken detail");
            await ChangeDockAsync(original.WithIconWidth(label, "Compact"), label);
            await Until(() => Tile() is { ActualWidth: 64, IsWideForValidation: false }, "Compact keeps square target");
            await Until(() => Hint() == $"{item.Name} · Night Drive — After Hours" && Spoken().Contains("Night Drive by After Hours"),
                "Compact tooltip expands without a narration change");
            await ChangeDockAsync(original.WithIconWidth(label, "Wide"), label);
            await Until(() => Tile()?.IsWideForValidation == true, "Wide restores track details");
            var widePreference = dock;
            var savedAppearance = Appearance;
            Appearance = Appearance with { Motion = WidgetRail.PlatformSettings.MotionPreference.Full, WidgetAnimationSpeed = 1 };
            var originalTile = Tile();
            ShowControllerProfile("Desk controls", "ChatGPT");
            await Until(() => statusTiles.Any(t => t.Descriptor?.Id == "controller-mapper" && t.ActualWidth is >= 128 and <= 164),
                "Two live tiles before customization");
            foreach (var preference in new[] {
                widePreference with { Gap = 24 }, widePreference with { Gap = 6, Size = 48 },
                widePreference with { Gap = 18, Size = 28, Style = "Solid", Magnification = 0 },
                widePreference with { Gap = 10, Size = 34, Style = "Minimal", CenterSelection = false, Magnification = 50 },
                widePreference with { Size = 44 },
                widePreference })
            {
                await ChangeDockAsync(preference, label);
                await Task.Delay(240);
                var layout = dockLayout!;
                if (dock != preference || (preference.Style == "Minimal") != (DockSurface.Paint.BorderThickness.Left == 0) ||
                    (preference.Style != "Floating" && DockSurface.HasDesktopAcrylic))
                    throw new InvalidOperationException("Dock preference or appearance did not apply");
                if (Math.Abs(layout.Gap - preference.Gap) > 1 || Tile()?.IsWideForValidation != true)
                    throw new InvalidOperationException($"Live tile lost on {preference.Gap} spacing, gap {layout.Gap}, " +
                        $"width {Tile()?.ActualWidth}, wide {Tile()?.IsWideForValidation}, reads {reads.Count}");
                for (int i = 0; i < layout.Count; i++)
                {
                    var target = (Microsoft.UI.Xaml.Controls.ListViewItem)Tray.ContainerFromIndex(i);
                    var tile = statusTiles.Single(t => t.IsLoaded && t.Descriptor?.Id == layout.Requests[i].Id);
                    if (Math.Abs(target.ActualWidth - layout.Width(i)) > 1 || Math.Abs(tile.ActualWidth - layout.Width(i)) > 1 ||
                        Math.Abs(target.Margin.Left * 2 - layout.Gap) > 1 || Math.Abs(tile.IconSize - RailIconSize) > .1)
                        throw new InvalidOperationException($"Inconsistent slot {i} on gap {preference.Gap}: native {target.ActualWidth}, " +
                            $"content {tile.ActualWidth}, layout {layout.Width(i)}, margin {target.Margin.Left}, icon {tile.IconSize}/{RailIconSize}");
                }
            }
            checks.Add("Mixed tile widths, margins and icon sizes survive customization");
            await Until(() => dockRun == null, "Customization settles");
            // Start and reverse on the UI thread. Disk writes can exceed the
            // whole animation and would turn this into a second settled change.
            dock = widePreference.WithIconWidth(label, "Compact");
            ProjectDock();
            if (dockRun == null) throw new InvalidOperationException("No live tile collapse");
            await Task.Delay(55);
            dock = widePreference;
            ProjectDock();
            if (dockRun == null || dockRun.From.Widths[RailItems.IndexOf(item)] <= 64)
                throw new InvalidOperationException("Reversal jumped to compact");
            await Until(() => dockRun == null && Tile()?.IsWideForValidation == true, "Interrupted collapse reopens in place");
            if (!ReferenceEquals(originalTile, Tile())) throw new InvalidOperationException("Tile was recreated");
            await CaptureSettingsListAsync(RailRegion, path + ".customized.png");
            Appearance = Appearance with { Motion = WidgetRail.PlatformSettings.MotionPreference.Reduced };
            await ChangeDockAsync(widePreference with { Gap = 10 }, label);
            if (dockRun != null) throw new InvalidOperationException("Reduced motion moved the rail");
            await ChangeDockAsync(widePreference, label);
            Appearance = savedAppearance;
            checks.Add("Reduced motion changes spacing without animation");
            ShowControllerProfile(null, null);
            const string longArtist = "After Hours featuring a very long list of guest artists";
            Publish("https://example.org/wide", wide: true, artist: longArtist);
            await Until(() => Hint() == $"{item.Name} · Night Drive — {longArtist}" && Spoken().EndsWith("by " + longArtist),
                "A clipped artist reveals the full track and artist");
            const string longTrack = "Night Drive extended version with additional remixes";
            Publish("https://example.org/wide", wide: true, track: longTrack);
            await Until(() => Hint() == $"{item.Name} · {longTrack} — After Hours" && Spoken().Contains(longTrack),
                "A clipped title also reveals both lines");
            await Until(() => Tile()!.ActualWidth == 172, "Long content reaches requested ceiling");
            Publish("https://example.org/wide", wide: true);
            await Until(() => Hint() == item.Name && Spoken().EndsWith("by After Hours"), "Short replacement removes stale detail");
            await Task.Delay(160);
            if (Tile()!.ActualWidth != 172) throw new InvalidOperationException("Transient label collapsed the tile");
            await Until(() => Math.Abs(Tile()!.ActualWidth - naturalWidth) <= 1 && dockRun == null, "Stable short content returns to fitted width");
            if (reads.Count != 5 || Tile()!.CoverForValidation != pixels) throw new InvalidOperationException("Width change reloaded artwork");
            await ChangeDockAsync(widePreference with { LiveIcons = false }, label);
            await Until(() => Tile() is { ActualWidth: 64, HasLiveFragment: false } && Hint() == Spoken(),
                "Turning off live icons clears both detail and extra width");
            await ChangeDockAsync(widePreference, label);
            await Until(() => Tile()?.IsWideForValidation == true && Hint() == item.Name,
                "Re-enabling restores the current report");
            lensPointer = dockLayout!.Mid(0);
            UpdateDockLens();
            if (Tile()!.RenderedLensScale <= 1 || Math.Abs(Tile()!.ActualWidth - naturalWidth) > 1)
                throw new InvalidOperationException("Wide magnification or hit bounds");
            checks.Add("Wide magnification keeps the native target fixed");
            Publish(null);
            await Until(() => Tile() is { HasLiveFragment: false }, "Paused playback clears details under pointer");
            lensPointer = null;
            QueueWidgetStatusRefresh();
            await Until(() => Tile() is { ActualWidth: 64, HasLiveFragment: false }, "Idle Wide tile releases its width");
            await ChangeDockAsync(original, label);
            await Until(() => Tile() is { ActualWidth: 64 }, "Automatic restores compact idle layout");
            ShowControllerProfile("Desk controls", "ChatGPT");
            label = "controller-mapper";
            await Until(() => Tile()?.ActualWidth is >= 128 and <= 164, "Active mapping expands without opening the editor");
            checks.Add($"Mapper width {Tile()!.ActualWidth} of 164");
            ShowControllerProfile(null, null);
            await Until(() => Tile()?.ActualWidth == 64, "Default mapping returns to compact");
            label = item.Id;
            void Call(string text, int minimum = 0) =>
                Publish("call", wide: true, track: "Lobby", artist: text, leadingSymbol: true, minimum: minimum);
            Call("1 in call · Muted");
            await Until(() => Tile()?.ActualWidth is >= 128 and < 182 && Tile()!.ShowsCompleteDetails && dockRun == null,
                "Call caption with leading icon fits both lines");
            var callWidth = Tile()!.ActualWidth;
            checks.Add($"Call width {callWidth} of 182");
            await CaptureSettingsListAsync(RailRegion, path + ".call.png");
            var callReport = reportedActivities[label];
            ReceiveWidgetActivity(this, new(callReport with { Sequence = ++sequence,
                Activity = callReport.Activity with { LocalAudio = true } }));
            await Until(() => Tile()!.BadgeHasRoom && Tile()!.ActualWidth == callWidth &&
                reportedActivities[label].Activity.LocalAudio, "Transient badge has space without moving the dock");
            await Task.Delay(100);
            if (!Tile()!.BadgeHasRoom || Tile()!.ActualWidth != callWidth)
                throw new InvalidOperationException("Badge overlaps the call caption");
            Call("2 in call · Muted");
            await Task.Delay(240);
            if (Tile()!.ActualWidth != callWidth || dockRun != null) throw new InvalidOperationException("Call count jitter");
            lensPointer = 24;
            Call("2 in call · Reconnecting");
            await Task.Delay(200);
            if (Tile()!.ActualWidth != callWidth) throw new InvalidOperationException("Resize under pointer");
            lensPointer = null;
            QueueWidgetStatusRefresh();
            await Until(() => SlotWidth(item) == 182 && Math.Abs(Tile()!.ActualWidth - 182) < 1 && dockRun == null, "Longer call status grows on pointer exit");
            Call("1 in call · Muted", 164);
            await Task.Delay(1250);
            if (SlotWidth(item) != 182 || Math.Abs(Tile()!.ActualWidth - 182) > 1) throw new InvalidOperationException("WRSS minimum width ignored");
            Publish(null);
            await Until(() => Tile()!.ActualWidth == 64 && !dockMeasures.ContainsKey(label), "Retirement drops width state");
            Publish("https://example.org/wide", wide: true, track: "GPU 8%", graph: true);
            await Until(() => Tile()!.ActualWidth == 152 && dockRun == null, "Graph uses fixed plotting width");
            Publish("https://example.org/wide", wide: true, track: "GPU 100%", graph: true);
            await Task.Delay(230);
            if (Tile()!.ActualWidth != 152 || dockRun != null || dockMeasures[label].Measurements != 0)
                throw new InvalidOperationException("Graph resized with its reading");
            Publish(null);
            await Until(() => !dockMeasures.ContainsKey(label) && Tile()!.ActualWidth == 64, "Graph cleared");

        }
        finally { NativeArtworkStream.ValidationPublicImage = null; }
    }
}
