using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class PlaynitePerformanceValidationPage
{
    private async Task CheckWheelNavigationAsync(ListViewBase view, bool horizontal)
    {
        var mode = horizontal ? "Home" : "Library";
        var scroll = Descendants(view).OfType<ScrollViewer>().First();
        var stride = view.ItemsPanelRoot is ItemsWrapGrid grid ? grid.MaximumRowsOrColumns : 1;
        await Until(() => view.ContainerFromIndex(0) is Control { IsEnabled: true, IsLoaded: true });
        ((Control)view.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
        await Task.Delay(450, lifetime.Token);
        using var wheel = new NativeWheelProbe(scroll);
        double Offset() => horizontal ? scroll.HorizontalOffset : scroll.VerticalOffset;
        if (horizontal) await CheckSectionReversalsAsync(view, scroll, wheel);
        foreach (var delta in new[] { -120, -360, 120, -240, 120 })
        {
            var before = Offset();
            wheel.Send(delta);
            await Task.Delay(600, lifetime.Token);
            var offset = Offset();
            var actual = FocusedIndex(view);
            navigationOffsets.Add(new { mode, delta, actual, before, offset });
            if (Math.Sign(offset - before) != -Math.Sign(delta))
                throw new InvalidOperationException($"{mode} wheel {delta} failed to move from {before} to {offset}");
            if (actual is > 0) throw new InvalidOperationException($"{mode} wheel moved focus to {actual}");
        }
        await Until(() => presenter.SettleScrollFocus());
        var start = FocusedIndex(view) ?? throw new InvalidOperationException("No visible starting game");
        presenter.MoveFocus(horizontal ? FocusNavigationDirection.Right : FocusNavigationDirection.Down);
        await Until(() => FocusedIndex(view) == start + stride);
        await Task.Delay(400, lifetime.Token);
        var item = (Control)view.ContainerFromIndex(start + stride);
        var bounds = item.TransformToVisual(scroll).TransformBounds(new(0, 0, item.ActualWidth, item.ActualHeight));
        var visible = Presentation.WidgetScrollViewport.ContentBounds(scroll);
        var distance = Presentation.WidgetScrollViewport.AnchorDistance(
            new(WidgetRail.WidgetProtocol.FocusAnchorPoint.Center, horizontal ? 50 : 45), visible, bounds, horizontal);
        if (Offset() > 1 && distance > 3) throw new InvalidOperationException($"{mode} controller drift after wheel {distance}");
        navigationChecks.Add($"{mode} scrolls freely, reverses and returns to directional alignment");
    }

    private async Task CheckSectionReversalsAsync(ListViewBase view, ScrollViewer scroll, NativeWheelProbe wheel)
    {
        if (Presentation.WidgetFocusRevealGrid.Containing(scroll) is not { } sections) return;
        var outer = sections.Viewport;
        var home = outer.VerticalOffset;
        if (outer.ScrollableHeight <= home + 1 || scroll.ScrollableWidth < 1) return;

        // A nested ScrollViewer can report the right offsets while the
        // compositor still paints the previous section. Compare desktop
        // pixels from the same visible, unfocused cards across reversals.
        wheel.MoveToTarget();
        await Task.Delay(350, lifetime.Token);
        uint[] Paint()
        {
            if (!foreground.IsOverlayForeground) throw new InvalidOperationException("Wheel fixture lost foreground.");
            return Enumerable.Range(1, 4).Select(index =>
            {
                if (view.ContainerFromIndex(index) is not FrameworkElement { IsLoaded: true } card)
                    throw new InvalidOperationException($"Home poster {index} was not realized.");
                return OverlayMouseValidationPage.Pixel(card);
            }).ToArray();
        }

        // The synthetic library can have thousands of games. Scale travel
        // through the list, keeping the actual handoff at one wheel notch.
        var travel = 120 * Math.Clamp((int)Math.Ceiling(scroll.ScrollableWidth / (6 * scroll.ViewportWidth)), 1, 250);
        var baseline = Paint();
        foreach (var delay in new[] { 70, 50, 90, 150, 550 })
        {
            var deadline = Environment.TickCount64 + 3500;
            while (scroll.HorizontalOffset < scroll.ScrollableWidth - 1)
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Wheel did not reach the end of Home.");
                wheel.Send(-travel);
                await Task.Delay(13, lifetime.Token);
            }
            wheel.Send(-120);
            await Task.Delay(delay, lifetime.Token);
            var turnedAt = outer.VerticalOffset;
            if (delay >= 150 && turnedAt <= home + 1)
                throw new InvalidOperationException("Wheel did not cross the Home section boundary.");
            deadline = Environment.TickCount64 + 3500;
            while (scroll.HorizontalOffset > 1)
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Wheel did not return to the first game.");
                wheel.Send(travel);
                await Task.Delay(13, lifetime.Token);
            }
            await Task.Delay(600, lifetime.Token);
            var returned = Paint();
            var matches = baseline.Zip(returned, SimilarColor).Count(match => match);
            navigationOffsets.Add(new { mode = "Home reversal", delay, home, turnedAt,
                settled = outer.VerticalOffset, scroll.HorizontalOffset, matches });
            if (Math.Abs(outer.VerticalOffset - home) > 2 || scroll.HorizontalOffset > 1 || matches < 2)
                throw new InvalidOperationException($"Home reversal after {delay}ms left stale poster paint or offset.");
        }
        navigationChecks.Add("Fast reversals across the Home rail boundary restore the visible posters");

        static bool SimilarColor(uint a, uint b)
        {
            for (var shift = 0; shift <= 16; shift += 8)
                if (Math.Abs((int)((a >> shift) & 255) - (int)((b >> shift) & 255)) >= 20) return false;
            return true;
        }
    }

    private async Task CompareWheelAsync(string mode)
    {
        if (mode is not ("stick" or "wheel-input"))
            throw new ArgumentException("Unknown comparison mode.");
        var view = View()!;
        var scroll = Descendants(view).OfType<ScrollViewer>().First();
        view.ScrollIntoView(view.Items[0], ScrollIntoViewAlignment.Leading);
        await Until(() => view.ContainerFromIndex(0) is Control { IsLoaded: true, IsEnabled: true });
        ((Control)view.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
        App.Window.Activate();
        await Task.Delay(500, lifetime.Token);
        using var input = new NativeWheelProbe(scroll);
        var positions = new List<object>();
        var wheelEvents = 0;
        var wheelDelta = 0L;
        scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Wheel), true);
        double pixelsPerNotch = 48;
        try
        {
            if (mode.StartsWith("wheel", StringComparison.Ordinal))
            {
                var before = scroll.VerticalOffset;
                // Measure a fractional wheel packet after native scrolling settles.
                input.Send(-60);
                await Until(() => scroll.VerticalOffset > before + 1);
                await Task.Delay(500, lifetime.Token);
                pixelsPerNotch = 2 * (scroll.VerticalOffset - before);
                await File.WriteAllTextAsync(Path.Combine(output, "wheel-admission.json"),
                    JsonSerializer.Serialize(new { mode, pixelsPerNotch, wheelEvents, wheelDelta, position = input.Position }), lifetime.Token);
                if (pixelsPerNotch < 1) throw new InvalidOperationException("Targeted wheel input did not scroll the native viewport.");
            }
            scroll.ChangeView(null, 0, null, true);
            await Until(() => scroll.VerticalOffset < 1);
            await Task.Delay(500, lifetime.Token);
            Sample("comparison-ready");
            await File.WriteAllTextAsync(Path.Combine(output, "comparison-ready.json"),
                JsonSerializer.Serialize(new { mode, pid = Environment.ProcessId, position = input.Position,
                    viewport = scroll.TransformToVisual(null).TransformBounds(new(0, 0, scroll.ActualWidth, scroll.ActualHeight)),
                    scale = XamlRoot.RasterizationScale, windowWidth = App.Window.AppWindow.Size.Width / XamlRoot.RasterizationScale,
                    pixelsPerNotch }), lifetime.Token);
            if (Environment.GetCommandLineArgs().Contains("--playnite-comparison-capture"))
                await Until(() => File.Exists(Path.Combine(output, "capture-started")));
            var timer = Stopwatch.StartNew();
            var sampler = new Shell.RightStickScroll();
            var inputMilliseconds = new List<double>();
            var fractionalWheel = 0d;
            frames.Clear(); ticks.Clear(); lastFrame = 0; scrolling = true;
            CompositionTarget.Rendering += Rendering;
            CompositionTarget.Rendering += Observe;
            scroll.ViewChanged += Changed;
            try
            {
                phase = "comparison";
                while (timer.Elapsed.TotalSeconds < 8)
                {
                    var delta = sampler.Sample(0, short.MinValue, Environment.TickCount64).Y;
                    if (mode == "stick")
                    {
                        var began=Stopwatch.GetTimestamp();
                        presenter.ScrollBy(0, delta);
                        inputMilliseconds.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
                    }
                    else
                    {
                        fractionalWheel += -delta * 120 / pixelsPerNotch;
                        var units = (int)fractionalWheel;
                        fractionalWheel -= units;
                        if (units != 0) input.Send(units);
                    }
                    if (failure is not null) throw failure;
                    await Task.Delay(15, lifetime.Token);
                }
                scrolling = false;
                Sample("comparison-end");
                await Task.Delay(1000, lifetime.Token);
                Sample("comparison-settled");
            }
            finally
            {
                CompositionTarget.Rendering -= Rendering;
                CompositionTarget.Rendering -= Observe;
                scroll.ViewChanged -= Changed;
            }
            await File.WriteAllTextAsync(Path.Combine(output, "wheel-comparison.json"),
                JsonSerializer.Serialize(new { mode, pixelsPerNotch, wheelEvents, wheelDelta, frames, positions, inputMilliseconds }), lifetime.Token);
            if (mode == "wheel-input")
            {
                // Outside the timed comparison: wheel ownership must retire
                // controller settlement without stopping the newly admitted wheel.
                var before = scroll.VerticalOffset;
                // A sustained run can exhaust even a large fixture. Exercise the
                // handoff in the direction with room to move at either boundary.
                var sign = before > scroll.ScrollableHeight / 2 ? -1 : 1;
                presenter.ScrollBy(0, sign * 400);
                await Until(() => sign * (scroll.VerticalOffset - before) > 5);
                var admitted = wheelEvents;
                input.Send(-120 * sign);
                await Until(() => wheelEvents > admitted);
                await Task.Delay(800, lifetime.Token);
                var focused = FocusedIndex(view);
                if (focused is null || !presenter.SettleScrollFocus() || FocusedIndex(view) != focused)
                    throw new InvalidOperationException("Wheel input inherited controller focus settlement.");
                if (sign * (scroll.VerticalOffset - before) <= 10)
                    throw new InvalidOperationException("Retiring controller ownership cancelled native wheel motion.");
                navigationChecks.Add("Native wheel takes over controller motion without controller focus settlement");
            }

            void Observe(object? sender, object args) => Position("render");
            void Changed(object? sender, ScrollViewerViewChangedEventArgs args) => Position(args.IsIntermediate ? "intermediate" : "final");
            void Position(string reason) => positions.Add(new { seconds = timer.Elapsed.TotalSeconds, reason,
                offset = scroll.VerticalOffset, extent = scroll.ScrollableHeight, focused = FocusedIndex(view) });
        }
        finally
        {
            scrolling = false;
            scroll.RemoveHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Wheel));
        }
        void Wheel(object sender, PointerRoutedEventArgs args)
        {
            ++wheelEvents;
            wheelDelta += args.GetCurrentPoint(scroll).Properties.MouseWheelDelta;
        }
    }
}
