using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Input;

/// <summary>Apply each exclusive-control request once, including explicit retry/reset revisions.</summary>
internal sealed class ControllerControlPreference
{
    private long? revision;
    private bool enabled;

    private bool accepted;
    internal bool PausedForXboxMode { get; private set; }

    internal bool? Apply(ControllerSettings preference, Func<bool, bool> apply,
        bool xboxMode = false, bool failed = false)
    {
        var pause = preference.ExclusiveControl && xboxMode;
        if (revision == preference.Revision && enabled == preference.ExclusiveControl)
        {
            // A mode transition may suspend an accepted request. It must never
            // double as a retry of a failed start or failed HidHide cleanup.
            if (!accepted || failed || pause == PausedForXboxMode) return null;
        }
        revision = preference.Revision;
        enabled = preference.ExclusiveControl;
        // Even the first Off receipt must ask the native owner to recover any
        // owned policy left by a crashed process. In-memory Off cannot prove that.
        accepted = false;
        PausedForXboxMode = false;
        accepted = apply(enabled && !pause);
        PausedForXboxMode = accepted && pause;
        return accepted;
    }
}
