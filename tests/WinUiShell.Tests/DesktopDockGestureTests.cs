using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Shell;

namespace WidgetRail.WinUiShell.Tests;

[TestClass]
public sealed class DesktopDockGestureTests
{
    private readonly DesktopDockGesture dock = new();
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
