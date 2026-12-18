using System.Text.Json.Nodes;
using WidgetRail.Samples.DiscordWebView.Domain;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.DiscordWebView;

public sealed partial class DiscordWebViewWidget
{
    public override WidgetView Render()
    {
        var data=state.Snapshot.HasValue?state.Snapshot.Value:null;
        var current=view.Value;var route=navigation.Value;
        var ready=data?.Ready==true;var busy=Operations.IsBusy("discord.command");
        ScrollRevealRequest? messageReveal=null;
        WidgetElement content;string first;
        // Modal visits own focus and input. Their background keeps the same
        // page, controls, and section identity as the originating Home visit.
        var page=route.Route is Route.VoiceSettings or Route.ConnectionDetails ? Route.Home : route.Route;
        if (page == Route.StreamViewer)
        {
            content = StreamViewerPage(data, route.BackActionId!);
            first = "discord.viewer.back";
        }
        else if(page==Route.Account)
        {
            content=UI.Stack("discord.account",
                UI.Row("discord.account.header",UI.Icon(DiscordIcons.Mark,"discord.account.brand","Discord").Classes("discord-brand"),
                    UI.Text("Discord","discord.account.title").Classes("discord-title","discord-copy"),
                    UI.IconButton(WidgetGlyph.Back,route.BackActionId!,"discord.account.back","Back").Classes("discord-control")).Classes("discord-header"),

                client?.Reference is { } reference?UI.WebView(reference,"discord.account.browser","Discord sign-in and account setup",BrowserInteractionMode.ActivateToInteract).Classes("discord-body"):
                    Empty("discord.account.wait","Connecting to Discord","Go back and try Refresh.",DiscordIcons.Account)).Classes("discord-page");
            first="discord.account.back";
        }
        else
        {
            var headerControls=new List<WidgetElement>
            {
                UI.Icon(DiscordIcons.Mark,"discord.brand","Discord").Classes("discord-brand").VisibleWhen(ResponsiveVisibility.ExpandedOnly),
                UI.Text("Discord","discord.title").Classes("discord-title","discord-copy").VisibleWhen(ResponsiveVisibility.ExpandedOnly),
                UI.IconButton(DiscordIcons.Refresh,"refresh","discord.refresh","Refresh Discord",size:IconButtonSize.Small)
                    .FocusLeft("discord.messages.open").FocusRight("discord.account.open").Classes("discord-toolbar-button")
            };
            if(page==Route.Home&&ready&&data!.ChannelId is null)
                headerControls.Add(UI.Button("Friends","friends","discord.friends.open").Classes("discord-control","discord-quiet")
                    .VisibleWhen(ResponsiveVisibility.CompactOnly));
            headerControls.Insert(2,SectionNavigation(data,page));
            headerControls.Add(UI.IconButton(DiscordIcons.Account,"account","discord.account.open","Open Discord")
                .FocusLeft("discord.refresh").FocusRight("discord.call.open").Disabled(client?.Reference is null).Classes("discord-toolbar-button"));
            WidgetElement header=UI.Row("discord.header",headerControls.ToArray()).Classes("discord-header");
            if(IsMessageRoute(page))header=header.AddClasses("discord-message-topbar");
            WidgetElement body;
            if(page==Route.Messages && messages.Value.Query is null && (messages.Value.IncomingFiles || messages.Value.Notice.Length>0))
            {
                body=UnboundMessageSharePage(out first);
            }
            else if(!ready)
            {
                body=UI.VerticalScroll("discord.connecting",
                    page is Route.Channels or Route.Friends?UI.Button("Back",route.BackActionId!,"discord.picker.back").Classes("discord-control","discord-quiet"):
                        UI.Spacer("discord.connecting.header"),
                    Empty("discord.connection",state.Snapshot.Error is not null?"Discord is unavailable":ConnectionTitle(data),
                        state.Snapshot.Error?.Message??ConnectionHelp(data),DiscordIcons.Account),
                    UI.Button("Open Discord","account","discord.setup.open").Disabled(client?.Reference is null).Classes("discord-control","discord-primary"),
                    current.Outgoing is not null||current.PreparingShare is not null?SharingControls(data):UI.Spacer("discord.share.inactive")).Classes("discord-page-scroll");
                first=client?.Reference is not null?"discord.setup.open":"discord.refresh";
            }
            else if(IsMessageRoute(page))
            {
                body=page!=Route.Messages?ConversationWorkspace(data!,out first,out messageReveal):MessagePage(data!,page,out first,out messageReveal);
            }
            else if(page==Route.Friends)
            {
                PublishActivities(data!);
                body=UI.Stack("discord.friends.page",
                    UI.Button("Back",route.BackActionId!,"discord.friends.back").Classes("discord-control","discord-quiet"),
                    ActivityPanel(data!,"discord.activities",false).Classes("discord-page")).Classes("discord-page");
                first="discord.friends.back";
            }
            else if(page==Route.Channels)
            {
                body=UI.Stack("discord.picker.page",
                    UI.Row("discord.picker.header",UI.Text("Servers & voice channels","discord.picker.title").Classes("discord-section-title","discord-copy"),
                        UI.Button("Back",route.BackActionId!,"discord.picker.back").Classes("discord-control","discord-quiet")),
                    PickerPage(data!)).Classes("discord-page-scroll");
                first=PickerInitialFocusId(data!);
            }
            else
            {
                PublishActivities(data!);
                WidgetElement primary;
                if(data!.ChannelId is null)
                {
                    var picker=PickerPage(data);
                    primary=CanStopSharing(current,data)
                        ?UI.Stack("discord.primary",SharingControls(data),picker)
                        :UI.Stack("discord.primary",picker);
                }
                else
                {
                    var callContent=new List<WidgetElement>();
                    if(current.Outgoing is not null&&current.Notice.Length>0)
                        callContent.Add(UI.Text(current.Notice,"discord.notice").Classes("discord-notice","discord-stream-notice"));
                    callContent.Add(CallPage(data,busy).AddClasses("discord-main-content"));
                    callContent.Add(ActivityPanel(data,"discord.activities.compact",true).VisibleWhen(ResponsiveVisibility.CompactOnly));
                    primary=UI.VerticalScroll("discord.primary",callContent.ToArray());
                }
                body=UI.Row("discord.unified",primary.AddClasses("discord-primary-pane"),
                    ActivityPanel(data,"discord.activities",false).VisibleWhen(ResponsiveVisibility.ExpandedOnly)).Classes("discord-body","discord-columns");
                first=data.ChannelId is null?PickerInitialFocusId(data):data.Capabilities.Mute?"discord.main.mute":"discord.main.servers";
            }
            var children=new List<WidgetElement>{header};
            if(data?.Calls?.Incoming is {Length:>0})children.Add(IncomingCalls(data,busy));
            if (page == Route.Home && NeedsNotificationSetup(data) && client?.Reference is { } session)
                children.Add(UI.Button("Enable notifications", DomainAction("notifications", session.Id, data.Account), "discord.notifications.enable")
                    .Classes("discord-control", "discord-quiet"));
            if(current.Notice.Length>0&&(page!=Route.Home||data?.ChannelId is null||current.Outgoing is null))children.Add(UI.Text(current.Notice,"discord.notice").Classes("discord-notice","discord-notice-compact"));
            // The region owns section changes, not individual conversations.
            // Source/query identity still scopes each chat's viewport and data.
            var sectionKey=(IsMessageRoute(page)?"messages":page.ToString().ToLowerInvariant())+
                (data?.Account is {Length:>0} account?"."+account:"");
            children.Add(UI.Stack("discord.section.content",body).Classes("discord-body")
                .TransitionContent("discord.sections.content",sectionKey,IsMessageRoute(page)?1:0));
            if(ready&&IsMessageRoute(page)&&data!.ChannelId is not null)children.Add(MessageCallDock(data));
            content=UI.Stack("discord.home",children.ToArray()).Classes("discord-page");
        }
        var bodyRoot=UI.Stack("discord.shell",content).Classes("discord-root");
        if(IsMessageRoute(route.Route))bodyRoot=bodyRoot.AddClasses("discord-message-shell");
        // A dialog route retains the Home background scope. WithModal supplies
        // the dialog scope registered with the navigator, so Back and indexed
        // return focus use the same SDK-owned visit without duplicate scopes.
        ContainerElement root = route.Route switch
        {
            // Keep this visit for the on-screen conversation-list button and
            // attachment return focus. An ordinary chat leaves B to the shell.
            Route.Conversation => bodyRoot.InputScope(route.InputScopeId),
            Route.MessageMedia => bodyRoot.InputScope("discord.conversation.scope"),
            Route.VoiceSettings or Route.ConnectionDetails => bodyRoot.InputScope("discord.root"),
            _ => navigation.Scope(route,bodyRoot),
        };
        var messageEntry=route.Route==Route.Conversation && CurrentMessageEntry(messages.Value.InitialReveal);
        if(ready && route.Route is Route.Home or Route.Messages or Route.Conversation)
        {
            root=root.Shortcut(ControllerButton.LeftBumper,"discord.section.call",ServersSectionLabel);
            if(data!.Messaging?.CanRead==true)root=root.Shortcut(ControllerButton.RightBumper,"messages","Messages");
        }
        if(!messageEntry && route.InitialFocusId is { } restored&&WidgetFocusTargetLookup.Resolve(root,restored,route.InputScopeId).IsEnabled)first=restored;
        if(route.Route==Route.Home&&ready&&data!.ChannelId is not null)
        {
            if(data.Capabilities.Mute)root=root.Shortcut(ControllerButton.X,CallAction("mute",data),data.Muted?"Unmute":"Mute");
            if(CanStartSharing(data,current))root=root.Shortcut(ControllerButton.Y,SharingAction(false,data,current,client?.Reference),"Share game");
            root=root.Shortcut(ControllerButton.LeftStick,"server-picker","Servers & channels");
            var commands=new List<WidgetContextAction>{
                new("server-picker","Servers & channels"),
                new(CallAction("deafen",data),data.Deafened?"Undeafen":"Deafen",IsDisabled:!data.Capabilities.Deafen),
                VoicePinCommand(callPin,data),
                new(VoiceSettingsAction(data,client?.Reference),"Voice settings"),
                new(ConnectionDetailsAction(data,client?.Reference),"Connection details"),
                new("account","Open Discord"),new("refresh","Refresh")};
            if(current.Outgoing is not null&&data.Sharing)commands.Insert(0,new(ShareDetailsAction(data,current,client?.Reference),"Stream details"));
            root=root.ContextMenu(ControllerButton.Menu,commands.ToArray());
        }
        else if(route.Route==Route.Home&&ready)
            root=root.ContextMenu(ControllerButton.Menu,new(VoiceSettingsAction(data!,client?.Reference),"Voice settings"),new("account","Open Discord"),new("refresh","Refresh"));
        else if(route.Route==Route.Conversation && ready)
        {
            root=root.Shortcut(ControllerButton.X,"message-focus-composer","Write message")
                .Shortcut(ControllerButton.Y,"message-latest","Latest messages")
                .ContextMenu(ControllerButton.Menu,MessageCommands());
            if(WidgetFocusTargetLookup.Resolve(root,"discord.message.call",route.InputScopeId).IsEnabled)
                root=root.Shortcut(ControllerButton.LeftStick,"message-focus-call","Focus call");
        }
        var returnFocus=route.CollectionReturnFocus;
        var collectionFocus=returnFocus is not null&&WidgetFocusTargetLookup.Resolve(root,returnFocus.Item.CollectionId,route.InputScopeId).IsEnabled&&
            CollectionSource(returnFocus.Item.CollectionId) is { } source
            ?returnFocus.Resolve(returnFocus.Item.CollectionId,source):null;
        var controls=messages.Value.ControlFocus;
        var messageFocus=route.Route==Route.Conversation && controls is not null && controls.NavigationRevision==route.Revision && controls.Selection==messages.Value.Selection
            && controls.Request.TargetId is {} controlTarget && WidgetFocusTargetLookup.Resolve(root,controlTarget,route.InputScopeId).IsEnabled
            ?controls.Request:messageEntry?messages.Value.InitialReveal!.Request.FocusElement("discord.message.actions","discord.message.draft"):null;
        var result=new WidgetView(root,first,QuickActions:DashboardActions(data,busy),ActiveInputScopeId:route.InputScopeId,
            Surface:new(){PreferredWidth=1040,PreferredHeight=680,MinimumWidth=420,MinimumHeight=360,Appearance=WidgetSurfaceAppearance.DesktopAcrylic})
        {FocusGroupEntryRequest=messageFocus??collectionFocus??route.FocusGroupEntryRequest,ScrollRevealRequest=messageReveal,PinnedLayouts=[
            ..watches.Where(slot=>slot.State.Value is {StreamKey:not null,Closed:false,Ended:false,OfferPin:true}).Select(StreamLayout),
            ..(ready&&data!.ChannelId is not null?new[]{callPin.PresentWithDock(
                ()=>VoicePin(data,busy), ()=>VoicePin(data,busy,dock:true), new(380,310,HideHeading:true),
                data.Capabilities.Mute?"discord.pin.mute":data.Capabilities.Deafen?"discord.pin.deafen":"discord.pin.leave") with {IndependentSelection=true,RestoreWhenAvailable=true},
            peoplePin.PresentWithDock(()=>ParticipantOverlay(data), ()=>ParticipantOverlay(data,dock:true),
                new(300,HideHeading:true)) with {IndependentSelection=true,RestoreWhenAvailable=true}}:[])]};
        var presented = ApplyCallNotificationFocus(ApplyMessageMedia(ApplyConnectionDetails(ApplyVoiceDialog(result,data),data)),data);
        var reason = !ready ? "Connect to Discord to use voice controls."
            : data!.ChannelId is null ? "Join a voice call to use Discord voice controls."
            : busy ? "Wait for the current Discord voice command to finish."
            : "Discord voice controls are unavailable for this call.";
        return presented.WithUnavailableTrayActions(reason, "mute", "deafen");
    }

    private IReadOnlyList<WidgetQuickAction> DashboardActions(DiscordState? data,bool busy)
    {
        if(busy || data is not {Ready:true,ChannelId:not null} || client?.Reference is not {} session)return [];
        var actions=new List<WidgetQuickAction>();
        void Add(string id, ControllerButton button, string label, bool selected)
        {
            var command = CallAction(id, data, session);
            actions.Add(new(button, command, label) { TrayOffer = new(id, command), DockSelected = selected });
        }
        if(data.Capabilities.Deafen) Add("deafen", ControllerButton.LeftBumper, data.Deafened ? "Undeafen" : "Deafen", data.Deafened);
        if(data.Capabilities.Mute) Add("mute", ControllerButton.X, data.Muted ? "Unmute" : "Mute", data.Muted);
        actions.Add(new(ControllerButton.RightBumper,CallAction("leave",data,session),"Leave call"));
        return actions;
    }

    protected override ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)
    {
        var current = CurrentState();
        if (client?.Reference is not { } session || current is not { Ready: true, ChannelId: not null } ||
            offer.TargetKey != CallAction(offer.Id, current, session))
            return ValueTask.FromResult(TrayActionResult.Unavailable("The call changed. Check the current Discord call."));
        return offer.Id switch
        {
            "mute" when current.Capabilities.Mute => CommandAsync("mute",
                new JsonObject
                {
                    ["account"] = current.Account,
                    ["channelId"] = current.ChannelId,
                    ["value"] = !current.Muted
                }, session, false, token),
            "deafen" when current.Capabilities.Deafen => CommandAsync("deafen",
                new JsonObject
                {
                    ["account"] = current.Account,
                    ["channelId"] = current.ChannelId,
                    ["value"] = !current.Deafened
                }, session, false, token),
            _ => ValueTask.FromResult(TrayActionResult.Unavailable("Discord voice controls are unavailable for this call."))
        };
    }

    private PinnedPresentationLayout StreamLayout(WatchSlot slot)
    {
        var current=slot.State.Value;
        var receiver=current.Closed?null:current.Receiver;
        var failure=current.Closed?null:current.ReceiverFailure;
        var streamName=current.Closed?null:current.StreamName;
        var pin=receiver is not null?(WidgetElement)UI.WebView(receiver.Receiver.Reference,"discord.pin.video","Discord shared screen",BrowserInteractionMode.ActivateToInteract).Classes("discord-video"):
            failure is not null?Empty("discord.pin.status","Screen unavailable",failure.Message,DiscordIcons.Screen).Classes("discord-pin"):
            Empty("discord.pin.status",streamName is null?"No screen selected":"Connecting to "+streamName,
                "Choose a shared screen in the call.",DiscordIcons.Screen).Classes("discord-pin");
        pin=UI.Stack("discord.stream.pin",receiver is not null?pin.Classes("discord-video-pane"):pin).Classes("discord-stream-pin");
        var name=streamName is null?slot.Pin.Name:streamName+" · Shared screen "+slot.Number;
        return slot.Pin.Present(pin) with {Name=name,IndependentSelection=true,
            Surface=slot.Pin.Surface with {Appearance=receiver is null?WidgetSurfaceAppearance.DesktopAcrylic:WidgetSurfaceAppearance.Transparent}};
    }

    private WidgetElement CallPage(DiscordState data,bool busy)
    {
        var participantContext=voiceControls.Value.Participants ?? new(data.Account,data.ChannelId,client?.Reference);
        participants.Publish(participantContext.Epoch,participantContext,data.Participants);
        var guild=data.Channels.FirstOrDefault(channel=>channel.Id==data.ChannelId)?.Guild;
        var pinCommand=VoicePinCommand(callPin,data);
        var participantPinCommand=VoicePinCommand(peoplePin,data,people:true);
        var rows=new List<WidgetElement>{
            UI.Stack("discord.main.call",
                UI.Row("discord.main.heading",
                    UI.Icon(DiscordIcons.Voice,"discord.main.voice-icon","Voice call").Classes("discord-call-emblem"),
                    UI.Stack("discord.main.heading.copy",
                        UI.Text(data.ChannelName,"discord.main.channel").Classes("discord-call-title"),
                        UI.Text(guild??"Voice call","discord.main.guild").Classes("discord-secondary","discord-call-guild")).Classes("discord-copy","discord-call-heading"),
                    UI.Row("discord.main.tools",
                        UI.IconButton(DiscordIcons.Info,ConnectionDetailsAction(data,client?.Reference),"discord.main.connected",
                            VoiceConnectionLabel(data)+" · Connection details",size:IconButtonSize.Small)
                            .Classes("discord-toolbar-button",data.VoiceConnection=="connected"?"discord-connection-ready":"discord-connection-pending"),
                        UI.IconButton(DiscordIcons.Pin,pinCommand.ActionId,"discord.voice.pin",pinCommand.Label,size:IconButtonSize.Small)
                            .Selected(callPin.IsSelected).Classes("discord-toolbar-button","discord-pin-toggle"),
                        ManagePinControl(callPin,data,"discord.voice.manage"),
                        UI.IconButton(DiscordIcons.Channels,"server-picker","discord.main.servers","Choose a server or voice channel",size:IconButtonSize.Small).Classes("discord-toolbar-button")).Classes("discord-actions"))
                    .Classes("discord-call-header"),
                UI.ResponsiveGrid("discord.main.actions",132,4,
                UI.Button(data.Muted?"Unmute":"Mute",CallAction("mute",data),"discord.main.mute").Icon(data.Muted?DiscordIcons.Muted:DiscordIcons.Microphone)
                    .Disabled(!data.Capabilities.Mute).Selected(data.Muted).FocusDown("discord.people.pin").Classes("discord-control","discord-call-toggle"),
                UI.Button(data.Deafened?"Undeafen":"Deafen",CallAction("deafen",data),"discord.main.deafen").Icon(data.Deafened?DiscordIcons.Deafened:DiscordIcons.Voice)
                    .Disabled(!data.Capabilities.Deafen).Selected(data.Deafened).FocusDown("discord.people.pin").Classes("discord-control","discord-call-toggle"),
                ShareButton(data).FocusDown("discord.people.pin"),
                UI.Button("Leave",CallAction("leave",data),"discord.main.leave").Icon(DiscordIcons.Leave).FocusDown("discord.people.pin").Classes("discord-control","discord-leave"))
                    .Classes("discord-call-actions")).Classes("discord-call-panel"),
            UI.Row("discord.participants.heading",
                UI.Text("Participants","discord.participants.title").Classes("discord-section-title"),
                UI.Text(busy?"Updating…":data.Participants.Length+" in call","discord.main.state").Classes("discord-secondary","discord-copy"),
                ManagePinControl(peoplePin,data,"discord.people.manage"),
                UI.IconButton(DiscordIcons.Pin,participantPinCommand.ActionId,"discord.people.pin",participantPinCommand.Label,size:IconButtonSize.Small)
                    .Selected(peoplePin.IsSelected).Classes("discord-toolbar-button","discord-pin-toggle")).Classes("discord-section-header"),
            UI.FocusPresentationSurface(
                UI.CollectionList("discord.participants",participants,176,"Call participants",ScrollAxis.Horizontal).Classes("discord-participants"),
                UI.Text("","discord.participants.empty-preview"),"discord.participants.preview") with
                { Preview=new(Width:320,Height:280){SizeToContentHeight=true,EnterButton=ControllerButton.X} }};
        if(data.Streams.Length>0)
        {
            rows.Add(SectionTitle("discord.streams.heading","Screens in this call",data.Streams.Length.ToString()));
            foreach(var stream in data.Streams)
            {
                var id="discord.stream."+stream.UserId;
                var slot=watches.FirstOrDefault(item=>!item.State.Value.Closed && item.State.Value.StreamKey==stream.Key);
                var selected=slot?.Pin.IsSelected==true;
                var suffix=slot?.ControlSuffix??"";
                var watchControl=UI.ActionSurface(ViewStreamAction(data,stream,client?.Reference),id+".view","Watch "+stream.Name,ActionSurfaceOrientation.Horizontal,
                    UI.Icon(DiscordIcons.Screen,id+".icon","Screen share").Classes("discord-stream-icon"),
                    UI.Stack(id+".copy",UI.Text(stream.Name,id+".name").Classes("discord-row-title"),
                        UI.Text(selected?"Pinned":"Live",id+".state").Classes("discord-secondary","discord-connected")).Classes("discord-copy")
                        .VisibleWhen(ResponsiveVisibility.ExpandedOnly),
                    UI.Text("Watch",id+".action").Classes("discord-row-state","discord-activity-action"))
                    .Disabled(!data.Capabilities.Watch).Classes("discord-stream-action");
                var header=new List<WidgetElement>{watchControl};
                header.Add((UI.Button(selected ? "Reconnect pin" : "Watch & pin", WatchAction(data,stream), id) with
                    { AccessibilityLabel = (selected ? "Reconnect pin for " : "Watch and pin ") + stream.Name })
                    .Disabled(!data.Capabilities.Watch).Classes("discord-control", "discord-quiet"));
                if(slot is not null)header.Add(ManagePinControl(slot.Pin,data,"discord.streams.manage"+suffix));
                if(slot?.Pin.Selection is { } selection)
                    header.Add(UI.IconButton(DiscordIcons.Pin,ClosePinAction(selection,data,client?.Reference),"discord.streams.unpin"+suffix,
                        "Unpin "+stream.Name,size:IconButtonSize.Small).Selected(true).Classes("discord-toolbar-button","discord-pin-toggle"));
                var card=new List<WidgetElement>{
                    UI.Row(id+".compact-heading",
                        UI.Text(stream.Name,id+".compact-name").Classes("discord-row-title","discord-copy"),
                        UI.Text(selected?"Pinned":"Live",id+".compact-state").Classes("discord-secondary","discord-connected"))
                        .Classes("discord-stream-header").VisibleWhen(ResponsiveVisibility.CompactOnly),
                    UI.Row(id+".header",header.ToArray()).Classes("discord-stream-header")};
                if(slot is not null && WatchedStream(data,slot,client?.Reference) is { } watched && watched.Key==stream.Key)
                    card.Add(StreamAudioControls(data,watched,slot.State.Value,"discord.streams.audio"+suffix));
                if(slot is not null)card.Add(UI.Row(id+".tools",
                    UI.Button("Stop watching",UnwatchAction(slot.State.Value),"discord.streams.stop"+suffix)
                        .Classes("discord-control","discord-quiet","discord-stream-stop")).Classes("discord-stream-tools"));
                rows.Add(UI.Stack(id+".card",card.ToArray()).Classes("discord-stream-card"));
            }
        }
        foreach(var slot in watches)
        {
            var watch=slot.State.Value;
            if(watch.StreamKey is null&&slot.Pin.Selection is null)continue;
            if(data.Streams.Any(stream=>stream.Key==watch.StreamKey))continue;
            var suffix=slot.ControlSuffix;
            var tools=new List<WidgetElement>{UI.Text(watch.StreamName??slot.Pin.Name,"discord.streams.ended.name"+suffix).Classes("discord-row-title","discord-copy")};
            if(slot.Pin.Selection is { } selection)
            {
                tools.Add(ManagePinControl(slot.Pin,data,"discord.streams.manage"+suffix));
                tools.Add(UI.IconButton(DiscordIcons.Pin,ClosePinAction(selection,data,client?.Reference),"discord.streams.unpin"+suffix,
                    "Unpin "+(watch.StreamName??slot.Pin.Name),size:IconButtonSize.Small).Selected(true).Classes("discord-toolbar-button","discord-pin-toggle"));
            }
            if(watch.StreamKey is not null)
                tools.Add(UI.Button("Stop watching",UnwatchAction(watch),"discord.streams.stop"+suffix).Classes("discord-control","discord-quiet","discord-stream-stop"));
            rows.Add(UI.Row("discord.streams.ended"+suffix,tools.ToArray()).Classes("discord-stream-card","discord-stream-header"));
        }
        if(CanStopSharing(view.Value,data)||view.Value.InterruptedCapture is not null||data.ShareError is not null)
            rows.Add(SharingDetails(data));
        return UI.Stack("discord.call.page",rows.ToArray()).Classes("discord-call-content");
    }

    private void PublishActivities(DiscordState data)
    {
        activities.Publish(data.Account,data.Account,OrderActivities(data).ToArray());
    }

    private static IEnumerable<DiscordFriendActivity> OrderActivities(DiscordState data) =>
        data.Activities.OrderBy(row=>row.CanWatch?0:row.CanJoinVoice?1:2)
            .ThenBy(row=>row.Name,StringComparer.OrdinalIgnoreCase).ThenBy(row=>row.UserId,StringComparer.Ordinal);

    private WidgetElement ActivityPanel(DiscordState data,string listId,bool compact)
    {
        var children=new List<WidgetElement>{SectionTitle(listId+".heading","Friends active now","")};
        if(data.ActivityAvailability!="ready")children.Add(UI.Text("Activity unavailable",listId+".unavailable").Classes("discord-secondary"));
        else if(data.Activities.Length==0)children.Add(UI.Text("No friends active",listId+".empty").Classes("discord-secondary"));
        else children.Add(UI.CollectionList(listId,activities,104,"Friends active now").Classes(compact?"discord-activity-compact-list":"discord-list"));
        if(data.ActivitiesTruncated)children.Add(UI.Text("Showing 50 active friends",listId+".limit").Classes("discord-secondary"));
        return UI.Stack(listId+".panel",children.ToArray()).Classes(compact?"discord-activity-compact":"discord-activity-pane");
    }

    private static RowElement SectionTitle(string id,string title,string count)=>UI.Row(id,
        UI.Text(title,id+".title").Classes("discord-section-title","discord-copy"),
        UI.Text(count,id+".count").Classes("discord-secondary")).Classes("discord-section-header");
    private static bool NeedsNotificationSetup([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] DiscordState? data)=>data is {Ready:true}&&
        (data.NotificationPermission is "default" or "denied" || data.NotificationPermission=="granted"&&data.DesktopNotifications!="enabled");
    private static StackElement Empty(string id,string title,string detail,WidgetIcon icon)=>UI.Stack(id,
        UI.Icon(icon,id+".icon",title).Classes("discord-empty-icon"),UI.Text(title,id+".title").Classes("discord-row-title"),
        UI.Text(detail,id+".detail").Classes("discord-secondary")).Classes("discord-empty");
    private static string ParticipantStatus(DiscordParticipant participant)=>participant.Audio is {Available:true,Muted:true}?"Muted for you":
        participant.Deafened?"Deafened":participant.Muted?"Muted":participant.Speaking?"Speaking":"Listening";
    private static WidgetElement Avatar(string? url,string id,string name)=>url is not null?UI.PublicImage(url,id,name).Classes("discord-avatar"):
        UI.Stack(id,UI.Text(name.Trim() is {Length:>0} label?System.Globalization.StringInfo.GetNextTextElement(label).ToUpperInvariant():"?",
            id+".initial",name).Classes("discord-avatar-initial")).Classes("discord-avatar","discord-avatar-fallback");

    private static WidgetElement VoiceAvatar(string id,DiscordParticipant person)=>UI.Grid(id+".person."+person.Id,[GridTrack.Star()],[GridTrack.Star()],
        Avatar(person.AvatarUrl,id+".avatar."+person.Id,person.Name+", "+ParticipantStatus(person))
            .AddClasses("discord-overlay-avatar-image").InGrid().AlignInGrid(GridCellAlignment.Center,GridCellAlignment.Center))
        .Classes("discord-voice-avatar-frame",person.Speaking&&!person.Muted&&!person.Deafened?"discord-voice-speaking":"discord-voice-listening");

    private StackElement ParticipantOverlay(DiscordState? data,string id="discord.people",bool dock=false)
    {
        var rows=new List<WidgetElement>();
        if(data is {Ready:true,ChannelId:not null})
        {
            foreach(var person in data.Participants.Take(dock?12:4))
            {
                var stream=data.Streams.FirstOrDefault(stream=>stream.UserId==person.Id);
                var live=stream is not null || person.Id==data.Account && data.Sharing;
                var watching=data.Sharing&&data.OutgoingViewers?.UserIds.Contains(person.Id)==true;
                var content=new List<WidgetElement>{UI.Text(person.Name,id+".name."+person.Id).Classes(dock?"discord-dock-name":"discord-overlay-name")};
                if(person.Muted || person.Audio is {Available:true,Muted:true})
                    content.Add(UI.Icon(DiscordIcons.Muted,id+".muted."+person.Id,"Muted").Classes(dock?"discord-dock-status":"discord-overlay-status"));
                if(person.Deafened)
                    content.Add(UI.Icon(DiscordIcons.Deafened,id+".deafened."+person.Id,"Deafened").Classes(dock?"discord-dock-status":"discord-overlay-status"));
                if(live)content.Add(UI.Stack(id+".live."+person.Id,
                    UI.Text("LIVE",id+".live.label."+person.Id).Classes("discord-overlay-live-label")).Classes("discord-overlay-live"));
                if(watching)content.Add(UI.Icon(DiscordIcons.Watching,id+".watching."+person.Id,"Watching your stream")
                    .Classes(dock?"discord-dock-status":"discord-overlay-watching"));
                var avatar=VoiceAvatar(id,person).AddClasses("discord-overlay-avatar");
                if(dock)
                {
                    if(person.Speaking&&!person.Muted&&!person.Deafened)
                        content.Add(UI.Text("Speaking",id+".speaking."+person.Id).Classes("discord-dock-speaking"));
                    rows.Add(UI.Row(id+".row."+person.Id,[avatar,..content]).Classes("discord-dock-person"));
                }
                else rows.Add(UI.Row(id+".row."+person.Id,avatar,
                    UI.Row(id+".label."+person.Id,content.ToArray()).Classes("discord-overlay-label")).Classes("discord-overlay-person"));
            }
            if(data.Participants.Length>rows.Count)
                rows.Add(UI.Text("+"+(data.Participants.Length-rows.Count),id+".more").Classes("discord-voice-count"));
        }
        if(rows.Count==0)
            rows.Add(UI.Text(data is {Ready:true,ChannelId:not null}?"No participants":"Not in voice",id+".status").Classes("discord-secondary"));
        if(dock && id=="discord.people")
            rows.Insert(0,UI.Row(id+".heading",UI.Text("Participants",id+".title").Classes("discord-voice-title","discord-copy"),
                UI.Text((data?.Participants.Length??0).ToString(),id+".count").Classes("discord-voice-count")).Classes("discord-voice-heading"));
        return UI.Stack(id+".overlay",rows.ToArray()).Classes(dock?"discord-dock-list":"discord-people-overlay");
    }

    private StackElement VoicePin(DiscordState? data,bool busy,bool dock=false)
    {
        const string id="discord.pin";var inCall=data?.Ready==true&&data.ChannelId is not null;
        var guild=inCall?data!.Channels.FirstOrDefault(channel=>channel.Id==data.ChannelId)?.Guild:null;
        var summary=new List<WidgetElement>{
            UI.Row(id+".heading",UI.Icon(DiscordIcons.Voice,id+".icon","Voice chat").Classes("discord-voice-icon"),
                UI.Stack(id+".heading.copy",UI.Text(inCall?data!.ChannelName:"Not in voice",id+".channel").Classes("discord-voice-title"),
                    UI.Text(guild??"Voice chat",id+".guild").Classes("discord-voice-guild")).Classes("discord-copy"),
                UI.Text(busy?"Updating…":inCall?data!.VoiceConnection=="connected"?data.Participants.Length+" in call":data.VoiceConnection switch
                    {"connecting"=>"Connecting…","reconnecting"=>"Reconnecting…","disconnected"=>"Disconnected",_=>"Status unavailable"}:"",id+".state").Classes("discord-voice-count")).Classes("discord-voice-heading")};
        WidgetElement controls;
        if(inCall)
        {
            // Keep provider order stable while speaking changes. Only the small
            // visible set requests artwork; decorative people are not focus stops.
            summary.Add(ParticipantOverlay(data,id,dock).AddClasses("discord-voice-list"));
            controls=UI.Grid(id+".actions",[],[GridTrack.Star(),GridTrack.Star(),GridTrack.Star()],
                UI.Button(data!.Muted?"Unmute":"Mute",CallAction("mute",data),id+".mute").Disabled(!data.Capabilities.Mute).Selected(data.Muted).Classes("discord-control","discord-voice-button","discord-voice-toggle"),
                UI.Button(data.Deafened?"Undeafen":"Deafen",CallAction("deafen",data),id+".deafen").Disabled(!data.Capabilities.Deafen).Selected(data.Deafened).Classes("discord-control","discord-voice-button","discord-voice-toggle").InGrid(column:1),
                UI.Button("Leave",CallAction("leave",data),id+".leave").Classes("discord-control","discord-voice-button","discord-leave").InGrid(column:2))
                .Spacing(0,8).Classes("discord-voice-actions");
        }
        else controls=UI.Text("Open Discord to join a channel.",id+".idle").Classes("discord-secondary");
        return UI.Stack(id+".controls",UI.Stack(id+".summary",summary.ToArray()).Classes("discord-voice-summary"),controls).Classes(dock?"discord-dock-call":"discord-voice-pin");
    }

    private static string ActivityDescription(DiscordFriendActivity activity)
    {
        var activityLabel=activity.Kind switch{"playing"=>"Playing","streaming"=>"Streaming","listening"=>"Listening to","watching"=>"Watching","competing"=>"Competing in",_=>"In voice"};
        var destination=string.Join(" · ",new[]{activity.ChannelName,activity.GuildName}.Where(value=>!string.IsNullOrWhiteSpace(value)));
        var detail=activity.Kind=="voice"?"Voice"+(destination.Length>0?" · "+destination:""):activityLabel+(activity.Title.Length==0?"":" "+activity.Title);
        if(activity.Kind!="voice")
        {
            if(activity.CanJoinVoice&&destination.Length>0)detail+="\nVoice · "+destination;
            else if(activity.Details.Length>0)detail+=" · "+activity.Details;
        }
        return detail;
    }

    private static WidgetElement ActivityRow(DiscordFriendActivity activity,string id)
    {
        var action=activity.CanWatch?"activity.watch":activity.CanJoinVoice?"activity.join":null;
        var detail=ActivityDescription(activity);
        var presence=activity.Status switch{"idle"=>"Away","dnd"=>"Do not disturb","offline"=>"Offline",_=>"Online"};
        var children=new List<WidgetElement>{UI.Row(id+".header",Avatar(activity.AvatarUrl,id+".avatar",activity.Name),
            UI.Text(activity.Name,id+".name").Classes("discord-row-title","discord-copy")).Classes("discord-actions","discord-activity-header"),UI.Text(detail,id+".detail").Classes("discord-secondary","discord-activity-copy")};
        var actionLabel=activity.CanWatch?"Watch & pin":"Join voice";
        if(action is not null)children.Add(UI.Text(actionLabel,id+".state").Classes("discord-activity-action","discord-activity-copy"));
        var label=activity.Name+", "+detail+", "+presence;
        return (action is null?UI.ReadingSurface(id,label,ActionSurfaceOrientation.Vertical,children.ToArray()):
            UI.ActionSurface(action,id,label+", "+actionLabel,ActionSurfaceOrientation.Vertical,children.ToArray())).Classes("discord-activity-row");
    }
}
