using System.Numerics;
using WidgetRail.OverlayFrontend.WinUI.Motion;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// Both poses act on the complete, fitted picture. At the first frame the
// window clips it exactly as UniformToFill did. At the last it is fully visible.
internal static class MediaCropMotion
{
    internal static (WidgetMotionPose From, WidgetMotionPose To) Return(
        Vector2 viewport, Vector2 fitted, Vector2 destinationOrigin, Vector2 destinationSize)
    {
        var offset = (viewport - fitted) / 2;
        var cover = Vector2.Divide(viewport, fitted);
        var fit = Vector2.Divide(destinationSize, fitted);
        return (Center(Math.Max(cover.X, cover.Y), viewport / 2),
            Center(Math.Min(fit.X, fit.Y), destinationOrigin + destinationSize / 2));

        WidgetMotionPose Center(float scale, Vector2 center) => WidgetMotionPose.Identity with
        {
            Scale = new(scale, scale, 1),
            Translation = new(center - offset - fitted * (scale / 2), 0)
        };
    }
}
