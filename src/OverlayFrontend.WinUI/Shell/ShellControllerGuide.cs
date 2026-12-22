using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

/// <summary>Bounded native cells, measured whole labels, and one stable-height guide slot.</summary>
internal sealed partial class ShellControllerGuide : ContentControl, IDisposable
{
    private sealed class GuideLayer
    {
        internal readonly GuidePanel Panel = new();
        internal readonly List<(Button Button, FontIcon Icon, TextBlock Text, SolidColorBrush Fill, SolidColorBrush Ink, SolidColorBrush Edge)> Cells = [];
    }
    private GuideLayer front = new(), back = new();
    private string? dockTitle;
    private GuidePanel stage => front.Panel;
    private List<(Button Button, FontIcon Icon, TextBlock Text, SolidColorBrush Fill, SolidColorBrush Ink, SolidColorBrush Edge)> cells => front.Cells;
    private readonly Grid layers = new();
    private readonly Canvas outgoing = new() { IsHitTestVisible = false };
    private readonly List<FrameworkElement> typography = [];
    private IReadOnlyList<ControllerGuideHint> contextualHints = [];
    private IReadOnlyList<ControllerGuideHint> hostHints = ControllerGuideModel.TrayHints(false);
    private IReadOnlyList<ControllerGuideHint> current = [];
    private readonly ControllerGuidePublication stability = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer settleTimer;
    private object guideContext = new();
    private bool ready = true;
    private bool hidden, subscribed, disposed;
    private ShellChromePalette? palette;
    internal event Action? Changed;
    internal event Action<ControllerGuideHint>? Invoked;
    internal string HelpText { get; private set; } = string.Empty;
    internal bool ContextualReady => ready;
    internal bool HasPendingHints => !ready || stability.Remaining(Environment.TickCount64) > 0;
    internal FrameworkElement BackgroundSurface => stage;
    internal IReadOnlyList<FrameworkElement> Typography => typography;
    internal IReadOnlyList<ControllerGuideHint> DisplayedHints => stage.Selected.Where(i => i < current.Count).Select(i => current[i]).ToArray();
#if ENABLE_WIDGET_VALIDATION
    internal IReadOnlyList<ControllerGuideHint> PublishedHintsForValidation => current.ToArray();
    internal Button? VisibleButtonForValidation(ControllerGuideHint hint) => stage.Selected
        .Where(i => i < current.Count && current[i] == hint).Select(i => cells[i].Button).FirstOrDefault();
#endif

    internal ShellControllerGuide()
    {
        settleTimer = DispatcherQueue.CreateTimer();
        settleTimer.IsRepeating = false;
        settleTimer.Tick += (_, _) =>
        {
            if (disposed) return;
            if (stability.Commit(Environment.TickCount64)) Paint();
            ScheduleSettle();
        };
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = layers;
        layers.Children.Add(outgoing); layers.Children.Add(stage);
        InitializeLayer(front); InitializeLayer(back);
        SizeChanged += (_, _) => StopFade();
        Loaded += (_, _) => { if (!subscribed && !disposed) { subscribed = true; WidgetControllerPrompts.Changed += PromptsChanged; } stability.Reset(); Update(); };
        Unloaded += (_, _) =>
        {
            if (IsLoaded) return;
            StopFade(); settleTimer.Stop(); stability.Reset();
            if (subscribed) { WidgetControllerPrompts.Changed -= PromptsChanged; subscribed = false; }
        };
        Update();
    }

    private void InitializeLayer(GuideLayer layer)
    {
        // Maximum is the finite normalized button set plus host Back and Close.
        for (var i = 0; i < 16; ++i)
        {
            var icon = new FontIcon { MinWidth = 24, MinHeight = 24, VerticalAlignment = VerticalAlignment.Center };
            WidgetGlyphs.Apply(icon, new() { Id = "shell.guide", Kind = ViewNodeKind.ControllerGlyph, ControllerPrompt = ControllerPrompt.A }, WidgetControllerPrompts.PlayStation);
            var text = new TextBlock { TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            content.Children.Add(icon); content.Children.Add(text);
            var button = new Button { Content = content, IsTabStop = false, AllowFocusOnInteraction = false,
                Padding = new Thickness(10, 4, 10, 4), BorderThickness = new Thickness(1), CornerRadius = new(8),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var fill = new SolidColorBrush(); var ink = new SolidColorBrush(); var edge = new SolidColorBrush();
            button.Background = fill; button.Foreground = ink; button.BorderBrush = edge;
            foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
            {
                button.Resources["ButtonBackground" + state] = fill;
                button.Resources["ButtonForeground" + state] = ink;
                button.Resources["ButtonBorderBrush" + state] = edge;
            }
            var index = i;
            button.Click += (_, _) =>
            {
                // Retained labels never dispatch an action that disappeared or
                // changed meaning while the replacement guide is settling.
                if (ReferenceEquals(layer, front) && !hidden && index < current.Count && stability.Latest.Contains(current[index])) Invoked?.Invoke(current[index]);
            };
            AutomationProperties.SetAutomationId(button, "Overlay.Guide." + i);
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            layer.Cells.Add((button, icon, text, fill, ink, edge)); typography.Add(icon); typography.Add(text); layer.Panel.Children.Add(button);
        }
        layer.Panel.AddChrome();
        typography.Add(layer.Panel.Caption);
        layer.Panel.Fitted += () => { if (ReferenceEquals(layer, front)) UpdateHelp(); };
    }

    private void PromptsChanged()
    {
        StopFade(); Paint();
        for (var i = 0; i < back.Cells.Count; ++i)
            WidgetGlyphs.Apply(back.Cells[i].Icon, new() { Id = "shell.guide", Kind = ViewNodeKind.ControllerGlyph,
                ControllerPrompt = i < back.Panel.Hints.Count ? back.Panel.Hints[i].Prompt : ControllerPrompt.A }, WidgetControllerPrompts.PlayStation);
    }

    internal void Present(object context, bool contextualReady, IReadOnlyList<ControllerGuideHint> contextual,
        IReadOnlyList<ControllerGuideHint> host, bool hide = false, string? dockTitle = null)
    {
        this.dockTitle = dockTitle;
        guideContext = context; ready = contextualReady; contextualHints = contextual; hostHints = host;
        var visibilityChanged = hidden != hide;
        hidden = hide;
        Update();
        if (visibilityChanged) Paint();
    }
    internal void ApplyAppearance(IReadOnlyDictionary<string, BridgeNodeRenderStyles>? styles, AppearanceSettings appearance, bool animationsEnabled = true)
    {
        var nextPalette = ShellChromePalette.Resolve(styles, appearance);
        if (motionAppearance != appearance || systemAnimations != animationsEnabled || palette != nextPalette) StopFade();
        motionAppearance = appearance; systemAnimations = animationsEnabled; palette = nextPalette;
        stage.Anchor = back.Panel.Anchor = appearance.OverlayPosition switch { OverlayPosition.BottomLeft => 0, OverlayPosition.BottomRight => 1, _ => .5 };
        ApplyPalette(); stage.InvalidateArrange();
    }

    private void ApplyPalette()
    {
        if (palette is not { } colors) return;
        var grouped = !string.IsNullOrEmpty(stability.DisplayedTitle) && !colors.HighContrast;
        stage.Caption.Foreground = ShellChromePalette.Brush(colors.Text);
        stage.Backing.Background = ShellChromePalette.Brush(colors.Surface with
            { A = motionAppearance.Transparency == TransparencyPreference.Reduced ? (byte)255 : (byte)234 });
        stage.Backing.BorderBrush = ShellChromePalette.Brush(colors.Text with { A = 52 });
        stage.Backing.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < cells.Count; i++)
        {
            var primary = i < current.Count && current[i].Prompt == ControllerPrompt.A;
            var cell = cells[i];
            var fill = primary ? colors.Selected : colors.Surface;
            fill.A = colors.HighContrast || motionAppearance.Transparency == TransparencyPreference.Reduced ? byte.MaxValue : (byte)216;
            cell.Fill.Color = grouped ? Microsoft.UI.Colors.Transparent : fill;
            cell.Ink.Color = primary && !grouped ? colors.SelectedText : colors.Text;
            var edge = cell.Ink.Color; edge.A = colors.HighContrast ? byte.MaxValue : (byte)64;
            cell.Edge.Color = grouped ? Microsoft.UI.Colors.Transparent : edge;
            cell.Text.Foreground = cell.Ink; cell.Icon.Foreground = cell.Ink;
        }
    }

    private void Update()
    {
        if (disposed) return;
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(Update); return; }
        if (stability.Update(guideContext, ready, contextualHints, hostHints, Environment.TickCount64, dockTitle)) Paint();
        ScheduleSettle();
    }

    private void ScheduleSettle()
    {
        settleTimer.Stop();
        var remaining = stability.Remaining(Environment.TickCount64);
        if (disposed || !IsLoaded || remaining == 0) return;
        settleTimer.Interval = TimeSpan.FromMilliseconds(remaining);
        settleTimer.Start();
    }

    private void Paint()
    {
        if (disposed) return;
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(Paint); return; }
        var next = stability.Displayed;
        var changed = !current.SequenceEqual(next);
        // A newer publication can arrive before the destination even reaches the
        // screen. Repaint that hidden bank without retiring the still-visible one.
        var reuseIncoming = changed && !hidden && next.Count > 0 && IncomingStillHidden;
        var animate = changed && !reuseIncoming && current.Count > 0 && next.Count > 0 &&
            !hidden && IsLoaded && stage.ActualWidth > 0 && stage.ActualHeight > 0 && FadeRecipe.Incoming.Duration > TimeSpan.Zero;
        if (animate) PrepareFade();
        else if (hidden || (changed && !reuseIncoming)) StopFade();
        current = next;
        for (var i = 0; i < cells.Count; ++i)
        {
            var cell = cells[i];
            var hint = i < current.Count ? current[i] : new ControllerGuideHint(ControllerPrompt.A, string.Empty);
            cell.Text.Text = hint.Label;
            WidgetGlyphs.Apply(cell.Icon, new() { Id = "shell.guide", Kind = ViewNodeKind.ControllerGlyph, ControllerPrompt = hint.Prompt }, WidgetControllerPrompts.PlayStation);
            AutomationProperties.SetName(cell.Button, WidgetGlyphs.AccessibleName(hint.Prompt, WidgetControllerPrompts.PlayStation) + ": " + hint.Label);
        }
        // PrepareFade has detached the outgoing panel. It keeps its own caption,
        // backing and chip fills until its original commands have faded out.
        stage.Caption.Text = stability.DisplayedTitle ?? "";
        stage.Hints = current;
        ApplyPalette();
        stage.InvalidateMeasure();
        Opacity = hidden ? 0 : 1;
        IsHitTestVisible = Opacity > 0;
        UpdateHelp();
        if (animate) StartFade();
    }

    private void UpdateHelp()
    {
        var displayed = stage.Selected.Count == 0 ? Enumerable.Range(0, current.Count) : stage.Selected;
        HelpText = string.Join(". ", displayed.Where(index => index < current.Count).Select(index =>
            WidgetGlyphs.AccessibleName(current[index].Prompt, WidgetControllerPrompts.PlayStation) + ": " + current[index].Label)) + ".";
        AutomationProperties.SetName(this, HelpText);
        AutomationProperties.SetAccessibilityView(this, Opacity == 0 ? AccessibilityView.Raw : AccessibilityView.Content);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        StopFade(); settleTimer.Stop(); stability.Reset();
        if (subscribed) WidgetControllerPrompts.Changed -= PromptsChanged;
        subscribed = false;
    }

    private sealed partial class GuidePanel : Panel
    {
        internal IReadOnlyList<ControllerGuideHint> Hints { get; set; } = [];
        internal IReadOnlyList<int> Selected { get; private set; } = [];
        internal event Action? Fitted;
        internal double Anchor { get; set; } = .5;
        internal bool Interactive { get; set; } = true;
        private const double Gap = 10;
        internal readonly TextBlock Caption = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 190, IsHitTestVisible = false };
        internal readonly Border Backing = new() { CornerRadius = new(14), BorderThickness = new(1), IsHitTestVisible = false };
        private int cellCount;
        internal void AddChrome()
        {
            cellCount = Children.Count;
            Canvas.SetZIndex(Backing, -1);
            Children.Add(Backing);
            Children.Add(Caption);
            AutomationProperties.SetAccessibilityView(Caption, AccessibilityView.Raw);
        }
        protected override Size MeasureOverride(Size availableSize)
        {
            // Every cell remains measured so navigation never changes guide height.
            foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Selected = ControllerGuideModel.Fit(Hints, Children.Select(child => child.DesiredSize.Width).ToArray(), availableSize.Width, Gap);
            var width = Selected.Sum(i => Children[i].DesiredSize.Width) + Math.Max(0, Selected.Count - 1) * Gap;
            return new Size(double.IsFinite(availableSize.Width) ? Math.Min(width, availableSize.Width) : width,
                Math.Max(40, Children.Max(child => child.DesiredSize.Height)));
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            Selected = ControllerGuideModel.Fit(Hints, Children.Select(child => child.DesiredSize.Width).ToArray(), finalSize.Width, Gap);
            var width = Selected.Sum(i => Children[i].DesiredSize.Width) + Math.Max(0, Selected.Count - 1) * Gap;
            var x = Math.Max(0, (finalSize.Width - width) * Anchor);
            // Fit the commands first. A long name never displaces a shortcut.
            var extra = Math.Max(0, finalSize.Width - width);
            var title = Caption.Text.Length > 0 && extra > Caption.DesiredSize.Width + 50
                ? Caption.DesiredSize.Width + 22 : 0;
            var inset = Math.Min(9, (extra - title) * .5);
            var extent = width + title + 2 * inset;
            x = Math.Max(0, (finalSize.Width - extent) * Anchor);
            Backing.Arrange(new Rect(x, 3, extent, Math.Max(0, finalSize.Height - 6)));
            Caption.Opacity = title > 0 ? 1 : 0;
            Caption.Arrange(new Rect(x + inset + 7, 0, Math.Max(0, title - 22), finalSize.Height));
            x += title + inset;
            for (var i = 0; i < cellCount; ++i)
            {
                var shown = Selected.Contains(i);
                var child = Children[i];
                var actionable = Interactive && shown && (Hints[i].Button is not null || Hints[i].Prompt == ControllerPrompt.Guide);
                child.Opacity = shown ? 1 : 0; child.IsHitTestVisible = actionable;
                AutomationProperties.SetAccessibilityView(child, actionable ? AccessibilityView.Content : AccessibilityView.Raw);
                child.Arrange(new Rect(shown ? x : 0, 0, child.DesiredSize.Width, finalSize.Height));
                if (shown) x += child.DesiredSize.Width + Gap;
            }
            Fitted?.Invoke();
            return finalSize;
        }
    }
}
