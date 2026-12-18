using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WindowsDisplayProvider;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private sealed record PreparedPin(ResolvedPinnedPlacement Placement, PinnedPlacementLimits Limits, string? DisplayId);

    private AppearanceSettings AppearanceForDisplay(string? displayId)
    {
        var scale = DisplayScalePolicy.Resolve(savedAppearance, displayId);
        return savedAppearance with { InterfaceScale = scale.InterfaceScale, TextScale = scale.TextScale };
    }

    private async Task<PreparedPin> PreparePinnedPlacementAsync(PinnedWidgetWindow window, WidgetSurfaceHints? hints, PinnedPlacement? saved, PinnedSurface? replacing = null)
    {
        // Place a hidden peer to identify its actual monitor, then resolve the
        // final native layout before showing it. No main-display context is sent
        // to the broker: Settings continues to describe the main overlay.
        var hostId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow((nint)hostWindow);
        var displays = PinnedDisplayAreas.Read();
        var preferred = OverlayDisplayArea.Resolve(hostId, hostId)?.WorkArea is { } area
            ? displays.FirstOrDefault(d => d.WorkArea.X == area.X && d.WorkArea.Y == area.Y)?.Id : null;
        var provisional = PinnedPlacementPolicy.Resolve(displays, saved, PinnedPlacementLimits.Default,
            railAtTop: Appearance.RailAtTop, preferredMonitor: preferred)
            ?? throw new InvalidOperationException("No display has enough room for this pinned layout.");
        window.Place(provisional.Bounds);
        var displayId = await ReadPinnedDisplayAsync(window.Handle);
        var appearance = AppearanceForDisplay(displayId);
        var limits = ResolvePinnedLimits(hints, appearance.InterfaceScale);
        var monitors = PinnedDisplayAreas.Read(window.Handle);
        var placement = PinnedPlacementPolicy.Resolve(monitors, saved, limits,
            (hints?.PreferredWidth ?? 480) * appearance.InterfaceScale,
            (hints?.PreferredHeight ?? 270) * appearance.InterfaceScale, Appearance.RailAtTop, preferred)
            ?? throw new InvalidOperationException("No display has enough room for this pinned layout.");
        if (placement.Monitor.Id != provisional.Monitor.Id)
        {
            displayId = null;
            appearance = AppearanceForDisplay(null);
            limits = ResolvePinnedLimits(hints, appearance.InterfaceScale);
            placement = PinnedPlacementPolicy.Resolve(monitors, saved, limits,
                (hints?.PreferredWidth ?? 480) * appearance.InterfaceScale,
                (hints?.PreferredHeight ?? 270) * appearance.InterfaceScale, Appearance.RailAtTop, preferred)
                ?? throw new InvalidOperationException("No display has enough room for this pinned layout.");
        }
        var obstacles=pins.Where(pin=>pin.Window.IsVisible && !ReferenceEquals(pin,replacing)).Select(pin=>pin.Window.Bounds).ToList();
        if (saved?.IsValid != true && visible && placement.Monitor.Id == preferred && RailContentArea(placement.Monitor.WorkArea) is { } free)
        {
            var work = placement.Monitor.WorkArea;
            var height = work.Height - free.Height;
            obstacles.Add(new(work.X, Appearance.RailAtTop ? work.Y : work.Y + free.Height, work.Width, height));
        }
        var bounds=PinnedPlacementPolicy.AvoidPins(placement.Bounds,placement.Monitor.WorkArea,obstacles);
        return new(placement with {Bounds=bounds},limits,displayId);
    }

    // The overlay and pins are separate HWNDs. Convert the measured content
    // band to screen pixels once per layout, never per pointer move.
    private PinnedBounds? RailContentArea(PinnedBounds work)
    {
        if (!visible || IsMediaFullscreen || hostWindow == 0 || !ShellOverlayLayer.IsLoaded ||
            ShellOverlayLayer.ActualHeight <= 0 || XamlRoot is null) return null;
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow((nint)hostWindow);
        var origin = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id).Position;
        if (origin.X != work.X || origin.Y != work.Y) return null;
        var rect = ShellOverlayLayer.TransformToVisual(null).TransformBounds(
            new(0, 0, ShellOverlayLayer.ActualWidth, ShellOverlayLayer.ActualHeight));
        var scale = XamlRoot.RasterizationScale;
        var start = Appearance.RailAtTop ? (int)Math.Ceiling(rect.Top * scale) : 0;
        var end = Appearance.RailAtTop ? work.Height : (int)Math.Floor(rect.Bottom * scale);
        return start >= 0 && end <= work.Height && start < end
            ? new(work.X, work.Y + start, work.Width, end - start) : null;
    }

    private Task<string?> ReadPinnedDisplayAsync(nint window) => Task.Run(() =>
    {
        var context = WindowDisplayContext.Read(window);
        return DisplayScaleIdentity.Resolve(context.DevicePaths);
    }, lifetime.Token);

    private async Task RefreshPinnedDisplayAsync(PinnedSurface current)
    {
        var revision = ++current.DisplayRevision;
        try
        {
            var id = await ReadPinnedDisplayAsync(current.Window.Handle);
            TryApplyPinnedDisplay(current, revision, id);
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception error)
        {
            if (!retired && pins.Contains(current) && current.DisplayRevision == revision)
                Diagnostics.FrontendFailureLog.Current.Write("pinned-display", error);
        }
    }

    private bool TryApplyPinnedDisplay(PinnedSurface current, long revision, string? id)
    {
        if (retired || !pins.Contains(current) || !current.IsCurrent || current.DisplayRevision != revision) return false;
        current.DisplayId = id;
        // A display-specific interface scale can change size limits. Apply it
        // when the move commits or cancels so it cannot cancel its own preview.
        if (ReferenceEquals(pinnedAdjustment?.Surface, current) || savingPinnedAdjustment && ReferenceEquals(pinned, current)) return true;
        ApplyPinnedAppearance(current);
        return true;
    }
}
