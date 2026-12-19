using System.Globalization;
using System.Numerics;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Browser;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private Dictionary<Binding, ElementAnimation>? elementAnimations;
    internal BrowserOwner? AnimationBrowser { get; set; }
    private bool motionSuspended;
#if ENABLE_WIDGET_VALIDATION
    internal int RunningAnimations => elementAnimations?.Values.Count(a => a.Running) ?? 0;
    internal int ElementStarts { get; private set; }
    internal string AnimationDiagnostics => elementAnimations == null ? "none" :
        string.Join(", ", elementAnimations.Values.Select(a => a.Diagnostics));
#endif

    internal void SuspendElementMotion(bool value)
    {
        if (motionSuspended == value) return;
        motionSuspended = value;
        RefreshElementAnimations();
    }

    private void RefreshElementAnimations()
    {
        if (elementAnimations == null) return;
        foreach (var pair in elementAnimations)
            pair.Value.Refresh(MotionOptions, presentationActive && !motionSuspended && !IsModalBackdrop(pair.Key.Identity.Id));
    }

    private WidgetMotionOptions MotionOptions => WidgetMotionOptions.From(appearance, systemAnimationsEnabled);

    private void RetireElementAnimation(Binding binding)
    {
        if (elementAnimations != null && elementAnimations.Remove(binding, out var animation)) animation.Dispose();
    }

    private void UpdateElementAnimation(Binding binding, ViewNode node, BridgeNodeRenderStyles? style)
    {
        // A repeating plot moves inside its fixed viewport. Ordinary charts,
        // button feedback and navigation keep their native targets.
        FrameworkElement? host = node.Kind switch
        {
            ViewNodeKind.Drawing => (binding.Element as WidgetDrawing)?.MotionLayer,
            ViewNodeKind.LineGraph => (binding.Element as WidgetLineGraph)?.MotionLayer,
            ViewNodeKind.Grid or ViewNodeKind.Stack or ViewNodeKind.Row or ViewNodeKind.Image or ViewNodeKind.Spacer => binding.MotionHost,
            _ => null
        };
        if (style?.Animation is not { Duration: > 0 } motion || host is null)
        {
            RetireElementAnimation(binding);
            return;
        }
        var repeat = style.Base.GetValueOrDefault("animation")?.Text.EndsWith(" infinite", StringComparison.Ordinal) == true;
        var delay = Math.Clamp(style.Base.GetValueOrDefault("animation-delay")?.Number ?? 0, 0, 2000);
        var pivot = style.Base.GetValueOrDefault("transform-origin")?.Text;
        var input = style.Base.GetValueOrDefault("animation-input")?.Text;
        var settings = (repeat, delay, pivot, input);
        elementAnimations ??= new();
        if (!elementAnimations.TryGetValue(binding, out var animation) || !animation.Matches(host, motion, settings))
        {
            RetireElementAnimation(binding);
            animation = new(host, motion, settings, this, (binding.Element as WidgetDrawing)?.MotionViewport);
            elementAnimations[binding] = animation;
        }
        animation.Refresh(MotionOptions, presentationActive && !motionSuspended && !IsModalBackdrop(node.Id));
    }

    private sealed class ElementAnimation : IDisposable
    {
        private readonly FrameworkElement layer;
        private readonly WrssMotionRecipe motion;
        private readonly (bool Repeat, double Delay, string? Pivot, string? Input) settings;
        private readonly WidgetViewPresenter owner;
        private readonly NativeMotionVisibility visibility;
        private WidgetCompositionTarget? target;
        private WidgetMotionOptions options;
        private WidgetMotionRecipe recipe;
        private Vector2 extent;
        private bool allowed, driven;
        private IDisposable? signal;
        internal bool Running => target != null;
#if ENABLE_WIDGET_VALIDATION
        internal string Diagnostics => visibility.Diagnostics;
#endif

        internal ElementAnimation(FrameworkElement layer, WrssMotionRecipe motion,
            (bool, double, string?, string?) settings, WidgetViewPresenter owner, FrameworkElement? viewport)
        {
            this.layer = layer;
            this.motion = motion;
            this.settings = settings;
            this.owner = owner;
            visibility = new(viewport ?? layer, () => allowed && layer.ActualWidth > 0 && layer.ActualHeight > 0, Show);
            if (viewport != null) layer.SizeChanged += MotionSizeChanged;
        }

        internal bool Matches(FrameworkElement host, WrssMotionRecipe other, (bool, double, string?, string?) next) =>
            ReferenceEquals(layer, host) && settings == next && (ReferenceEquals(motion, other) || motion.Name == other.Name &&
                motion.Duration == other.Duration && motion.Easing == other.Easing && motion.Frames.SequenceEqual(other.Frames));

        internal void Refresh(WidgetMotionOptions policy, bool active)
        {
            if (options != policy) Stop();
            options = policy;
            allowed = active && !policy.Reduced;
            visibility.Refresh();
        }

        private void Show(bool visible)
        {
            var size = new Vector2((float)layer.ActualWidth, (float)layer.ActualHeight);
            if (visible && target != null && size == extent) return;
            Stop();
            if (!visible) return;
            extent = size;
            var identity = WidgetMotionPose.Identity;
            recipe = WidgetMotionRecipe.Named(motion, options, identity, identity, viewport: size) with
                { Delay = options.Duration(settings.Delay) };
            if (recipe.Duration < TimeSpan.FromMilliseconds(1)) return;
            target = WidgetCompositionTarget.ForClippedDialog(layer, size);
            if (settings.Pivot?.Split(' ') is [var x, var y])
            {
                static float Fraction(string text) => float.TryParse(text.TrimEnd('%'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? Math.Clamp(v / 100, 0, 1) : .5f;
                target.SetAnchor(new Vector3(size.X * Fraction(x), size.Y * Fraction(y), 0));
            }
            target.StartElement(recipe, settings.Repeat);
#if ENABLE_WIDGET_VALIDATION
            owner.ElementStarts++;
#endif
            if (settings.Input?.Split(' ') is [var key, var index] && index.Length == 1 && index[0] is >= '0' and <= '3' &&
                owner.frame is { } frame)
                signal = (owner.AnimationBrowser ?? owner.BrowserOwner)?.SubscribeMotion(frame.Authority, key, index[0] - '0', Sample);
        }

        private void Sample(double? value)
        {
            if (target == null) return;
            if (value is double progress)
            {
                driven = true;
                target.Set(recipe.Sample(progress));
            }
            else if (driven)
            {
                driven = false;
                target.StartElement(recipe, settings.Repeat);
            }
        }

        private void Stop()
        {
            signal?.Dispose(); signal = null; driven = false;
            target?.Dispose(); target = null;
        }
        private void MotionSizeChanged(object sender, SizeChangedEventArgs args) => visibility.Refresh();

        public void Dispose()
        {
            layer.SizeChanged -= MotionSizeChanged;
            visibility.Dispose();
        }
    }
}
