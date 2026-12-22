using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Input;

namespace WinUiShell.Tests;

[TestClass]
public sealed class GameKeyboardConfirmationTests
{
    private sealed class Return
    {
        public long Time;
        public Action<Return>? After;
        public GameKeyboardObservation Current = new(true, 0, 10);
        public readonly CancellationTokenSource Cancellation = new();

        public Task<bool> Confirm(bool accepted = true, uint? tick = 10) =>
            GameKeyboardConfirmation.ConfirmAsync(accepted, 42, tick, () => Current,
                Cancellation.Token, () => Time, (delay, _) =>
                {
                    Time += delay;
                    After?.Invoke(this);
                    return Task.CompletedTask;
                });
    }

    [TestMethod]
    public async Task ImmediateAndDelayedExactTarget()
    {
        var handoff = new Return { Current = new(true, 42, 10) };
        Assert.IsTrue(await handoff.Confirm());
        Assert.AreEqual(0L, handoff.Time);
        handoff = new Return { After = r => { if (r.Time >= 32) r.Current = new(true, 42, 10); } };
        Assert.IsTrue(await handoff.Confirm());
        Assert.AreEqual(32L, handoff.Time);
    }

    [TestMethod]
    public async Task AnEmptyTargetCannotMatchAnEmptyForeground()
    {
        Assert.IsFalse(await GameKeyboardConfirmation.ConfirmAsync(true, 0, 10,
            () => new(true, 0, 10), CancellationToken.None));
    }

    [TestMethod]
    public async Task CancellationDuringObservationWinsOverAnExactMatch()
    {
        using var lifetime = new CancellationTokenSource();
        Assert.IsFalse(await GameKeyboardConfirmation.ConfirmAsync(true, 42, 10, () =>
        {
            lifetime.Cancel();
            return new(true, 42, 10);
        }, lifetime.Token));
    }

    [TestMethod]
    public async Task ExactForegroundRequiresNoNewActivationOrDelay()
    {
        // Windows can already have returned to the original target even when
        // the activation request itself was declined. Never poll on a refusal.
        var handoff = new Return { Current = new(true, 42, 10) };
        Assert.IsTrue(await handoff.Confirm(accepted: false));
        Assert.AreEqual(0L, handoff.Time);
    }

    [TestMethod]
    public async Task LastAllowedSampleIsInclusive()
    {
        var handoff = new Return { After = r =>
        {
            if (r.Time == TaskSwitchConfirmation.ConfirmationMilliseconds)
                r.Current = new(true, 42, 10);
        }};
        Assert.IsTrue(await handoff.Confirm());
        Assert.AreEqual((long)TaskSwitchConfirmation.ConfirmationMilliseconds, handoff.Time);
    }

    [TestMethod]
    public async Task OnlyAcceptedTemporaryEmptyForegroundCanWait()
    {
        var handoff = new Return();
        Assert.IsFalse(await handoff.Confirm(false));
        handoff.Current = new(true, 0, null);
        Assert.IsFalse(await handoff.Confirm(tick: null));
        Assert.AreEqual(0L, handoff.Time);
        handoff = new Return();
        Assert.IsFalse(await handoff.Confirm());
        Assert.AreEqual((long)TaskSwitchConfirmation.ConfirmationMilliseconds, handoff.Time);
    }

    [TestMethod]
    public async Task AbortOnReopenNewInputDialogOrStall()
    {
        foreach (var invalid in new GameKeyboardObservation[]
        {
            new(false, 42, 10), new(true, 42, 11), new(true, 42, null), new(true, 43, 10)
        })
        {
            var changed = new Return { After = r => r.Current = invalid };
            Assert.IsFalse(await changed.Confirm());
            Assert.AreEqual(16L, changed.Time);
        }
        var cancelled = new Return { After = r => r.Cancellation.Cancel() };
        Assert.IsFalse(await cancelled.Confirm());
        var late = new Return { After = r => { r.Time += 300; r.Current = new(true, 42, 10); } };
        Assert.IsFalse(await late.Confirm());
    }
}
