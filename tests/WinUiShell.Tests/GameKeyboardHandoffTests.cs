using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using static WidgetRail.OverlayFrontend.WinUI.Input.GuardedKeyboardChord;

namespace WinUiShell.Tests;

// Drive both production guards without creating windows, polling devices or
// calling SendInput. "Current" is the host's identity/lifetime decision.
[TestClass]
public sealed class GameKeyboardHandoffTests
{
    private const long Target = 0x1_0000_002A;
    private const uint InputTick = uint.MaxValue;

    [TestMethod]
    public async Task InterruptedReturnCannotRecoverByWaitingForTheTargetAgain()
    {
        foreach (var interruption in new GameKeyboardObservation[]
        {
            new(true, Target + 1, InputTick),          // owned popup, same process
            new(true, 0x2A, InputTick),                // different HWND sharing low bits
            new(false, Target, InputTick),             // replacement under the same handle
            new(false, 0, InputTick),                  // target exited during the gap
            new(true, 0, 0),                           // user input at the tick rollover
            new(true, Target, 0),                      // exact window after intervening input
            new(true, 0, null),                        // input evidence disappeared
        })
        {
            var observations = 0;
            long now = 0;
            var confirmed = await GameKeyboardConfirmation.ConfirmAsync(true, Target, InputTick,
                () => ++observations switch
                {
                    1 => new(true, 0, InputTick),
                    2 => interruption,
                    _ => new(true, Target, InputTick)
                }, CancellationToken.None, () => now,
                (delay, _) => { now += delay; return Task.CompletedTask; });
            Assert.IsFalse(confirmed);
            Assert.AreEqual(2, observations, "A later match cannot repair an interrupted request.");
        }
    }

    [TestMethod]
    public async Task ReopeningWhileAwaitingForegroundCancelsThePendingDelay()
    {
        using var lifetime = new CancellationTokenSource();
        var observations = 0;
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = GameKeyboardConfirmation.ConfirmAsync(true, Target, InputTick,
            () => new(true, ++observations == 1 ? 0 : Target, InputTick),
            lifetime.Token, () => 0, (_, token) => delay.Task.WaitAsync(token));
        Assert.IsFalse(pending.IsCompleted);
        lifetime.Cancel();
        try
        {
            Assert.IsFalse(await pending.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.AreEqual(1, observations);
        }
        finally { delay.TrySetResult(); }
    }

    [TestMethod]
    public async Task ExactConfirmationDoesNotAuthorizeAnEditAfterFocusChanges()
    {
        foreach (var edit in new[] { new KeyboardEdit(KeyboardEditKind.Insert, "abc"),
            new KeyboardEdit(KeyboardEditKind.Key, Key: "ArrowLeft", KeyCode: 37) })
        foreach (var loss in new[] { "before", "during", "none" })
        {
            long now = 0;
            var confirmed = await GameKeyboardConfirmation.ConfirmAsync(true, Target, InputTick,
                () => new(true, now == 0 ? 0 : Target, InputTick),
                CancellationToken.None, () => now,
                (delay, _) => { now += delay; return Task.CompletedTask; });
            Assert.IsTrue(confirmed);
            bool current = loss != "before";
            var sends = 0;
            var result = TypeGame(edit, false, () => current,
                _ => { if (loss == "during") current = false; return false; },
                batch => { ++sends; return (uint)batch.Length; },
                () => throw new AssertFailedException("No scan-code translation expected."));
            Assert.AreEqual(loss == "none" ? GameInputResult.Delivered : GameInputResult.WrongWindow, result);
            Assert.AreEqual(loss == "none" ? 1 : 0, sends);
        }
    }

    [TestMethod]
    public void DraftRejectsEachModifierAndNeverSubmitsAtMaximumLength()
    {
        var text = new string('a', 254) + "💡";
        var edit = new KeyboardEdit(KeyboardEditKind.Insert, text);
        foreach (var held in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
            Assert.AreEqual(GameInputResult.KeyboardBusy, TypeGame(edit, false, () => true, key => key == held,
                _ => throw new AssertFailedException("Draft sent while modifier held."), () => 0));
        var calls = 0;
        var result = TypeGame(edit, false, () => true, _ => false, batch =>
        {
            ++calls;
            Assert.HasCount(text.Length * 2, batch);
            for (var i = 0; i < batch.Length; ++i)
            {
                Assert.AreEqual(1u, batch[i].Type);
                var key = batch[i].Data.Keyboard;
                Assert.AreEqual((ushort)0, key.VirtualKey);
                Assert.AreEqual((ushort)text[i / 2], key.Scan);
                Assert.AreEqual(i % 2 == 0 ? 4u : 6u, key.Flags);
            }
            return (uint)batch.Length;
        }, () => 0);
        Assert.AreEqual(GameInputResult.Delivered, result);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void PartialSendOnlyReleasesTheOutstandingKeyEvenIfFocusIsLostAndCleanupFails()
    {
        foreach (var edit in new[] { new KeyboardEdit(KeyboardEditKind.Insert, "abc"),
            new KeyboardEdit(KeyboardEditKind.Key, Key: "ArrowRight", KeyCode: 39) })
        {
            var calls = new List<NativeInput[]>();
            var result = TypeGame(edit, false, () => calls.Count == 0, _ => false, batch =>
            {
                calls.Add(batch);
                return calls.Count == 1 ? (uint)batch.Length - 1 : 0;
            }, () => 0);
            Assert.AreEqual(GameInputResult.Partial, result);
            Assert.HasCount(2, calls);
            var down = calls[0][^2].Data.Keyboard;
            var cleanup = calls[1].Single().Data.Keyboard;
            Assert.AreEqual(down.VirtualKey, cleanup.VirtualKey);
            Assert.AreEqual(down.Scan, cleanup.Scan);
            Assert.AreEqual(down.Flags | 2u, cleanup.Flags);
        }
    }
}
