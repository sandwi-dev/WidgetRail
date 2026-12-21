using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.OverlayFrontend.WinUI.Motion;

namespace WinUiMotion.Tests;

[TestClass]
public sealed class MediaCropMotionTests
{
    [TestMethod]
    [DataRow(6144, 1728, 16, 9, 844.8f, 475.2f)]
    [DataRow(2048, 1152, 4, 3, 1061.6f, 597.15f)]
    [DataRow(1024, 1920, 16, 9, 400f, 225f)]
    [DataRow(1920, 1080, 9, 16, 272f, 512f)]
    [DataRow(1920, 1080, 16, 9, 640f, 360f)]
    public void CropRevealsTheEntireRecordingAtTheInlineDestination(int width, int height,
        int videoWidth, int videoHeight, float slotWidth, float slotHeight)
    {
        var viewport = new Vector2(width, height);
        var picture = new Vector2(videoWidth, videoHeight);
        var slot = new Vector2(slotWidth, slotHeight);
        var origin = new Vector2(343.4f, 126.625f);
        var fitted = picture * Math.Min(width / picture.X, height / picture.Y);
        var cover = picture * Math.Max(width / picture.X, height / picture.Y);
        var expected = picture * Math.Min(slotWidth / picture.X, slotHeight / picture.Y);
        var (from, to) = MediaCropMotion.Return(viewport, fitted, origin, slot);
        Check(from, (viewport - cover) / 2, cover);
        Check(to, origin + (slot - expected) / 2, expected);

        void Check(WidgetMotionPose pose, Vector2 position, Vector2 size)
        {
            Assert.AreEqual(pose.Scale.X, pose.Scale.Y);
            var shift = new Vector2(pose.Translation.X, pose.Translation.Y);
            var actual = shift + (viewport - fitted) / 2;
            Assert.AreEqual(position.X, actual.X, .01f);
            Assert.AreEqual(position.Y, actual.Y, .01f);
            Assert.AreEqual(size.X, fitted.X * pose.Scale.X, .01f);
            Assert.AreEqual(size.Y, fitted.Y * pose.Scale.Y, .01f);
        }
    }
}
