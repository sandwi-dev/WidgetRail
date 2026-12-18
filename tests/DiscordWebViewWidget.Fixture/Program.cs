using System.Text.Json.Nodes;
using System.Text.Json;
using System.Collections.Concurrent;
using WidgetRail.Samples.DiscordWebView;
using WidgetRail.Samples.DiscordWebView.Domain;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetRuntime;

// No Discord page, network, media capture or account credentials exist in this fixture.
var audioMode=args.Contains("--audio",StringComparer.Ordinal)||File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-audio.enabled"));
var voicePinMode=File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-voice-pin.enabled"));
var voiceControlsMode=File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-voice-controls.enabled"));
var fixtureArgs=args.Where(arg=>arg!="--audio").ToArray();
if(fixtureArgs is ["--calls-contract-check",var callCheckDirectory])
{await SyntheticCallContractCheck.RunAsync(callCheckDirectory);return;}
if(fixtureArgs is ["--messages-contract-check",var messageCheckDirectory])
{
    await SyntheticMessagesContractCheck.RunAsync(messageCheckDirectory);
    return;
}
if(fixtureArgs is ["--snapshots",var destination])
{
    Directory.CreateDirectory(destination);
    var widget=WidgetTestHost.Attach(new DiscordWebViewWidget(new SyntheticDiscordSession(audioMode,voicePinMode,voiceControlsMode)),new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetPinningCapabilities.Open,(_,token)=>{token.ThrowIfCancellationRequested();return ValueTask.FromResult(new WidgetPinReceipt(true));}).Build());
    await WidgetTestHost.InitializeAsync(widget);
    await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
    await widget.WaitForStateReadAsync();
    foreach(var section in new[]{"call","channels"})
    {
        if(section=="channels")await widget.OnActionAsync(new("server-picker","fixture"){FocusedElementId="discord.main.mute"});
        var snapshot=widget.Render().CreateSnapshot("discord.fixture",1);
        var errors=WidgetTestHost.ValidateWinUiPresentation(snapshot);
        if(errors.Count!=0)throw new InvalidDataException(string.Join("; ",errors));
        await File.WriteAllTextAsync(Path.Combine(destination,section+".json"),JsonSerializer.Serialize(snapshot,new JsonSerializerOptions{WriteIndented=true}));
    }
    if(audioMode)
    {
        var picker=widget.Render().CreateSnapshot("discord.fixture",2);
        await widget.OnActionAsync(new(picker.Root.Shortcuts.Single(s=>s.Button==ControllerButton.B).ActionId,"fixture"));
        var before=widget.Render().CreateSnapshot("discord.fixture",2);
        var watch=Nodes(before.Root).Single(node=>node.Id=="discord.stream.2");
        await widget.OnActionAsync(new(watch.ActionId!,watch.Id,InputScopeId:before.ActiveInputScopeId));
        var pin=WidgetTestHost.CreatePinnedLayoutHost(widget,"discord.fixture",10);
        if(!await pin.SelectAsync("discord.stream"))throw new InvalidOperationException("Synthetic audio pin was not selected.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(!Nodes(widget.Render().CreateSnapshot("discord.fixture",11).Root)
            .Any(node=>node.Id=="discord.streams.audio.volume"))await Task.Delay(10,deadline.Token);
        var watched=widget.Render().CreateSnapshot("discord.fixture",12);
        var videoPin=watched.PinnedLayouts.Single(layout=>layout.Id=="discord.stream").Root!;
        if(!Nodes(videoPin).Any(node=>node.Id=="discord.pin.video")||Nodes(videoPin).Any(node=>node.Kind is ViewNodeKind.Button or ViewNodeKind.Slider))
            throw new InvalidDataException("The stream pin must contain video without audio controls.");
        var errors=WidgetTestHost.ValidateWinUiPresentation(watched);
        if(errors.Count!=0)throw new InvalidDataException(string.Join("; ",errors));
        await File.WriteAllTextAsync(Path.Combine(destination,"streams-audio.json"),JsonSerializer.Serialize(watched,new JsonSerializerOptions{WriteIndented=true}));
    }
    await WidgetTestHost.DestroyAsync(widget);
    return;
}
if(File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-messages.enabled")) &&
    !File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-private-calls.enabled")))
{
    await SyntheticMessagesWorker.RunAsync(fixtureArgs);
    return;
}
Environment.ExitCode=await WidgetApplicationBootstrap.RunAsync(fixtureArgs,services=>
{
    var session=new SyntheticDiscordSession(audioMode,voicePinMode,voiceControlsMode);
    if (File.Exists(Path.Combine(AppContext.BaseDirectory, "fixture-summary-microphone.js")))
        session.UseSummaryMicrophoneFixture(services.WebSessions);
    return new DiscordWebViewWidget(session,uploadAttachment:session.UploadMessagesFixtureAsync);
});
static IEnumerable<ViewNode> Nodes(ViewNode root)=>new[]{root}.Concat(root.Children.SelectMany(Nodes));

internal sealed partial class SyntheticDiscordSession:IDiscordSession
{
    private readonly bool audioMode;
    private readonly bool voiceControlsMode;
    private readonly bool speakingMode = File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-participant-speaking.enabled"));
    private DiscordVoiceSettings voiceSettings=new(true,true,false,[new("input-a","Microphone A"),new("input-b","Microphone B")],
        [new("output-a","Speakers A"),new("output-b","Speakers B")],"input-a","output-a",null);
    private readonly ConcurrentDictionary<string,string> leases=new(StringComparer.Ordinal);
    private DiscordState state=new(1,true,"1",new(true,true,true,true,false,false),
        [new("10","100","The lobby","Friends & games"),new("11","100","Co-op night","Friends & games"),
         new("12","100","Quiet corner","Friends & games"),new("21","200","Build planning","Path of Exile"),
         new("22","200","Trading lounge","Path of Exile"),new("31","300","Indie discoveries","After hours")],
        "10","The lobby",true,false,[new("1","You",true,false,false),new("2","Avery",false,false,true),
            new("3","Morgan",false,true,false),new("4","Sky",false,false,false)],
        [new("guild:100:10:2","2","Avery"),new("guild:100:10:4","4","Sky")],false,false,null,"closed",
        [new("2","Avery","online","streaming","Hades II","On a new run","10","100","The lobby","Friends & games",false,"guild:100:10:2",true),
         new("3","Morgan","idle","listening","Evening playlist","",null,null,null,null,false,null,false),
         new("4","Sky","online","voice","Co-op night","Friends & games","11","100","Co-op night","Friends & games",true,null,false),
         new("5","Reese","dnd","playing","Hollow Knight: Silksong","",null,null,null,null,false,null,false)],"ready"){VoiceConnection="connected"};
    internal SyntheticDiscordSession(bool audioMode=false,bool voicePinMode=false,bool voiceControlsMode=false,string? messagesAuditPath=null)
    {
        this.audioMode=audioMode;
        this.voiceControlsMode=voiceControlsMode;
        InitializeMessagesFixture(messagesAuditPath);
        InitializePrivateCalls();
        state=state with{Channels=[..state.Channels,..Enumerable.Range(40,20)
            .Select(id=>new DiscordChannel(id.ToString(),"300","Voice "+id,"After hours"))]};
        if(voiceControlsMode)state=state with{Participants=state.Participants.Select(person=>person.Id==state.Account?person:person with{Audio=new(true,false,50)}).ToArray()};
        if(audioMode)state=state with{Streams=state.Streams.Select(stream=>stream with{Audio=new(true,false,100)}).ToArray()};
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-voice-overflow.enabled")))state=state with{Participants=[..state.Participants,new("5","Jules",false,false,false)]};
        var countPath=Path.Combine(AppContext.BaseDirectory,"fixture-dock-people.txt");
        if(File.Exists(countPath) && int.TryParse(File.ReadAllText(countPath),out var count) && count is >=1 and <=100)
            state=state with{Participants=Enumerable.Range(1,count).Select(i=>i<=state.Participants.Length
                ?state.Participants[i-1]:new DiscordParticipant(i.ToString(),"Participant "+i,false,false,false)).ToArray()};
        if(voicePinMode)state=state with{ChannelName="A very long voice channel name for compact controller pin layout checks",Muted=true,Deafened=true,
            Sharing=true,OutgoingViewers=new("guild:100:10:1",["2"]),
            Streams=state.Streams.Select((stream,index)=>stream with{Watching=index==0}).ToArray()};
    }
    private WidgetWebSessionService? fixtureWeb;
    private WidgetWebSession? fixtureBackend;
    internal void UseSummaryMicrophoneFixture(WidgetWebSessionService web)
    {
        fixtureWeb = web;
        state = state with { ChannelId = null, ChannelName = "", VoiceConnection = "disconnected", Participants = [], Streams = [],
            Activities = state.Activities.Select(friend => friend with { CanWatch = false }).ToArray() };
    }
    // Navigation-only sentinel: deliberately never registered with the broker.
    // The account route can be entered/backed out without any page, network or login.
    public WebSessionReference? Reference=>fixtureWeb is null ? new("00000000000000000000000000000000") : fixtureBackend?.Reference;
    public async ValueTask<DiscordState> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (fixtureWeb is not null && fixtureBackend is null)
            fixtureBackend = await fixtureWeb.OpenAsync(new("test.voice", "Test voice", WebSessionSource.Remote("https://example.org/"))
            {
                PageAdapter = new() { Mode = WebSessionPageAdapterMode.SessionBackend,
                    ScriptAsset = "payload/fixture-summary-microphone.js", Origins = ["https://example.org"] }
            }, token);
        ApplyCallDockFixturePhase();
        if(speakingMode)state=state with{Participants=state.Participants.Select(person=>person.Id=="2"?person with{Speaking=!person.Speaking}:person).ToArray()};
        return state;
    }
    public ValueTask<WebSessionPermissionResult> RequestNotificationsAsync(CancellationToken token) =>
        ValueTask.FromResult(new WebSessionPermissionResult(WebSessionPermissionState.Unavailable));
    public ValueTask<WebSessionMicrophoneResult> RequestMicrophoneAsync(CancellationToken token)
    {token.ThrowIfCancellationRequested();ObserveMicrophoneRequest();return ValueTask.FromResult(new WebSessionMicrophoneResult(WebSessionMicrophoneState.Granted));}
    public ValueTask<JsonElement> InvokeAsync(string method,JsonObject? args,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var value=JsonSerializer.SerializeToElement(args);
        if(callsAuditPath is not null && method is "callStart" or "callAnswer" or "callDecline")
            return ValueTask.FromResult(InvokePrivateCall(method,value));
        if (messageAuditPath is not null && method.StartsWith("message", StringComparison.Ordinal)) return InvokeMessagesFixtureAsync(method, value, token);
        if(method=="connectionDiagnostics")
        {
            if(value.GetProperty("account").GetString()!=state.Account||value.GetProperty("channelId").GetString()!=state.ChannelId)
                throw new InvalidDataException("Synthetic connection owner changed.");
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(new{phase="connected",pingMilliseconds=42,averagePingMilliseconds=45,quality="fine"}));
        }
        if(voiceControlsMode&&method is "voiceMute" or "voiceVolume")
        {
            if(value.GetProperty("account").GetString()!=state.Account||value.GetProperty("channelId").GetString()!=state.ChannelId)
                throw new InvalidDataException("Synthetic participant owner changed.");
            var person=state.Participants.Single(person=>person.Id==value.GetProperty("userId").GetString()&&person.Id!=state.Account);
            var audio=method=="voiceMute"?person.Audio! with{Muted=value.GetProperty("value").GetBoolean()}:person.Audio! with{Volume=value.GetProperty("value").GetDouble()};
            state=state with{Participants=state.Participants.Select(item=>item.Id==person.Id?item with{Audio=audio}:item).ToArray()};
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(new{audio},DiscordWebSessionClient.Json));
        }
        if(voiceControlsMode&&method is "voiceSettings" or "voiceInputDevice" or "voiceOutputDevice")
        {
            if(value.GetProperty("account").GetString()!=state.Account)throw new InvalidDataException("Synthetic device account changed.");
            if(method=="voiceInputDevice")voiceSettings=voiceSettings with{InputDeviceId=value.GetProperty("value").GetString()};
            if(method=="voiceOutputDevice")voiceSettings=voiceSettings with{OutputDeviceId=value.GetProperty("value").GetString()};
            voiceSettings.Validate();return ValueTask.FromResult(JsonSerializer.SerializeToElement(voiceSettings,DiscordWebSessionClient.Json));
        }
        if(audioMode&&method is "watch" or "watchActivity")
        {
            var stream=state.Streams.Single(stream=>stream.Key==value.GetProperty("key").GetString());
            if(value.GetProperty("account").GetString()!=state.Account||value.GetProperty("channelId").GetString()!=state.ChannelId)
                throw new InvalidDataException("Synthetic watch owner changed.");
            var lease=value.GetProperty("lease").GetString()!;
            leases[lease]=stream.Key;
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(new{lease,videoView=value.GetProperty("videoView").GetString()}));
        }
        if(audioMode&&method is "streamMute" or "streamVolume")
        {
            var key=value.GetProperty("key").GetString();var user=value.GetProperty("userId").GetString();
            if(value.GetProperty("account").GetString()!=state.Account||value.GetProperty("channelId").GetString()!=state.ChannelId||
                !leases.TryGetValue(value.GetProperty("lease").GetString()!,out var watched)||watched!=key)
                throw new InvalidDataException("Synthetic audio owner changed.");
            var stream=state.Streams.Single(stream=>stream.Key==key&&stream.UserId==user&&stream.Audio is {Available:true});
            var audio=stream.Audio!;
            if(method=="streamMute")audio=audio with{Muted=value.GetProperty("value").GetBoolean()};
            else
            {
                var volume=value.GetProperty("value").GetDouble();
                if(!double.IsFinite(volume)||volume is <0 or >100)throw new InvalidDataException("Synthetic volume is invalid.");
                audio=audio with{Volume=volume};
            }
            state=state with{Streams=state.Streams.Select(item=>item.Key==key?item with{Audio=audio}:item).ToArray()};
            // Match the provider's observed-state acknowledgement. An empty
            // response exercises the uncertain-write error path, not success.
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(new{audio}));
        }
        if(audioMode&&method=="unwatch"&&value.TryGetProperty("lease",out var removed))leases.TryRemove(removed.GetString()!,out _);
        if(method=="mute")state=state with{Muted=value.GetProperty("value").GetBoolean()};
        if(method=="deafen")state=state with{Deafened=value.GetProperty("value").GetBoolean()};
        if(method=="leave")state=state with{ChannelId=null,Participants=[],Streams=[],VoiceConnection="disconnected",Sharing=false,OutgoingViewers=null,
            Calls=callsAuditPath is null?state.Calls:AvailableCalls(),
            Activities=state.Activities.Where(activity=>activity.CanJoinVoice).ToArray()};
        if(method=="leave")PrivateCallLeft();
        if(method is "join" or "joinActivity")
        {
            var channel=state.Channels.Single(c=>c.Id==value.GetProperty("target").GetString());
            state=state with{ChannelId=channel.Id,ChannelName=channel.Name,VoiceConnection="connected",Participants=[new("1","You",state.Muted,state.Deafened,false)],Streams=[],
                Activities=state.Activities.Select(row=>row with{CanJoinVoice=row.ChannelId is not null&&row.ChannelId!=channel.Id,CanWatch=false}).ToArray()};
        }
        return ValueTask.FromResult(JsonSerializer.SerializeToElement(new{}));
    }
    public ValueTask<IDiscordReceiver> OpenReceiverAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!audioMode)throw new NotSupportedException("Synthetic fixture has no media.");
        return ValueTask.FromResult<IDiscordReceiver>(new SyntheticAudioReceiver());
    }
    public async ValueTask DisposeAsync(){if(fixtureBackend is not null)await fixtureBackend.DisposeAsync();leases.Clear();callLifetime.Cancel();await callSchedule;callLifetime.Dispose();}
}

// A protocol-shaped receiver only. This session is never registered with the
// host, so no WebView, remote document, audio device or media stream is opened.
internal sealed class SyntheticAudioReceiver:IDiscordReceiver
{
    private readonly TaskCompletionSource<DiscordReceiverFailure> failure=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<DiscordReceiverFailure> Failure=>failure.Task;
    public WebSessionReference Reference{get;}=new(Guid.NewGuid().ToString("N"));
    public void Bind(string lease) { if(!Guid.TryParseExact(lease,"N",out _))throw new InvalidDataException("Invalid video lease."); }
    public ValueTask DisposeAsync(){failure.TrySetCanceled();return ValueTask.CompletedTask;}
}
