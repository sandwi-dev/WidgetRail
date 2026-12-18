using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetProtocol;

namespace WinUiShell.Tests;

[TestClass]
public sealed class ProductionShellGeometryTests
{
    [TestMethod]
    public void MeasuredTextReturnsSpaceToAnotherAutomaticTile()
    {
        var width = ProductionShellGeometry.FitDockWidth(138, 182);
        Assert.AreEqual(144, width);
        Assert.AreEqual(128, ProductionShellGeometry.FitDockWidth(12, 182));
        Assert.AreEqual(172, ProductionShellGeometry.FitDockWidth(400, 172));
        Assert.AreEqual(182, ProductionShellGeometry.FitDockWidth(double.NaN, 182));
        ProductionShellGeometry.SlotRequest[] slots = [new("call", 182, false, true), new("song", 172, false, true)];
        Assert.AreEqual(64d, ProductionShellGeometry.ArrangeDock(666, slots, 14).Width(1));
        slots[0] = slots[0] with { Width = width };
        var result = ProductionShellGeometry.ArrangeDock(666, slots, 14);
        Assert.AreEqual(144d, result.Width(0));
        Assert.AreEqual(172d, result.Width(1));
        Assert.IsFalse(result.Geometry.Overflow);
    }

    [TestMethod]
    public void TopRailLensKeepsBadgeClearanceAndLiftsTowardContent()
    {
        foreach (var size in new[] { 50, 56, 64 })
        foreach (var weight in new[] { 0d, .15, .3 })
        {
            var lower = ProductionShellGeometry.ArrangeIcon(size, 34, weight, 3, false, true);
            var upper = lower.ForTopRail();
            Assert.AreEqual(lower.Scale, upper.Scale);
            Assert.AreEqual(lower.X, upper.X);
            Assert.AreEqual(-lower.Y, upper.Y);
            Assert.IsTrue(upper.Y >= 0 && upper.BadgeTop >= 7 && upper.BadgeBottom <= -1 && upper.DotY <= -1);
        }
    }

    [TestMethod]
    public void WidthSettlesWithoutFollowingEveryUpdate()
    {
        var sizing = new ProductionShellGeometry.StableDockWidth();
        Assert.AreEqual(144, sizing.Update(144, 0, true));
        Assert.AreEqual(152, sizing.Update(152, 50, false));
        Assert.AreEqual(152, sizing.Update(144, 100, false));
        Assert.AreEqual(0L, sizing.ShrinkAt);
        Assert.AreEqual(152, sizing.Update(128, 150, false));
        Assert.AreEqual(152, sizing.Update(128, 1050, false));
        Assert.AreEqual(152, sizing.Update(152, 1080, false));
        Assert.AreEqual(0L, sizing.ShrinkAt);
        Assert.AreEqual(152, sizing.Update(128, 1100, false));
        Assert.AreEqual(128, sizing.Update(128, 2100, false));
        Assert.AreEqual(182, sizing.Update(182, 2200, false));
        Assert.AreEqual(128, sizing.Update(128, 2300, true));
        Assert.AreEqual(0L, sizing.ShrinkAt);
    }

    [TestMethod]
    public void AutomaticPrioritizesReplayAndPlaybackWithoutEatingStatusSpace()
    {
        var slots = Enumerable.Range(0, 13).Select(i => new ProductionShellGeometry.SlotRequest(i.ToString(), 0, false, false)).ToArray();
        slots[2] = new("replay", 128, false, true);
        slots[3] = new("graph", 152, false, false);
        slots[5] = new("player", 172, false, true);
        double available = 3840 / 2.25 - 48 - 32 - 112;
        var dock = ProductionShellGeometry.ArrangeDock(available, slots, 14);
        Assert.AreEqual(1186, dock.Geometry.ViewportWidth, .01);
        Assert.AreEqual(288, dock.Geometry.StatusWidth, .01);
        Assert.AreEqual(64, dock.Width(3), .01);
        Assert.AreEqual(172, dock.Width(5), .01);
        Assert.AreEqual(128, dock.Width(2), .01);
        slots[2] = slots[2] with { Fixed = true };
        slots[3] = slots[3] with { Fixed = true };
        slots[5] = slots[5] with { Fixed = true };
        var forced = ProductionShellGeometry.ArrangeDock(available, slots, 14);
        Assert.AreEqual(1274, forced.Geometry.ViewportWidth, .01);
        Assert.AreEqual(208, forced.Geometry.StatusWidth, .01);
    }

    [TestMethod]
    public void MixedDockEdgesRoundTripThroughWheelCenterAndReveal()
    {
        foreach (var width in new[] { 320, 480, 800, 1280, 1600, 3400 })
        foreach (var count in new[] { 1, 6, 13, 40, 256 })
        foreach (var gap in new[] { 6, 14, 24 })
        {
            var slots = Enumerable.Range(0, count).Select(i => new ProductionShellGeometry.SlotRequest(
                i.ToString(), i % 3 == 0 ? 172 : 0, i % 3 == 0, false)).ToArray();
            var dock = ProductionShellGeometry.ArrangeDock(width, slots, gap);
            var view = dock.Geometry;
            Assert.IsTrue(view.ViewportWidth + (view.Overflow ? 84 : 0) +
                (view.StatusWidth > 0 ? view.StatusWidth + 28 : 0) <= width + .01);
            for (int i = 0; i < count; ++i)
            {
                Assert.AreEqual(i, dock.At(dock.Mid(i)));
                Assert.AreEqual(dock.Edges[i + 1], dock.Wheel(dock.Edges[i], 1), .01);
                Assert.AreEqual(dock.Edges[i], dock.Wheel(dock.Edges[i + 1], -1), .01);
                foreach (var center in new[] { true, false })
                {
                    var x = dock.Reveal(i, 2000, center);
                    Assert.IsTrue(x <= dock.Edges[i] + .01 && dock.Edges[i + 1] <= x + view.ViewportWidth + .01,
                        $"width {width}, count {count}, index {i}, gap {gap}");
                }
            }
        }
    }

    [TestMethod]
    public void WideZoomPreservesSpacingAndSelectionMark()
    {
        foreach (var width in new[] { 128, 152, 172, 200 })
        foreach (var gap in new[] { 6, 10, 14, 24 })
        {
            Assert.AreEqual(0d, ProductionShellGeometry.WideZoom(width, gap, 0));
            var scale = ProductionShellGeometry.WideZoom(width, gap, .4);
            Assert.IsTrue(scale > 0 && scale * width <= gap - 2.99);
            Assert.IsTrue(56 * (1 + scale) <= 60);
        }
    }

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
        foreach (var gap in new[] { 6d, 14d, 32d / 2.25, 24d })
        {
            var layout = ProductionShellGeometry.ArrangeDock(width, new ProductionShellGeometry.SlotRequest[count], gap).Geometry;
            Assert.IsTrue(layout.TileSize > 0 && layout.TileSize <= 64);
            Assert.IsTrue(layout.VisibleCount <= count && layout.VisibleCount >= 0);
            Assert.IsTrue(layout.GuideWidth > 0 && layout.GuideWidth <= width);
            Assert.IsTrue(layout.ViewportWidth + (layout.Overflow ? 84 : 0) <= width);
            if (layout.StatusWidth > 0)
                Assert.IsTrue(layout.ViewportWidth + (layout.Overflow ? 84 : 0) + layout.StatusWidth + 28 <= width + .001);
        }
    }

    [TestMethod]
    public void CatalogShrinksTilesBeforeIntroducingOverflow()
    {
        // The same 720 DIP widget budget after reserving the two utilities.
        var fitting = ProductionShellGeometry.ArrangeDock(852, new ProductionShellGeometry.SlotRequest[10], 14).Geometry;
        Assert.IsFalse(fitting.Overflow);
        Assert.AreEqual(58, fitting.TileSize);
        var overflowing = ProductionShellGeometry.ArrangeDock(852, new ProductionShellGeometry.SlotRequest[30], 14).Geometry;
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
