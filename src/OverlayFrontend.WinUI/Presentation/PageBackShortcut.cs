using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal static class PageBackShortcut
{
    // The active scope may sit inside a retained background. Only consider
    // the path within that scope, just as the controller guide does.
    internal static bool CanInvoke(IReadOnlyList<ViewNode> path, string scope)
    {
        if (path.Count == 0 || (path[0].InputScopeId ?? path[0].Id) != scope) return false;
        var back = ControllerShortcutResolver.ResolvePath(path, ControllerButton.B, ControllerEventPhase.Pressed);
        return back.Status == ControllerShortcutResolutionStatus.Resolved && ReferenceEquals(back.Owner, path[0]) &&
            back.Shortcut?.RepeatPolicy == ControllerActionRepeatPolicy.None &&
            path.SelectMany(node => node.Shortcuts).Count(s => s.Button == ControllerButton.B) == 1;
    }
}
