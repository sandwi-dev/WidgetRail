using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;

internal static class ControllerProfileAuthority
{
    internal static async Task Run()
    {
        const string capability = PlatformCapabilities.ControllerProfilesV1;
        if (PlatformCapabilities.IsManifestDeclarable(capability))
            throw new Exception("Any widget can request mapper access.");
        var root = Directory.CreateTempSubdirectory("wrail-map-broker-");
        try
        {
            var identity = new BrokerWidgetIdentity("widgetrail.firstparty.controller-mapper", "widgetrail.firstparty", "test");
            var consent = new ConsentStore(root.FullName);
            var backend = new SimulatedPlatformBrokerBackend();
            int calls = 0;
            await using var ordinary = new PlatformCapabilityBroker(identity, [], consent, backend, [PlatformCapabilities.PrivateStateV1]);
            await using var mapper = new PlatformCapabilityBroker(identity, [], consent, backend, [capability],
                AppLibrarySavedIdIssuer.Shared, controllerMapping: (request, _) =>
                {
                    ++calls;
                    return ValueTask.FromResult(new ControllerMappingSnapshot(Guid.Empty, [], false, null, null, null));
                });
            async Task Request(PlatformCapabilityBroker broker, string op, ControllerMappingCommand command, string? denial = null)
            {
                try
                {
                    await broker.ExecuteAsync(new(1, 1, identity, capability, op, BrokerJson.ToElement(command)));
                    if (denial is not null) throw new Exception("Unexpectedly allowed " + op);
                }
                catch (BrokerException error) when (error.Code == denial) { }
            }
            ordinary.SetLifecycle(BrokerLifecycleState.Interactive);
            await Request(ordinary, "profiles.read", new("read"), "capability_not_declared");
            mapper.SetLifecycle(BrokerLifecycleState.Visible);
            await Request(mapper, "profiles.read", new("read"));
            var nextPage = new ControllerMappingCommand("read", Guid.NewGuid()) { Page = 1 };
            await Request(mapper, "profiles.read", nextPage);
            await Request(mapper, "profiles.read", nextPage with { Revision = Guid.Empty }, "invalid_payload");
            await Request(mapper, "profiles.read", nextPage with { Page = ControllerMappingSnapshot.PageCountLimit }, "invalid_payload");
            await Request(mapper, "profiles.read", new("save"), "invalid_payload");
            await Request(mapper, "profiles.delete", new("delete", ProfileId: Guid.NewGuid()), "lifecycle_denied");
            var mode = new ControllerMappingCommand("mode") { Mode = ControllerMappingMode.Desktop };
            var assignment = new ControllerMappingCommand("assign", ProfileId: Guid.NewGuid(), TargetTicket: Guid.NewGuid());
            await Request(mapper, "profiles.mode", mode, "lifecycle_denied");
            await Request(mapper, "profiles.assign", assignment, "lifecycle_denied");
            mapper.SetLifecycle(BrokerLifecycleState.Interactive);
            await Request(mapper, "profiles.mode", mode);
            await Request(mapper, "profiles.mode", mode with { ProfileId = assignment.ProfileId }, "invalid_payload");
            await Request(mapper, "profiles.mode", new("mode"), "invalid_payload");
            await Request(mapper, "profiles.assign", assignment);
            await Request(mapper, "profiles.assign", assignment with { TargetTicket = null, AssignmentId = Guid.NewGuid() });
            await Request(mapper, "profiles.assign", assignment with { AssignmentId = Guid.NewGuid() }, "invalid_payload");
            await Request(mapper, "profiles.assign", assignment with { TargetTicket = null }, "invalid_payload");
            await Request(mapper, "profiles.assign", assignment with { TargetTicket = Guid.Empty }, "invalid_payload");
            await Request(mapper, "profiles.assign", assignment with { Name = "Not a trusted identity" }, "invalid_payload");
            await Request(mapper, "profiles.save", new("save", Name:"Test", Bindings:ControllerLayout.Default.Bindings,
                TargetTicket: assignment.TargetTicket, ClearAssociation:true), "invalid_payload");
            var reading = mapper.ExecuteAsync(new(1, 2, identity, capability, "profiles.identify", BrokerJson.ToElement(new {})));
            var prompt = FilePickerRequests.Pending;
            if (prompt is not { IsButtonChoice: true } || FilePickerRequests.CompleteWindow(prompt.Id, null) ||
                FilePickerRequests.Complete(prompt.Id, [Path.GetFullPath("button.txt")]) ||
                FilePickerRequests.CompleteButton("other", ControllerButton.B))
                throw new Exception("Invalid identify prompt or wrong owner.");
            try
            {
                FilePickerRequests.CompleteButton(prompt.Id, ControllerButton.Menu);
                throw new Exception("Reserved button accepted.");
            }
            catch (BrokerException error) when (error.Code == "invalid_payload") { }
            if (!FilePickerRequests.CompleteButton(prompt.Id, ControllerButton.B) ||
                BrokerJson.ParsePayload<ControllerButtonChoice>(await reading)?.Button != ControllerButton.B ||
                FilePickerRequests.CompleteButton(prompt.Id, ControllerButton.X))
                throw new Exception("Identification was not one-shot.");
            var mapping = mapper.ExecuteAsync(new(1, 3, identity, capability, "profiles.identify",
                BrokerJson.ToElement(new ControllerButtonPrompt(true, ControllerButton.X))));
            var recording = FilePickerRequests.Pending!;
            foreach (var pair in new[] { (ControllerButton.B, ControllerButton.A), (ControllerButton.X, ControllerButton.View) })
            {
                try
                {
                    FilePickerRequests.CompleteButton(recording.Id, pair.Item1, pair.Item2);
                    throw new Exception("Wrong source or protected destination accepted.");
                }
                catch (BrokerException error) when (error.Code == "invalid_payload") { }
            }
            if (!FilePickerRequests.CompleteButton(recording.Id, ControllerButton.X, ControllerButton.A) ||
                BrokerJson.ParsePayload<ControllerButtonChoice>(await mapping) != new ControllerButtonChoice(ControllerButton.X, ControllerButton.A))
                throw new Exception("Remap did not round trip.");
            await Request(mapper, "profiles.apply", new("apply"), "invalid_payload");
            await Request(mapper, "profiles.apply", new("apply", TargetTicket:Guid.NewGuid(), DesktopSession:true), "invalid_payload");
            await Request(mapper, "profiles.save", new("save", Name:"Invalid", Bindings:ControllerLayout.Default.Bindings,
                Controls:ControllerLayout.Desktop.Controls), "invalid_payload");
            var desktop = mapper.ExecuteAsync(new(1, 4, identity, capability, "profiles.identify",
                BrokerJson.ToElement(new ControllerButtonPrompt(true, ControllerButton.X))));
            var pending = FilePickerRequests.Pending!;
            if (!FilePickerRequests.CompleteButton(pending.Id, ControllerButton.X, desktop:new(67, KeyModifiers.Control)) ||
                BrokerJson.ParsePayload<ControllerButtonChoice>(await desktop)?.Desktop?.Label != "Ctrl + C")
                throw new Exception("Desktop binding did not round trip.");
            await Request(mapper, "profiles.save", new("save", Name: "Test"), "invalid_payload");
            await Request(mapper, "profiles.delete", new("delete", ProfileId: Guid.NewGuid()));
            mapper.SetLifecycle(BrokerLifecycleState.Background);
            await Request(mapper, "profiles.read", new("read"), "lifecycle_denied");
            if (calls != 6) throw new Exception("Unexpected number of controller profile calls.");
        }
        finally { root.Delete(true); }
    }
}
