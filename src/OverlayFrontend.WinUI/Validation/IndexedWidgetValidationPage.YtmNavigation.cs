using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class IndexedWidgetValidationPage
{
    private async Task ValidateYtmNavigationAsync(string output)
    {
        var checks = new List<string>();
        var failures = new List<string>();
        var observations = new List<object>();
        var traces = new Queue<string>();
        presenter.FocusTrace = line => { traces.Enqueue(line); if (traces.Count > 1000) traces.Dequeue(); };
        Exception? error = null;
        var mode = session!.GetTarget("indexed-owned").Descriptor.InstanceId["ytm-navigation-".Length..];
        ViewSnapshot Snapshot() => session.GetState("indexed-owned")!.LastGood!.Snapshot;
        IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
        ViewNode? Collection() => Nodes(Snapshot().Root).FirstOrDefault(node => node.IndexedCollection is not null);
        bool Shown(string text) => Descendants(presenter).OfType<TextBlock>().Any(node => node.IsLoaded && node.Text == text);
        ScrollViewer Scroll() => Descendants(View()!).OfType<ScrollViewer>().First();
        double RowY(int index) => ((FrameworkElement)View()!.ContainerFromIndex(index)).TransformToVisual(View()!).TransformPoint(default).Y;
        int FocusIndex()
        {
            for (DependencyObject? node = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is ListViewItem or GridViewItem) return View()?.IndexFromContainer(node) ?? -1;
            return -1;
        }
        async Task Until(Func<bool> predicate, string label)
        {
            var deadline = Environment.TickCount64 + 8000;
            while (!predicate())
            {
                if (failure is not null) throw new InvalidOperationException(failure);
                if (Environment.TickCount64 > deadline) throw new TimeoutException(label + "; focus=" + FocusIndex() + "; collection=" + Collection()?.Id + "; native=" + presenter.FocusDiagnostics() + "; entries=" + System.Text.Json.JsonSerializer.Serialize(Descendants(presenter).OfType<Presentation.WidgetIndexedCollectionView>().Select(item => item.NavigationDiagnosticState())));
                await Task.Delay(20, lifetime.Token);
            }
        }
        void Check(bool pass, string label) { if (pass) checks.Add(label); else failures.Add(label); }
        async Task SettleViewport()
        {
            await Until(() => !presenter.HasPendingMemoryRestore &&
                Descendants(presenter).OfType<Presentation.WidgetIndexedCollectionView>().All(collection => !collection.IsEntryPending),
                "host viewport restoration completed");
            var offset = Scroll().VerticalOffset;
            var stable = 0;
            await Until(() =>
            {
                var current = Scroll().VerticalOffset;
                stable = Math.Abs(current - offset) < .1 ? stable + 1 : 0;
                offset = current;
                return stable >= 10;
            }, "viewport settled");
        }
        async Task FocusRow(int index)
        {
            await Until(() => FocusIndex() >= 0, "initial collection focus");
            while (FocusIndex() < index)
            {
                var previous = FocusIndex();
                presenter.MoveFocus(FocusNavigationDirection.Down);
                await Until(() => FocusIndex() > previous, "controller row navigation");
            }
            Check(FocusIndex() == index, "controller navigation reaches deep row " + index);
            await SettleViewport();
        }
        async Task CheckQueue(int index)
        {
            // The same recording also occurs at index 1. A wrong key, a second
            // header-focus request or a late animation reset must fail here.
            var visits = Environment.GetCommandLineArgs().Contains("--queue-pointer") ? 4 : 2;
            for (var visit = 0; visit < visits; ++visit)
            {
                if (visit == 0) await presenter.HandleControllerButtonAsync(ControllerButton.LeftTrigger);
                else if (visit == 2)
                {
                    var tab = Nodes(Snapshot().Root).Single(n => n.ActionId == "tab.queue");
                    var button = Descendants(presenter).OfType<Control>().First(control =>
                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(control) == "Widget." + tab.Id);
                    await NativeContextProbeInput.LeftClickAsync(button, new(button.ActualWidth / 2, button.ActualHeight / 2));
                }
                else
                {
                    await Until(() => Nodes(Snapshot().Root).Any(n => n.ActionId == "tab.queue" &&
                        presenter.FocusHostTarget(n.Id)), "queue tab focus");
                    if (visit == 3) NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Enter);
                    else await presenter.HandleControllerButtonAsync(ControllerButton.A);
                }
                await Until(() => Collection()?.Id == "music.scroll.queue" && View()?.Items.Count == 180 &&
                    FocusIndex() == index, "queue occurrence focus");
                await SettleViewport();
                var row = (FrameworkElement)View()!.ContainerFromIndex(index);
                var scroll = Scroll();
                var clip = Presentation.WidgetScrollViewport.ContentBounds(scroll);
                var bounds = row.TransformToVisual(scroll).TransformBounds(new(0, 0, row.ActualWidth, row.ActualHeight));
                observations.Add(new { phase = "queue", visit, index, top = RowY(index), height = row.ActualHeight,
                    viewport = scroll.ViewportHeight, scroll.VerticalOffset, scroll.ScrollableHeight,
                    clipTop = clip.Top, clipBottom = clip.Bottom, rowTop = bounds.Top, rowBottom = bounds.Bottom });
                await Shell.OverlayShellPage.CaptureSettingsListAsync(presenter, output + "." + visit + ".png");
                Check(FocusIndex() == index && bounds.Top >= clip.Top - 1 && bounds.Bottom <= clip.Bottom + 1,
                    "queue occurrence fully visible and focused after layout on visit " + visit);
                presenter.MoveFocus(FocusNavigationDirection.Up);
                await Until(() => FocusIndex() == index - 1, "neighbor after entry");
                await SettleViewport();
                Check(FocusIndex() == index - 1, "manual movement wins over the previous entry request");
                if (visit + 1 == visits)
                {
                    // Browse away until the current row is offscreen. A transport
                    // action publishes a new current song and then a progress tick.
                    for (int n = 2; n <= 8; n++)
                    {
                        presenter.MoveFocus(FocusNavigationDirection.Up);
                        await Until(() => FocusIndex() == index - n, "manual browsing");
                    }
                    await SettleViewport();
                    var offset = Scroll().VerticalOffset;
                    int next = index == 179 ? index - 1 : index + 1;
                    await presenter.HandleControllerButtonAsync(index == 179 ? ControllerButton.LeftBumper : ControllerButton.RightBumper);
                    await Until(() => Nodes(Snapshot().Root).Any(n => n.Id.EndsWith(".title", StringComparison.Ordinal) &&
                        n.Text == "Song " + next), "changed current song");
                    await Until(() => Nodes(Snapshot().Root).Any(n => n.Text == "0:02"), "playback progress after replacement");
                    await SettleViewport();
                    Check(FocusIndex() == index - 8 && Math.Abs(offset - Scroll().VerticalOffset) < 1,
                        "transport and progress updates respect the user's offscreen queue position");
                }
                if (visit + 1 < visits)
                {
                    await presenter.HandleControllerButtonAsync(ControllerButton.RightTrigger);
                    await Until(() => Collection()?.Id == "music.scroll.home" && View()?.Items.Count == 100,
                        "home between queue visits");
                    await SettleViewport();
                }
            }
        }
        async Task CheckQueueReturn()
        {
            const int playing = 9;
            await presenter.HandleControllerButtonAsync(ControllerButton.LeftTrigger);
            await Until(() => Collection()?.Id == "music.scroll.queue" && FocusIndex() == playing, "paused queue entry");
            await SettleViewport();
            for (int visit = 0; visit < 3; visit++)
            {
                var request = Snapshot().FocusGroupEntryRequest?.RequestId;
                if (visit == 0)
                {
                    presenter.MoveFocus(FocusNavigationDirection.Down);
                    await Until(() => FocusIndex() == playing + 1, "nearby focus");
                }
                else
                {
                    var height = Scroll().ViewportHeight;
                    for (int step = 0; step < 32; step++)
                    {
                        presenter.ScrollBy(0, height / 4);
                        await Task.Delay(32, lifetime.Token);
                    }
                    await Until(() => presenter.SettleScrollFocus() && FocusIndex() > playing + 12, "distant focus");
                    await SettleViewport();
                    // WinUI can retain the previous focus container beyond the cache.
                    // A second gesture after focus settles lets it recycle normally.
                    if (visit == 2)
                    {
                        for (int step = 0; step < 30; step++)
                        {
                            presenter.ScrollBy(0, height / 3);
                            await Task.Delay(25, lifetime.Token);
                        }
                        await Until(() => presenter.SettleScrollFocus() && FocusIndex() > playing + 35, "second distant focus");
                        await SettleViewport();
                    }
                    var previous = View()!.ContainerFromIndex(playing) as FrameworkElement;
                    observations.Add(new { phase = "offscreen", visit, realized = previous?.IsLoaded == true });
                    Check(previous?.IsLoaded != true || RowY(playing) + previous.ActualHeight < 0,
                        "playing row outside viewport before return " + visit);
                }
                observations.Add(new { phase = "depart", visit, focus = FocusIndex(), offset = Scroll().VerticalOffset });
                await presenter.HandleControllerButtonAsync(ControllerButton.LeftTrigger);
                await Until(() => Collection()?.Id.StartsWith("music.scroll.library.", StringComparison.Ordinal) == true &&
                    FocusIndex() >= 0, "Library ready");
                await SettleViewport();
                await presenter.HandleControllerButtonAsync(ControllerButton.RightTrigger);
                await Until(() => Collection()?.Id == "music.scroll.queue" && View()?.Items.Count == 180, "Queue returned");
                var entry = Snapshot().FocusGroupEntryRequest;
                Check(entry?.IndexedItem?.Index == playing && entry.RequestId > request, "new playing target " + visit);
                observations.Add(new { phase = "entry", visit, request = entry?.RequestId, index = entry?.IndexedItem?.Index,
                    focus = FocusIndex(), offset = Scroll().VerticalOffset });
                if (visit == 1) await Task.Delay(3000, lifetime.Token);
                await SettleViewport();
                var scroll = Scroll();
                var clip = Presentation.WidgetScrollViewport.ContentBounds(scroll);
                var row = View()!.ContainerFromIndex(playing) as FrameworkElement;
                var bounds = row?.TransformToVisual(scroll).TransformBounds(new(0, 0, row.ActualWidth, row.ActualHeight));
                observations.Add(new { phase = "settled", visit, focus = FocusIndex(), offset = scroll.VerticalOffset,
                    top = bounds?.Top, bottom = bounds?.Bottom, clipTop = clip.Top, clipBottom = clip.Bottom });
                Check(FocusIndex() == playing && bounds?.Top >= clip.Top - 1 && bounds?.Bottom <= clip.Bottom + 1,
                    "current occurrence visible without extra input " + visit);
                presenter.MoveFocus(FocusNavigationDirection.Down);
                await Until(() => FocusIndex() == playing + 1, "first Down follows playing row");
                if (visit == 2)
                {
                    // A temporary focus handoff must not replay the consumed
                    // Queue entry. This exercises the presenter, not shell chrome.
                    presenter.SetAutomaticFocusEnabled(false);
                    presenter.SetPresentationInputEnabled(false);
                    await SettleViewport();
                    presenter.SetPresentationInputEnabled(true);
                    presenter.SetAutomaticFocusEnabled(true);
                    presenter.Enter(restoreNativeFocus: true);
                    await SettleViewport();
                    Check(FocusIndex() == playing + 1, "restore the user's row after a focus handoff");
                }
                presenter.MoveFocus(FocusNavigationDirection.Up);
                await Until(() => FocusIndex() == playing, "Up returns to playing row");
                await SettleViewport();
            }
        }

        async Task CheckQueueChanges()
        {
            var live = session!;
            var queue = "music.scroll.queue";
            var home = "music.scroll.home";
            async Task Enter(ControllerButton button, string id)
            {
                var handled = await presenter.HandleControllerButtonAsync(button);
                observations.Add(new { phase = "press", button, handled, focus = FocusIndex(),
                    rendered = presenter.CurrentBinding?.View.Sequence, latest = Snapshot().Sequence });
                await Until(() => Collection()?.Id == id &&
                    presenter.CurrentBinding?.Frame.Authority == live.GetState("indexed-owned")?.LastGood?.Authority,
                    "displayed section " + id);
                // A user can see the new tab after it reaches the presenter.
                // Do not wait for its animation or requested focus to finish.
                var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Tick(object? sender, object args) => frame.TrySetResult();
                CompositionTarget.Rendering += Tick;
                try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
                finally { CompositionTarget.Rendering -= Tick; }
            }
            // A new queue invalidates the old deferred focus even if its index
            // is valid in both generations.
            await Enter(ControllerButton.LeftTrigger, queue);
            var entry = Snapshot().FocusGroupEntryRequest?.IndexedItem;
            observations.Add(new { phase = "enter", entry, focus = FocusIndex() });
            Check(entry?.Index == 120, "started queue entry with original playing occurrence");
            var displayed = live.GetState("indexed-owned")!.LastGood!;
            var nextButton = Nodes(displayed.Snapshot.Root).First(n => n.ActionId == "player.next");
            await live.SendActionAsync(displayed.Authority, new("player.next", nextButton.Id,
                InputScopeId:displayed.Authority.ActiveInputScopeId), lifetime.Token);
            await Until(() => Collection()?.Id == queue && View()?.Items.Count == 179 &&
                Shown("Song 121"), "playing song changed during queue entry");
            observations.Add(new { phase = "replacement", entry = Snapshot().FocusGroupEntryRequest?.IndexedItem,
                focus = FocusIndex() });
            await SettleViewport();
            Check(Snapshot().FocusGroupEntryRequest?.IndexedItem is null,
                "edited queue retired the superseded entry target");
            await Enter(ControllerButton.RightTrigger, home);
            await Enter(ControllerButton.LeftTrigger, queue);
            await Until(() => FocusIndex() == 58, "shuffled occurrence");
            await SettleViewport();
            Check(FocusIndex() == 58 && Snapshot().FocusGroupEntryRequest?.IndexedItem?.Index == 58,
                "reentry focuses the current shuffled occurrence");
            for (int i = 1; i <= 6; ++i)
            {
                presenter.MoveFocus(FocusNavigationDirection.Down);
                await Until(() => FocusIndex() == 58 + i, "manual navigation before hiding");
            }
            await SettleViewport();
            var before = Scroll().VerticalOffset;
            var request = Snapshot().FocusGroupEntryRequest?.RequestId;
            presenter.SetAutomaticFocusEnabled(false);
            presenter.SetPresentationInputEnabled(false);
            await presenter.SetPresentationActiveAsync(false);
            await live.SetLifecycleAsync(live.GetTarget("indexed-owned"), WidgetRail.WidgetSdk.WidgetLifecycleState.Background, lifetime.Token);
            await live.EstablishPresentationAsync(live.GetTarget("indexed-owned"), WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive, lifetime.Token);
            await presenter.SetPresentationActiveAsync(true);
            presenter.SetPresentationInputEnabled(true);
            presenter.SetAutomaticFocusEnabled(true);
            await SettleViewport();
            Check(FocusIndex() == 64 && Math.Abs(Scroll().VerticalOffset - before) < 1 &&
                Snapshot().FocusGroupEntryRequest?.RequestId == request,
                $"reopen respects manual focus and offset (index={FocusIndex()}, y={Scroll().VerticalOffset:F1}, prior={before:F1})");
            // Change tabs without waiting for transitions to settle.
            await Enter(ControllerButton.RightTrigger, home);
            await Enter(ControllerButton.LeftTrigger, queue);
            await Enter(ControllerButton.RightTrigger, home);
            await Until(() => View()?.Items.Count == 100, "last section available");
            await SettleViewport();
            Check(Collection()?.Id == home && Shown("Artists"), "no late queue takeover on Home");
            await Enter(ControllerButton.LeftTrigger, queue);
            await Until(() => FocusIndex() == 58, "return after rapid navigation");
            await presenter.HandleControllerButtonAsync(ControllerButton.LeftBumper);
            await Until(() => Shown("Your next songs appear here"), "queue cleared");
            Check(Snapshot().FocusGroupEntryRequest?.IndexedItem is null,
                "clearing the queue discards the playing-row request");
            await Enter(ControllerButton.RightTrigger, home);
            await presenter.HandleControllerButtonAsync(ControllerButton.LeftTrigger);
            await Until(() => Shown("Your next songs appear here"), "empty queue reentry");
            await Enter(ControllerButton.RightTrigger, home);
            await Until(() => Shown("Artists"), "Home after empty queue");
            Check(Collection()?.Id == home, "empty queue remains navigable");
        }
        async Task CheckBrowse()
        {
            await FocusRow(60);
            var homeQuery = Collection()!.IndexedCollection;
            var homeOffset = Scroll().VerticalOffset;
            var homeY = RowY(60);
            Check(Descendants(presenter).Count(node => node is ListViewItem or GridViewItem) < 50, "home realizes a bounded subset of the real widget's rows");
            await presenter.HandleControllerButtonAsync(ControllerButton.A);
            await Until(() => Shown("Artist albums 1") && View()?.Items.Count == 100, "artist loaded");
            await FocusRow(75);
            await presenter.HandleControllerButtonAsync(ControllerButton.A);
            await Until(() => Shown("Album songs") && View()?.Items.Count == 1, "album loaded");
            await presenter.HandleControllerButtonAsync(ControllerButton.B);
            await Until(() => Shown("Artist albums 2") && View()?.Items.Count == 100 && FocusIndex() >= 0, "artist returned");
            var expectedIndex = mode == "reordered" ? 24 : 0;
            await Until(() => FocusIndex() == expectedIndex, "return target after " + mode);
            Check(FocusIndex() == expectedIndex, mode == "reordered" ? "nested Back follows the unique album identity after provider reorder" : "missing or ambiguous album identity uses valid collection entry instead of a stale row index");
            Check(Descendants(presenter).Count(node => node is ListViewItem or GridViewItem) < 50, "nested return keeps native realization bounded");
            await presenter.HandleControllerButtonAsync(ControllerButton.B);
            await Until(() => Collection()?.Id == "music.scroll.home" && Shown("Artists") && FocusIndex() == 60, "home return");
            await SettleViewport();
            observations.Add(new { phase = "home-return", before = homeOffset, after = Scroll().VerticalOffset, beforeY = homeY, afterY = RowY(60) });
            Check(Math.Abs(RowY(60) - homeY) < 2, "Home Back restores the opener's native screen position");
            Check(Collection()!.IndexedCollection == homeQuery, "Home Back retains the original query identity");
            Check(Math.Abs(Scroll().VerticalOffset - homeOffset) < 2, "Home Back restores the original viewport offset");
            var settingsOffset = Scroll().VerticalOffset;
            var settingsY = RowY(60);
            await presenter.HandleControllerButtonAsync(ControllerButton.Y);
            await Until(() => Descendants(presenter).OfType<Button>().Any(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) == "Widget.panel.back"), "settings panel");
            var back = Descendants(presenter).OfType<Button>().Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) == "Widget.panel.back");
            back.Focus(FocusState.Keyboard); presenter.ActivateFocused();
            await Until(() => Collection()?.Id == "music.scroll.home" && Shown("Artists") && FocusIndex() == 60, "visible Settings Back");
            await SettleViewport();
            observations.Add(new { phase = "settings-return", before = settingsOffset, after = Scroll().VerticalOffset, beforeY = settingsY, afterY = RowY(60) });
            Check(Math.Abs(RowY(60) - settingsY) < 2, "visible Settings Back restores the opener's native screen position");
            Check(Math.Abs(Scroll().VerticalOffset - settingsOffset) < 2, "visible Settings Back restores the exact opener and viewport");
            var recreationY = RowY(60);
            await presenter.HandleControllerButtonAsync(ControllerButton.Y);
            await Until(() => Shown("YouTube Music · Settings"), "settings before recreation");
            var memory = presenter.CapturePresentationState()!;
            Check(memory.CollectionReturns.Any(item => item.Element.Id == "music.scroll.home" && item.Index == 60),
                "host memento includes value-only return geometry while the original page is absent");
            var old = presenter;
            await old.SetPresentationActiveAsync(false);
            await session!.SetLifecycleAsync(session.GetTarget("indexed-owned"), WidgetRail.WidgetSdk.WidgetLifecycleState.Background, lifetime.Token);
            var layout = (Grid)Content;
            layout.Children.Remove(old);
            await old.DisposeAsync();
            presenter = new() { Session = session, Failed = old.Failed, DispatchActionAsync = old.DispatchActionAsync, FocusTrace = old.FocusTrace };
            await presenter.SetPresentationActiveAsync(false);
            presenter.SetAutomaticFocusEnabled(false);
            Grid.SetRow(presenter, 1); layout.Children.Add(presenter);
            await session.EstablishPresentationAsync(session.GetTarget("indexed-owned"), WidgetRail.WidgetSdk.WidgetLifecycleState.Interactive, lifetime.Token);
            AdoptCurrentPresentation();
            await Until(() => presenter.IsLoaded && Shown("YouTube Music · Settings"), "recreated settings");
            Check(presenter.RestorePresentationState(memory), "same-owner recreation accepts return memory");
            Check(!presenter.RestorePresentationState(memory with { Owner = memory.Owner with { Runtime = "other" } }),
                "another runtime cannot supply return memory");
            await presenter.SetPresentationActiveAsync(true);
            presenter.SetAutomaticFocusEnabled(true);
            await Until(() => presenter.FocusHostTarget("panel.back"), "recreated Back focus");
            presenter.ActivateFocused();
            await Until(() => Shown("Artists") && FocusIndex() == 60, "return after native recreation");
            await SettleViewport();
            observations.Add(new { phase = "recreated-return", beforeY = recreationY, afterY = RowY(60) });
            Check(Math.Abs(RowY(60) - recreationY) < 2, "return after native recreation preserves the opener's screen position");
        }
        try
        {
            await Until(() => Collection()?.Id == "music.scroll.home" && Shown("Artists") && View()?.Items.Count == 100, "home loaded");
            if (mode is "queue" or "queue-last") await CheckQueue(mode == "queue" ? 120 : 179);
            else if (mode == "queue-return") await CheckQueueReturn();
            else if (mode == "queue-changing") await CheckQueueChanges();
            else await CheckBrowse();
        }
        catch (Exception exception) { error = exception; }
        await File.WriteAllTextAsync(output, System.Text.Json.JsonSerializer.Serialize(new { mode, passed = error is null && failures.Count == 0, checks, failures, observations, trace = traces.ToArray(), error = error?.ToString() }));
        if (error is not null) throw error;
        if (failures.Count != 0) throw new InvalidOperationException(string.Join("; ", failures));
    }
}
