using Microsoft.UI.Xaml;
using System.Runtime.CompilerServices;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>Shared decorative-motion visibility; owns no source or decoder.</summary>
internal sealed class NativeMotionVisibility : IDisposable
{
    // WinUI caches effective viewports on the element and does not replay an
    // unchanged value to a listener attached after asynchronous image decode.
    // Observe when the presentation element is created; source/policy owners
    // can then come and go without losing its native viewport state. Weak keys
    // bind this small observation to the element, never to a decoded image.
    private static readonly ConditionalWeakTable<FrameworkElement, ViewportObservation> observations = new();
    internal static void Prepare(FrameworkElement target) => _ = observations.GetValue(target, static element => new(element));
    private sealed class ViewportObservation
    {
        internal Rect? Viewport { get; private set; }
        internal bool IsAttached { get; private set; }
        internal event Action? Changed;
        internal void VisibilityChanged(DependencyObject sender, DependencyProperty property) => Changed?.Invoke();
        internal ViewportObservation(FrameworkElement target)
        {
            // IsLoaded also reflects pending Loaded-event delivery in WinUI.
            // Adding a source-lifetime listener to an already active element can
            // make that property false until a later load cycle. Retain actual
            // attachment events from the element's lifetime instead.
            IsAttached = target.IsLoaded;
            target.Loaded += (_, _) => { IsAttached = true; Changed?.Invoke(); };
            target.Unloaded += (_, _) =>
            { if (!target.IsLoaded) { IsAttached = false; Changed?.Invoke(); } };
            target.SizeChanged += (_, _) => Changed?.Invoke();
            target.EffectiveViewportChanged += (_, args) =>
            { Viewport = args.EffectiveViewport; Changed?.Invoke(); };
        }
    }
    private readonly FrameworkElement target;
    private readonly ViewportObservation observation;
    private readonly Func<bool> allowed;
    private readonly Action<bool> changed;
    private XamlRoot? root;
    private bool disposed;
    private List<(UIElement Element, long Token)>? ancestors;
    internal NativeMotionVisibility(FrameworkElement target, Func<bool> allowed, Action<bool> changed)
    {
        this.target = target; this.allowed = allowed; this.changed = changed;
        observation = observations.GetValue(target, static element => new(element));
        observation.Changed += Refresh;
    }
    // A collapsed ancestor can leave the descendant's effective viewport unchanged.
    // One owner can opt the shared observation into invalidation for all its listeners.
    internal void ObserveAncestorVisibility()
    {
        if (disposed || ancestors != null) return;
        ancestors = [];
        target.Loaded += AttachAncestors;
        target.Unloaded += DetachAncestors;
        if (observation.IsAttached) WatchAncestors();
    }

    private void AttachAncestors(object sender, RoutedEventArgs args) => WatchAncestors();

    private void WatchAncestors()
    {
        ClearAncestors();
        for (DependencyObject? parent = target; parent != null; parent = PresentationLayers.LogicalParent(parent))
            if (parent is UIElement element)
                ancestors!.Add((element, element.RegisterPropertyChangedCallback(
                    UIElement.VisibilityProperty, observation.VisibilityChanged)));
    }

    private void DetachAncestors(object sender, RoutedEventArgs args)
    {
        if (!target.IsLoaded) ClearAncestors();
    }

    private void ClearAncestors()
    {
        foreach (var (element, token) in ancestors!)
            element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
        ancestors.Clear();
    }

    // Static decorations may pre-realize an adjacent row. Animation, images and
    // video retain the exact viewport by default.
    internal double RealizationMargin { get; set; }

    internal void Refresh()
    {
        if (disposed) return;
        if (!ReferenceEquals(root, target.XamlRoot))
        {
            if (root is not null) root.Changed -= RootChanged;
            root = target.XamlRoot;
            if (root is not null) root.Changed += RootChanged;
        }
        var visible = observation.Viewport is { } viewport && viewport.Width > 0 && viewport.Height > 0 &&
            viewport.Right > -RealizationMargin && viewport.Bottom > -RealizationMargin &&
            viewport.Left < target.ActualWidth + RealizationMargin && viewport.Top < target.ActualHeight + RealizationMargin;
        var play = visible && observation.IsAttached && root?.IsHostVisible == true && allowed();
        for (DependencyObject? parent = target; play && parent is not null; parent = PresentationLayers.LogicalParent(parent))
            if (parent is FrameworkElement { Visibility: Visibility.Collapsed }) play = false;
        changed(play);
    }
    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();
#if ENABLE_WIDGET_VALIDATION
    internal string Diagnostics => $"attached={observation.IsAttached}, viewport={observation.Viewport}, host={root?.IsHostVisible}, allowed={allowed()}";
#endif
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        observation.Changed -= Refresh;
        if (ancestors != null)
        {
            target.Loaded -= AttachAncestors;
            target.Unloaded -= DetachAncestors;
            ClearAncestors();
        }
        if (root is not null) root.Changed -= RootChanged;
        changed(false);
    }
}
