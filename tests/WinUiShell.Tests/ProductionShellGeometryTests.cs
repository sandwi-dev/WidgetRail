using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetProtocol;

namespace WinUiShell.Tests;

[TestClass]
public sealed class ProductionShellGeometryTests
{
    [TestMethod]
    public void DockLensIsSymmetricAndStaysWithinTheRail()
    {
        var peak = ProductionShellGeometry.Lens(0, 40, 78, 40);
        Assert.AreEqual(.4, peak, .001);
        Assert.AreEqual(peak / 2, ProductionShellGeometry.Lens(-1, 40, 78, 40), .001);
        Assert.AreEqual(peak / 2, ProductionShellGeometry.Lens(1, 40, 78, 40), .001);
        Assert.AreEqual(0, ProductionShellGeometry.Lens(2, 40, 78, 40));
        Assert.AreEqual(0, ProductionShellGeometry.Lens(0, 40, 78, 0));
        foreach (var size in new[] { 28, 36, 40, 48 })
            for (var i = -200; i <= 200; ++i)
                Assert.IsTrue((1 + ProductionShellGeometry.Lens(i / 100d, size, 70, 50)) * size <= 60.01);
    }

    [TestMethod]
    public void DockArtFocusBadgesAndRecordingDotStayInsideEverySlot()
    {
        foreach (var tile in new double[] { 44, 45.5, 48, 50, 53.25, 60, 64 })
        foreach (var requested in new[] { 28, 34, 40, 44, 48 })
        foreach (var gap in new[] { 6, 14, 24 })
        foreach (var framed in new[] { true, false })
        foreach (var pressed in new[] { true, false })
        foreach (var strength in new[] { 0, 20, 40, 50 })
        for (var step = -20; step <= 20; step++)
        {
            var distance = step / 10d;
            var icon = ProductionShellGeometry.DockIconSize(tile, requested);
            var weight = ProductionShellGeometry.Lens(distance, icon, tile + gap, strength);
            var p = ProductionShellGeometry.ArrangeIcon(tile, icon, weight, Math.Clamp(distance, -1, 1) * weight * 14, pressed, framed);
            var radius = p.Scale * (icon / 2 + (framed ? ProductionShellGeometry.FocusPadding : 0));
            Assert.IsTrue(Math.Abs(p.X) + radius <= tile / 2 - 1 + .001);
            Assert.IsTrue(tile / 2 + p.Y - radius >= 1 - .001);
            Assert.IsTrue(tile / 2 + p.Y + radius <= tile - 7 + .001);
            Assert.IsTrue(p.BadgeX <= -1 && tile + p.BadgeX >= 30 && p.BadgeTop >= 1 && p.BadgeBottom <= -7);
            Assert.IsTrue(p.DotX <= -1 && p.DotY <= -7);
            if (tile >= 50) Assert.IsTrue(tile + p.BadgeBottom - p.BadgeTop >= 36);
        }
    }

    [TestMethod]
    public void GuideUsesBalancedCompactGapsWithoutShrinkingItsTextSlot()
    {
        var bands = ProductionShellGeometry.Bands(900);
        Assert.AreEqual(8, bands.ContentGap);
        Assert.AreEqual(8, bands.GuideGap);
        Assert.AreEqual(58, bands.GuideHeight);
        Assert.AreEqual(76, bands.RailHeight);
    }

    [TestMethod]
    public void TileCapacityIsBoundedAndStatusCannotConsumeIcons()
    {
        foreach (var width in new[] { 1d, 64, 180, 320, 640, 900, 1920, 3840 })
        foreach (var count in new[] { 0, 1, 5, 9, 15, 100, 256 })
        foreach (var centered in new[] { true, false })
        {
            var layout = ProductionShellGeometry.Rail(width, count, centered);
            Assert.IsTrue(layout.TileSize > 0 && layout.TileSize <= 64);
            Assert.IsTrue(layout.VisibleCount <= count && layout.VisibleCount >= 0);
            Assert.IsTrue(layout.GuideWidth > 0 && layout.GuideWidth <= width);
            Assert.IsTrue(layout.ViewportWidth + (layout.Overflow ? 84 : 0) <= width);
            if (layout.StatusWidth > 0)
                Assert.IsTrue(layout.ViewportWidth + (layout.Overflow ? 84 : 0) + layout.StatusWidth * (centered ? 2 : 1) + 28 <= width);
        }
    }

    [TestMethod]
    public void CatalogShrinksTilesBeforeIntroducingOverflow()
    {
        var fitting = ProductionShellGeometry.Rail(1200, 10);
        Assert.IsFalse(fitting.Overflow);
        Assert.AreEqual(58, fitting.TileSize);
        var overflowing = ProductionShellGeometry.Rail(1200, 30);
        Assert.IsTrue(overflowing.Overflow);
        Assert.AreEqual(64, overflowing.TileSize);
        Assert.AreEqual(8, overflowing.VisibleCount);
    }

    [TestMethod]
    public void ShortViewportsCollapseEmptyBandsWithoutNegativeOrOverflowingRegions()
    {
        foreach (var height in new[] { 0d, 1, 64, 140, 183, 400, 1080 })
        {
            var bands = ProductionShellGeometry.Bands(height);
            Assert.IsTrue(bands.ContentHeight >= 0 && bands.ContentGap >= 0 && bands.GuideHeight >= 0 && bands.GuideGap >= 0 && bands.RailHeight >= 0);
            Assert.AreEqual(height, bands.ContentHeight + bands.ContentGap + bands.GuideHeight + bands.GuideGap + bands.RailHeight, .001);
        }
    }
}
