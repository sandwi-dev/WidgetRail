using System.Numerics;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Motion;

internal readonly record struct WidgetMotionOptions(WidgetSectionAnimation Section, WidgetModalAnimation Modal,
    WidgetFocusAnimation Focus, bool AnimateDialogs, bool Reduced, double Speed, WidgetPageAnimation Page = WidgetPageAnimation.Slide)
{
    internal static WidgetMotionOptions From(AppearanceSettings appearance, bool systemAnimationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var reduced = appearance.Motion == MotionPreference.Reduced ||
            appearance.Motion == MotionPreference.System && !systemAnimationsEnabled;
        var speed = double.IsFinite(appearance.WidgetAnimationSpeed)
            ? Math.Clamp(appearance.WidgetAnimationSpeed, AppearanceSettings.MinimumWidgetAnimationSpeed,
                AppearanceSettings.MaximumWidgetAnimationSpeed) : 1;
        return new(appearance.SectionAnimation, appearance.ModalAnimation, appearance.FocusAnimation,
            appearance.AnimateWidgetModals, reduced, speed, appearance.PageAnimation);
    }

    internal TimeSpan Duration(double milliseconds) => Reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(milliseconds /
        (double.IsFinite(Speed) ? Math.Clamp(Speed, .5, 2) : 1));
}

/// <summary>Viewport-local presentation only. Insets are outside the content transform.</summary>
internal readonly record struct WidgetMotionPose(Vector3 Translation, Vector3 Scale, float Opacity, Vector4 Insets, float Rotation = 0)
{
    internal static WidgetMotionPose Identity => new(Vector3.Zero, Vector3.One, 1, Vector4.Zero);
}

internal enum WidgetMotionEasing { Smooth, EaseIn, EaseOut, Linear }
internal readonly record struct WidgetMotionStep(float At, WidgetMotionPose Pose);
internal readonly record struct WidgetMotionRecipe(WidgetMotionPose From, WidgetMotionPose To, TimeSpan Duration,
    WidgetMotionEasing Easing = WidgetMotionEasing.Smooth, TimeSpan Delay = default)
{
    internal IReadOnlyList<WidgetMotionStep>? Steps { get; init; }

    internal static WidgetMotionRecipe Named(WidgetRail.WidgetStyling.WrssMotionRecipe recipe, WidgetMotionOptions options,
        WidgetMotionPose from, WidgetMotionPose to, bool reverse = false, Vector2 viewport = default, int direction = 1,
        bool outgoing = false, bool page = false)
    {
        var frames = reverse ? recipe.Frames.Reverse() : recipe.Frames;
        var steps = frames.Select(frame =>
        {
            var track = outgoing ? frame.Outgoing! : frame.Incoming;
            var sign = recipe.FixedDirection || direction >= 0 ? 1 : -1;
            var pose = Interpolate(from, to, (float)track.Travel);
            var left = sign > 0 ? track.ClipLeading : track.ClipTrailing;
            var right = sign > 0 ? track.ClipTrailing : track.ClipLeading;
            return new WidgetMotionStep((float)(reverse ? 1 - frame.At : frame.At), pose with
            {
                Translation = pose.Translation + new Vector3((float)(track.OffsetX + sign * track.ShiftX * viewport.X / 100),
                    (float)(track.OffsetY + sign * track.ShiftY * viewport.Y / 100), 0),
                Scale = pose.Scale * new Vector3((float)(track.Scale * (track.ScaleX ?? 1)), (float)(track.Scale * (track.ScaleY ?? 1)), 1),
                Opacity = pose.Opacity * (float)track.Opacity, Rotation = pose.Rotation + (float)track.Rotation,
                Insets = pose.Insets + new Vector4((float)(left * viewport.X / 100), 0, (float)(right * viewport.X / 100),
                    (float)(track.ClipBottom * viewport.Y / 100)),
            });
        }).ToArray();
        var easing = recipe.Easing switch
        {
            "linear" => WidgetMotionEasing.Linear,
            "ease-in" => reverse ? WidgetMotionEasing.EaseOut : WidgetMotionEasing.EaseIn,
            "ease-out" => reverse ? WidgetMotionEasing.EaseIn : WidgetMotionEasing.EaseOut,
            _ => WidgetMotionEasing.Smooth,
        };
        var duration = page ? recipe.PageDuration ?? recipe.Duration : recipe.Duration;
        return new(steps[0].Pose, steps[^1].Pose, options.Duration(Math.Min(duration, 2000 * options.Speed)), easing) { Steps = steps };
    }

    internal WidgetMotionPose Sample(double t)
    {
        if (Steps is not { Count: >= 2 } steps) return Interpolate(From, To, (float)(t * t * (3 - 2 * t)));
        for (var i = 1; i < steps.Count; ++i)
        {
            if (t > steps[i].At) continue;
            var p = (float)Math.Clamp((t - steps[i - 1].At) / (steps[i].At - steps[i - 1].At), 0, 1);
            var eased = Easing switch
            {
                WidgetMotionEasing.Linear => p, WidgetMotionEasing.EaseIn => p * p * p,
                WidgetMotionEasing.EaseOut => 1 - MathF.Pow(1 - p, 3), _ => p * p * (3 - 2 * p),
            };
            return Interpolate(steps[i - 1].Pose, steps[i].Pose, eased);
        }
        return To;
    }

    private static WidgetMotionPose Interpolate(WidgetMotionPose a, WidgetMotionPose b, float p) => new(
        Vector3.Lerp(a.Translation, b.Translation, p), Vector3.Lerp(a.Scale, b.Scale, p), a.Opacity + (b.Opacity - a.Opacity) * p,
        Vector4.Lerp(a.Insets, b.Insets, p), a.Rotation + (b.Rotation - a.Rotation) * p);
}
internal readonly record struct WidgetSectionMotion(WidgetMotionRecipe Incoming, WidgetMotionRecipe Outgoing);
internal enum WidgetResizeReason { WidgetSwitch, ContentSizeChanged }

/// <summary>Existing global preset meaning, independent of controls and compositor resources.</summary>
internal static class WidgetMotionPolicy
{
    // Selection paints and layout moves share an ancestor's clip. A theme can
    // request a content recipe there; fall back to native travel if it needs its own clip.
    internal static bool SupportsUnclippedTarget(WidgetRail.WidgetStyling.WrssMotionRecipe recipe) =>
        recipe.Frames.All(frame => frame.Incoming.ClipLeading == 0 && frame.Incoming.ClipTrailing == 0 && frame.Incoming.ClipBottom == 0);

    internal static bool CanAnimateSize(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) &&
        width > 0 && height > 0 && width <= float.MaxValue && height <= float.MaxValue;

    // Whole-overlay entrance is independent of section and widget-switch presets.
    internal static WidgetMotionRecipe OverlayVisibility(AppearanceSettings appearance, bool systemAnimationsEnabled,
        bool opening)
    {
        var options = WidgetMotionOptions.From(appearance, systemAnimationsEnabled);
        var animate = appearance.AnimateOverlayVisibility && !options.Reduced;
        var hidden = WidgetMotionPose.Identity with { Opacity = 0 };
        return new(opening ? hidden : WidgetMotionPose.Identity, opening ? WidgetMotionPose.Identity : hidden,
            animate ? options.Duration(opening ? 140 : 100) : TimeSpan.Zero,
            opening ? WidgetMotionEasing.EaseOut : WidgetMotionEasing.EaseIn);
    }

    // The shell resizes from the previously presented extent, anchored above the
    // tray. This is independent of section presets; equal extents need no motion.
    internal static WidgetMotionRecipe WidgetResize(AppearanceSettings appearance, bool systemAnimationsEnabled,
        Vector2 previousSize, Vector2 destinationSize, bool systemHighContrast = false,
        WidgetResizeReason reason = WidgetResizeReason.WidgetSwitch)
    {
        ValidateSize(previousSize); ValidateSize(destinationSize);
        var options = WidgetMotionOptions.From(appearance, systemAnimationsEnabled);
        var duration = options.Duration((reason == WidgetResizeReason.ContentSizeChanged || appearance.AnimateWidgetSwitching) && appearance.Transparency != TransparencyPreference.Reduced &&
            appearance.Contrast != ContrastPreference.High && !(appearance.Contrast == ContrastPreference.System && systemHighContrast) &&
            previousSize != destinationSize ? 140 : 0);
        return new(WidgetMotionPose.Identity with { Scale = new(previousSize / destinationSize, 1) }, WidgetMotionPose.Identity, duration);
    }

    internal static WidgetSectionMotion ArtworkCrossfade(TimeSpan duration)
    {
        var shown = WidgetMotionPose.Identity;
        return new(new(shown with { Opacity = 0 }, shown, duration), new(shown, shown, duration));
    }

    internal static WidgetSectionMotion GuideFadeThrough(AppearanceSettings appearance, bool systemAnimationsEnabled, bool highContrast)
    {
        var options = WidgetMotionOptions.From(appearance, systemAnimationsEnabled);
        var animate = options.Section != WidgetSectionAnimation.None && !highContrast &&
            appearance.Transparency != TransparencyPreference.Reduced;
        var dismiss = options.Duration(animate ? 80 : 0);
        var reveal = options.Duration(animate ? 160 : 0);
        var shown = WidgetMotionPose.Identity;
        var hidden = shown with { Opacity = 0 };
        // Text cannot crossfade legibly at the same coordinates. Keep the
        // old labels until their fade finishes. Give the new labels enough
        // time to appear gradually even when a widget is laying out a new view.
        return new(new(hidden, shown, reveal, WidgetMotionEasing.EaseOut, Delay: dismiss),
            new(shown, hidden, dismiss, WidgetMotionEasing.EaseIn));
    }

    internal static WidgetSectionMotion Page(WidgetMotionOptions options, Vector2 viewport, int direction)
    {
        ValidateSize(viewport);
        var duration = options.Duration(options.Page == WidgetPageAnimation.None ? 0 : 200);
        var shown = WidgetMotionPose.Identity;
        if (duration == TimeSpan.Zero) return new(new(shown, shown, duration), new(shown, shown, duration));
        if (direction == 0 || options.Page == WidgetPageAnimation.Fade)
            return new(new(shown with { Opacity = 0 }, shown, duration / 2, Delay: duration / 2),
                new(shown, shown with { Opacity = 0 }, duration / 2));
        var section = options.Page switch
        {
            WidgetPageAnimation.VerticalSlide => WidgetSectionAnimation.VerticalSlide,
            WidgetPageAnimation.Reveal => WidgetSectionAnimation.Reveal,
            WidgetPageAnimation.CoverSlide => WidgetSectionAnimation.CoverSlide,
            _ => WidgetSectionAnimation.Slide,
        };
        var recipe = Section(options with { Section = section }, viewport, direction);
        return new(recipe.Incoming with { Duration = duration }, recipe.Outgoing with { Duration = duration });
    }

    internal static WidgetSectionMotion Section(WidgetMotionOptions options, Vector2 viewport, int direction)
    {
        ValidateSize(viewport);
        var incoming = WidgetMotionPose.Identity;
        var outgoing = WidgetMotionPose.Identity;
        var sign = direction < 0 ? -1 : 1;
        var duration = options.Duration(options.Section == WidgetSectionAnimation.None ? 0 : 208);
        if (duration == TimeSpan.Zero) return new(new(incoming, incoming, duration), new(outgoing, outgoing, duration));
        switch (options.Section)
        {
            case WidgetSectionAnimation.Slide:
                incoming = incoming with { Translation = new(sign * viewport.X, 0, 0) };
                outgoing = outgoing with { Translation = new(-sign * viewport.X, 0, 0) }; break;
            case WidgetSectionAnimation.VerticalSlide:
                incoming = incoming with { Translation = new(0, sign * viewport.Y, 0) };
                outgoing = outgoing with { Translation = new(0, -sign * viewport.Y, 0) }; break;
            case WidgetSectionAnimation.Reveal:
            case WidgetSectionAnimation.CoverSlide:
                incoming = incoming with { Insets = sign > 0 ? new(viewport.X, 0, 0, 0) : new(0, 0, viewport.X, 0) };
                outgoing = outgoing with { Insets = sign > 0 ? new(0, 0, viewport.X, 0) : new(viewport.X, 0, 0, 0) };
                if (options.Section == WidgetSectionAnimation.CoverSlide)
                    incoming = incoming with { Translation = new(sign * viewport.X, 0, 0) };
                break;
            case WidgetSectionAnimation.Paging:
                incoming = incoming with { Translation = new(0, viewport.Y, 0) };
                outgoing = outgoing with { Translation = new(0, -viewport.Y * .08f, 0), Scale = new(.96f, .96f, 1),
                    Insets = new(0, 0, 0, viewport.Y) }; break;
            default: throw new ArgumentOutOfRangeException(nameof(options));
        }
        return new(new(incoming, WidgetMotionPose.Identity, duration), new(WidgetMotionPose.Identity, outgoing, duration));
    }

    internal static WidgetMotionRecipe Preview(WidgetMotionOptions options, bool media = false)
    {
        var duration = options.Duration(140);
        var shown = WidgetMotionPose.Identity;
        var hidden = duration == TimeSpan.Zero ? shown : shown with
        { Opacity = 0, Scale = media ? Vector3.One : new(.97f, .97f, 1) };
        return new(hidden, shown, duration, WidgetMotionEasing.EaseOut);
    }

    internal static WidgetMotionRecipe Dialog(WidgetMotionOptions options, bool opening, bool scrim = false, bool fadeOnly = false)
    {
        var hidden = WidgetMotionPose.Identity with { Opacity = 0 };
        if (!scrim && !fadeOnly) hidden = hidden with { Translation = new(0, 14, 0),
            Scale = options.Modal == WidgetModalAnimation.Zoom ? new(.9f, .9f, 1) : Vector3.One };
        var duration = options.AnimateDialogs ? options.Duration(fadeOnly ? 160 : 260) : TimeSpan.Zero;
        return opening ? new(hidden, WidgetMotionPose.Identity, duration) : new(WidgetMotionPose.Identity, hidden, duration);
    }

    /// <summary>Apply only to the focus decoration. Text/artwork and WRSS control scale are separate.</summary>
    internal static WidgetMotionRecipe Focus(WidgetMotionOptions options, Vector2 size, bool entering)
    {
        ValidateSize(size);
        var hidden = WidgetMotionPose.Identity with { Opacity = 0 };
        var duration = options.Duration(options.Focus switch
        {
            WidgetFocusAnimation.Fade => 240, WidgetFocusAnimation.Settle => 220,
            WidgetFocusAnimation.None => 0, _ => throw new ArgumentOutOfRangeException(nameof(options)),
        });
        if (entering && options.Focus == WidgetFocusAnimation.Settle)
        {
            var inset = Math.Min(Math.Min(size.X, size.Y) * .15f, 6);
            hidden = hidden with { Scale = new(1 - 2 * inset / size.X, 1 - 2 * inset / size.Y, 1), Opacity = .65f };
        }
        return entering ? new(hidden, WidgetMotionPose.Identity, duration) :
            new(WidgetMotionPose.Identity, WidgetMotionPose.Identity with { Opacity = 0 }, duration);
    }

    /// <summary>Headers translate without resizing glyphs; selection surfaces may also resize.</summary>
    internal static WidgetMotionRecipe Layout(WidgetMotionOptions options, Vector2 displacement, Vector2 priorSize,
        Vector2 currentSize, bool selectionSurface)
    {
        ValidateSize(priorSize); ValidateSize(currentSize);
        if (!float.IsFinite(displacement.X) || !float.IsFinite(displacement.Y)) throw new ArgumentOutOfRangeException(nameof(displacement));
        // The compositor target scales around the current surface center.
        // Compensate that pivot so the old selection's top-left stays exact.
        var translation = selectionSurface ? displacement + (priorSize - currentSize) / 2 : displacement;
        var from = WidgetMotionPose.Identity with { Translation = new(translation, 0),
            Scale = selectionSurface ? new(priorSize.X / currentSize.X, priorSize.Y / currentSize.Y, 1) : Vector3.One };
        return new(from, WidgetMotionPose.Identity, options.Duration(options.Section == WidgetSectionAnimation.None ? 0 : 208));
    }

    private static void ValidateSize(Vector2 size)
    {
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
    }
}
