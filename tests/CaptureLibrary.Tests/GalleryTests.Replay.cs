using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static partial class GalleryTests
{
    internal static async Task ReplayDuringFilteredSelection()
    {
        await using var fixture = new GalleryFixture();
        var seed = fixture.Items[0];
        fixture.Items.Clear();
        fixture.Items.AddRange(Enumerable.Range(1, 200).Select(i => seed with
            { Id = i.ToString("x32"), Title = $"Screen {i:D3}" }));
        fixture.Items.Add(seed with { Id = 201.ToString("x32"), Title = "Outside" });
        await fixture.Start();
        await fixture.Action("capture-library.replay.start");
        await fixture.Until(() => !fixture.Busy && fixture.Node("capture-library.replay.stop") != null);
        await fixture.Action("capture-library.filter.screenshots");
        await fixture.Until(() => !fixture.Busy && fixture.LastQuery?.MediaKind == CaptureLibraryMediaKind.Screenshot);
        await fixture.Action("capture-library.sort.Title");
        await fixture.Until(() => !fixture.Busy && fixture.LastQuery?.Sort == CaptureLibrarySort.Title);
        await fixture.Action("capture-library.search", "Screen");
        await fixture.Until(() => !fixture.Busy && fixture.Collection?.IndexedCollection?.Count == 200);
        var filter = fixture.LastQuery;
        await fixture.Action("capture-library.selection.toggle");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(fixture.Widget, "gallery-replay", 100);
        fixture.Host = host;
        async Task Toggle(int index, string key, int expected)
        {
            var epoch = fixture.Collection!.IndexedSelection!.Epoch;
            using var range = await host.AcquireAsync("capture-library.entries", index, 1);
            Check(range.RouteSelection(key, new(epoch, IndexedSelectionGesture.Toggle)) != null, "Stale filtered selection");
            await fixture.Until(() => fixture.Collection?.IndexedSelection?.Count == expected);
        }
        var distant = fixture.Items[170].Id;
        await Toggle(1, fixture.Items[1].Id, 1);
        await Toggle(170, distant, 2);
        var before = fixture.Collection!;
        int reads = 0;
        fixture.BeforeQuery = _ => { Interlocked.Increment(ref reads); return Task.CompletedTask; };
        for (var i = 0; i < 8; i++)
            fixture.NotifyReplay(fixture.Replay with { Revision = 10 + i, TargetName = "Game " + i, BufferedDurationSeconds = 5 });
        await fixture.Until(() => fixture.Node("capture-library.replay.status")?.Text?.Contains("Game 7") == true);
        Check(Volatile.Read(ref reads) == 0 && before.IndexedCollection == fixture.Collection!.IndexedCollection &&
            before.IndexedSelection!.Epoch == fixture.Collection.IndexedSelection!.Epoch,
            "Replay ticks forced a gallery read or replaced a filtered selection");
        fixture.Items.Insert(0, seed with { Id = 202.ToString("x32"), Title = "Screen 000" });
        fixture.Notify();
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 201);
        Check(fixture.LastQuery == filter && fixture.Collection?.IndexedSelection?.Count == 2 &&
            fixture.Node("capture-library.replay.save") != null, "A matching arrival lost the filter, selection or replay controls");
        await Toggle(171, distant, 1);
        Check(fixture.ReplaySaves == 0 && fixture.ReplayStops == 0, "Changing selection affected replay");
    }

    internal static async Task ReplayControllerShortcutsFollowSessionAndScope()
    {
        await using var fixture = new GalleryFixture { ReplayStartOutcome = CaptureReplayOutcome.Cancelled };
        await fixture.Start();
        await fixture.Until(() => fixture.ReplayReads >= 1);
        string? Shortcut(ControllerButton button) => fixture.View().Root.Shortcuts.SingleOrDefault(item => item.Button == button)?.ActionId;
        Check(Shortcut(ControllerButton.RightBumper) is null, "An empty replay cannot be saved");
        Check(Shortcut(ControllerButton.LeftBumper) == "capture-library.replay.start", "LB starts replay recording on the home page");
        await fixture.Action(Shortcut(ControllerButton.LeftBumper)!);
        await fixture.Until(() => fixture.ReplayStarts == 1 && Shortcut(ControllerButton.LeftBumper) is not null);
        Check(Shortcut(ControllerButton.LeftBumper) == "capture-library.replay.start", "Cancelled source selection retains Start");
        fixture.ReplayStartOutcome = CaptureReplayOutcome.Accepted;
        await fixture.Action(Shortcut(ControllerButton.LeftBumper)!);
        await fixture.Until(() => fixture.Node("capture-library.replay.stop") is not null && Shortcut(ControllerButton.LeftBumper)?.Contains("stop.") == true);
        Check(fixture.Node("capture-library.replay.controls")?.InitialChildFocusId == "capture-library.replay.stop",
            "An empty replay buffer has only Stop available");
        var staleStop = Shortcut(ControllerButton.LeftBumper)!;
        fixture.NotifyReplay(fixture.Replay with { Revision = 10, SessionId = new string('b', 32), BufferedDurationSeconds = 5 });
        await fixture.Until(() => Shortcut(ControllerButton.RightBumper)?.EndsWith(new string('b', 32)) == true);
        void CheckHints()
        {
            Check(fixture.Node("capture-library.replay.save.hint")?.ControllerPrompt == ControllerPrompt.RightBumper &&
                fixture.Node("capture-library.replay.stop.hint")?.ControllerPrompt == ControllerPrompt.LeftBumper,
                "Save and Stop show the same bumper glyphs that invoke them");
            Check(Shortcut(ControllerButton.RightBumper) == fixture.Node("capture-library.replay.save")?.ActionId &&
                Shortcut(ControllerButton.LeftBumper) == fixture.Node("capture-library.replay.stop")?.ActionId,
                "Replay button and shortcut use the same session");
        }
        CheckHints();
        Check(fixture.Node("capture-library.replay.controls")?.InitialChildFocusId == "capture-library.replay.save",
            "Vertical entry should prefer Save over Stop when a replay is ready");
        await fixture.Action("capture-library.settings"); await fixture.Action("capture-library.section.Replay.open");
        await fixture.Until(() => fixture.Node("capture-library.settings.back") is not null && Shortcut(ControllerButton.RightBumper) is not null);
        CheckHints();
        Check(fixture.Node("capture-library.replay.controls")?.InitialChildFocusId is null,
            "Home row navigation should not change settings navigation");
        await fixture.Until(() => fixture.Node("capture-library.replay.last-interruption")?.Text?.Contains("Automatic restart was blocked") == true);
        await fixture.Action("capture-library.settings.back");
        await fixture.Until(() => fixture.Node("capture-library.settings.back") is null && Shortcut(ControllerButton.RightBumper) is not null);
        await fixture.Action(staleStop);
        Check(fixture.ReplayStops == 0, "A stale shortcut cannot stop the replacement recording");
        fixture.ReplaySaveGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = Shortcut(ControllerButton.RightBumper)!;
        await fixture.Action(save); await fixture.Until(() => fixture.ReplaySaves == 1);
        Check(Shortcut(ControllerButton.RightBumper) is null && Shortcut(ControllerButton.LeftBumper) is null,
            "Pending replay commands remove duplicate controller bindings");
        await fixture.Action(save);
        Check(fixture.ReplaySaves == 1, "Repeated save cannot dispatch twice");
        fixture.ReplaySaveGate.SetResult();
        await fixture.Until(() => Shortcut(ControllerButton.LeftBumper) is not null);
        Check(fixture.ReplayStops == 0, "Saving replay keeps recording active");
        await fixture.Action("capture-library.selection.toggle");
        Check(Shortcut(ControllerButton.RightBumper) is null && Shortcut(ControllerButton.LeftBumper) is null,
            "Selection mode owns the main gallery controls");
        Check(fixture.Node("capture-library.replay.save.hint") is null && fixture.Node("capture-library.replay.stop.hint") is null,
            "Selection mode hides inactive bumper hints");
        Check(fixture.Node("capture-library.replay.controls")?.InitialChildFocusId == "capture-library.replay.save" &&
            ViewSnapshotValidator.Validate(fixture.View()).Count == 0,
            "Selection mode should keep the replay row reachable even without shortcuts");
        await fixture.Action("capture-library.selection.toggle");
        await fixture.Action(Shortcut(ControllerButton.LeftBumper)!);
        await fixture.Until(() => fixture.ReplayStops == 1 && Shortcut(ControllerButton.LeftBumper) == "capture-library.replay.start");
        Check(Shortcut(ControllerButton.RightBumper) is null, "Stopped recording cannot offer Save replay");
        Check(fixture.View().Root.Shortcuts.Any(item => item.Button == ControllerButton.X && item.ActionId == "capture-library.video"),
            "Manual Record clip keeps its existing X shortcut");
    }

    internal static async Task ReplayUnstartedHomeKeepsOneStart()
    {
        foreach(var outcome in new[]{CaptureReplayOutcome.Cancelled,CaptureReplayOutcome.Unavailable,CaptureReplayOutcome.Failed})
        {
            await using var fixture=new GalleryFixture{ReplayStartOutcome=outcome};
            await fixture.Start();
            await fixture.Until(()=>fixture.ReplayReads>=1&&fixture.Node("capture-library.replay.start") is not null);
            await fixture.Action("capture-library.replay.start");
            await fixture.Until(()=>fixture.ReplayStarts==1&&fixture.Nodes.Any(node=>node.Id=="capture-library.replay.start"&&node.IsDisabled!=true));
            Check(ViewSnapshotValidator.Validate(fixture.View()).Count==0,"An unstarted replay must publish a valid home view: "+outcome);
            Check(fixture.Nodes.Count(node=>node.Id=="capture-library.replay.start")==1&&!fixture.Replay.Settings.Enabled,
                "An unstarted replay must retain one Start command without enabling recording");
            Check((fixture.Node("capture-library.replay.notice") is null)==(outcome==CaptureReplayOutcome.Cancelled),
                "User cancellation is quiet; unavailable/failed starts retain actionable feedback");
            fixture.ReplayStartOutcome=CaptureReplayOutcome.Accepted;
            await fixture.Action("capture-library.replay.start");
            await fixture.Until(()=>fixture.ReplayStarts==2&&fixture.Node("capture-library.replay.stop") is not null);
            Check(ViewSnapshotValidator.Validate(fixture.View()).Count==0&&fixture.Node("capture-library.replay.start") is null,
                "Retry must replace the single Start with the active replay controls");
        }
    }

    internal static async Task ReplayUsesHostStatusAndSessionFences()
    {
        await using var fixture=new GalleryFixture();await fixture.Start();
        await fixture.Until(()=>fixture.ReplayReads>=1 && fixture.Node("capture-library.replay.start") is not null);
        Check(fixture.ReplayStarts==0&&fixture.ReplayReads==1,"Opening Capture Library must observe without starting recording or polling");
        await fixture.Action("capture-library.replay.start");await fixture.Until(()=>fixture.Node("capture-library.replay.stop") is not null);
        var stoppedSession=fixture.Node("capture-library.replay.stop")!.ActionId!;
        fixture.NotifyReplay(fixture.Replay with{Revision=10,SessionId=new string('b',32),TargetName="New game",BufferedDurationSeconds=5,Issue=CaptureReplayIssue.AudioUnavailable});
        await fixture.Until(()=>fixture.Node("capture-library.replay.status")?.Text?.Contains("New game")==true);
        Check(fixture.Node("capture-library.replay.audio-warning") is not null && fixture.Node("capture-library.replay.stop") is not null,
            "Audio loss must keep the active replay controls and report silence");
        await fixture.Action(stoppedSession);
        Check(fixture.ReplayStops==0,"A stale Stop must not affect a replacement recording");
        fixture.NotifyReplay(fixture.Replay with{Revision=9,TargetName="Old event"});
        await Task.Yield();
        Check(fixture.Node("capture-library.replay.status")?.Text?.Contains("New game")==true,"Delayed replay event replaced newer status");
        fixture.NotifyReplay(fixture.Replay with{Revision=11,TargetName="New game",Issue=CaptureReplayIssue.None});
        await fixture.Until(()=>fixture.Node("capture-library.replay.audio-warning") is null);
        Check(fixture.Node("capture-library.replay.save") is { IsDisabled: not true },
            "Audio recovery must clear the warning and keep Save available");
        fixture.ReplaySaveGate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var save=fixture.Node("capture-library.replay.save")!.ActionId!;
        var query=fixture.Collection!.IndexedCollection!;
        await fixture.Action(save);await fixture.Until(()=>fixture.ReplaySaves==1);await fixture.Action(save);
        Check(fixture.ReplaySaves==1&&fixture.Collection!.IndexedCollection==query&&fixture.Node("capture-library.search")?.IsBusy!=true,
            "Saving is single-flight without disabling or replacing the gallery");
        fixture.ReplaySaveGate.SetResult();await fixture.Until(()=>fixture.LastFeedback=="Saved 5 seconds of replay from Recorded game.");
        Check(fixture.Node("capture-library.replay.notice") is null&&
            fixture.Node("capture-library.replay.buffer")?.Text?.StartsWith("Saved 5s · ")==true&&
            fixture.Node("capture-library.replay.panel") is not null,"Saved feedback must fit in the recording deck without an extra notice row");
        var notifications=fixture.Notifications.Count;
        for(var render=0;render<3;render++)fixture.View();
        Check(fixture.Notifications.Count==notifications&&fixture.Notifications.Last() is
            {Retention:WidgetNotificationRetention.BannerOnly,Interaction:WidgetNotificationInteraction.Informational,Visibility:WidgetNotificationVisibility.Always},
            "Action feedback must use an informational host banner and not republish during rendering");
        var subscriptions=fixture.ReplaySubscriptions;
        await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget,WidgetLifecycleState.Background);
        Check(fixture.ReplayStops==0,"Widget backgrounding stopped a host-owned recording");
        await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget,WidgetLifecycleState.Interactive);
        await fixture.Until(()=>fixture.ReplaySubscriptions==subscriptions+1);
        await fixture.Action(fixture.Node("capture-library.replay.stop")!.ActionId!);
        await fixture.Until(()=>fixture.ReplayStops==1&&fixture.Node("capture-library.replay.start") is not null);
        Check(!fixture.Replay.Settings.Enabled,"Explicit Stop did not disable recording");
    }

    internal static async Task ReplaySettingsPreserveHostRevision()
    {
        await using var fixture=new GalleryFixture();await fixture.Start();await fixture.Action("capture-library.settings"); await fixture.Action("capture-library.section.Replay.open");
        await fixture.Until(()=>fixture.Node("capture-library.recording.replay.resolution") is not null&&!fixture.Busy);
        Check(fixture.Node("capture-library.recording.replay.resolution")!.SelectOptions.Single(option=>option.IsSelected).Label.Contains("1280",StringComparison.Ordinal),
            "Replay default must show its actual720p setting, not the larger1080p qualification envelope");
        Check(fixture.Node("capture-library.replay.audio")!.SelectOptions.Single(option=>option.IsSelected) is {IsDisabled:true} unavailableAudio &&
            unavailableAudio.Label.Contains("unavailable",StringComparison.Ordinal),
            "Unsupported saved application audio stays visible and cannot masquerade as an available choice");
        var oldMemory=fixture.Node("capture-library.replay.memory")!.SelectOptions.Single(option=>option.Label=="64 MiB").ActionId;
        await fixture.Action(fixture.Node("capture-library.replay.duration")!.SelectOptions.Single(option=>option.Label=="30 seconds").ActionId);
        await fixture.Until(()=>fixture.ReplayConfigurations==1&&fixture.Node("capture-library.replay.duration")!.SelectOptions.Any(option=>option.Label=="30 seconds"&&option.IsSelected));
        await fixture.Action(oldMemory);Check(fixture.ReplayConfigurations==1,"Stale settings control overwrote latest host preferences");
        Check(fixture.Replay.Settings.ReplayDurationSeconds==30&&!fixture.Replay.Settings.Enabled&&fixture.ReplayStarts==0,
            "Editing replay preferences must not silently start capture");
        Check(ViewSnapshotValidator.Validate(fixture.View()).Count==0,"Replay settings declaration invalid");
    }

    internal static async Task ReplayStoppingRemainsVisible()
    {
        await using var fixture=new GalleryFixture();await fixture.Start();
        await fixture.Until(()=>fixture.ReplayReads==1);await fixture.Action("capture-library.replay.start");
        await fixture.Until(()=>fixture.ReplayStarts==1);
        fixture.NotifyReplay(fixture.Replay with{Revision=10,Settings=fixture.Replay.Settings with{Enabled=false},Phase=CaptureReplayPhase.Stopping,Saving=true});
        await fixture.Until(()=>fixture.Node("capture-library.replay.status")?.Text=="Stopping recording…");
        Check(fixture.Node("capture-library.replay.stop")?.IsDisabled==true && fixture.Node("capture-library.replay.start") is null &&
            fixture.Node("capture-library.more")!.SelectOptions.All(option=>option.ActionId!="capture-library.replay.start") &&
            fixture.Node("capture-library.count")?.Text?.Contains("Replay off")==false,
            "Stopping/saving remains visible after desired Enabled becomes false; a replacement Start must not be offered yet");
        fixture.NotifyReplay(fixture.Replay with{Revision=11,Phase=CaptureReplayPhase.Off,SessionId=null,Saving=false});
        await fixture.Until(()=>fixture.ReplayReads>=1 && fixture.Node("capture-library.replay.start") is not null);
        Check(fixture.Node("capture-library.replay.status") is null,"Completed Stop should release the active recording row");
    }
}
