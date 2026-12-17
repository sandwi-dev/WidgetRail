using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
internal static class ActivityBrokerTests
{
    internal static async Task Authority()
    {
        var consent = new ConsentStore(Path.Combine(Path.GetTempPath(), "activity-authority-" + Guid.NewGuid().ToString("N")));
        var identity = new BrokerWidgetIdentity("example.widget", "example.publisher", "instance");
        var calls = 0;
        var holds = new List<WidgetBackgroundWork>();
        if (PlatformCapabilities.IsManifestDeclarable(PlatformCapabilities.WidgetActivityV1)) throw new Exception("Activity must be intrinsic");
        await using var broker = new PlatformCapabilityBroker(identity, [], consent, new SimulatedPlatformBrokerBackend(),
            [PlatformCapabilities.WidgetActivityV1], AppLibrarySavedIdIssuer.Shared,
            activity: (_, _) => { calls++; return ValueTask.FromResult(new WidgetActivityReceipt(true)); },
            backgroundWork: work => { holds.Add(work); return true; });
        broker.SetLifecycle(BrokerLifecycleState.Background);
        var request = new BrokerRequestEnvelope(1, 1, identity, PlatformCapabilities.WidgetActivityV1, "activity.report", BrokerJson.ToElement(new WidgetActivity(LocalAudio: true)));
        await broker.ExecuteAsync(request); await broker.ExecuteAsync(request with { RequestId = 2 });
        if (calls != 1) throw new Exception("Unchanged status republished");
        await broker.ExecuteAsync(request with { RequestId = 3, Payload = BrokerJson.ToElement(new WidgetActivity()) });
        if (calls != 2) throw new Exception("Clearing status was lost");
        try { await broker.ExecuteAsync(request with { Widget = identity with { PackageId = "other.widget" } }); throw new Exception("Spoof accepted"); }
        catch (BrokerException) { }
        try { await broker.ExecuteAsync(request with { Payload = BrokerJson.ToElement(new { widgetId = "other", localAudio = true }) }); throw new Exception("Custom identity accepted"); }
        catch (BrokerException error) when (error.Code == "invalid_payload") { }
        var validIcon = new RailIcon(new() { Kind = ViewNodeKind.Text, Id = "label", Text = "68%" }, "GPU");
        var forged = new WidgetActivity { Icon = validIcon with { Root = validIcon.Root with { ActionId = "click" } } };
        try { await broker.ExecuteAsync(request with { RequestId = 12, Payload = BrokerJson.ToElement(forged) });
            throw new Exception("Action routed through a rail icon"); }
        catch (BrokerException error) when (error.Code == "invalid_payload") { }
        await Task.Delay(150);
        await broker.ExecuteAsync(request with { RequestId = 13, Payload = BrokerJson.ToElement(new WidgetActivity { Icon = validIcon }) });
        if (calls != 3) throw new Exception("Decorative report did not reach the host");
        var wide = validIcon with { ToolTip = "GPU 68%", WideRoot = validIcon.Root with { Id = "summary", Text = "Summary" }, WideWidth = 152 };
        await Task.Delay(100);
        await broker.ExecuteAsync(request with { RequestId = 14, Payload = BrokerJson.ToElement(new WidgetActivity { Icon = wide }) });
        if (calls != 4) throw new Exception("Adaptive icon rejected");
        var unsafeWide = wide with { WideRoot = wide.WideRoot! with { ActionId = "click" } };
        try { await broker.ExecuteAsync(request with { RequestId = 15, Payload = BrokerJson.ToElement(new WidgetActivity { Icon = unsafeWide }) });
            throw new Exception("Wide variant action accepted"); }
        catch (BrokerException error) when (error.Code == "invalid_payload") { }
        try { await broker.ExecuteAsync(request with { RequestId = 16, Payload = BrokerJson.ToElement(
                new WidgetActivity { Icon = wide with { ToolTip = new string('a', RailIcon.MaximumDescriptionLength + 1) } }) });
            throw new Exception("Invalid tooltip accepted"); }
        catch (BrokerException error) when (error.Code == "invalid_payload") { }
        var work = request with { RequestId = 17, Operation = "activity.background-work",
            Payload = BrokerJson.ToElement(new WidgetBackgroundWork(1, true)) };
        await broker.ExecuteAsync(work);
        await broker.ExecuteAsync(work with { RequestId = 18, Payload = BrokerJson.ToElement(new WidgetBackgroundWork(2, false)) });
        if (!holds.SequenceEqual(new WidgetBackgroundWork[] { new(1, true), new(2, false) }) || calls != 4)
            throw new Exception("Residency renewals interfered with activity reporting");
        foreach (var invalid in new[] { BrokerJson.ToElement(new { revision = 0, active = true }),
            BrokerJson.ToElement(new { revision = 3, active = true, widgetId = "foreign" }),
            BrokerJson.ToElement(new { revision = 3, active = 1 }) })
        {
            try { await broker.ExecuteAsync(work with { RequestId = 19, Payload = invalid }); throw new Exception("Invalid lease accepted"); }
            catch (BrokerException error) when (error.Code == "invalid_payload") { }
        }
        broker.SetLifecycle(BrokerLifecycleState.Destroying);
        try { await broker.ExecuteAsync(request); throw new Exception("Retired worker reported activity"); }
        catch (BrokerException) { }
    }
}
