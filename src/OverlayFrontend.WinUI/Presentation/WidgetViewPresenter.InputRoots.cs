using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    // Escape bubbles after the focused WinUI control and modal dismissal.
    // Only a declared page Back is eligible. Never synthesize a shell-level
    // controller gesture, fall back to raw input, or forward into pin content.
    private async void PageBackKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || args.Key != Windows.System.VirtualKey.Escape ||
            Input.GamepadKeyBoundary.Owns(this, args) || fragmentRootId != null ||
            presentation is not { Selection: null } displayed || !IsInteractionCurrent(displayed.Frame.Authority) ||
            OwnsKeyboardEscape || textEntryPopup != null || adjustingSlider != null ||
            FocusedBrowser != null || FocusedMediaPlayer is { IsExpanded: true } or { IsMovingPresentation: true } or { HasOptionsMenu: true } ||
            XamlRoot == null || FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or WebView2 ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(popup => popup.IsOpen && popup.Child is not ToolTip)) return;

        if (!PageBackShortcut.CanInvoke(ControllerFocusPath(includeUnavailable: true), activeScope)) return;
        args.Handled = true;
        if (args.KeyStatus.WasKeyDown) return;
        try
        {
            await HandleControllerButtonAsync(ControllerButton.B, ControllerEventPhase.Pressed,
                ControllerInputOrigin.AccessibilityAutomation);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportFailure(error, IsBindingCurrent(displayed));
        }
    }

    // The same policy applies to the ordinary tree and root-level overlay portals.
    internal IDisposable AttachPresentationInput(UIElement root)
    {
        RoutedEventHandler focused = (_, _) =>
        {
            RememberFocus(); RefreshScrollFocusOutline(); NotifyControllerGuideChanged();
        };
        Windows.Foundation.TypedEventHandler<UIElement,LosingFocusEventArgs> departing=(_,args)=>ObserveDeferredRevealFocus(args.NewFocusedElement);
        PointerEventHandler pressed = (_, _) => { CancelPassiveScrollFocus(); CancelGroupEntry(); CancelScrollReveal(); scrollGesture=null;directionalScroll=null;RefreshScrollFocusOutline(); };
        PointerEventHandler wheel = (_, args) => TrackWheel(args);
        KeyEventHandler key = (_, args) =>
        {
            if (Input.GamepadKeyBoundary.Owns(this, args)) return;
            if (args.Key == Windows.System.VirtualKey.Tab && scrollGesture is { NativeWheel: true }) scrollGesture = null;
            if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space &&
                scrollGesture is { NativeWheel: true } && !HasTransientControl &&
                FocusManager.GetFocusedElement(XamlRoot) is Control previous and not (TextBox or PasswordBox or RichEditBox))
            {
                // A routed key retains its original target even after Focus().
                // Only let it activate a control that was already visible.
                if (!SettleScrollFocus() || !ReferenceEquals(previous, FocusManager.GetFocusedElement(XamlRoot)))
                { args.Handled = true; return; }
            }
            if (args.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down or
                Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right &&
                AwaitingDirectionalEntry()) return;
            if (args.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Left or
                Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Tab or Windows.System.VirtualKey.Home or
                Windows.System.VirtualKey.End or Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.PageDown or
                Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Escape)
            { CancelPassiveScrollFocus(); scrollGesture?.Stop(); CancelGroupEntry(); CancelScrollReveal(); }
        };
        root.ContextRequested += NativeContextRequested;
        root.PreviewKeyDown += NativeContextKeyDown;
        root.GotFocus += focused;
        // GotFocus is asynchronous and can describe a focus move from before
        // the current wheel gesture. Retire ownership at the actual transfer.
        void TrackFocus(UIElement sender, GettingFocusEventArgs args)
        {
            OnGettingFocus(sender, args);
            if (!args.Cancel && scrollGesture is { NativeWheel: true } gesture &&
                !ReferenceEquals(FindBinding(args.NewFocusedElement)?.Element, gesture.Owner.Element))
                scrollGesture = null;
        }
        root.GettingFocus += TrackFocus;
        root.LosingFocus += departing;
        // Cancel the previous intent before this key starts a new one. Doing
        // this on bubbling KeyDown cancels the collection entry just queued by
        // DirectionalKeyDown for the very same arrow press.
        root.PreviewKeyDown += key;
        root.PreviewKeyDown += DirectionalKeyDown;
        // Bubble after native child controls have had their own Escape handling.
        root.KeyDown += ModalKeyDown;
        if (ReferenceEquals(root, this)) root.KeyDown += PageBackKeyDown;
        root.AddHandler(PointerPressedEvent, pressed, true);
        root.AddHandler(PointerWheelChangedEvent, wheel, true);
        // Dialog paint portals live outside this presenter's visual subtree.
        // Forward their preview events through the same owner and scope checks.
        var portal = !ReferenceEquals(root, this);
        PointerEventHandler previewMoved = (sender, args) => { if (previewEventsAttached) PreviewPointerMoved(sender, args); };
        PointerEventHandler previewExited = (sender, args) => { if (previewEventsAttached) PreviewPointerExited(sender, args); };
        RoutedEventHandler previewFocused = (sender, args) => { if (previewEventsAttached) PreviewGotFocus(sender, args); };
        RoutedEventHandler previewLost = (sender, args) => { if (previewEventsAttached) PreviewLostFocus(sender, args); };
        KeyEventHandler previewKey = (sender, args) => { if (previewEventsAttached) PreviewKeyPressed(sender, args); };
        if (portal)
        {
            root.PointerMoved += previewMoved; root.PointerExited += previewExited;
            root.GotFocus += previewFocused; root.LostFocus += previewLost; root.PreviewKeyDown += previewKey;
        }
        return new InputRootLease(() =>
        {
            root.ContextRequested -= NativeContextRequested; root.PreviewKeyDown -= NativeContextKeyDown;
            root.GotFocus -= focused; root.GettingFocus -= TrackFocus; root.LosingFocus-=departing;root.PreviewKeyDown -= key; root.PreviewKeyDown -= DirectionalKeyDown;
            root.KeyDown -= ModalKeyDown;
            if (!portal) root.KeyDown -= PageBackKeyDown;
            root.RemoveHandler(PointerPressedEvent, pressed); root.RemoveHandler(PointerWheelChangedEvent, wheel);
            if (portal)
            {
                root.PointerMoved -= previewMoved; root.PointerExited -= previewExited;
                root.GotFocus -= previewFocused; root.LostFocus -= previewLost; root.PreviewKeyDown -= previewKey;
            }
        });
    }
    private sealed class InputRootLease(Action release) : IDisposable
    {
        private Action? release = release;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
}
