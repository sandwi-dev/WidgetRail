using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json;
using WidgetRail.Samples.DiscordWebView.Domain;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.DiscordWebView;

internal sealed class DiscordCommandException(string code) : InvalidOperationException("Discord could not confirm this command.")
{
    internal string Code { get; } = code;
}

internal interface IDiscordSession : IAsyncDisposable
{
    event Action<WebSessionReference>? Invalidated { add { } remove { } }
    bool MainViewVisible => true;
    event Action<WebSessionReference>? MainViewVisibilityChanged { add { } remove { } }
    WebSessionReference? Reference { get; }
    ValueTask<DiscordState> ReadAsync(CancellationToken token);
    ValueTask<JsonElement> InvokeAsync(string method,JsonObject? args,CancellationToken token);
    ValueTask<IDiscordReceiver> OpenReceiverAsync(CancellationToken token);
    ValueTask<WebSessionMicrophoneResult> RequestMicrophoneAsync(CancellationToken token);
    ValueTask<WebSessionPermissionResult> RequestNotificationsAsync(CancellationToken token);
}

internal interface IDiscordReceiver : IAsyncDisposable
{
    Task<DiscordReceiverFailure> Failure {get;}
    WebSessionReference Reference { get; }
    void Bind(string lease);
}

internal sealed class DiscordWebSessionClient(WidgetWebSessionService sessions) : IDiscordSession
{
    public event Action<WebSessionReference>? Invalidated;
    public event Action<WebSessionReference>? MainViewVisibilityChanged;
    private volatile bool mainViewVisible=true;
    public bool MainViewVisible=>mainViewVisible;
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim connectionGate=new(1,1);
    private readonly SemaphoreSlim readGate=new(1,1);
    private readonly CancellationTokenSource lifetime=new();
    private readonly string owner=Guid.NewGuid().ToString("N");
    private WidgetWebSession? session;
    private Task? drain;
    private string? channelVersion;
    private string? channelAccount;
    private DiscordChannel[] channels=[];
    private bool disposed;
    public WebSessionReference? Reference => session?.Reference;

    public async ValueTask<DiscordState> ReadAsync(CancellationToken token)
    {
        await readGate.WaitAsync(token);
        try
        {
        var current=await EnsureAsync(token);
        var response=await current.RequestJsonAsync("snapshot",new JsonObject { ["owner"] = owner },token);
        var context=response.GetProperty("context");
        var version=context.GetProperty("channelVersion").GetString();
        var count=context.GetProperty("channelCount").GetInt32();
        if(count is <0 or >1000)throw new InvalidDataException("Invalid channel count.");
        if(!Guid.TryParseExact(version,"N",out _))throw new InvalidDataException("Invalid channel catalog version.");
        var state=context.Deserialize(DiscordWireJson.Default.DiscordState)??throw new InvalidDataException("Missing Discord snapshot.");
        var participants=new List<DiscordParticipant>();var streams=new List<DiscordStream>();var activities=new List<DiscordFriendActivity>();
        foreach(var item in response.GetProperty("items").EnumerateArray())
        {
            switch(item.GetProperty("kind").GetString())
            {
                case "participant" when participants.Count<100:participants.Add(item.GetProperty("value").Deserialize(DiscordWireJson.Default.DiscordParticipant)??throw new InvalidDataException("Invalid participant."));break;
                case "stream" when streams.Count<50:streams.Add(item.GetProperty("value").Deserialize(DiscordWireJson.Default.DiscordStream)??throw new InvalidDataException("Invalid stream."));break;
                case "activity" when activities.Count<50:activities.Add(item.GetProperty("value").Deserialize(DiscordWireJson.Default.DiscordFriendActivity)??throw new InvalidDataException("Invalid activity."));break;
                default:throw new InvalidDataException("Invalid status item.");
            }
        }
        state=state with{Channels=[],Participants=participants.ToArray(),Streams=streams.ToArray(),Activities=activities.ToArray()};state.Validate();
        if(participants.Select(participant=>participant.Id).Distinct(StringComparer.Ordinal).Count()!=participants.Count)
            throw new InvalidDataException("Duplicate participant identity.");
        var nextChannels=channels;
        if(version!=channelVersion || channelAccount!=state.Account)
        {
            if(count==0)nextChannels=[];
            else
            {
                var catalog=await current.RequestJsonAsync("channels",new JsonObject { ["owner"] = owner, ["account"] = state.Account, ["channelVersion"] = version },token);
                var catalogContext=catalog.GetProperty("context");
                if(catalogContext.GetProperty("channelVersion").GetString()!=version || catalogContext.GetProperty("account").GetString()!=state.Account)
                    throw new InvalidDataException("Discord account or channel catalog changed during loading.");
                nextChannels=catalog.GetProperty("items").Deserialize(DiscordWireJson.Default.DiscordChannelArray)??throw new InvalidDataException("Missing channels.");
            }
        }
        if(nextChannels.Length!=count)throw new InvalidDataException("Discord channel count changed without its contents.");
        var complete=state with{Channels=nextChannels};complete.Validate();token.ThrowIfCancellationRequested();
        channels=nextChannels;channelVersion=version;channelAccount=state.Account;
        return complete;
        }
        finally{readGate.Release();}
    }

    public ValueTask<WebSessionPermissionResult> RequestNotificationsAsync(CancellationToken token) =>
        (session ?? throw new InvalidOperationException("Discord is not connected.")).RequestPermissionAsync(WebSessionPermissionKind.Notifications, token);

    public async ValueTask<WebSessionMicrophoneResult> RequestMicrophoneAsync(CancellationToken token)
    {
        var current = session ?? throw new InvalidOperationException("Discord is not connected.");
        var result = await current.RequestPermissionAsync(WebSessionPermissionKind.Microphone, token);
        return new((WebSessionMicrophoneState)result.State, result.Remembered);
    }

    public async ValueTask<JsonElement> InvokeAsync(string method,JsonObject? args,CancellationToken token)
    {
        // Commands never reopen/replay on transport failure. A later read can recover the connection.
        var current=session??throw new InvalidOperationException("Discord is not connected.");
        var response=await current.RequestJsonAsync("command",new JsonObject { ["owner"] = owner, ["method"] = method, ["args"] = args },token);
        if(method is "messageConversations" or "messageHistory" or "messageChanges" or "messageRecover" && response.TryGetProperty("context",out var batch) &&
            batch.TryGetProperty("ok",out var batchOk) && batchOk.ValueKind==JsonValueKind.True)
            return JsonSerializer.SerializeToElement(new DiscordBatch(batch.GetProperty("value"),response.GetProperty("items")),DiscordWireJson.Default.DiscordBatch);
        if(!response.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True)
        {
            var exception=new DiscordCommandException(response.TryGetProperty("code",out var failure) &&
                failure.ValueKind==JsonValueKind.String && failure.GetString() is {Length:>0 and <=80} code &&
                code.All(c=>char.IsAsciiLetterLower(c)||c=='_') ? code : "provider_error");
            DiscordReadDiagnostics.Log.RecordFailure(method,exception.Code);
            throw exception;
        }
        return response.GetProperty("value").Clone();
    }

    private async Task<WidgetWebSession> EnsureAsync(CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await connectionGate.WaitAsync(linked.Token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(session is { } previous && previous.Completion.IsCompleted)
            {session=null;await previous.DisposeAsync();channelVersion=null;channelAccount=null;channels=[];}
            if(session is not null)return session;
            var opened=await sessions.OpenAsync(new("discord.backend","Discord",WebSessionSource.Remote("https://discord.com/app"))
            {
                NativeCapture=true,
                NativeNotificationIntents=true,
                Browser=new(){Storage=BrowserStorage.Persistent,ProfileKey="discord",Background=BrowserBackgroundMode.KeepAlive,
                    Chrome=BrowserChrome.OnDemand,Popups=BrowserPopupMode.SystemBrowser,ExternalLinks=BrowserExternalLinkMode.OtherOriginsInWindows},
                PageAdapter=new(){ScriptAsset="payload/web/backend.js",Origins=["https://discord.com"],Mode=WebSessionPageAdapterMode.SessionBackend}
            },linked.Token);
            if(linked.IsCancellationRequested){await opened.DisposeAsync();linked.Token.ThrowIfCancellationRequested();}
            mainViewVisible=true;
            session=opened;drain=DrainAsync(opened,lifetime.Token);return opened;
        }
        finally{connectionGate.Release();}
    }

    public async ValueTask<IDiscordReceiver> OpenReceiverAsync(CancellationToken token)
    {
        var parent=session??throw new InvalidOperationException("Discord is not connected.");
        var receiver=await sessions.OpenAsync(new("discord.receiver."+Guid.NewGuid().ToString("N"),"Discord shared screen",WebSessionSource.BackendVideo(parent.Reference)),token);
        return new DiscordReceiver(receiver);
    }

    private async Task DrainAsync(WidgetWebSession current,CancellationToken token)
    {
        try { await foreach(var message in current.ReadMessagesAsync(token))
        {
            if(disposed || !ReferenceEquals(session,current) || message.ValueKind!=JsonValueKind.Object ||
                !message.TryGetProperty("kind",out var kind) || kind.ValueKind!=JsonValueKind.String)continue;
            if(kind.GetString()=="backend-invalidated")
                Invalidated?.Invoke(current.Reference);
            else if(kind.GetString()=="main-view-visibility" && message.TryGetProperty("visible",out var visible) &&
                visible.ValueKind is JsonValueKind.True or JsonValueKind.False && mainViewVisible!=visible.GetBoolean())
            {
                mainViewVisible=visible.GetBoolean();
                MainViewVisibilityChanged?.Invoke(current.Reference);
            }
        } }
        catch(Exception) { /* Requests and Completion expose the connection failure to its owner. */ }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();
        await connectionGate.WaitAsync();
        try{if(session is { } current){session=null;await current.DisposeAsync();}if(drain is not null)await drain;}
        finally{connectionGate.Release();lifetime.Dispose();}
    }
    private sealed class DiscordReceiver : IDiscordReceiver
    {
        private readonly WidgetWebSession session;
        private readonly DiscordReceiverHealth health = new();
        private readonly Task completion;
        private int disposed;
        internal DiscordReceiver(WidgetWebSession session)
        {
            this.session=session;
            completion=ObserveCompletionAsync();
        }
        public WebSessionReference Reference => session.Reference;
        public Task<DiscordReceiverFailure> Failure => health.Failure;
        public void Bind(string lease) => health.Bind(lease);
        private async Task ObserveCompletionAsync()
        {
            try { await session.Completion; }
            catch(Exception error) when(error is not OutOfMemoryException) { }
            finally { health.SessionEnded(); }
        }
        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            health.Retire();
            try { await session.DisposeAsync(); }
            finally { await completion; }
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(DiscordBatch))]
[JsonSerializable(typeof(DiscordChannel[]))]
[JsonSerializable(typeof(DiscordFriendActivity))]
[JsonSerializable(typeof(DiscordParticipant))]
[JsonSerializable(typeof(DiscordState))]
[JsonSerializable(typeof(DiscordStream))]
[JsonSerializable(typeof(DiscordStreamAudio))]
[JsonSerializable(typeof(DiscordVoiceSettings))]
internal sealed partial class DiscordWireJson : JsonSerializerContext;

internal sealed record DiscordBatch(JsonElement Context, JsonElement Items);
internal sealed record CallTarget(string sessionId, string account, string invitationId);
internal sealed record DeviceTarget(string id, string? selected, string[] devices);

// Action hashes and summary contracts use the original case-sensitive property names.
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(CallTarget))]
[JsonSerializable(typeof(DeviceTarget))]
[JsonSerializable(typeof(WidgetRail.Samples.Integrations.DiscordActivitySummary))]
[JsonSerializable(typeof(DiscordWebViewWidget.ShareCadenceSample))]
internal sealed partial class DiscordLocalJson : JsonSerializerContext;
