using WidgetRail.Samples.DiscordWebView;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class DashboardTests
{
    internal static async Task RunAsync(Action<bool,string> check)
    {
        var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "discord-manifest.json")));
        check(manifest.TrayActions.Single(action => action.Id == "deafen").Dock?.Glyph == WidgetGlyph.Headphones &&
              manifest.TrayActions.Single(action => action.Id == "mute").Dock?.Glyph == WidgetGlyph.Microphone,
            "Desktop call controls distinguish headphone output from microphone input");
        var voice = WidgetIcon.PackageSvg("discord.voice", WidgetPackageIconColorMode.ThemeTint, WidgetGlyph.Headphones);
        var microphone = WidgetIcon.PackageSvg("discord.microphone", WidgetPackageIconColorMode.ThemeTint, WidgetGlyph.Microphone);
        var deafen = manifest.TrayActions.Single(action => action.Id == "deafen").Dock!;
        var muteDock = manifest.TrayActions.Single(action => action.Id == "mute").Dock!;
        var panels = manifest.Presentation.DockPanels!;
        check(deafen == deafen.WithIcon(voice) && muteDock == muteDock.WithIcon(microphone) &&
              panels.Count == 2 && panels.All(p => p.PackageIcon?.AssetId == "discord.person" && p.Icon == WidgetGlyph.Connection) &&
              panels[0].Name != panels[1].Name && panels[0].LayoutId != panels[1].LayoutId,
            "Discord dock commands and both flyouts reference the widget's own SVGs");
        check(deafen == deafen.WithSelectedIcon(DiscordIcons.Deafened) && muteDock == muteDock.WithSelectedIcon(DiscordIcons.Muted),
            "The selected microphone and headphones each have their own crossed-out icon");
        var playing = deafen.WithPlayingIcon(microphone);
        WidgetManifest WithDock(DockActionPresentation action) => manifest with
        {
            TrayActions = [new TrayActionDefinition("toggle", "Toggle") { Dock = action }]
        };
        var roundTrip = ManifestJson.Deserialize(ManifestJson.Serialize(WithDock(playing)));
        check(WidgetManifestValidator.Validate(roundTrip).Count == 0 && roundTrip.TrayActions.Single().Dock == playing,
            "Action SVGs and playing variants round-trip with separate fallback glyphs");
        check(!TrayActionContract.ValidDefinitions(WithDock(playing with { PlayingGlyph = null }).TrayActions),
            "A playing SVG cannot silently reuse the resting glyph");
        check(!TrayActionContract.ValidDefinitions(WithDock(deafen with { SelectedGlyph = null }).TrayActions),
            "A selected SVG requires its own fallback");
        var unknown = new WidgetPackageIcon("discord.unknown", WidgetPackageIconColorMode.ThemeTint);
        check(WidgetManifestValidator.Validate(WithDock(deafen with { PackageIcon = unknown })).Any(e => e.Code == "undeclared_icon_asset") &&
              WidgetManifestValidator.Validate(WithDock(deafen with { SelectedPackageIcon = unknown })).Any(e => e.Code == "undeclared_icon_asset") &&
              WidgetManifestValidator.Validate(WithDock(playing with { PlayingPackageIcon = unknown })).Any(e => e.Code == "undeclared_icon_asset") &&
              WidgetManifestValidator.Validate(manifest with { Presentation = manifest.Presentation with {
                  DockPanels = [panels[0] with { PackageIcon = unknown }] } }).Any(e => e.Code == "undeclared_icon_asset"),
            "Dock controls reject undeclared icon IDs");
        check(WidgetManifestValidator.Validate(WithDock(deafen with { PackageIcon = deafen.PackageIcon! with {
            Catalog = new("other.widget", "1.0.0", false) } })).Any(e => e.Code == "catalog_icon_not_allowed"),
            "A dock action cannot borrow another package's asset authority");
        var fake=new FakeSession();
        var widget=WidgetTestHost.Attach(new DiscordWebViewWidget(fake,refreshInterval:TimeSpan.FromHours(1)),new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await widget.WaitForStateReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"discord.dashboard");
            var snapshot=host.PublishSnapshot();
            check(snapshot.QuickActions.Select(action=>action.Label).SequenceEqual(new[]{"Deafen","Unmute","Leave call"}),
                "Discord dashboard declares state-aware call controls through the shared quick-action contract");
            check(WidgetTestHost.ValidateWinUiPresentation(snapshot).Count==0,
                "Discord dashboard actions satisfy protocol and native presentation admission");
            check(snapshot.QuickActions.Select(action=>action.DockSelected).SequenceEqual(new bool?[]{false,true,null}),
                "Each dock command follows its own state and Leave remains stateless");
            var stale=snapshot.QuickActions.Single(action=>action.Button==ControllerButton.X).ActionId;

            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
            // The production dashboard promotes its selected widget to Visible
            // before dispatch; Background itself grants no action admission.
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Visible);
            snapshot=host.PublishSnapshot();
            fake.CommandGate=new(TaskCreationOptions.RunContinuationsAsynchronously);
            check(await widget.OnControllerInputAsync(new(ControllerButton.X,ControllerEventPhase.Pressed,
                ControllerInputContext.DashboardQuickAction,Sequence:1,SnapshotSequence:snapshot.Sequence)),
                "Dashboard mute is admitted with the host's Visible lifecycle without opening the Discord page");
            await Wait(()=>fake.Commands.Count==1);
            check(fake.Commands.Single().Method=="mute" && !fake.Commands.Single().Args.GetProperty("value").GetBoolean(),
                "Dashboard mute uses the existing desired-state command against the current call");
            check(!await widget.OnControllerInputAsync(new(ControllerButton.X,ControllerEventPhase.Repeated,
                ControllerInputContext.DashboardQuickAction,SnapshotSequence:snapshot.Sequence)),
                "Holding a dashboard toggle never repeats it");
            check(host.PublishSnapshot().QuickActions.Count==0,"In-flight call commands withdraw dashboard actions");
            fake.CommandGate.TrySetResult();fake.CommandGate=null;
            await Wait(()=>widget.Render().QuickActions?.Count==3);

            fake.State=fake.State with{Muted=false,Deafened=true};await Refresh();
            snapshot=host.PublishSnapshot();
            check(snapshot.QuickActions.Select(action=>action.Label).SequenceEqual(new[]{"Undeafen","Mute","Leave call"}),
                "Externally changed call state updates dashboard labels");
            check(snapshot.QuickActions.Select(action=>action.DockSelected).SequenceEqual(new bool?[]{true,false,null}),
                "External call changes update both dock toggles");
            await widget.OnActionAsync(new(stale,"dashboard-card"));
            check(fake.Commands.Count==1,"A delayed dashboard toggle cannot invert externally changed mute state");
            stale=snapshot.QuickActions.Single(action=>action.Button==ControllerButton.RightBumper).ActionId;
            fake.State=fake.State with{Account="2",ChannelId="20"};await Refresh();host.PublishSnapshot();
            await widget.OnActionAsync(new(stale,"dashboard-card"));
            check(fake.Commands.Count==1,"A delayed dashboard leave cannot disconnect a replacement account/call");
            var current = host.PublishSnapshot();
            var mute = current.QuickActions.Single(action => action.TrayOffer?.Id == "mute");
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            check((await WidgetTestHost.InvokeTrayActionAsync(widget, current, mute)).Handled, "Tray mute works with a resident background call");
            await Wait(() => fake.Commands.Count == 2);
            check(fake.Commands.Last().Args.GetProperty("channelId").GetString() == "20" && !widget.IsActive, "Tray mute targets only the offered call");
            var retry = host.PublishSnapshot();
            fake.CommandGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.FailCommands = true;
            var failure = WidgetTestHost.InvokeTrayActionAsync(widget, retry, retry.QuickActions.Single(item => item.TrayOffer?.Id == "mute")).AsTask();
            await Wait(() => fake.Commands.Count == 3);
            check(!failure.IsCompleted, "Tray mute waits for its Discord command reply");
            fake.CommandGate.SetResult();
            var rejected = await failure.WaitAsync(TimeSpan.FromSeconds(5));
            check(!rejected.Handled && rejected.Reason?.Contains("could not confirm", StringComparison.Ordinal) == true,
                "A refused Discord mute reports a single user-facing outcome");
            fake.FailCommands = false;
            fake.CommandGate = null;
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);

            fake.State=fake.State with{Capabilities=fake.State.Capabilities with{Mute=false,Deafen=false}};await Refresh();
            check(host.PublishSnapshot().QuickActions is [{Label:"Leave call"}],"Unsupported dashboard controls are not advertised");
            fake.State=fake.State with{ChannelId=null};await Refresh();
            snapshot = host.PublishSnapshot();
            check(snapshot.QuickActions.Count == 0 && snapshot.UnavailableTrayActions?["mute"] == "Join a voice call to use Discord voice controls.",
                "Leaving a call replaces the mute offer with an explanation");
            fake.State=fake.State with{Ready=false};await Refresh();
            snapshot = host.PublishSnapshot();
            check(snapshot.QuickActions.Count == 0 && snapshot.UnavailableTrayActions?["deafen"] == "Connect to Discord to use voice controls.",
                "A disconnected account replaces the previous call explanation");
        }
        finally
        {
            fake.CommandGate?.TrySetResult();
            await WidgetTestHost.DestroyAsync(widget);
        }
        async Task Refresh()
        {
            await widget.OnActionAsync(new("refresh","dashboard.test"));
            await widget.WaitForStateReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        static async Task Wait(Func<bool> condition)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while(!condition())await Task.Delay(10,timeout.Token);
        }
    }
}
