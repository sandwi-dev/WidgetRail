using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>Focus snaps between measured sections. The trailing body keeps its
/// own viewport while the header or intermediate sections scroll out of view.</summary>
internal sealed partial class WidgetFocusRevealGrid : Grid
{
    private readonly RevealContent content = new();
    private readonly ScrollViewer viewport = new()
    {
        IsTabStop = false, BringIntoViewOnFocusChange = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
        HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        ZoomMode = ZoomMode.Disabled,
    };
    private readonly Border wheelTarget = new()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        IsHitTestVisible = false,
    };
    private int? activeRow;
    private double?[]? snapEnds;
    private FrameworkElement? peekTarget;
    private double peekExtent;

    internal void ConfigureStops(double?[]? ends, FrameworkElement? peek, double extent)
    {
        if ((snapEnds == ends || snapEnds is not null && ends is not null && snapEnds.SequenceEqual(ends)) &&
            ReferenceEquals(peekTarget, peek) && peekExtent == extent) return;
        snapEnds = ends;
        peekTarget = peek;
        peekExtent = extent;
        content.SetHeaderCount(ends is null ? 1 : ends.Length - 1);
        QueueReveal();
    }
    private bool queued;
    private bool initialSectionPosition = true;
    internal Grid Tracks => content;
    private bool reducedMotion;
    internal bool ReducedMotion
    {
        get => reducedMotion;
        set
        {
            if (reducedMotion == value) return;
            reducedMotion = value;
            if (value && activeRow.HasValue) QueueReveal();
        }
    }

    internal WidgetFocusRevealGrid()
    {
        Children.Add(viewport);
        // WinUI can start a second native scroll on a list passing under
        // the pointer during a section snap. A quick reversal can then leave
        // the painted content frozen even as both offsets keep changing.
        // Hit-test the moving viewport instead. The presenter still receives
        // reversals, and the focused control stays in the input tree.
        var surface = new Grid { Children = { content, wheelTarget } };
        viewport.Content = surface;
        viewport.ViewChanged += (_, args) =>
        {
            if (!args.IsIntermediate) wheelTarget.IsHitTestVisible = false;
        };
        // GotFocus can arrive after a subsequent wheel event. Sample the
        // committed destination on the dispatcher and let newer wheel input win.
        content.GettingFocus += (_, _) => RevealFocusedSection();
        // Give inner controls first refusal, then keep native wheel chaining from
        // leaving the outer viewport between sections. The presenter observes
        // handled events too, after the innermost scroll viewer has had its turn.
        content.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        surface.PointerWheelChanged += (_, args) => args.Handled = true;
        Unloaded += (_, _) =>
        {
            wheelDirection = 0;
            wheelTarget.IsHitTestVisible = false;
        };
        content.SizeChanged += (_, _) => { if (activeRow.HasValue) QueueReveal(); };
        // Nested controls have already processed their own reveal. The outer
        // viewport moves to a section boundary, never to an individual child.
        content.BringIntoViewRequested += (_, args) => args.Handled = true;
        Loaded += (_, _) => RevealFocusedSection();
    }

    internal void RevealFocusedSection()
    {
        observeNextFocus = true;
        QueueReveal();
    }

    private bool observeNextFocus;
    private int wheelDirection;
    private long lastWheel;
    internal ScrollViewer Viewport => viewport;
    internal bool InActiveSection(DependencyObject child) => activeRow is { } row && SectionOf(child) == row;

    private int? SectionOf(DependencyObject? child)
    {
        while (child is not null)
        {
            var parent = VisualTreeHelper.GetParent(child);
            if (ReferenceEquals(parent, content) && child is FrameworkElement element) return GetRow(element);
            child = parent;
        }
        return null;
    }

    internal static WidgetFocusRevealGrid? Containing(DependencyObject child)
    {
        for (var parent = VisualTreeHelper.GetParent(child); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is WidgetFocusRevealGrid sections) return sections;
        return null;
    }

    // Reserve the boundary packet before the native viewer starts scrolling.
    // The presenter observes handled events and decides whether to step.
    // Also guard a sliver of a different section under its own reveal.
    internal static void GuardInnerWheel(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not FrameworkElement element || Containing(element) is not { } sections ||
            args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;
        var point = args.GetCurrentPoint(element).Properties;
        if (point.IsHorizontalMouseWheel || point.MouseWheelDelta == 0) return;
        var direction = -Math.Sign(point.MouseWheelDelta);
        if (sections.Towards(element, direction) ||
            WidgetViewPresenter.NearestScroll(element) is { } inner && sections.AtEdge(inner, direction))
            args.Handled = true;
    }

    private bool AtEdge(ScrollViewer inner, int direction)
    {
        var horizontal = inner.VerticalScrollMode == ScrollMode.Disabled;
        var offset = horizontal ? inner.HorizontalOffset : inner.VerticalOffset;
        var extent = horizontal ? inner.ScrollableWidth : inner.ScrollableHeight;
        return (direction < 0 ? offset : extent - offset) <= 1 / XamlRoot.RasterizationScale;
    }

    private bool Towards(DependencyObject element, int direction) =>
        SectionOf(element) is { } row && (OffsetFor(row) - OffsetFor(activeRow ?? 0)) * direction > .5;

    private void ObserveFocus()
    {
        if (XamlRoot is null || SectionOf(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject) is not { } row) return;
        wheelDirection = 0;
        activeRow = row;
    }

    // One outer step per continuous wheel burst, including inertial tails.
    // Reversing direction is a new intent, even during the previous animation.
    internal bool TryStepWheel(int direction, ScrollViewer inner)
    {
        if (!IsLoaded || content.RowDefinitions.Count < 2 || viewport.ScrollableHeight <= 0) return false;
        var now = Environment.TickCount64;
        var continuing = direction == wheelDirection && now - lastWheel < 180;
        lastWheel = now;
        if (continuing) return true;
        wheelDirection = 0;
        var current = activeRow ?? 0;
        if (!ReferenceEquals(inner, viewport) && !AtEdge(inner, direction) && !Towards(inner, direction)) return false;
        // Several rows can share one stop (e.g. tabs and body in Details).
        var from = OffsetFor(current);
        for (var row = current + direction; row >= 0 && row < content.RowDefinitions.Count; row += direction)
        {
            if ((OffsetFor(row) - from) * direction < .5) continue;
            observeNextFocus = false;
            activeRow = row;
            wheelDirection = direction;
            QueueReveal();
            return true;
        }
        // At the first/last section, repeated input over a different row
        // must not give that clipped row ownership of the next direction.
        return !ReferenceEquals(inner, viewport) && SectionOf(inner) is { } other &&
            Math.Abs(OffsetFor(other) - from) > .5;
    }

    private double OffsetFor(int row)
    {
        var offset = row > 0 ? content.RowDefinitions[0].ActualHeight + content.RowSpacing : 0;
        if (snapEnds is { } ends && row < ends.Length && row < content.RowDefinitions.Count)
        {
            offset = 0;
            for (var i = 0; i < row; ++i) offset += content.RowDefinitions[i].ActualHeight + content.RowSpacing;
            if (row == 0 && peekTarget is { IsLoaded: true } peek && ReferenceEquals(peek.XamlRoot, XamlRoot))
                offset = Math.Clamp(peek.TransformToVisual(content).TransformPoint(new Point()).Y +
                    peekExtent - viewport.ViewportHeight, 0, content.RowDefinitions[0].ActualHeight);
            else if (ends[row] is { } end)
                offset = Math.Max(0, offset - Math.Max(0, end - content.RowDefinitions[row].ActualHeight));
        }
        return Math.Clamp(offset, 0, viewport.ScrollableHeight);
    }

    private void QueueReveal()
    {
        if (queued) return;
        queued = DispatcherQueue.TryEnqueue(() =>
        {
            queued = false;
            if (observeNextFocus)
            {
                observeNextFocus = false;
                ObserveFocus();
            }
            if (!IsLoaded || activeRow is not { } row || content.RowDefinitions.Count < 2) return;
            // Restoring the initial section should not play a long scroll.
            var offset = OffsetFor(row);
            var instant = ReducedMotion || snapEnds is not null && initialSectionPosition;
            wheelTarget.IsHitTestVisible = wheelDirection != 0 && !instant &&
                Math.Abs(viewport.VerticalOffset - offset) > 1 / XamlRoot.RasterizationScale;
            if (!viewport.ChangeView(null, offset, null, disableAnimation: instant)) wheelTarget.IsHitTestVisible = false;
            initialSectionPosition = false;
        });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        content.SetViewport(availableSize.Height);
        return base.MeasureOverride(availableSize);
    }

    private sealed partial class RevealContent : Grid
    {
        private int headerCount = 1;
        internal void SetHeaderCount(int count)
        {
            if (headerCount == count) return;
            headerCount = count;
            InvalidateMeasure();
        }
        private double viewportHeight = double.PositiveInfinity;
        internal void SetViewport(double height)
        {
            if (viewportHeight == height) return;
            viewportHeight = height;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (!double.IsFinite(viewportHeight) || RowDefinitions.Count < 2)
                return base.MeasureOverride(availableSize);
            // Let Grid measure Auto using the authored column widths and margins.
            // A second measure is only needed when the intrinsic header size changes.
            var count = Math.Min(headerCount, RowDefinitions.Count - 1);
            var previous = 0d;
            for (var i = 0; i < count; i++) previous += RowDefinitions[i].ActualHeight;
            var size = new Size(availableSize.Width, viewportHeight + previous + count * RowSpacing);
            var desired = base.MeasureOverride(size);
            double measured = 0;
            for (var i = 0; i < count; ++i)
            {
                var height = 0d;
                foreach (var child in Children)
                    if (child is FrameworkElement element && GetRow(element) == i)
                        height = Math.Max(height, element.DesiredSize.Height);
                measured += Math.Clamp(height, RowDefinitions[i].MinHeight, RowDefinitions[i].MaxHeight);
            }
            if (Math.Abs(measured - previous) > .01)
            {
                size.Height = viewportHeight + measured + count * RowSpacing;
                desired = base.MeasureOverride(size);
            }
            return new Size(desired.Width, size.Height);
        }
    }
}
