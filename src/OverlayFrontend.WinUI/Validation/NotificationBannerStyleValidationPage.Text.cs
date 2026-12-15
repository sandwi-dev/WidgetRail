using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WidgetRail.OverlayFrontend.WinUI.Notifications;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class NotificationBannerStyleValidationPage
{
    private async Task VerifyTextFitAsync()
    {
        using var peer = new PinnedWidgetWindow("banner text validation", WinRT.Interop.WindowNative.GetWindowHandle(App.Window), PeerWindowLayer.Notification);
        var card = new NotificationCard((_, _, _) => Task.FromException<WidgetPresentationPackageIcon>(new InvalidOperationException()));
        using var chrome = new NotificationBannerChrome(card);
        var palette = ShellChromePalette.Resolve(ShellChromeValidationPage.Palette("builtin-mono-ink"), PlatformSettings.AppearanceSettings.Default);
        chrome.Apply(palette, 100, reducedTransparency: true, acrylicEffects: false);
        card.ApplyBannerPalette(palette);
        peer.SetContent(chrome);
        var descriptor = new BridgeWidgetDescriptor { Id = "capture-library", Name = "Capture Library", InstanceId = "fixture",
            RuntimeGeneration = "fixture", PresentationGeneration = "fixture", PackageContentDigest = "", Icon = WidgetGlyph.Fullscreen };
        var entry = new NotificationEntry(1, descriptor.Id, "widget", "", "", descriptor.Name, "", this, new(() => true, () => {}, () => {}, () => {}, () => {}));
        const string single = "1 captures moved to the Recycle Bin.";
        const string wrapped = "Preparing your gallery preview and grouping the newly saved screenshots by application.";
        foreach (var (zoom, textScale, message) in new[] { (.9, 1d, single), (.9, 1d, wrapped), (1d, 1.5, wrapped), (.75, 1d, single), (1.25, 1d, single) })
        {
            peer.InterfaceScale = zoom;
            entry.UpdateContent(new("capture-result", descriptor.Name) { Body = message });
            card.Update(entry, descriptor, textScale);
            await LayoutAsync();
            var label = FindBody(card, message) ?? throw new InvalidOperationException("Notification body was not realized.");
            var production = await InkHeightAsync(label);
            var padding = label.Padding;
            // Grow only the paint area below the last line. The same text, font,
            // width, DPI and zoom give us a reference with an unclipped descent.
            label.Padding = new(padding.Left, padding.Top, padding.Right, padding.Bottom + 12);
            await LayoutAsync();
            var reference = await InkHeightAsync(label);
            label.Padding = padding;
            if (production < 1 || reference < 1 || Math.Abs(production - reference) > 1)
                throw new InvalidOperationException($"Banner ink at zoom {zoom}, text {textScale}: {production}px, reference {reference}px.");
        }

        // The source must stay painted for the life of a passive banner, including
        // after its first layout and subsequent updates while the overlay is hidden.
        foreach (var source in new[] { descriptor with { Id = "settings", Name = "Settings", Icon = WidgetGlyph.Settings }, descriptor })
        {
            peer.Hide();
            var notice = new NotificationEntry(2, source.Id, "widget", "", "", source.Name, "", this, new(() => true, () => {}, () => {}, () => {}, () => {}));
            notice.UpdateContent(new("tray-action", "Start replay") { Body = "Open WidgetRail to choose the application to record." });
            var pending = new TaskCompletionSource<WidgetPresentationPackageIcon>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = 0;
            var fresh = new NotificationCard((_, _, _) => { requests++; return pending.Task; });
            using var banner = new NotificationBannerChrome(fresh) { Width = 480 };
            banner.Apply(palette, 100, reducedTransparency: true, acrylicEffects: false);
            fresh.ApplyBannerPalette(palette);
            fresh.Update(notice, source, 1);
            // Production measures the banner off-tree before placing it on the peer canvas.
            banner.Measure(new(480, double.PositiveInfinity));
            var prepared = FindVisual<FontIcon>(fresh) is not null;
            var canvas = new Canvas { Width = 480, Height = banner.DesiredSize.Height };
            peer.SetContent(canvas);
            canvas.Children.Add(banner);
            var scale = XamlRoot.RasterizationScale * peer.InterfaceScale;
            peer.Place(new(200, 200, (int)Math.Round(480 * scale), (int)Math.Ceiling(canvas.Height * scale)));
            peer.Show();
            await Task.Delay(120);
            var icon = FindVisual<FontIcon>(fresh) ?? throw new InvalidOperationException("Missing notification source glyph.");
            var initialInk = await InkHeightAsync(icon);
            await Task.Delay(1200);
            var settledInk = await InkHeightAsync(icon);
            fresh.Update(notice, source, 1);
            await Task.Delay(120);
            if (!prepared || !ReferenceEquals(icon, FindVisual<FontIcon>(fresh)) || initialInk < 4 || settledInk < 4 || await InkHeightAsync(icon) < 4)
                throw new InvalidOperationException($"{source.Name} glyph prepared={prepared}, initial={initialInk}px, settled={settledInk}px.");
            if (source.Id == descriptor.Id)
            {
                var packaged = source with { PackageIcon = new("captures.mark", WidgetPackageIconColorMode.ThemeTint) };
                fresh.Update(notice, packaged, 1);
                await Task.Delay(120);
                if (requests != 1 || FindVisual<FontIcon>(fresh) is not { } fallback || await InkHeightAsync(fallback) < 4)
                    throw new InvalidOperationException("Delayed package icon left the banner blank.");
                var svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><circle cx="16" cy="16" r="12" fill="#ffffff"/></svg>"""u8.ToArray();
                pending.SetResult(new("captures.mark", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(svg)), svg));
                for (var i = 0; i < 60 && FindVisual<ImageIcon>(fresh) is not { IsLoaded: true, ActualWidth: > 0 }; i++) await Task.Delay(50);
                if (FindVisual<ImageIcon>(fresh) is not { IsLoaded: true, ActualWidth: > 0 })
                    throw new InvalidOperationException("Package icon did not replace the notification fallback.");
                notice.UpdateContent(new("tray-action", "Playing") { ShowWidgetIcon = false });
                fresh.Update(notice, packaged, 1);
                if (FindVisual<WidgetPackageIconView>(fresh) is not null)
                    throw new InvalidOperationException("Notification ignored the widget icon opt-out.");
            }
            fresh.Clear();
        }

        static T? FindVisual<T>(DependencyObject root) where T : FrameworkElement
        {
            if (root is T glyph) return glyph;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindVisual<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
            return null;
        }

        async Task LayoutAsync()
        {
            var scale = XamlRoot.RasterizationScale * peer.InterfaceScale;
            var width = (int)Math.Round(480 * scale);
            chrome.Measure(new(width / scale, double.PositiveInfinity));
            var height = (int)Math.Ceiling(Math.Clamp(chrome.DesiredSize.Height, 152, 420) * scale);
            peer.Place(new(200, 200, width, height));
            peer.Show();
            await Task.Delay(120);
            peer.AutomationRoot.UpdateLayout();
        }

        async Task<int> InkHeightAsync(FrameworkElement label)
        {
            var root = peer.AutomationRoot;
            var rect = label.TransformToVisual(root).TransformBounds(new(0, 0, label.ActualWidth, label.ActualHeight));
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var dpi = bitmap.PixelWidth / root.ActualWidth;
            var left = Math.Clamp((int)Math.Floor(rect.Left * dpi), 0, bitmap.PixelWidth);
            var right = Math.Clamp((int)Math.Ceiling(rect.Right * dpi), left, bitmap.PixelWidth);
            var top = Math.Clamp((int)Math.Floor(rect.Top * dpi), 0, bitmap.PixelHeight);
            var bottom = Math.Clamp((int)Math.Ceiling(rect.Bottom * dpi), top, bitmap.PixelHeight);
            int first = bottom, last = -1;
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                    if (pixels[(y * bitmap.PixelWidth + x) * 4 + 2] > 100)
                    {
                        first = Math.Min(first, y);
                        last = y;
                        break;
                    }
            return last < first ? 0 : last - first + 1;
        }
    }

    private static TextBlock? FindBody(DependencyObject root, string text)
    {
        if (root is TextBlock label && label.Text == text) return label;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindBody(VisualTreeHelper.GetChild(root, i), text) is { } child) return child;
        return null;
    }
}
