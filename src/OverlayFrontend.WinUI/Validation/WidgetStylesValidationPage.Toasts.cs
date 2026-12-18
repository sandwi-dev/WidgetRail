using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class WidgetStylesValidationPage
{
    private async Task ToastChecksAsync(string path)
    {
        var stage = new Grid { Width = 560, Height = 410 };
        PresentationLayers.Attach(stage);
        presenter.Visibility = Visibility.Collapsed;
        var page = new WidgetViewPresenter { DispatchActionAsync = _ => Task.CompletedTask };
        stage.Children.Add(page);
        host.Children.Add(stage);
        var scale = XamlRoot.RasterizationScale;
        App.Window.AppWindow.Resize(new((int)(850 * scale), (int)(760 * scale)));
        try
        {
            var catalog = new ThemeCatalog(new PlatformSettingsPaths(Path.GetDirectoryName(path)!));
            var theme = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, new([], []),
                catalog.Load(ThemeIdentity.BuiltInMonoInk, "1.0.0").Package).Theme!;
            WidgetView Body(string? message, bool modal = false, bool background = false)
            {
                WidgetElement[] Notices(string? text, string id) => text == null ? [] :
                    [UI.Toast("Saved", text, ToastTone.Success, id)];
                var grid = UI.Grid("form", new[] { GridTrack.Auto(), GridTrack.Pixel(290), GridTrack.Auto() }, new[] { GridTrack.Star() },
                    UI.Button("First option", "first", "first").InGrid(0),
                    UI.Button("Last option", "last", "last").InGrid(2));
                var view = new WidgetView(UI.Stack("page", [grid, .. Notices(background ? "Obscured" : modal ? null : message, "notice")])
                    .InputScope("page"), "first", ActiveInputScopeId: "page");
                return !modal ? view : view.WithModal(new("confirm", "Confirm changes",
                    UI.Stack("dialog.body", [UI.Button("Dismiss", "dismiss", "dismiss"), .. Notices(message, "dialog.notice")]),
                    "dismiss", "dismiss"));
            }
            void Publish(WidgetViewPresenter target, WidgetView view)
            {
                ViewSnapshot snapshot;
                try { snapshot = view.CreateSnapshot("toast.fixture", ++sequence); }
                catch (ProtocolValidationException error) { throw new InvalidOperationException(string.Join(" / ", error.Errors)); }
                var styles = new Dictionary<string, BridgeNodeRenderStyles>();
                void Visit(ViewNode node) { styles[node.Id] = Compute(theme, node); foreach (var child in node.Children) Visit(child); }
                Visit(snapshot.Root);
                foreach (var role in new[] { "body", "canvas", "panel", "hint", "tray-item" }) styles[role] = Compute(theme, role, role, []);
                var descriptor = new BridgeWidgetDescriptor { Id = "toast", Name = "Feedback", InstanceId = snapshot.WidgetInstanceId,
                    RuntimeGeneration = "toast", PresentationGeneration = "toast", Icon = WidgetGlyph.Settings, PackageContentDigest = "" };
                target.Apply(new(new(descriptor.Id, descriptor.RuntimeGeneration, descriptor.PresentationGeneration, 1,
                    snapshot.WidgetInstanceId, snapshot.Sequence, snapshot.ActiveInputScopeId), descriptor, snapshot, styles));
                target.UpdateLayout();
            }
            Publish(page, Body(null));
            await Wait(() => Find<Button>("Widget.first", stage) is { IsLoaded: true, ActualHeight: > 0 });
            var first = Find<Button>("Widget.first", stage)!;
            var last = Find<Button>("Widget.last", stage)!;
            first.Focus(FocusState.Keyboard);
            await Task.Delay(100);
            var baseline = last.TransformToVisual(stage).TransformPoint(default);
            Publish(page, Body("Your settings have been saved."));
            await Wait(() => page.TestToast is { ActualWidth: > 0, ActualHeight: > 0 });
            var notice = page.TestToast!;
            await Task.Delay(240);
            Check(!notice.IsHitTestVisible && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), first), "Passive toast retains input focus");
            Check(ReferenceEquals(last, Find<Button>("Widget.last", stage)) &&
                last.TransformToVisual(stage).TransformPoint(default) == baseline, "Existing controls keep native identity and geometry");
            await Shell.OverlayShellPage.CaptureDesktopDockAsync(stage, path, "toast");
            Publish(page, Body("New feedback"));
            Check(ReferenceEquals(notice, page.TestToast) && AutomationProperties.GetName(notice).Contains("New feedback"),
                "New status replaces the visible message");
            last.Focus(FocusState.Keyboard);
            await Task.Delay(200);
            Check(notice.VerticalAlignment == VerticalAlignment.Top &&
                  notice.TransformToVisual(stage).TransformPoint(default).Y + notice.ActualHeight <= baseline.Y &&
                  ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), last), "Toast moves away from bottom focus");
            Publish(page, Body(null));
            Publish(page, Body("Survives the old exit"));
            await Task.Delay(260);
            Check(page.TestToast != null, "Old dismissal cannot clear a replacement");
            Publish(page, Body(null, true, true));
            await Wait(() => Find<Button>("Widget.dismiss", stage)?.IsLoaded == true);
            Check(page.TestToast == null, "Background feedback cannot paint over the modal");
            var button = Find<Button>("Widget.dismiss", stage)!;
            button.Focus(FocusState.Keyboard);
            await Task.Delay(300);
            var before = button.TransformToVisual(stage).TransformPoint(default);
            Publish(page, Body("Inside the dialog", true, true));
            await Wait(() => page.TestToast?.IsLoaded == true);
            await Task.Delay(260);
            Check(ReferenceEquals(button, FocusManager.GetFocusedElement(XamlRoot)) &&
                button.TransformToVisual(stage).TransformPoint(default) == before &&
                AutomationProperties.GetName(page.TestToast!).Contains("Inside the dialog"), "Dialog toast preserves geometry and focus");
            await Shell.OverlayShellPage.CaptureDesktopDockAsync(stage, path, "modal");
            Publish(page, Body(null));
            Check(page.TestToast == null, "Modal exit retires feedback immediately");
            using var pin = new Shell.PinnedWidgetWindow("Toast island validation");
            await using var other = new WidgetViewPresenter();
            pin.Place(new(-20000, -20000, 390, 280));
            pin.SetContent(other);
            pin.PrepareContent();
            other.ApplyAppearance(AppearanceSettings.Default with { Motion = MotionPreference.Reduced }, false);
            Publish(other, Body("Pinned status"));
            await Wait(() => other.TestToast is { IsLoaded: true, ActualHeight: > 0 });
            Check(page.TestToast == null && other.TestToast!.ActualWidth <= other.ActualWidth, "Independent pinned island clips and owns its own toast");
            Publish(other, Body(null));
            Check(other.TestToast == null, "Reduced motion has no delayed removal");
            Publish(other, Body("Short-lived"));
            await other.SetPresentationActiveAsync(false);
            Check(other.TestToast == null, "Suspension clears toast visuals");
            Publish(page, Body("Unloading"));
            await page.SetPresentationActiveAsync(false);
            Check(page.TestToast == null, "Page suspension clears portal");
        }
        finally { await page.DisposeAsync(); host.Children.Remove(stage); }
    }
}
