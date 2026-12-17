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
            var globalGame = new ControllerMappingCommand("apply", removed.Revision, id, DesktopSession:true);
            if ((await Issue(globalGame)).DesktopSession != id || bridge.Observe(other).DesktopSession != id)
                throw new Exception("Explicit controller profile did not span apps");
            if ((await Issue(globalGame with { ProfileId = Guid.Empty })).SelectedProfile != null)
                throw new Exception("Global controller selection did not clear");
            bridge.Observe(new(null,null,null,null,true));
            var desktop = ControllerLayout.Desktop;
            var desktopDoc = await Issue(new("save", removed.Revision, Name:"Desktop", Bindings:desktop.Bindings,
                Automatic:false, Controls:desktop.Controls));
            var desk = desktopDoc.Profiles.Single(p => p.Name == "Desktop");
            if (desktopDoc.SelectedProfile != null || desk.Automatic) throw new Exception("Desktop activated without selection");
            var command = new ControllerMappingCommand("apply",desktopDoc.Revision,desk.Id,DesktopSession:true);
            await Issue(command);
            if (bridge.Observe(other).DesktopSession != desk.Id || (await Issue(new("read"))).SelectedProfile != desk.Id)
                throw new Exception("Explicit desktop session lost on app change");
            if ((await restored.ExecuteAsync(new("read"),default)).DesktopSession != null)
                throw new Exception("Desktop session persisted across restart");
            if ((await Issue(command with { ProfileId = Guid.Empty })).SelectedProfile != null)
                throw new Exception("Desktop session did not end");
            var linked = await Issue(new("save", desktopDoc.Revision, desk.Id,"Desktop",desktop.Bindings,false,other.Ticket,Controls:desktop.Controls));
            if (linked.SelectedProfile != null) throw new Exception("Linked manual desktop auto-started.");
            var globalLinked = await Issue(command with { Revision=linked.Revision });
            if (globalLinked.DesktopSession != desk.Id || globalLinked.ManualForTarget ||
                bridge.Observe(app).DesktopSession != desk.Id || bridge.Observe(other).DesktopSession != desk.Id)
                throw new Exception("Explicit global override lost the linked profile");
            var local = new ControllerMappingCommand("apply", linked.Revision, desk.Id, TargetTicket: other.Ticket);
            var localOnly = await Issue(local);
            if (localOnly.SelectedProfile != desk.Id || !localOnly.ManualForTarget || localOnly.DesktopSession.HasValue)
                throw new Exception("Target session did not replace the global override.");
            bridge.Observe(app);
            if ((await Issue(new("read"))).SelectedProfile != null) throw new Exception("Manual desktop followed app switch.");
            await Denied(local, "controller_target_changed");
            var different = await Issue(local with { TargetTicket = app.Ticket });
            if (!different.ManualForTarget || different.SelectedProfile != desk.Id ||
                different.Profiles.Single(p => p.Id == desk.Id).MatchesTarget)
                throw new Exception("Manual target choice changed the saved link");
            var unchanged = (await store.LoadAsync()).Items.Single(p => p.Id == desk.Id);
            if (unchanged.Automatic || unchanged.Application?.Key != other.Key)
                throw new Exception("Manual choice altered the automatic rule");
            bridge.Observe(other);
            await Issue(new("save", linked.Revision, desk.Id,"Desktop",desktop.Bindings,true,other.Ticket,Controls:desktop.Controls));
            var automatic = await Issue(new("read"));
            if (automatic.SelectedProfile != desk.Id || automatic.ManualForTarget) throw new Exception("Automatic desktop profile missing");
            var original = await Issue(new("apply", automatic.Revision, Guid.Empty, TargetTicket:other.Ticket));
            if (!original.ManualForTarget || original.SelectedProfile != Guid.Empty) throw new Exception("Default override lost");
            var resumed = await Issue(new("apply", automatic.Revision, DesktopSession:true));
            if (resumed.ManualForTarget || resumed.SelectedProfile != desk.Id || resumed.DesktopSession.HasValue)
                throw new Exception("Automatic selection did not resume immediately");
            bridge.Observe(app);
            if ((await Issue(new("read"))).SelectedProfile != null) throw new Exception("Desktop followed unlinked foreground");
        }
        finally { root.Delete(true); }
    }
}
