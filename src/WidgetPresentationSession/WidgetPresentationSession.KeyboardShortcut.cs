using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetPresentationSession;

public sealed partial class WidgetPresentationSession
{
    public const string ControllerTaskViewAction = "controller-mapper.task-view";
    public void ValidateControllerTaskView(WidgetPresentationFrame displayed, WidgetActionEvent action)
    {
        using (_gate.Enter())
        {
            var current = ValidateDisplayedOrdinaryFrameLocked(displayed, action.InputScopeId);
            if (displayed.Authority.WidgetId != "controller-mapper" || action.ActionId != ControllerTaskViewAction ||
                action.SourceElementId != "mapper.tasks" || action.InputScopeId != "mapper.scope" ||
                action.Phase != ControllerEventPhase.Pressed || action.RequestedValue is not null || action.CommittedText is not null ||
                ResolveDisplayedAction(displayed.Snapshot, action) is not { } declared || declared != ResolveDisplayedAction(current.Snapshot, action))
                throw OrdinaryInputStale("Task View requires a current mapper command.");
        }
    }

    public const string EditKeyboardShortcutAction = "controllers.keyboard-shortcut.edit";
    public const string EditReplayShortcutAction = "controllers.replay-shortcut.edit";
    public const string DesktopDockAction = "appearance.desktop-dock.edit";
    public const string DockPreferencesAction = "appearance.dock.edit";
    public const string ResetTypingModesAction = "controllers.typing.reset";
    public const string EditTrayFavoritesAction = "controllers.tray-actions.edit";

    /// <summary>Only the displayed Settings command may open the host's keyboard recorder.</summary>
    public void ValidateKeyboardShortcutCommand(WidgetPresentationFrame displayed, WidgetActionEvent action)
    {
        using (_gate.Enter())
        {
            var current = ValidateDisplayedOrdinaryFrameLocked(displayed, action.InputScopeId);
            var expectedElement=action.ActionId switch { DesktopDockAction=>"appearance.desktop-dock",DockPreferencesAction=>"appearance.dock",EditKeyboardShortcutAction=>"controllers.keyboard-shortcut",EditReplayShortcutAction=>"controllers.replay-shortcut",EditTrayFavoritesAction=>"controllers.tray-actions",ResetTypingModesAction=>"controllers.typing",_=>null };
            if (displayed.Authority.WidgetId != "settings" || expectedElement is null ||
                action.SourceElementId != expectedElement || action.InputScopeId != (action.ActionId is DockPreferencesAction or DesktopDockAction ? "appearance.page" : "controllers.page") ||
                action.Phase != ControllerEventPhase.Pressed || action.RequestedValue is not null || action.CommittedText is not null ||
                ResolveDisplayedAction(displayed.Snapshot, action) is not { } declared || declared != ResolveDisplayedAction(current.Snapshot, action))
                throw OrdinaryInputStale("Keyboard shortcut editing requires the current Settings command.");
        }
    }
}
