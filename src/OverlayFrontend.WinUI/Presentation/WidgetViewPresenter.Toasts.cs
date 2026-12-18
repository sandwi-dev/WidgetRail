using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.WidgetProtocol;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
#if ENABLE_WIDGET_VALIDATION
    internal FrameworkElement? TestToast => toast?.Card;
#endif
    private ViewNode? toastNode;
    private FloatingToast? toast;

    private void RemoveToast()
    {
        var previous = toast;
        toast = null;
        previous?.Dispose();
    }

    private void RefreshToast(bool force = false)
    {
        if (disposed || !presentationActive || !IsLoaded || motionStage == null || presentation is not { IsCurrent: true } view)
        {
            RemoveToast();
            return;
        }
        if (toastNode == null)
        {
            toast?.Exit();
            return;
        }
        var dialog = view.View.Root.Kind == ViewNodeKind.ModalLayer;
        FrameworkElement anchor = dialog ? bindings[view.View.Root.Children[1].Id].Element : this;
        if (toast != null && (!ReferenceEquals(anchor, toast.Anchor) || toast.Exiting)) RemoveToast();
        toast ??= new(this, anchor, dialog);
        toast.Present(view, toastNode, force);
    }

    // One passive layer per real presentation. No notifications, action routes,
    // deadlines or command authority are shared between the main view and pins.
    private sealed class FloatingToast : IDisposable
    {
        private readonly WidgetViewPresenter owner;
        internal FrameworkElement Anchor { get; }
        internal FrameworkElement Card => card;
        private readonly Grid layer = new() { IsHitTestVisible = false };
        private readonly WidgetViewPresenter card = new(presentationOnly: true)
        {
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new(12), MaxWidth = 420
        };
        private readonly PresentationPortal? portal;
        private readonly UIElement focusRoot;
        private readonly bool dialog;
        private WidgetCompositionMotion? motion;
        private WidgetCompositionTarget? target;
        private ViewNode? current;
        private long appearanceRevision;
        internal bool Exiting { get; private set; }

        internal FloatingToast(WidgetViewPresenter owner, FrameworkElement anchor, bool dialog)
        {
            this.owner = owner;
            this.dialog = dialog;
            Anchor = anchor;
            card.SetPresentationInputEnabled(false);
            layer.Children.Add(card);
            if (PresentationLayers.Find(owner) is { } layers)
                portal = new(layers, anchor, layer, dialog ? PresentationLayer.WidgetDialogFeedback :
                    PresentationLayer.ContentFeedback, passive: true, followComposition: false, attachInput: false);
            else owner.motionStage!.SetFeedback(layer);
            focusRoot = owner.XamlRoot.Content;
            focusRoot.GotFocus += FocusChanged;
            layer.SizeChanged += SizeChanged;
            card.SizeChanged += SizeChanged;
            AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        }

        private static bool SameCopy(ViewNode a, ViewNode b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Id != b.Id || a.Text != b.Text || a.Glyph != b.Glyph || a.PackageIcon != b.PackageIcon ||
                a.Children.Count != b.Children.Count || !a.StyleClasses.SequenceEqual(b.StyleClasses)) return false;
            for (var i = 0; i < a.Children.Count; i++)
                if (!SameCopy(a.Children[i], b.Children[i])) return false;
            return true;
        }

        internal void Present(WidgetPresentationBinding view, ViewNode node, bool force)
        {
            bool changed = current == null || !SameCopy(current, node);
            if (!force && !changed && appearanceRevision == view.Frame.AppearanceRevision) return;
            appearanceRevision = view.Frame.AppearanceRevision;
            current = node;
            card.Session = owner.Session;
            card.FontSize = owner.FontSize;
            card.ApplyInheritedAppearance(owner.appearance, owner.systemAnimationsEnabled);
            card.ApplyFragment(view, node, view.Scope);
            if (!changed) return;
            var text = string.Join(". ", node.Children.SelectMany(c => c.Children).Select(c => c.Text));
            AutomationProperties.SetName(card, text);
            owner.DispatcherQueue.TryEnqueue(() =>
            {
                if (owner.toast != this || current != node || Exiting) return;
                Place();
                if (card.IsLoaded && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                    FrameworkElementAutomationPeer.CreatePeerForElement(card)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            });
            Animate(false);
        }

        private void SizeChanged(object sender, SizeChangedEventArgs args) => Place();
        private void FocusChanged(object sender, RoutedEventArgs args) => Place();
        private void Place()
        {
            if (Exiting || !layer.IsLoaded || layer.ActualHeight <= 0) return;
            var top = false;
            if (FocusManager.GetFocusedElement(layer.XamlRoot) is FrameworkElement focused &&
                focused.IsLoaded && focused.XamlRoot == layer.XamlRoot)
            {
                var rect = focused.TransformToVisual(layer).TransformBounds(new Rect(0, 0, focused.ActualWidth, focused.ActualHeight));
                var x = (layer.ActualWidth - card.ActualWidth) / 2;
                top = rect.Right > x && rect.Left < x + card.ActualWidth && rect.Top < layer.ActualHeight &&
                    rect.Bottom > layer.ActualHeight - card.ActualHeight - 20 && rect.Top + rect.Height / 2 > layer.ActualHeight / 2;
            }
            card.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        }

        internal void Exit()
        {
            if (Exiting) return;
            Exiting = true;
            if (dialog != (owner.effectiveView?.Root.Kind == ViewNodeKind.ModalLayer)) owner.RemoveToast();
            else Animate(true);
        }

        private void Animate(bool exit)
        {
            motion?.Dispose();
            target?.Dispose();
            motion = null;
            target = null;
            var duration = owner.MotionOptions.Duration(exit ? 115 : 160);
            if (duration == TimeSpan.Zero)
            {
                if (exit) owner.RemoveToast();
                return;
            }
            target = WidgetCompositionTarget.ForClippedDialog(card, System.Numerics.Vector2.One);
            motion = new(target.Compositor, card.DispatcherQueue);
            var rest = WidgetMotionPose.Identity;
            var hidden = rest with { Opacity = 0, Translation = new(0, exit ? 4 : 8, 0) };
            _ = PlayAsync(motion, new(target, new(exit ? rest : hidden, exit ? hidden : rest,
                duration, exit ? WidgetMotionEasing.EaseIn : WidgetMotionEasing.EaseOut)));
        }

        private async Task PlayAsync(WidgetCompositionMotion playback, WidgetMotionPlayback animation)
        {
            try { await playback.PlayAsync((WidgetMotionPlayback[])[animation]); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { Diagnostics.FrontendFailureLog.Current.Write("toast-motion", null, error.GetType().Name); }
            if (owner.toast == this && playback == motion && Exiting) owner.RemoveToast();
        }

        public void Dispose()
        {
            focusRoot.GotFocus -= FocusChanged;
            layer.SizeChanged -= SizeChanged;
            card.SizeChanged -= SizeChanged;
            motion?.Dispose();
            target?.Dispose();
            if (portal != null) portal.Dispose();
            else owner.motionStage!.SetFeedback(null);
            layer.Children.Clear();
            owner.TrackRetirement(card.DisposeAsync().AsTask());
        }
    }
}
