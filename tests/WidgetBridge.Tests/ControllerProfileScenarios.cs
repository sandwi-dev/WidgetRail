using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

internal static class ControllerProfileScenarios
{
    internal static Task ForegroundSelection() =>
        Task.Run(RunAsync).WaitAsync(TimeSpan.FromSeconds(15));

    private static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("wrail-profiles-");
        try
        {
            var paths = new PlatformSettingsPaths(root.FullName);
            var store = new ControllerProfileStore(paths);
            var control = new BridgeControllerControl(new PlatformSettingsStore(paths));
            var active = new ControllerControlStatus(ControllerControlState.Active, true, true, true);
            control.Report(active with { UsingDualSense = true });
            var bridge = new BridgeControllerMapping(store, control);
            var app = new BridgeMappingTarget(Guid.NewGuid(), new string('A',64), "A", null, false);
            var other = new BridgeMappingTarget(Guid.NewGuid(), new string('B',64), "B", null, false);
            try { bridge.Observe(app with { Key = new string('a',64) }); throw new Exception("Accepted a noncanonical identity."); }
            catch (BridgeProtocolException) { }
            bridge.Observe(app);
            async Task<ControllerMappingSnapshot> Issue(ControllerMappingCommand request) =>
                await Task.Run(async () => await bridge.ExecuteAsync(request, default));
            async Task Denied(ControllerMappingCommand request, string code)
            {
                try { await Issue(request); throw new Exception("Accepted " + code); }
                catch (BrokerException error) when (error.Code == code) { }
            }
            var draft = new ControllerMappingCommand("save", Name:"Layout", Bindings:ControllerLayout.Default.Bindings,
                TargetTicket:app.Ticket);
            bridge.Observe(other);
            await Denied(draft,"controller_target_changed");
            bridge.Observe(app);
            var saved = await Issue(draft);
            var id = saved.Profiles.Single().Id;
            if (!saved.DualSenseOutput || saved.SelectedProfile != id || !saved.Profiles[0].MatchesTarget) throw new Exception("Automatic selection failed.");
            await Denied(draft,"controller_profile_changed");
            var copy = draft with { Revision=saved.Revision, Name="Second" };
            await Denied(copy,"controller_activation_conflict");
            var replaced = await Issue(copy with { ReplaceAutomatic=id });
            var second = replaced.SelectedProfile;
            if (!second.HasValue || second==id || replaced.Profiles.Single(p=>p.Id==id).Automatic)
                throw new Exception("Automatic association replacement lost.");
            var manual = new ControllerMappingCommand("apply", replaced.Revision, id, TargetTicket:app.Ticket);
            control.Report(active with { State = ControllerControlState.Off });
            await Denied(manual, "controller_unavailable");
            control.Report(active with { State = ControllerControlState.WaitingForController });
            var waiting = await Issue(new("read"));
            if (!waiting.Waiting || waiting.Exclusive || waiting.SelectedProfile.HasValue)
                throw new Exception("Offline mapper advertised a stale active profile.");
            control.Report(active);
            if ((await Issue(manual)).SelectedProfile!=id || bridge.Observe(app).ProfileId!=id)
                throw new Exception("Same-window manual override not retained.");
            if (bridge.Observe(other).ProfileId!=null || (await Issue(new("read"))).SelectedProfile!=null)
                throw new Exception("Manual selection followed another application.");
            await Denied(manual,"controller_target_changed");
            bridge.Observe(app);
            if ((await Issue(new("read"))).SelectedProfile!=second) throw new Exception("Manual override survived app switch.");
            var restored = new BridgeControllerMapping(new ControllerProfileStore(paths),control);
            restored.Observe(app);
            if ((await restored.ExecuteAsync(new("read"),default)).SelectedProfile!=second)
                throw new Exception("Cold restart lost the automatic profile.");
            var removed = await Issue(new("delete", replaced.Revision, second.Value));
            if (removed.SelectedProfile!=null || removed.Profiles.Single().Automatic)
                throw new Exception("Deleting a profile promoted a manual layout.");
            bridge.Observe(new(null,null,null,null,true));
            await Denied(manual with { Revision=removed.Revision },"controller_target_changed");
            if (!(await Issue(new("read"))).DetectionFailed) throw new Exception("Lost foreground uncertainty.");
        }
        finally { root.Delete(true); }
    }
}
