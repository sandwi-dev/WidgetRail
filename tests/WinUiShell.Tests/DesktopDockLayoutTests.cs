using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using Item = WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockLayout.Item;

namespace WidgetRail.WinUiShell.Tests;

[TestClass]
public sealed class DesktopDockLayoutTests
{
    [TestMethod]
    public void ControlsShareTheOwnerSlotWithoutOverlappingTransport()
    {
        for (var count = 1; count <= 4; count++)
        {
            var player = new Item("player", 160 + count * 48, Actions:true, Panels:count);
            var dock = DesktopDockLayout.Fit([player, new("group"), new("member:mixer",248,Panels:2)],1200,720,10,40,1);
            Assert.AreEqual(3, dock.Slots.Length);
            var row = dock.Slots[0];
            Assert.IsTrue(row.Actions && !row.Split && row.TransportWidth >= 144);
            Assert.AreEqual(row.Width, row.TransportWidth + count * row.PanelWidth + 13);
            var mixer = dock.Slots[2];
            Assert.IsFalse(mixer.Actions);
            Assert.AreEqual(120d, mixer.PanelWidth);
            Assert.AreEqual("member:mixer", mixer.Id);
            Assert.IsTrue(mixer.X >= dock.Slots[1].X + dock.Slots[1].Width);
        }
    }

    [TestMethod]
    public void ShortcutsCollapseBesideTheIconWithoutLosingTheBody()
    {
        foreach (var (width,height,text) in new[]{(260,900,1d),(1200,94,1d),(900,680,1.5),(315,720,1d)})
        {
            var dock = DesktopDockLayout.Fit([new("a"),new("b"),new("mixer",280,Panels:2)],width,height,8,40,text);
            var mixer = dock.Slots[2];
            Assert.IsTrue(mixer.Split);
            Assert.AreEqual(64d,mixer.BodyWidth);
            Assert.IsTrue(mixer.PanelWidth >= 36);
            Assert.AreEqual(2,mixer.Panels);
            Assert.AreEqual(mixer.Width,mixer.PanelWidth + mixer.BodyWidth);
            Assert.IsFalse(mixer.Actions);
        }
    }

    [TestMethod]
    public void HighContrastKeepsPanelAccessInOneRowWithoutChangingTheRequests()
    {
        Item[] items = [new("plain"), new("mixer",192,Panels:1), new("music",256,Actions:true,Panels:2)];
        var dock = DesktopDockLayout.Fit(items,1200,900,14,40,1,highContrast:true);
        Assert.AreEqual(64d,dock.Height);
        Assert.IsTrue(dock.Slots.All(s => !s.Actions && s.Height == 64 && s.Y == 0));
        Assert.IsTrue(dock.Slots[1] is { Split:true, Panels:1, BodyWidth:64 });
        Assert.IsTrue(dock.Slots[2] is { Split:true, Panels:2, BodyWidth:64 });
        var restored = DesktopDockLayout.Fit(items,1200,900,14,40,1);
        Assert.IsTrue(restored.Height>64 && restored.Slots[2] is { Actions:true, Split:false, Panels:2 });
    }

    [TestMethod]
    public void ScreenSeamsRespectPortraitNegativeCoordinatesAndGaps()
    {
        var primary = new DesktopDockLayout.Screen(0, 0, 3840, 2160);
        var left = new DesktopDockLayout.Screen(-1080, -480, 1080, 1920);
        var above = new DesktopDockLayout.Screen(0, -1440, 2560, 1440);
        var below = new DesktopDockLayout.Screen(1920, 2160, 1920, 1080);
        Assert.IsTrue(left.Contains(-1, 0));
        Assert.IsFalse(left.Contains(0, 0));
        Assert.IsTrue(primary.Contains(0, 0));
        Assert.IsFalse(primary.Contains(3840, 300));
        Assert.IsFalse(primary.Contains(10, 2160));
        Assert.IsTrue(below.Contains(1920, 2160));
        Assert.IsFalse(primary.SharesEdge(left, true, 10, 900));
        Assert.IsTrue(primary.SharesEdge(above, true, 1700, 880));
        Assert.IsFalse(primary.SharesEdge(above, true, 2560, 900));
        Assert.IsTrue(primary.SharesEdge(below, false, 1900, 500));
        Assert.IsFalse(primary.SharesEdge(below, true, 1900, 500));
        Assert.IsFalse(primary.SharesEdge(below with { Y = 2161 }, false, 1900, 500));
    }

    [TestMethod]
    public void PartiallySharedEdgeKeepsAnExposedDwellTarget()
    {
        var lower = new DesktopDockLayout.Screen(0,0,5120,1440);
        var upper = new DesktopDockLayout.Screen(101,-1440,2560,1440);
        var exposed = DesktopDockLayout.ExposedEdges(lower, [upper], true, 0, 5120);
        CollectionAssert.AreEqual(new[] { new DesktopDockLayout.Trigger(0,101), new DesktopDockLayout.Trigger(2661,2459) }, exposed);
        Assert.IsFalse(exposed.Any(s => s.Contains(2560)));
        Assert.IsTrue(exposed.Any(s => s.Contains(5010)));
        Assert.AreEqual(0, DesktopDockLayout.ExposedEdges(upper, [lower], false, 101, 2560).Length);
        Assert.AreEqual(new DesktopDockLayout.Trigger(101,2560), DesktopDockLayout.ExposedEdges(upper, [lower], true, 101,2560).Single());
        Assert.AreEqual(0, DesktopDockLayout.ExposedEdges(lower, [upper, upper with { X = 2500 }],
            true, 2000, 1120).Length);
    }

    [TestMethod]
    public void PointerAtFarEndsCanEnterTheDockWithoutCrossingTheDisplay()
    {
        foreach (int left in new[] {-1920,0,101})
        foreach (int width in new[] { 494, 1100, 1920 })
        for (int x = left; x < left + 1920; x++)
        {
            int start = DesktopDockLayout.PositionAtPointer(left, 1920, width, x);
            Assert.IsTrue(start >= left && start + width <= left + 1920 && start <= x && x < start + width);
        }
        Assert.AreEqual(2313, DesktopDockLayout.PositionAtPointer(0,5120,494,2690));
        Assert.AreEqual(2853, DesktopDockLayout.PositionAtPointer(0,5120,494,3100));
    }

    [TestMethod]
    public void StandardFallbackRespectsScaledWorkArea()
    {
        var monitor = new PinnedMonitor("test", new(0, 0, 870, 290), 1.25);
        Assert.AreEqual((300d, 116d, 2.5d), DesktopDockLayout.Available(monitor, 2));
        Assert.IsTrue(DesktopDockLayout.FitsTall(300, 116, 1.0));
        Assert.IsFalse(DesktopDockLayout.FitsTall(299, 600, 1.0));
        Assert.IsFalse(DesktopDockLayout.FitsTall(1200, 115, 1.0));
        Assert.IsFalse(DesktopDockLayout.FitsTall(1200, 600, 1.5));
        Assert.AreEqual(DesktopDockLayout.CardLimit.TextSize, DesktopDockLayout.Limit(1200, 600, 1.5));
        Assert.AreEqual(DesktopDockLayout.CardLimit.Space, DesktopDockLayout.Limit(299, 600, 1));
        Assert.AreEqual(DesktopDockLayout.CardLimit.None, DesktopDockLayout.Limit(300, 116, 1.35));
    }

    [TestMethod]
    public void AdaptiveHeightUsesOnlyAdmittedCards()
    {
        Item[] idle = [new("a"), new("b"), new("c", 152)];
        var row = DesktopDockLayout.Fit(idle, 1100, 800, 10, 40, 1);
        Assert.AreEqual(64d, row.Height);
        Assert.AreEqual(2, row.Slots[2].Column);
        var music = new Item("music", 206, Actions: true, MinimumHeight: 58, PreferredHeight: 66);
        var perf = new Item("perf", 152, MinimumHeight: 96, PreferredHeight: 116);
        var cards = DesktopDockLayout.Fit([..idle, music, perf], 1100, 800, 10, 40, 1);
        Assert.AreEqual(132d, cards.Height);
        Assert.AreEqual(0, cards.Slots[1].Column);
        Assert.IsTrue(cards.Slots[3].Actions);
        Assert.AreEqual(124d, DesktopDockLayout.Fit([music], 800, 800, 10, 40, 1).Height);
        Assert.AreEqual(148d, DesktopDockLayout.Fit([music with { PreferredHeight = 100 }], 800, 800, 10, 40, 1).Height);
        Assert.AreEqual(64d, DesktopDockLayout.Fit([..idle, music], 800, 120, 10, 40, 1).Height);
        Assert.AreEqual(64d, DesktopDockLayout.Fit([..idle, music], 800, 600, 10, 40, 1.5).Height);
        Assert.AreEqual(64d, DesktopDockLayout.Fit([..idle, music, ..idle], 300, 900, 10, 40, 1).Height);
        var narrow = DesktopDockLayout.Fit([new("a"),new("b"),music], 300, 900, 10, 40, 1);
        Assert.AreEqual(124d, narrow.Height);
        Assert.IsTrue(narrow.Width <= 300);
    }

    [TestMethod]
    public void PackingKeepsOrderAndHonorsEveryBoundary()
    {
        var items = new Item[] { new("a"), new("b"), new("c"), new("group", Divider:true),
            new("d"), new("live", 215), new("e"), new("f", Divider:true), new("g") };
        var layout = new DesktopDockLayout(items, 1200, 14, true, true);
        var slots = layout.Slots;
        CollectionAssert.AreEqual(new[] { 0,0,1,2,2,3,4,5,5 }, slots.Select(x => x.Column).ToArray());
        CollectionAssert.AreEqual(items.Select(x => x.Id).ToArray(), slots.Select(x => x.Id).ToArray());
        Assert.AreEqual(215d, slots[5].Width);
        Assert.AreEqual(64d, slots[5].Height);
        Assert.AreEqual(layout.Height / 2, slots[5].MidY);
        Assert.AreEqual(1, layout.Neighbor(0, 0, 1));
        Assert.AreEqual(0, layout.Neighbor(1, 0, -1));
        Assert.AreEqual(2, layout.Neighbor(1, 1, 0));
        Assert.AreEqual(5 * 56 + 215 + 6 * 14, layout.Width, .01);
        CollectionAssert.AreEqual(new[] { 140d, 509d }, layout.Dividers);
    }

    [TestMethod]
    public void SharedOrderFitsContentAcrossWidgetAndDisplaySettings()
    {
        foreach (var size in new[] { 28, 34, 40, 44, 48 })
        foreach (var gap in new[] { 6, 10, 14, 18, 24 })
        foreach (var available in new[] { 348, 970, 1920, 4096, 5120 })
        foreach (var tall in new[] { true, false })
        foreach (var stack in new[] { true, false })
        foreach (var live in new[] { true, false })
        {
            // Includes the reported ultrawide configuration, with Capture Library
            // first, three group mosaics and three divider boundaries.
            Item[] widgets = [new("capture", live ? 160 : 0, live, Actions: live), new("playnite"),
                new("games"), new("perf"), new("spotify", live ? 220 : 0, live, Divider:true),
                new("music", live ? 182 : 0), new("video"), new("media"), new("chat", Divider:true), new("browser"),
                new("controls", Divider:true), new("settings"), new("power")];
            var layout = new DesktopDockLayout(widgets, available, gap, tall, stack, size);
            CollectionAssert.AreEqual(widgets.Select(i => i.Id).ToArray(), layout.Slots.Select(i => i.Id).ToArray());
            Assert.AreEqual(3, layout.Dividers.Length);
            Assert.AreEqual(tall && live, layout.Slots[0].Actions);
            Assert.IsTrue(layout.Width <= widgets.Sum(w => Math.Max(w.Width,64) + gap));
            Assert.AreEqual(layout.Slots[^1].X + layout.Slots[^1].Width + gap / 2d, layout.Width, .001);
            for (int i = 1; i < widgets.Length; i++)
            {
                var slot = layout.Slots[i];
                var prior = layout.Slots[i - 1];
                if (slot.Column == prior.Column)
                {
                    Assert.IsTrue(tall && stack && !widgets[i].Divider);
                    Assert.IsTrue(slot.Height >= size + 16 && slot.Y >= prior.Height);
                }
                else Assert.AreEqual(gap, slot.X - prior.X - prior.Width, .001);
                if (widgets[i].Divider) Assert.IsTrue(layout.Dividers.Contains(slot.X - gap / 2d));
            }
        }
    }

    [TestMethod]
    public void HandoffFollowsTheArtworkAndSkipsTransportButtons()
    {
        var items = new Item[] { new("music", 220, Actions: true), new("one"), new("two") };
        var slots = new DesktopDockLayout(items, 700, 12, true, true).Slots;
        var compact = slots[0].Artwork(64, 40, 64);
        Assert.AreEqual(slots[0].X + 29, compact.MidX, .01);
        Assert.AreEqual(32, compact.MidY, .01);
        var wide = slots[0].Artwork(64, 40, 220);
        Assert.AreEqual(slots[0].MidX, wide.MidX);
        Assert.AreEqual(32, wide.MidY, .01);
        Assert.AreEqual(slots[2], slots[2].Artwork(slots[2].Height, 40, 64));
    }

    [TestMethod]
    public void ShortSummaryFollowsItsCenteredArtworkNextToCoverAndTransport()
    {
        var layout = DesktopDockLayout.Fit([
            new("game", 216, MinimumHeight: 92, PreferredHeight: 112),
            new("summary", 172),
            new("music", 202, Actions: true, MinimumHeight: 58, PreferredHeight: 66)
        ], 840, 650, 10, 40, 1);
        Assert.AreEqual(128d, layout.Height);
        var summary = layout.Slots[1];
        Assert.AreEqual(32d, summary.Y);
        Assert.AreEqual(64d, summary.Height);
        Assert.AreEqual(64d, summary.Artwork(64, 40, 172).MidY);
        Assert.AreEqual(64d, summary.Artwork(64, 40, 56).MidY);
        Assert.AreEqual(0d, layout.Slots[0].Y);
        Assert.AreEqual(layout.Height, layout.Slots[0].Height);
        Assert.IsTrue(layout.Slots[2].Actions);
        Assert.AreEqual(43d, layout.Slots[2].Artwork(86, 40, 202).MidY);
    }

    [TestMethod]
    public void EverySlotCanBeRevealedAtAnyDensity()
    {
        foreach (var width in new[] { 1, 40, 100, 320, 687, 1920 })
        foreach (bool tall in new[] { true, false })
        foreach (bool stack in new[] { true, false })
        foreach (int count in new[] { 0, 1, 2, 17, 256 })
        {
            var items = Enumerable.Range(0,count).Select(i =>
                new Item(i.ToString(), i%5 == 0 ? 208 : 0, i%10 == 0, Divider:i%11 == 0)).ToArray();
            var layout = new DesktopDockLayout(items, width, 24, tall, stack);
            Assert.IsTrue(layout.Viewport <= width);
            for (int i = 0; i < count; i++)
            {
                var slot = layout.Slots[i];
                var offset = layout.Reveal(i, 0, true);
                Assert.IsTrue(slot.X >= offset - .01 && slot.X + slot.Width <= offset + layout.Viewport + .01);
                Assert.IsTrue(slot.Height >= 44 && slot.Y + slot.Height <= layout.Height);
                if (!tall || !stack) Assert.AreEqual(i, slot.Column);
                if (i == 0) continue;
                var prior = layout.Slots[i-1];
                Assert.IsTrue(slot.X >= prior.X + prior.Width || slot.Y >= prior.Y + prior.Height);
            }
        }
    }
}
