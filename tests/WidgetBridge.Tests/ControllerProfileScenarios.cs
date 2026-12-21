using System.Collections.Immutable;
using System.Text.Json;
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
            var app = new BridgeMappingTarget(Guid.NewGuid(), new string('A',64), "Same title", null, false);
            var other = new BridgeMappingTarget(Guid.NewGuid(), new string('B',64), "Same title", null, false);
            var unknown = new BridgeMappingTarget(null, null, null, null, true);
            try { bridge.Observe(app with { Key = new string('a',64) }); throw new Exception("Accepted a noncanonical identity."); }
            catch (BridgeProtocolException) { }
            bridge.Observe(app);
            async Task<ControllerMappingSnapshot> Issue(ControllerMappingCommand request) =>
                await bridge.ExecuteAsync(request, default);
            async Task Denied(ControllerMappingCommand request, string code)
            {
                try { await Issue(request); throw new Exception("Accepted " + code); }
                catch (BrokerException error) when (error.Code == code) { }
            }
            void Check(bool condition, string failure)
            {
                if (!condition) throw new Exception(failure);
            }
            var draft = new ControllerMappingCommand("save", Name:"Layout", Bindings:ControllerLayout.Default.Bindings,
                TargetTicket:app.Ticket);
            bridge.Observe(other);
            await Denied(draft,"controller_target_changed");
            bridge.Observe(app);
            // Hold the store writer lock across a foreground change. The ticket
            // was current at admission and must be rechecked before publication.
            Task pending;
            using (var writer = new FileStream(Path.Combine(root.FullName, ".controller-profiles.lock"),
                       FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                pending = Denied(draft, "controller_target_changed");
                Check(!pending.IsCompleted, "Fixture did not delay the write");
                bridge.Observe(other);
            }
            await pending;
            Check(!File.Exists(store.FilePath), "Delayed save created a stray profile");
            bridge.Observe(app);
            var saved = await Issue(draft);
            var id = saved.SavedProfileId!.Value;
            Check(saved.DualSenseOutput && saved.Mode == ControllerMappingMode.Auto && saved.SelectedProfile == id &&
                saved.AppliedProfile is null && saved.Assignments.Single().MatchesTarget, "Inferred output before host confirmation");
            await Denied(draft,"controller_profile_changed");
            bridge.Observe(app with { AppliedProfile = id, AppliedRevision = saved.Revision });
            Check((await Issue(new("read"))).AppliedProfile == id, "Host confirmation lost");
            var copy = draft with { Revision=saved.Revision, Name="Second" };
            await Denied(copy,"controller_activation_conflict");
            var replaced = await Issue(copy with { ReplaceAutomatic=id });
            var second = replaced.SavedProfileId!.Value;
            Check(second != id && replaced.AppliedProfile is null && replaced.SelectedProfile == second &&
                replaced.Profiles.Any(p => p.Id == id), "Replacement deleted another layout or carried a stale confirmation");
            bridge.Observe(other);
            Check((await Issue(new("read"))).SelectedProfile == Guid.Empty, "Matched by window title");
            saved = await Issue(new("assign", replaced.Revision, second, TargetTicket: other.Ticket));
            Check(saved.Assignments.Count == 2 && saved.Assignments.All(a => a.ProfileId == second), "Cannot share a profile");
            var edited = ControllerLayout.Default.Assign(ControllerButton.A, ControllerButton.B, true);
            saved = await Issue(new("save", saved.Revision, second, "Shared", edited.Bindings));
            for (int i = 0; i < 20; ++i)
            {
                bridge.Observe(i % 2 == 0 ? app : other);
                var read = await Issue(new("read"));
                Check(read.SelectedProfile == second && read.Profiles.Single(p => p.Id == second).Bindings[ControllerButton.A] == ControllerButton.B &&
                    read.Assignments.Count(a => a.MatchesTarget) == 1, "Foreground switch lost shared edit");
            }
            bridge.Observe(unknown);
            Check((await Issue(new("read"))).SelectedProfile == Guid.Empty, "Unknown app inherited an assignment");
            await Denied(new("assign", saved.Revision, id, TargetTicket: app.Ticket), "controller_target_changed");
            await Denied(new("assign", saved.Revision, id) { AssignmentId = Guid.NewGuid() }, "controller_target_changed");
            control.Report(active with { State = ControllerControlState.WaitingForController });
            var waiting = await Issue(new("read"));
            Check(waiting.Waiting && !waiting.Exclusive && waiting.SelectedProfile is null && waiting.AppliedProfile is null,
                "Offline mapper advertised a stale active profile");
            control.Report(active with { State = ControllerControlState.PausedForXboxMode });
            Check(await Issue(new("read")) is { OutputUnavailable: true, PausedForXboxMode: true, AppliedProfile: null },
                "Xbox mode suspension advertised active output");
            control.Report(ControllerControlStatus.Unavailable);
            Check(await Issue(new("read")) is { OutputUnavailable: true, PausedForXboxMode: false, AppliedProfile: null },
                "Unavailable output reported as off");
            control.Report(active with { State = ControllerControlState.Off });
            saved = await Issue(new("mode", saved.Revision) { Mode = ControllerMappingMode.Desktop });
            Check(!saved.Exclusive && !saved.OutputUnavailable && saved.AppliedProfile is null, "Offline mode switch claimed output");
            var restored = new BridgeControllerMapping(new ControllerProfileStore(paths), control);
            control.Report(active);
            bridge = restored;
            bridge.Observe(app);
            saved = await Issue(new("read"));
            Check(saved.Mode == ControllerMappingMode.Desktop && saved.SelectedProfile == saved.DesktopId &&
                saved.AppliedProfile is null, "Desktop override lost on restart");
            var desktopId = saved.DesktopId;
            var publicItem = saved.Assignments.Single(a => a.MatchesTarget);
            saved = await Issue(new("assign", saved.Revision, id) { AssignmentId = publicItem.Id });
            bridge.Observe(other);
            saved = await Issue(new("read"));
            Check(saved.Mode == ControllerMappingMode.Desktop && saved.Assignments.Single(a => a.MatchesTarget).ProfileId == second,
                "An assignment changed the mode or another app");
            saved = await Issue(new("mode", saved.Revision) { Mode = ControllerMappingMode.Default });
            saved = await Issue(new("assign", saved.Revision, desktopId, TargetTicket: other.Ticket));
            Check(saved.SelectedProfile == Guid.Empty && saved.Mode == ControllerMappingMode.Default,
                "Assignment overrode Default");
            saved = await Issue(new("mode", saved.Revision) { Mode = ControllerMappingMode.Auto });
            Check(saved.SelectedProfile == desktopId, "Auto ignored Desktop assignment");
            saved = await Issue(new("assign", saved.Revision, TargetTicket: other.Ticket));
            Check(saved.SelectedProfile == Guid.Empty && saved.Assignments.Single().ProfileId == id, "Unassign affected another app");
            saved = await Issue(new("delete", saved.Revision, id));
            Check(saved.Assignments.Count == 0 && saved.Profiles.Count == 2, "Delete did not clear only its own assignments");
            await Denied(new("delete", saved.Revision, desktopId), "controller_profile_invalid");
            await Denied(new("apply", saved.Revision, desktopId, DesktopSession:true), "invalid_payload");
            bridge.Observe(other with { Observation = 9, AppliedProfile = Guid.Empty, AppliedRevision = saved.Revision });
            bridge.Observe(app with { Observation = 8 });
            var latest = await Issue(new("read"));
            Check(latest.TargetTicket == other.Ticket && latest.AppliedProfile == Guid.Empty,
                "Stale callback overwrote target or discarded confirmed Default");
            await MaximumLibrary(store, bridge);
        }
        finally { root.Delete(true); }
    }

    private static async Task MaximumLibrary(ControllerProfileStore store, BridgeControllerMapping bridge)
    {
        var layout = ControllerLayout.Desktop.AssignDesktop(ControllerButton.LeftTrigger, new(1))
            .AssignDesktop(ControllerButton.RightTrigger, new(2));
        var profiles = Enumerable.Range(1, ControllerProfiles.Limit).Select(i =>
            new ControllerProfile(Guid.NewGuid(), new string('界', 61) + i.ToString("D3"), layout)).ToImmutableArray();
        var apps = Enumerable.Range(1, ControllerProfiles.AssignmentLimit).Select(i =>
            new ControllerAssignment(Guid.NewGuid(), new(i.ToString("X64"), new string('界', 157) + i.ToString("D3")),
                profiles[i % profiles.Length].Id)).ToImmutableArray();
        var source = ControllerProfiles.Empty with { Items = profiles, Assignments = apps, Revision = Guid.NewGuid() };
        await File.WriteAllBytesAsync(store.FilePath, JsonSerializer.SerializeToUtf8Bytes(source,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var snapshot = await bridge.ExecuteAsync(new("read"), default);
        var profileIds = new List<Guid>();
        var appIds = new List<Guid>();
        for (var page = 0; ; ++page)
        {
            var payload = BrokerJson.ToElement(snapshot);
            BrokerJson.SerializeResponse(new(1, 1, true, payload, null));
            profileIds.AddRange(snapshot.Profiles.Select(item => item.Id));
            appIds.AddRange(snapshot.Assignments.Select(item => item.Id));
            if (!snapshot.HasMorePages) break;
            if (page + 1 >= ControllerMappingSnapshot.PageCountLimit) throw new Exception("Library too large");
            snapshot = await bridge.ExecuteAsync(new("read", source.Revision) { Page = page + 1 }, default);
        }
        if (!profileIds.SequenceEqual(profiles.Prepend(source.Desktop).Select(p => p.Id)) ||
            !appIds.SequenceEqual(apps.Select(a => a.Id))) throw new Exception("Lost records crossing the broker");
        try
        {
            await store.AssignAsync(source.Revision, new(new string('F', 64), "New game"), source.Desktop.Id);
            throw new Exception("Saved more mappings than the limit");
        }
        catch (PlatformSettingsException e) when (e.Code == "controller_mapping_limit") { }
        await store.SetModeAsync(source.Revision, ControllerMappingMode.Default);
        try
        {
            await bridge.ExecuteAsync(new("read", source.Revision) { Page = 1 }, default);
            throw new Exception("Combined pages from different revisions");
        }
        catch (BrokerException e) when (e.Code == "controller_profile_changed") { }
    }
}
