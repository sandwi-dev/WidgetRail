using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    internal void ApplyDockFragment(BridgeWidgetDescriptor item, WidgetPresentationActivity report, ViewNode root)
    {
        var scope = report.Activity.Icon!.ToSnapshot();
        var authority = new WidgetPresentationAuthority(item.Id, item.RuntimeGeneration, item.PresentationGeneration,
            report.Authority.SessionGeneration, item.InstanceId, report.Sequence, scope.ActiveInputScopeId)
            { WorkerRun = report.WorkerRun };
        ApplyFragment(new WidgetPresentationFrame(authority, item, scope, report.IconStyles!), root, scope.ActiveInputScopeId);
    }

    // Measure only the passive wide fragment, before slot allocation. A detached
    // presenter uses the same Grid, fonts and WRSS as the real tile, but has no
    // session, package resolver, artwork demand, clock or input authority.
    internal static double MeasureDockFragment(BridgeWidgetDescriptor item, WidgetPresentationActivity report,
        AppearanceSettings appearance)
    {
        var probe = new WidgetViewPresenter(presentationOnly: true) { IsDockFragment = true };
        try
        {
            probe.ApplyInheritedAppearance(appearance, false);
            probe.ApplyDockFragment(item, report, report.Activity.Icon!.WideRoot!);
            if (probe.Content is not Microsoft.UI.Xaml.FrameworkElement root) return 0;
            root.Measure(new(double.PositiveInfinity, 42));
            return root.DesiredSize.Width;
        }
        finally { _ = probe.DisposeAsync(); }
    }
}
