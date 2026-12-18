using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using WinUIEx;
using static WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockEdge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Native desktop peer. Edge admission never acquires foreground or controller ownership.
internal sealed class DesktopDockPreview : IDisposable
{
    private readonly PinnedWidgetWindow window = new("Desktop dock", layer: PeerWindowLayer.Toolbar);
    private readonly DesktopDockGesture gesture = new();
    private readonly DispatcherQueueTimer timer;
    private readonly OverlayKeyboardShortcut? shortcut;
    private readonly Func<bool> overlayVisible;
    private readonly DesktopDockStrip strip;
    private readonly DesktopDockCursor cursor;
    internal event Action? Invalidated;
    internal Func<nint, bool>? Excluded { get; set; }
    internal bool PendingLayout { get; set; }
    private readonly bool top, motion;
    private readonly Button[] buttons;
    private readonly RectInt32 screen;
    private readonly DesktopDockLayout.Screen displayBounds;
    private readonly DesktopDockLayout.Screen[]? otherDisplays;
    private readonly DesktopDockEdge edge;
    private nint returnTo;
    private readonly WindowsWindowActivation.WindowsTaskWindowActivation activation = new();
    private bool popupActivated;
    internal WindowsWindowActivation.TaskWindowTarget? ForegroundSource { get; private set; }
    private bool desktopEnabled, keyboard, disposed, animating, target;
    private nint hoverOwner;
    private bool eventDriven;
    private readonly DesktopDockLayout.Trigger[] triggers;
    private readonly DesktopDockLayout.Screen[] neighbors;
    private readonly RectInt32 workspace;
    private bool shared;
    internal bool TravelRequested { get; private set; }
#if ENABLE_WIDGET_VALIDATION
    internal bool CanFollowPointer => otherDisplays != null;
    // Absolute SendInput coordinates can round one pixel toward the adjacent
    // monitor. Keep the injected point inside its interval. Pure geometry tests
    // cover the exact pixel on each side of a shared boundary.
    internal int TestDwellX => triggers.Select(t =>
    {
        int inset = Math.Min(8, (t.Width - 1) / 2);
        return Math.Clamp(Bounds.X + Bounds.Width / 2, t.Start + inset, t.Start + t.Width - 1 - inset);
    })
        .OrderBy(x => Math.Abs(x - Bounds.X - Bounds.Width / 2)).DefaultIfEmpty(Bounds.X + Bounds.Width / 2).First();
#endif
    private double from, progress;
    private long started;
    private long nextOwnerCheck;
    private int index;
    internal bool Visible => window.IsVisible;
    internal bool Ready => target && !animating && Visible;
    internal bool EdgeAvailable => desktopEnabled && edge.Available(workspace);
    internal bool ShortcutAvailable => shortcut?.IsRegistered == true;
    internal bool Listening => cursor.Active;
    internal bool TimerActive => timer.IsRunning;
#if ENABLE_WIDGET_VALIDATION
    internal void OpenKeyboardForTest() => ToggleKeyboard();
    internal int Signals => cursor.Signals;
    internal bool KeyboardReady => keyboard && buttons[index].FocusState != FocusState.Unfocused;
    internal string FocusDetails => $"keyboard={keyboard} loaded={buttons[index].IsLoaded} focus={buttons[index].FocusState} index={index} visible={Visible}";
#endif
    internal nint Handle => window.Handle;
    internal DesktopDockStrip Strip => strip;

    // Prepare a passive destination while the last transfer frame still
    // covers it. Input and edge tracking must wait for the physical hide.
    internal bool PresentReturn()
    {
        if (disposed || !EdgeAvailable) return false;
        Transition(true, false, passive: true);
        Panel.UpdateLayout();
        return true;
    }

    internal void ResumeFromOverlay()
    {
        if (disposed || overlayVisible()) return;
        // A keyboard-only peer never held an edge. Only a previously
        // available edge can be lost while the handoff is in flight.
        if (!desktopEnabled) return;
        if (!EdgeAvailable) { InvalidateDisplay(); return; }
        gesture.Resume();
        Start();
        if (!Listening || GetCursorPos(out _) == 0 || !AllowsReveal(GetForegroundWindow(), screen) ||
            Excluded?.Invoke(GetForegroundWindow()) == true)
        {
            Hide(false);
            return;
        }
        if (Visible)
        {
            window.SetNonActivatingInput();
            strip.RevealReturnMaterial();
        }
        else if (gesture.Revealed) Transition(true, false);
    }
    internal FrameworkElement Panel => window.Child!;
    internal PinnedBounds Bounds { get; private set; }
    internal int Selection => index;
    internal int Samples { get; private set; }
    internal int Frames { get; private set; }
    internal bool Moving => animating;

    internal DesktopDockPreview(DisplayArea display, double scale, bool top, bool motion, Func<bool> overlayVisible,
        DesktopDockStrip strip, bool enableShortcut, double interfaceScale = 1, bool followPointer = false)
    {
        this.top = top;
        this.motion = motion && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        this.overlayVisible = overlayVisible;
        this.strip = strip;
        window.InterfaceScale = interfaceScale;
        screen = display.OuterBounds;
        var work = workspace = display.WorkArea;
        int Px(double units) => (int)Math.Round(units * scale);
        int width = Px(strip.Width), height = Px(strip.Height);
        Bounds = new(work.X + (work.Width - width) / 2,
            top ? work.Y : work.Y + work.Height - height, width, height);
        window.SetHostIdentity("Desktop dock", "DesktopDock.Preview");
        window.Place(Bounds);
        // GetScaleFactorForMonitor rounds 125% to 120% on some displays.
        // Once placed, the dock HWND has the exact DPI for its XAML content.
        var actualScale = PinnedDisplayAreas.Read(window.Handle).FirstOrDefault(m =>
            m.WorkArea == new PinnedBounds(work.X, work.Y, work.Width, work.Height))?.Scale;
        if (actualScale.HasValue && Math.Abs(actualScale.Value * interfaceScale - scale) > .001)
        {
            scale = actualScale.Value * interfaceScale;
            width = Px(strip.Width);
            height = Px(strip.Height);
            Bounds = new(work.X + (work.Width - width) / 2,
                top ? work.Y : work.Y + work.Height - height, width, height);
            window.Place(Bounds);
        }
        strip.PopupTheme.DesktopRoom = new Windows.Foundation.Size(
            Math.Max(64, (work.Width / scale - 32) * interfaceScale),
            Math.Max(48, ((work.Height - height) / scale - 32) * interfaceScale));
        buttons = strip.Buttons.ToArray();
        var panel = strip.Panel;
        panel.PreviewKeyDown += OnKey;
        strip.OpeningPopup = ActivateForPopup;
        strip.ClosedPopup = ReleasePopupActivation;
        window.SetContent(panel);
        window.PrepareContent();
        timer = panel.DispatcherQueue.CreateTimer();
        timer.Tick += Tick;
        edge = new(window.Handle, screen, top);
        cursor = new(panel.DispatcherQueue, CursorMoved);
        try
        {
            if (enableShortcut)
                shortcut = new(window.Handle, ToggleKeyboard, new() { Enabled = true, Key = 0x77,
                    Modifiers = OverlayShortcutModifiers.Control | OverlayShortcutModifiers.Alt });
            displayBounds = new(screen.X, screen.Y, screen.Width, screen.Height);
            var others = MonitorInfo.GetDisplayMonitors().Select(m => m.RectMonitor)
                .Select(b => new DesktopDockLayout.Screen((int)b.Left, (int)b.Top, (int)b.Width, (int)b.Height))
                .Where(other => other != displayBounds).ToArray();
            neighbors = others;
            shared = neighbors.Any(r => displayBounds.SharesEdge(r, top, Bounds.X, width));
            triggers = DesktopDockLayout.ExposedEdges(displayBounds, others, top, work.X, work.Width);
            desktopEnabled = triggers.Length > 0 && width <= work.Width && height <= work.Height && edge.Available(work);
            // If this edge is unavailable, only watch for a monitor change
            // when another display actually has an exposed edge to move to.
            if (followPointer && others.Length > 0)
            {
                var screens = others.Append(displayBounds).ToArray();
                var reachable = others.Where(other =>
                    DesktopDockLayout.ExposedEdges(other, screens, top, other.X, other.Width).Length > 0).ToArray();
                if (reachable.Length > 0) otherDisplays = reachable;
            }
            window.CloseRequested += Dismiss;
            window.PlacementEnvironmentChanged += InvalidateDisplay;
            window.ForegroundChanged += OnForeground;
        }
        catch { Dispose(); throw; }
    }

    internal void Start(bool onMovement = true, bool enteredDisplay = false)
    {
        if (disposed || (!desktopEnabled && otherDisplays == null)) return;
        if (enteredDisplay) gesture.EnteredDisplay();
        eventDriven = onMovement;
        if (eventDriven && !cursor.Start()) { edge.Dispose(); desktopEnabled = false; return; }
        if (!desktopEnabled) return; // Busy here. Stay subscribed only for a move to a different display.
        Tick(timer, this);
        if (!eventDriven) timer.Start();
    }

    // The timer handles dwell, leave grace and a visible surface only.
    internal void CursorMoved()
    {
        if (!eventDriven || disposed || keyboard || strip.HasPopup) return;
        if (CheckDisplay()) return;
        if (desktopEnabled && (!timer.IsRunning || Visible && !gesture.Pending)) Tick(timer, this);
    }

    private bool CheckDisplay()
    {
        // Recreate only after the outgoing peer has finished hiding. Never run
        // monitor enumeration, DPI queries or edge registration on every move.
        if (otherDisplays == null || Visible || GetCursorPos(out var point) == 0 ||
            displayBounds.Contains(point.X, point.Y) || MouseDown || overlayVisible()) return false;
        foreach (var monitor in otherDisplays)
            if (monitor.Contains(point.X, point.Y))
            {
                TravelRequested = true;
                Invalidated?.Invoke();
                return true;
            }
        return false;
    }

    internal void YieldInput()
    {
        cursor.Dispose();
        eventDriven = false;
        timer.Stop();
        keyboard = popupActivated = false;
        if (Visible) window.SetInteraction(false);
    }

    internal void Stop()
    {
        YieldInput();
        Hide(false);
    }

    private void InvalidateDisplay()
    {
        desktopEnabled = false;
        Stop();
        edge.Dispose();
        Invalidated?.Invoke();
    }

    private void Tick(DispatcherQueueTimer sender, object args)
    {
        if (disposed || keyboard) { timer.Stop(); return; }
        var now = Environment.TickCount64;
        if (Visible && now >= nextOwnerCheck)
        {
            nextOwnerCheck = now + 150;
            if (!EdgeAvailable)
            {
                InvalidateDisplay();
                return;
            }
        }
        if (strip.HasPopup) return;
        if (overlayVisible() || GetCursorPos(out var point) == 0)
        {
            if (eventDriven) timer.Stop();
            if (Visible || gesture.Pending) Hide(false);
            gesture.Reset();
            return;
        }
        var inward = top ? point.Y - Bounds.Y : Bounds.Y + Bounds.Height - 1 - point.Y;
        var near = inward >= 0 && inward < Bounds.Height * 2;
        var interval = TimeSpan.FromMilliseconds(Visible && !gesture.Pending ? 150 : near || Visible ? 24 : 80);
        if (timer.Interval != interval) timer.Interval = interval;
        Observe(point, now);
        if (eventDriven)
        {
            if (gesture.Pending || Visible)
            {
                if (!timer.IsRunning) timer.Start();
            }
            else timer.Stop();
        }
    }

    internal void Observe(Point point, long now)
    {
        Samples++;
        int x = point.X - Bounds.X, y = top ? point.Y - Bounds.Y : Bounds.Y + Bounds.Height - 1 - point.Y;
        // No shell calls outside the target. Hold geometry stationary throughout a click.
        if (Visible && MouseDown) return;
        bool candidate = false;
        if (y is 0 or 1)
            foreach (var span in triggers)
                if (span.Contains(point.X)) { candidate = true; break; }
        if (candidate || Visible)
        {
            var foreground = GetForegroundWindow();
            if (!desktopEnabled || !AllowsReveal(foreground, screen) || (hoverOwner != 0 && hoverOwner != foreground))
            {
                Hide(false);
                return;
            }
            hoverOwner = foreground;
        }
        else hoverOwner = 0;
        if (!target && animating && x >= 0 && x < Bounds.Width && y >= 0 && y < Bounds.Height * progress)
        {
            // Re-entering a still visible tile reverses the exit without another dwell.
            gesture.Resume();
        }
        // Acquire on the exposed edge. Once visible, keep the hit target
        // stationary and apply normal leave grace outside the actual strip.
        bool show = gesture.Revealed
            ? gesture.Sample(now, x, y, Bounds.Width, Bounds.Height, Bounds.Height / 10, desktopEnabled)
            : gesture.Sample(now, point.X - workspace.X, candidate ? y : 2,
                workspace.Width, Bounds.Height, Bounds.Height / 10, desktopEnabled);
        if (show && !target && !Visible)
        {
            // One identity check after dwell, never per pointer sample. An
            // excluded app must see a fresh approach before another check.
            if (Excluded?.Invoke(hoverOwner) == true) { gesture.Reset(); return; }
            var left = DesktopDockLayout.PositionAtPointer(workspace.X, workspace.Width, Bounds.Width, point.X);
            Bounds = Bounds with { X = left };
            shared = neighbors.Any(r => displayBounds.SharesEdge(r, top, left, Bounds.Width));
        }
        if (show && !target && !EdgeAvailable) { Hide(false); return; }
        Transition(show);
    }

    internal void Transition(bool show, bool animate = true, bool passive = false)
    {
        if (show == target && animate) return;
        target = show;
        from = progress;
        started = Environment.TickCount64;
        // Instant reveals already know the final position. Skip an
        // intermediate offscreen move or invisible pose at a shared seam.
        if (show && (!animate || !motion)) progress = 1;
        if (show && !Visible)
        {
            if (!passive) window.SetNonActivatingInput();
            Place();
            window.Show();
            strip.SetShown(true);
            // A passive return is still covered by the overlay. Wait for
            // ResumeFromOverlay so the fade starts on a visible frame.
            if (!passive) strip.RevealReturnMaterial();
        }
        if (!animate || !motion) { Finish(); return; }
        if (!animating) CompositionTarget.Rendering += Frame;
        animating = true;
    }

    private void Frame(object? sender, object args)
    {
        Frames++;
        if (MouseDown) return;
        double t = (Environment.TickCount64 - started) / (target ? 180d : 140d);
        if (t >= 1) { Finish(); return; }
        progress = from + ((target ? 1 : 0) - from) * (1 - Math.Pow(1 - t, 3));
        Place();
    }

    private void Place()
    {
        if (shared)
        {
            // Moving a topmost HWND across a seam would briefly paint over the
            // neighboring display and may cause an unwanted DPI transition.
            if (window.Bounds != Bounds) window.Place(Bounds);
            strip.Panel.Opacity = progress;
            return;
        }
        if (strip.Panel.Opacity != 1) strip.Panel.Opacity = 1;
        int offset = (int)Math.Round((Bounds.Height - 1) * (1 - progress));
        window.Place(Bounds with { Y = Bounds.Y + (top ? -offset : offset) });
    }

    private void Finish()
    {
        if (animating) CompositionTarget.Rendering -= Frame;
        animating = false;
        progress = target ? 1 : 0;
        if (target) Place();
        else if (Visible)
        {
            strip.SetShown(false);
            window.Hide();
            if (!disposed && eventDriven && CheckDisplay()) return;
            if (!disposed && PendingLayout) { PendingLayout = false; Invalidated?.Invoke(); }
        }
    }

    private void ToggleKeyboard()
    {
        if (keyboard) { Dismiss(); return; }
        if (disposed || overlayVisible() || buttons.Length == 0) return;
        if (!popupActivated) RememberForeground();
        popupActivated = false;
        gesture.Reset();
        Transition(true, false);
        keyboard = true;
        timer.Stop();
        window.SetInteraction(true);
        window.Activate();
        if (GetForegroundWindow() != Handle) { Hide(false); return; }
        // A cold island may have a foreground HWND before its ScrollViewer
        // has laid out the first button. Route keys only after XAML focus lands.
        Panel.UpdateLayout();
        if (!buttons[0].IsLoaded)
            buttons[0].Loaded += EnterFirst;
        else Focus(0);
    }

    private void EnterFirst(object sender, RoutedEventArgs args)
    {
        buttons[0].Loaded -= EnterFirst;
        if (!disposed && keyboard && GetForegroundWindow() == Handle) Focus(0);
    }

    private void Focus(int next)
    {
        index = (next + buttons.Length) % buttons.Length;
        if (!buttons[index].Focus(FocusState.Keyboard)) Dismiss();
    }

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (!keyboard) return;
        switch (args.Key)
        {
            case VirtualKey.Left: Focus(strip.Neighbor(index, -1, 0)); break;
            case VirtualKey.Right: Focus(strip.Neighbor(index, 1, 0)); break;
            case VirtualKey.Up: Focus(strip.Neighbor(index, 0, -1)); break;
            case VirtualKey.Down: Focus(strip.Neighbor(index, 0, 1)); break;
            case VirtualKey.Home: Focus(0); break;
            case VirtualKey.End: Focus(buttons.Length - 1); break;
            case VirtualKey.Escape: Dismiss(); break;
            default: return;
        }
        args.Handled = true;
    }

    private void RememberForeground()
    {
        returnTo = GetForegroundWindow();
        var external = activation.CaptureForegroundTarget();
        ForegroundSource = external != null && (nint)(nuint)external.Handle == returnTo ? external : null;
    }

    // A passive dock receives no deactivation when the user clicks back into
    // the already-foreground app. Only an explicit flyout/menu invocation asks
    // Windows to activate its owner. Keep WS_EX_NOACTIVATE for ordinary clicks.
    private void ActivateForPopup()
    {
        if (disposed || keyboard || popupActivated || !Visible || overlayVisible()) return;
        RememberForeground();
        HwndExtensions.SetForegroundWindow(Handle);
        popupActivated = GetForegroundWindow() == Handle;
        if (!popupActivated) ForegroundSource = null;
    }

    private void ReleasePopupActivation()
    {
        if (disposed || !popupActivated) return;
        // A menu may hand off to a panel in the same Closed event. Avoid
        // bouncing focus between apps during that transition.
        Panel.DispatcherQueue.TryEnqueue(() =>
        {
            if (disposed || !popupActivated || strip.HasPopup || !Visible || overlayVisible()) return;
            popupActivated = false;
            var prior = ForegroundSource;
            ForegroundSource = null;
            if (GetForegroundWindow() == Handle && prior != null) activation.TryReturnForeground(prior);
        });
    }

    private void OnForeground(bool active)
    {
        if (active || disposed || !keyboard && !popupActivated) return;
        // WM_ACTIVATE can arrive inside XAML's light-dismiss path. Let it
        // finish before retiring the panel and never reclaim an outside click.
        Panel.DispatcherQueue.TryEnqueue(() =>
        {
            if (disposed || !Visible || !keyboard && !popupActivated) return;
            var foreground = GetForegroundWindow();
            if (foreground == Handle || GetAncestor(foreground, 3 /* GA_ROOTOWNER */) == Handle) return;
            strip.DismissPopup();
            Hide(false);
        });
    }

    private void Dismiss() => Hide(true);

    internal void Hide(bool restore)
    {
        var previous = restore && keyboard && GetForegroundWindow() == Handle ? returnTo : 0;
        ForegroundSource = null;
        keyboard = popupActivated = false;
        buttons[0].Loaded -= EnterFirst;
        hoverOwner = 0;
        gesture.Reset();
        if (previous != 0) HwndExtensions.SetForegroundWindow(previous);
        Transition(false, false);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        Panel.PreviewKeyDown -= OnKey;
        window.ForegroundChanged -= OnForeground;
        window.PlacementEnvironmentChanged -= InvalidateDisplay;
        window.CloseRequested -= Dismiss;
        Hide(false);
        shortcut?.Dispose();
        cursor.Dispose();
        strip.Dispose();
        edge.Dispose();
        window.Dispose();
    }
}
