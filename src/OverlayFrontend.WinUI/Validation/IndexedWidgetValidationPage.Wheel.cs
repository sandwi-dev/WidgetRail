using System.Text.Json;
using Windows.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class IndexedWidgetValidationPage
{
    private async Task ValidateWheelAsync(string path)
    {
        var checks = new List<string>();
        var trace = new List<object>();
        string Focus() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject current ?
            AutomationProperties.GetAutomationId(current) : "none";
        async Task Until(Func<bool> condition, string phase)
        {
            var end = Environment.TickCount64 + 5000;
            while (!condition())
            {
                if (failure != null || Environment.TickCount64 > end)
                {
                    trace.Add(Descendants(presenter).OfType<WidgetIndexedCollectionView>().Single().NavigationDiagnosticState());
                    throw new InvalidOperationException($"{phase} focus={Focus()} {failure}");
                }
                await Task.Delay(20, lifetime.Token);
            }
        }
        try
        {
            await Until(() => App.Window is MainWindow { ValidationOwnsForeground: true }, "foreground");
            App.Window.AppWindow.Resize(new((int)(1050 * XamlRoot.RasterizationScale), (int)(800 * XamlRoot.RasterizationScale)));
            async Task Publish(string mode)
            {
                var frame = session!.GetState("indexed-owned")!.LastGood!;
                await session.SendActionAsync(frame.Authority, new(mode, "root", InputScopeId: "root"), lifetime.Token);
                await Until(() => (mode == "wheel-sections"
                    ? Descendants(presenter).OfType<WidgetFocusRevealGrid>().Any()
                    : Descendants(presenter).OfType<TextBlock>().Any(t => t.Text == mode)) &&
                    View()?.ContainerFromIndex(0) is Control { IsLoaded: true, IsEnabled: true }, mode);
            }
            void Check(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException(message + " focus=" + Focus());
                checks.Add(message);
            }
            await Publish("wheel-sections");
            var sections = Descendants(presenter).OfType<WidgetFocusRevealGrid>().Single();
            var outer = sections.Viewport;
            var feed = Descendants(View()!).OfType<ScrollViewer>().First();
            ((Control)View()!.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
            await Until(() => outer.ScrollableHeight > 20 && outer.VerticalOffset >= outer.ScrollableHeight - 1, "initial body snap");
            await Task.Delay(300);
            using (var wheel = new NativeWheelProbe(feed))
            {
                void Record(string phase) => trace.Add(new { phase, inner = feed.VerticalOffset, outer = outer.VerticalOffset,
                    maximum = outer.ScrollableHeight, focus = Focus() });
                Record("body");
                wheel.Send(-360);
                await Task.Delay(600);
                Record("inner scroll");
                Check(feed.VerticalOffset > 1 && outer.VerticalOffset >= outer.ScrollableHeight - 1, "Inner grid scrolls before the section changes");
                wheel.Send(2400);
                await Task.Delay(650);
                Record("leading edge");
                Check(feed.VerticalOffset < 1 && outer.VerticalOffset >= outer.ScrollableHeight - 1, "Reaching the start does not overshoot");
                wheel.Send(120);
                await Task.Delay(60);
                wheel.Send(120);
                await Task.Delay(500);
                Record("back to games");
                Check(outer.VerticalOffset > 1 && outer.VerticalOffset < outer.ScrollableHeight - 1, "Next gesture over first row returns exactly one section");
                Check(presenter.SettleScrollFocus() && Focus() == "Widget.games", "Controller picks up on Games");
                Record("after settlement");
                wheel.Send(120);
                await Task.Delay(500);
                Record("playing");
                Check(outer.VerticalOffset < 1 && presenter.SettleScrollFocus() && Focus() == "Widget.playing", "Next gesture reaches Playing");
                wheel.Send(-120);
                await Task.Delay(500);
                Record("down to games");
                Check(feed.VerticalOffset < 1 && outer.VerticalOffset > 1 && outer.VerticalOffset < outer.ScrollableHeight - 1, "Down advances one section");
                Check(presenter.SettleScrollFocus() && Focus() == "Widget.games", "Games regains focus on handoff");
                presenter.MoveFocus(FocusNavigationDirection.Down);
                await Until(() => Focus().StartsWith("Widget.items.Item.") && outer.VerticalOffset >= outer.ScrollableHeight - 1, "Down into activity");
                Check(true, "Controller reveals body after mouse moves header");
                await Task.Delay(350);
                wheel.Send(120);
                await Task.Delay(500);
                Check(outer.VerticalOffset > 1 && outer.VerticalOffset < outer.ScrollableHeight - 1,
                    "Wheel works directly after controller re-entry");
                NativeContextProbeInput.PressKey(VirtualKey.Up);
                await Until(() => Focus() == "Widget.playing" && outer.VerticalOffset < 1, "Arrow key picks up at new section");
                Check(true, "Keyboard direction continues from the wheel-selected section");
                wheel.Send(120);
                await Task.Delay(400);
                Check(presenter.SettleScrollFocus() && Focus() == "Widget.playing", "At the first section the wheel cannot enter clipped activity");
                wheel.Send(-120);
                await Task.Delay(350);
                wheel.Send(-120);
                await Task.Delay(500);
                Record("down to body");
                Check(outer.VerticalOffset >= outer.ScrollableHeight - 1 && feed.VerticalOffset < 1,
                    "Down reaches activity before the first card scrolls");
                presenter.MoveFocus(FocusNavigationDirection.Down);
                await Until(() => Focus() == "Widget.items.Item.2", "First controller direction after section chain");
                Check(true, "First controller direction moves from a visible grid row");
            }
            foreach (var mode in new[] { "wheel-rail", "wheel-grid", "wheel-list", "wheel-group", "wheel-free" })
            {
                await Publish(mode);
                var view = View()!;
                var scroll = Descendants(view).OfType<ScrollViewer>().First();
                var horizontal = mode == "wheel-rail";
                Check(ReferenceEquals(Descendants(presenter).OfType<WidgetIndexedCollectionView>().Single().NativeViewport, scroll),
                    mode + " routes input to the current native viewport");
                double Offset() => horizontal ? scroll.HorizontalOffset : scroll.VerticalOffset;
                var stride = view.ItemsPanelRoot is ItemsWrapGrid grid ? grid.MaximumRowsOrColumns : 1;
                ((Control)view.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
                await Task.Delay(350);
                using var wheel = new NativeWheelProbe(scroll);
                void Log(string phase) => trace.Add(new { mode, phase, stride, focus = Focus(), offset = Offset() });
                Log("start");
                wheel.Send(-120);
                await Task.Delay(550);
                Log("first");
                Check(Offset() > 1 && Focus() == "Widget.items.Item.0", mode + " native scrolling preserves focus");
                var one = Offset();
                wheel.Send(-60);
                await Task.Delay(550);
                Log("fraction");
                Check(Offset() > one && Focus() == "Widget.items.Item.0", mode + " fractional wheel stays free after idle");
                wheel.Send(-120); wheel.Send(-120); wheel.Send(-120); wheel.Send(120);
                await Task.Delay(650);
                Log("burst");
                Check(Offset() > one, mode + " immediate reversal moves by net travel");
                wheel.Send(-2400);
                await Task.Delay(750);
                var deep = Offset();
                Log("deep");
                Check(deep > (horizontal ? scroll.ViewportWidth : scroll.ViewportHeight), mode + " wheel scrolls past the original target");
                await Until(presenter.SettleScrollFocus, mode + " pickup");
                var index = FocusManager.GetFocusedElement(XamlRoot) is Control focused ? view.IndexFromContainer(focused) : -1;
                Check(index > 0 && Math.Abs(Offset() - deep) < 2, mode + " controller rejoins without rewinding");
                Log($"pickup {index}");
                Check(presenter.MoveFocus(horizontal ? FocusNavigationDirection.Right : FocusNavigationDirection.Down),
                    mode + " directional move is admitted after pickup");
                await Until(() => Focus() == $"Widget.items.Item.{index + stride}", mode + " controller after wheel");
                await Task.Delay(350);
                Log("direction");
                Check(Offset() > 1, mode + " directional focus stays in the scrolled range");
                if (mode != "wheel-free")
                {
                    var selected = (Control)view.ContainerFromIndex(index + stride);
                    var bounds = selected.TransformToVisual(scroll).TransformBounds(new(0, 0, selected.ActualWidth, selected.ActualHeight));
                    var distance = WidgetScrollViewport.AnchorDistance(new(
                        mode is "wheel-group" or "wheel-list" ? FocusAnchorPoint.Leading : FocusAnchorPoint.Center,
                        horizontal ? 50 : mode == "wheel-grid" ? 45 : 25), WidgetScrollViewport.ContentBounds(scroll), bounds, horizontal);
                    trace.Add(new { mode, distance, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                        arranged = selected.ActualOffset.Y, scroll.ViewportHeight, scroll.ViewportWidth, offset = Offset() });
                    Check(distance <= 3, mode + " directional anchor restored after handoff, distance " + distance);
                }
                var before = Offset();
                wheel.Send(120);
                await Task.Delay(500);
                Check(Offset() < before, mode + " wheel works after controller");
                var start = Offset();
                presenter.ScrollBy(horizontal ? 95 : 0, horizontal ? 0 : 95);
                await Task.Delay(550);
                Check(Math.Abs(Offset() - start - 95) <= 2, mode + " right stick remains free");
                wheel.Send(12000);
                await Task.Delay(650);
                wheel.Send(120);
                await Task.Delay(250);
                Log("boundary");
                Check(Offset() < 1, mode + " standalone boundary does not escape");
                NativeContextProbeInput.PressKey(horizontal ? VirtualKey.Right : VirtualKey.Down);
                await Until(() => Focus() == $"Widget.items.Item.{stride}", mode + " keyboard after return to top");
                Check(true, mode + " arrow picks up at the visible edge");
                if (mode == "wheel-grid")
                {
                    wheel.Send(-2400);
                    await Task.Delay(750);
                    await presenter.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                    await presenter.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                    var chosen = FocusManager.GetFocusedElement(XamlRoot) as Control;
                    var selectedIndex = chosen is null ? -1 : view.IndexFromContainer(chosen);
                    Check(selectedIndex > stride && chosen!.TransformToVisual(scroll).TransformPoint(new()).Y >= -1,
                        "Controller A picks up a visible grid card");
                    await Until(() => Descendants(presenter).OfType<TextBlock>().Any(t => t.Text == $"row:110:{selectedIndex}:open"),
                        "A invoked the visible occurrence");
                    Check(true, "No stale offscreen activation after wheel scrolling");
                }
            }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = true, checks, trace }));
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = false, checks, trace, error = error.ToString() }));
        }
    }
}
