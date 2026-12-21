using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetProtocol;

namespace WinUiShell.Tests;

[TestClass]
public sealed class PageBackShortcutTests
{
    private static readonly ControllerShortcut Back = new(ControllerButton.B, "leave");
    private static readonly ViewNode Page = new()
    {
        Id = "foreground", InputScopeId = "details", Kind = ViewNodeKind.Stack, Shortcuts = [Back]
    };
    private static readonly ViewNode Row = new() { Id = "item", Kind = ViewNodeKind.Button };

    [TestMethod]
    public void OnlyTheActiveScopeOwnsEscape()
    {
        Assert.IsTrue(PageBackShortcut.CanInvoke([Page, Row], "details"));
        Assert.IsTrue(PageBackShortcut.CanInvoke([Page with { InputScopeId = null }], "foreground"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page, Row], "background"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { Shortcuts = [] }], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { IsBusy = true }], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { IsDisabled = true }], "details"));
    }

    [TestMethod]
    public void LocalActionsAndOtherGesturePhasesNeverBecomePageBack()
    {
        var release = Back with { Phase = ControllerEventPhase.Released };
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page, Row with { Shortcuts = [Back] }], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page, Row with { Shortcuts = [release] }], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { Shortcuts = [Back, release] }], "details"));
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { Shortcuts = [release] }], "details"));
        var repeat = Back with { RepeatPolicy = ControllerActionRepeatPolicy.WhileHeld };
        Assert.IsFalse(PageBackShortcut.CanInvoke([Page with { Shortcuts = [repeat] }], "details"));
    }
}
