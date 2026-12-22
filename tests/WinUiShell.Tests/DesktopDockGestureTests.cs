using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using NotificationState = WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockLayout.NotificationState;

namespace WidgetRail.WinUiShell.Tests;

[TestClass]
public sealed class DesktopDockGestureTests
{
    private readonly DesktopDockGesture dock = new();

    [TestMethod]
    public void FullscreenOnlyBlocksTheDisplaysCoveredByTheForegroundWindow()
    {
        var tv = new DesktopDockLayout.Screen(-3840, -451, 3840, 2160);
        var wide = new DesktopDockLayout.Screen(0, 0, 5120, 1440);
        var upper = new DesktopDockLayout.Screen(101, -1440, 2560, 1440);
        foreach (var state in new[] { NotificationState.Busy, NotificationState.FullscreenD3D })
        {
            Assert.IsTrue(wide.AllowsDock(state, tv, false, false), $"TV fullscreen, dock on ultrawide, state {state}");
            Assert.IsTrue(tv.AllowsDock(state, wide, true, false));
            Assert.IsTrue(upper.AllowsDock(state, wide, false, false));
            Assert.IsFalse(tv.AllowsDock(state, tv, false, false));
            Assert.IsFalse(wide.AllowsDock(state, wide, true, false));
            Assert.IsFalse(wide.AllowsDock(state, new(-3840, -451, 8960, 2160), false, false));
        }
    }

    [TestMethod]
    public void DockKeepsDesktopAndMaximizedWindowsButRespectsGlobalBlocks()
    {
        var screen = new DesktopDockLayout.Screen(0, 0, 5120, 1440);
        Assert.IsTrue(screen.AllowsDock(NotificationState.AcceptsNotifications, screen, true, false));
        Assert.IsTrue(screen.AllowsDock(NotificationState.AcceptsNotifications, screen, false, true));
        Assert.IsFalse(screen.AllowsDock(NotificationState.AcceptsNotifications, screen, false, false));
        foreach (int state in new[] { 1, 4, 7 })
            Assert.IsFalse(screen.AllowsDock((NotificationState)state, new(-3840, -451, 3840, 2160), false, true));
    }

    [TestMethod]
    public void RestoredFrameCanDifferFromTheCurrentMonitorsResizeMetrics()
    {
        var wide = new DesktopDockLayout.Screen(0, 0, 5120, 1440);
        var tv = new DesktopDockLayout.Screen(-3840, -451, 3840, 2160);
        const uint framed = 0x14C70000;
        Assert.IsTrue(tv.MatchesMaximizedFrame(new(-3857, -468, 3874, 2194), framed));
        foreach (var window in new[] { new DesktopDockLayout.Screen(-9, -9, 5138, 1458), new(-14, -14, 5148, 1468) })
        {
            var maximized = wide.MatchesMaximizedFrame(window, framed);
            Assert.IsTrue(maximized);
            Assert.IsTrue(wide.AllowsDock(NotificationState.AcceptsNotifications, window, maximized, false));
            Assert.IsFalse(wide.AllowsDock(NotificationState.Busy, window, maximized, false));
            Assert.IsFalse(wide.AllowsDock(NotificationState.FullscreenD3D, window, maximized, false));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window with { X = window.X + 1 }, framed));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window with { Height = window.Height - 1 }, framed));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window, 0x94000000));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window, framed | 0x80000000));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window, 0x14C00000));
            Assert.IsFalse(wide.MatchesMaximizedFrame(window, 0x14040000));
        }
    }

    [TestMethod]
    public void ExactFullscreenAndUnevenOverscanDoNotCountAsAFrame()
    {
        var wide = new DesktopDockLayout.Screen(0, 0, 5120, 1440);
        foreach (var window in new[] { wide, new(-9, -14, 5138, 1468), new(-3840, -451, 8960, 2160) })
        {
            bool framed = wide.MatchesMaximizedFrame(window, 0x14C70000);
            Assert.IsFalse(framed);
            Assert.IsFalse(wide.AllowsDock(NotificationState.AcceptsNotifications, window, framed, false));
        }
    }

    [TestMethod]
    public void HiddenTaskbarUsesFullDepthOnItsOwnEdgeOnly()
    {
        var display = new DesktopDockLayout.Screen(101, -1440, 2560, 1440);
        Assert.AreEqual(60, display.TaskbarDepth(new(101, -2, 2560, 60), false));
        Assert.AreEqual(48, display.TaskbarDepth(new(101, -1486, 2560, 48), true));
        Assert.AreEqual(0, display.TaskbarDepth(new(101, -1486, 2560, 48), false));
        Assert.AreEqual(0, display.TaskbarDepth(new(101, 0, 2560, 48), false));
        Assert.AreEqual(0, display.TaskbarDepth(new(2661, -60, 1920, 60), false));
        Assert.AreEqual(0, display.TaskbarDepth(new(101, -1440, 64, 1440), true));
    }

    [TestMethod]
    public void ReservedBarsAndSideInsetsAreNotCountedTwice()
    {
        var display = new DesktopDockLayout.Screen(-2560, 0, 2560, 1440);
        var work = new DesktopDockLayout.Screen(-2490, 80, 2480, 1220);
        foreach (bool top in new[] { true, false })
        {
            Assert.AreEqual(work, display.WithClearance(work, top, 0));
            Assert.AreEqual(work, display.WithClearance(work, top, 60));
        }
        Assert.AreEqual(work with { Y = 100, Height = 1200 }, display.WithClearance(work, true, 100));
        Assert.AreEqual(work with { Height = 1200 }, display.WithClearance(work, false, 160));
    }

    [TestMethod]
    public void PhysicalEdgeArmsDockAndTransitAcrossAReservedBarKeepsItOpen()
    {
        bool Move(long time, int y) => dock.Sample(time, 40, y, 400, 80, 6, true, clearance: 100);
        Assert.IsFalse(Move(0, 100));
        Assert.IsFalse(Move(800, 100));
        Assert.IsFalse(Move(801, 1));
        Assert.IsTrue(Move(1041, 1));
        Assert.IsTrue(Move(1400, 30));
        Assert.IsTrue(Move(2100, 95));
        Assert.IsTrue(Move(2401, 179));
        Assert.IsTrue(Move(2500, 180));
        Assert.IsFalse(Move(2800, 180));
    }

    [TestMethod]
    public void SharedSeamAllowsDeliberatePauseAndNeverCapturesACrossing()
    {
        bool Move(long time, int y) => dock.Sample(time, 80, y, 320, 86, 6, true,
            seamBand: DesktopDockGesture.SharedEdgeDepth(1));
        Assert.IsFalse(Move(0, 30));
        Assert.IsFalse(Move(1, 4));
        Assert.IsFalse(Move(30, -1));
        Assert.IsFalse(Move(600, -1));
        Assert.IsFalse(Move(601, 5));
        Assert.IsFalse(Move(1000, 4));
        Assert.IsTrue(Move(1001, 4));
        Assert.IsTrue(Move(1002, -1));
        Assert.IsFalse(Move(1302, -1));
    }
    [TestMethod]
    [DataRow(1.0, 24)]
    [DataRow(1.25, 30)]
    [DataRow(1.5, 36)]
    [DataRow(2.0, 48)]
    public void WiderTargetEndsAtScaledBoundaryAndDoesNotExpandOuterEdge(double scale, int depth)
    {
        int band = DesktopDockGesture.SharedEdgeDepth(scale);
        Assert.AreEqual(depth, band);
        Assert.IsFalse(dock.Sample(0, 40, depth, 320, 120, 6, true, seamBand: band));
        Assert.IsFalse(dock.Sample(500, 40, depth, 320, 120, 6, true, seamBand: band));
        Assert.IsFalse(At(510, 2));
        Assert.IsFalse(At(920, 2));
        Assert.IsFalse(dock.Sample(930, 40, depth - 1, 320, 120, 6, true, seamBand: band));
        Assert.IsFalse(dock.Sample(1329, 40, depth - 3, 320, 120, 6, true, seamBand: band));
        Assert.IsTrue(dock.Sample(1330, 40, depth - 2, 320, 120, 6, true, seamBand: band));
    }

    [TestMethod]
    public void SlowCrossingDoesNotCountAsPausingAtTheSeam()
    {
        bool Move(long time, int y) => dock.Sample(time, 80, y, 320, 100, 10, true, seamBand: 24);
        Assert.IsFalse(Move(0, 40));
        for (int step = 0; step < 8; step++)
            Assert.IsFalse(Move(100 + step * 100, 23 - step * 3));
        Assert.IsFalse(Move(900, -1));
        Assert.IsFalse(Move(1400, -1));
    }

    private bool At(long time, int inward = 0, int x = 180, bool allowed = true) =>
        dock.Sample(time, x, inward, 374, 60, 6, allowed);

    [TestMethod]
    public void FastMonitorChangeStillRequiresDwellButNoSecondApproach()
    {
        dock.EnteredDisplay();
        Assert.IsFalse(At(0));
        Assert.IsFalse(At(239));
        Assert.IsTrue(At(240));
        dock.Reset();
        Assert.IsFalse(At(250));
        Assert.IsFalse(At(600));
    }

    [TestMethod]
    public void ParkedOnStartupOrAfterDismissalNeedsFreshApproach()
    {
        for (int i = 0; i < 2; i++)
        {
            Assert.IsFalse(At(0));
            Assert.IsFalse(At(500));
            Assert.IsFalse(At(600, 2));
            Assert.IsFalse(At(601, 1));
            Assert.IsFalse(At(840));
            Assert.IsTrue(At(841));
            dock.Reset();
        }
    }

    [TestMethod]
    public void CrossingsCornersAndSlidingAlongTabsAreNotDwells()
    {
        At(0, 100);
        for (int i = 0; i < 50; i++)
        {
            int start = i * 1000;
            Assert.IsFalse(At(start, 0, -1));
            Assert.IsFalse(At(start + 250, 0, 374));
            Assert.IsFalse(At(start + 500));
            Assert.IsFalse(At(start + 700, 0, 200));
            Assert.IsFalse(At(start + 800, -1));
        }
    }

    [TestMethod]
    public void DragOrSuppressionCancelsBothPendingAndRevealedDock()
    {
        At(0, 8);
        At(12);
        Assert.IsFalse(At(252, allowed: false));
        Assert.IsFalse(At(1000));
        At(1010, 80);
        At(1020);
        Assert.IsTrue(At(1260));
        Assert.IsFalse(At(1261, allowed: false));
        Assert.IsFalse(At(2000));
    }

    [TestMethod]
    public void ReenteringPartlyVisibleTileCanReverseExitWithoutDwellingAgain()
    {
        At(0, 60);
        At(1);
        Assert.IsTrue(At(241));
        At(300, 60);
        Assert.IsFalse(At(600, 60));
        dock.Resume();
        Assert.IsTrue(At(620, 20));
        Assert.IsFalse(dock.Pending);
    }

    [TestMethod]
    public void CrossingIntoDockCancelsLeaveGrace()
    {
        At(0, 90);
        At(1);
        Assert.IsTrue(At(241));
        Assert.IsTrue(At(300, 60));
        Assert.IsTrue(At(599, 59));
        Assert.IsTrue(At(800, 70));
        Assert.IsTrue(At(1099, 80));
        Assert.IsFalse(At(1100, 80));
    }
}
