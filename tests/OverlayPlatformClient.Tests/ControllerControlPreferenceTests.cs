using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformSettings;

namespace OverlayPlatformClient.Tests;

[TestClass]
public sealed class ControllerControlPreferenceTests
{
    [TestMethod]
    public void InitialOffChecksRecoveryAndShortcutChangesDoNotReapply()
    {
        var helper = new ControllerControlPreference();
        var calls = new List<bool>();
        bool Apply(bool enabled) { calls.Add(enabled); return true; }
        var off = new ControllerSettings();
        Assert.AreEqual(true, helper.Apply(off, Apply));
        Assert.IsNull(helper.Apply(off with { OpenShortcut = ControllerOpenShortcut.Guide }, Apply));
        CollectionAssert.AreEqual(new[] { false }, calls);
        var on = off with { ExclusiveControl = true, Revision = 1 };
        Assert.AreEqual(true, helper.Apply(on, Apply));
        Assert.IsNull(helper.Apply(on, Apply));
        Assert.IsNull(helper.Apply(on with { OpenShortcut = ControllerOpenShortcut.Guide }, Apply));
        CollectionAssert.AreEqual(new[] { false, true }, calls);
    }

    [TestMethod]
    public void XboxModeSeparatesSavedConsentFromEffectiveControl()
    {
        var helper = new ControllerControlPreference();
        var calls = new List<bool>();
        bool Apply(bool enabled) { calls.Add(enabled); return true; }
        var on = new ControllerSettings { ExclusiveControl = true, Revision = 3 };
        Assert.IsTrue(helper.Apply(on, Apply, xboxMode: true));
        Assert.IsTrue(helper.PausedForXboxMode);
        Assert.IsNull(helper.Apply(on, Apply, xboxMode: true));
        Assert.IsTrue(helper.Apply(on, Apply));
        Assert.IsFalse(helper.PausedForXboxMode);
        for (var i = 0; i < 50; ++i)
        {
            Assert.IsTrue(helper.Apply(on, Apply, xboxMode: true));
            Assert.IsNull(helper.Apply(on, Apply, xboxMode: true));
            Assert.IsTrue(helper.Apply(on, Apply));
            Assert.IsNull(helper.Apply(on, Apply));
        }
        Assert.AreEqual(102, calls.Count);
        for (var i = 0; i < calls.Count; i++) Assert.AreEqual(i % 2 != 0, calls[i]);
        var off = on with { Revision = 4, ExclusiveControl = false };
        helper.Apply(on, Apply, xboxMode: true);
        helper.Apply(off, Apply, xboxMode: true);
        Assert.IsFalse(helper.PausedForXboxMode);
        Assert.IsNull(helper.Apply(off, Apply));
        Assert.IsFalse(calls.Last());
    }

    [TestMethod]
    public void XboxModeCannotRetryFailedStartOrCleanup()
    {
        var helper = new ControllerControlPreference();
        var on = new ControllerSettings { ExclusiveControl = true, Revision = 1 };
        Assert.IsFalse(helper.Apply(on, _ => false));
        Assert.IsNull(helper.Apply(on, _ => throw new Exception(), xboxMode: true));
        on = on with { Revision = 2 };
        Assert.IsTrue(helper.Apply(on, _ => true));
        Assert.IsNull(helper.Apply(on, _ => throw new Exception(), xboxMode: true, failed: true));
        Assert.IsFalse(helper.Apply(on, _ => false, xboxMode: true));
        Assert.IsFalse(helper.PausedForXboxMode);
        Assert.IsNull(helper.Apply(on, _ => throw new Exception()));
        Assert.IsTrue(helper.Apply(on with { Revision = 3, ExclusiveControl = false }, enabled => !enabled));
    }

    [TestMethod]
    public void FailedRequestIsNotRetriedUntilAnExplicitRevision()
    {
        var helper = new ControllerControlPreference();
        var calls = 0;
        bool Apply(bool enabled) { calls++; return false; }
        var requested = new ControllerSettings { ExclusiveControl = true, Revision = 8 };
        Assert.AreEqual(false, helper.Apply(requested, Apply));
        Assert.IsNull(helper.Apply(requested, Apply));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(false, helper.Apply(requested with { Revision = 9 }, Apply));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public void RecoveryAndResetToEarlierRevisionStillApplyOff()
    {
        var helper = new ControllerControlPreference();
        var calls = new List<bool>();
        bool Apply(bool enabled) { calls.Add(enabled); return true; }
        Assert.AreEqual(true, helper.Apply(new() { Revision = 4 }, Apply));
        Assert.AreEqual(true, helper.Apply(new(), Apply));
        Assert.IsNull(helper.Apply(new(), Apply));
        CollectionAssert.AreEqual(new[] { false, false }, calls);
    }

    [TestMethod]
    public void UnexpectedFailureIsNotReplayedOnNextExchange()
    {
        var helper = new ControllerControlPreference();
        var calls = 0;
        bool Apply(bool enabled) { calls++; throw new InvalidOperationException("native failure"); }
        var requested = new ControllerSettings { ExclusiveControl = true, Revision = 1 };
        Assert.Throws<InvalidOperationException>(() => helper.Apply(requested, Apply));
        Assert.IsNull(helper.Apply(requested, Apply));
        Assert.AreEqual(1, calls);
    }
}
