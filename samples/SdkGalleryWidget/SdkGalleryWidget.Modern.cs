using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SdkGalleryWidget;

public sealed partial class SdkGalleryWidget
{
    private sealed record DemoState
    {
        public string Text { get; init; } = "";
        public bool SecretReceived { get; init; }
        public bool Expanded { get; init; }
        public double Level { get; init; } = 50;
        public int Messages { get; init; }
        public ScrollRevealRequest? Reveal { get; init; }
        public string Surface { get; init; } = "none";
        public bool ActivateBrowser { get; init; } = true;
        public bool WebAppWorkProfile { get; init; }
        public bool WebAppKeepAlive { get; init; }
        public bool ModalOpen { get; init; }
        public bool Loop { get; init; }
        public string MediaUrl { get; init; } = "";
        public long MediaRevision { get; init; } = 1;
        public ProviderDocumentReference? Document { get; init; }
        public CaptureAttachment? Capture { get; init; }
        public CaptureCapabilities? CaptureCapabilities { get; init; }
        public CaptureAudioMode CaptureAudio { get; init; } = CaptureAudioMode.None;
        public string Status { get; init; } = "Choose a demo. Nothing opens or records automatically.";
    }
    private readonly WidgetModel<DemoState> _demo;

    private void SetLevel(double value) => _demo.Update(s => s with { Level = value });
    private void SetMessage(string value) => _demo.Update(s => s with { Text = value });
    private void ReceiveSecret(string value) => _demo.Update(s => s with { SecretReceived = value.Length != 0 });
    private void SetBrowserInteraction(bool value) => _demo.Update(s => s with { ActivateBrowser = value });
    private void SetWorkProfile(bool value) => _demo.Update(s => s with { WebAppWorkProfile = value });
    private void SetKeepAlive(bool value) => _demo.Update(s => s with { WebAppKeepAlive = value });
    private void SetLoop(bool value) => _demo.Update(s => s with { Loop = value, MediaRevision = s.MediaRevision + 1 });
    private void ResetMedia() => _demo.Update(s => s with { MediaUrl = "", MediaRevision = s.MediaRevision + 1 });
    private void OpenPreview() => _demo.Update(s => s with { ModalOpen = true });
    private void AppendMessage() => _demo.Update(s => s with
    {
        Messages = s.Messages + 1,
        Reveal = CreateFocusRequest().Reveal("gallery.page-scroll", "gallery.message." + (s.Messages + 1))
    });

    private void StartTask() => Operations.RunSingleFlight("gallery.busy", async context =>
        await Task.Delay(2000, context.CancellationToken));

    private StackElement ModernControls() => UI.Stack("gallery.modern-controls",
        UI.SettingsField("gallery.field", "Level", UI.Slider(_demo.Value.Level, 0, 100, 5,
            SetLevel, "gallery.level.direct", "Level: adjust on focus"),
            "Adjust on focus, or use the second slider to enter with A and leave with B."),
        UI.Slider(_demo.Value.Level, 0, 100, 5, SetLevel, "gallery.level.explicit", "Level: press A to adjust")
            .RequireControllerActivation(),
        UI.Drawing(new(300, 24, [
            new("track", DrawingShape.Rectangle, DrawingPaint.Muted, Opacity: .38, X: 10, Y: 10, Width: 280, Height: 4, Radius: 2),
            new("mark", DrawingShape.Path, Stroke: DrawingPaint.Text, StrokeWidth: 2,
                Commands: [new(DrawingVerb.Move, 220, 2), new(DrawingVerb.Line, 220, 22)]),
            new("level", DrawingShape.Ellipse, DrawingPaint.Foreground, X: 2 + _demo.Value.Level * 2.8, Y: 4, Width: 16, Height: 16)
        ]), "gallery.drawing").Classes("gallery-drawing"),
        UI.Text("The dot follows Level. The vertical line marks 75%. The sliders provide the accessible value and controls.", "gallery.drawing.help"),
        UI.Row("gallery.busy.row",
            UI.Button("Run two-second task", StartTask, "gallery.busy").Busy(Operations.IsBusy("gallery.busy")),
            UI.Button("Unavailable action", "gallery.unavailable", "gallery.disabled").Disabled()),
        UI.Text("Busy controls keep their focus while preventing duplicate activation. Disabled controls are unavailable.", "gallery.busy.help"),
        UI.SectionHeader("Line graphs", "gallery.graph.header", description: "Informational charts have no controller focus stop. Null samples leave a gap."),
        UI.LineGraph("Example load history", new LineGraphDefinition(
            [new(-60, 20), new(-50, 35), new(-40, 30), new(-30, null), new(-20, 55), new(-10, 85), new(0, 65)],
            -60, 0, 0, 100, "%"), "gallery.graph"),
        UI.Text("This is illustrative data. Authors publish up to 120 ordered samples, units, and axis bounds; the host draws the graph using the active theme.", "gallery.graph.help"));

    private StackElement TextPage()
    {
        var state = _demo.Value;
        var content = new List<WidgetElement>
        {
            UI.SectionHeader("Text and input", "gallery.text.header", description: "Native text, controller keyboard, inline links, and scroll reveal."),
            UI.SettingsField("gallery.text.field", "Example message",
                UI.TextEntry(state.Text, "Type a message", SetMessage, "gallery.text.entry", 240),
                "Select to open the shared keyboard. Ordinary keyboard input and paste also work."),
            UI.Text(state.Text.Length == 0 ? "No message entered." : state.Text, "gallery.text.echo"),
            UI.SensitiveTextEntry("Enter a dummy secret", ReceiveSecret, "gallery.secret", 120),
            UI.Text(state.SecretReceived ? "Dummy secret received and immediately discarded." : "Use dummy text only. This demo never stores or echoes the secret.", "gallery.secret.status"),
            UI.RichText("gallery.rich",
                UI.Text("Rich text keeps ", "gallery.rich.before"),
                UI.InlineLink("a web link", "gallery.rich.link", WebRequest("https://example.com"), "Open example.com"),
                UI.Text(" and a compact reference ", "gallery.rich.middle"),
                UI.InlineLink("[1]", "gallery.rich.citation", WebRequest("https://example.com"), "Reference 1: example.com").Classes("gallery-inline-citation"),
                UI.Text(" inside the same wrapping paragraph. Links are reachable with the controller.", "gallery.rich.after")),
            UI.DisclosureHeader("gallery.details", state.Expanded ? "Hide details" : "Show details", state.Expanded,
                "gallery.details.body", "gallery.details.expand", "gallery.details.collapse"),
        };
        if (state.Expanded)
            content.Add(UI.Card("gallery.details.body", CardVariant.Subtle,
                UI.Text("This expansion is ordinary widget state and composition, not HTML or another browser.", "gallery.details.copy")));
        content.Add(UI.Button("Append message and reveal it", AppendMessage, "gallery.message"));
        for (var i = Math.Max(1, state.Messages - 5); i <= state.Messages; i++)
            content.Add(UI.Text($"Message {i}: the shared scroll container reveals this new item once, without moving focus away from the button.", "gallery.message." + i));
        content.Add(UI.Text("The remaining text has no focusable controls. Keep using the D-pad or left stick at the focus boundary to scroll to the end of this container.\n\n" +
            string.Join("\n\n", Enumerable.Repeat("Native text follows the active theme, text scale, and available width. Containers need no artificial focus target to make this content reachable.", 5)), "gallery.text.scroll-tail"));
        return UI.Stack("gallery.text", content.ToArray()).Classes("gallery-page");
    }

    private StackElement SurfacesPage()
    {
        var state = _demo.Value;
        var content = new List<WidgetElement>
        {
            UI.SectionHeader("Web and media", "gallery.surfaces.header", description: "One live demo at a time. Playback never starts automatically."),
            UI.Select("Demo",
                [("none", "Choose a demo"), ("browser", "Browser"), ("webapp", "Persistent webapp"),
                 ("player", "Native media player"), ("document", "Provider document"), ("capture", "Capture preview")],
                state.Surface, SetSurface, "gallery.surfaces.choose", "Choose a web or media demo"),
            UI.Text(state.Status, "gallery.surfaces.status"),
        };
        switch (state.Surface)
        {
            case "browser":
                content.Add(UI.Switch("Press A to interact", state.ActivateBrowser, SetBrowserInteraction, "gallery.browser.mode"));
                content.Add(UI.Text("On: A enters and B leaves interaction. Off: focus starts interaction and B follows the normal host back behavior. Y opens URL/Google search; LS opens the toolbar.", "gallery.browser.help"));
                content.Add(UI.WebBrowser(new("gallery.browser", 1, WebBrowserDocument.StartPage, "Gallery browser"),
                    state.ActivateBrowser ? BrowserInteractionMode.ActivateToInteract : BrowserInteractionMode.InteractOnFocus, "gallery.browser").Classes("gallery-live-surface"));
                break;
            case "webapp":
                content.Add(UI.Switch("Use separate work profile", state.WebAppWorkProfile, SetWorkProfile, "gallery.webapp.account"));
                content.Add(UI.Switch("Keep session when Gallery is hidden", state.WebAppKeepAlive, SetKeepAlive, "gallery.webapp.background"));
                content.Add(UI.Text("Persistent website data is isolated by widget and profile. LS opens controls, permissions and clear-data; Menu opens page actions. Switching profiles reloads the page. Leaving this demo removes its declaration and closes the session.", "gallery.webapp.help"));
                content.Add(UI.WebBrowser(new("gallery.webapp", 1, "https://example.com", "Gallery webapp")
                {
                    Options = WebBrowserOptions.WebApp with
                    {
                        ProfileKey = state.WebAppWorkProfile ? "gallery.work" : "gallery.personal",
                        Background = state.WebAppKeepAlive ? BrowserBackgroundMode.KeepAlive : BrowserBackgroundMode.Automatic,
                    },
                }, BrowserInteractionMode.InteractOnFocus, "gallery.webapp").Classes("gallery-live-surface"));
                break;
            case "player":
                content.Add(UI.Text("The bundled clip works offline. Optionally enter a direct HTTP(S) media URL; a web page or YouTube URL is not a media file.", "gallery.player.help"));
                content.Add((UI.TextEntry(state.MediaUrl, "Optional direct media URL", SetMediaUrl, "gallery.media.url", 2048) with { InputKind = TextEntryInputKind.Url }));
                content.Add(UI.Button("Use bundled clip", ResetMedia, "gallery.media.reset"));
                content.Add(UI.Switch("Loop playback", state.Loop, SetLoop, "gallery.media.loop"));
                content.Add(UI.Button("Open player in modal", OpenPreview, "gallery.media.modal.open"));
                if (!state.ModalOpen) content.Add(UI.MediaPlayer(state.MediaUrl.Length == 0 ? MediaPlayerSource.PackageAsset("payload/media/sample.mp4") : MediaPlayerSource.WebUrl(state.MediaUrl),
                    "gallery.player", "Gallery native media player", new(Loop: state.Loop), state.MediaRevision).Classes("gallery-live-surface"));
                break;
            case "document":
                content.Add(UI.Text("Requires the optional presentation.documents.v1 permission. The host sanitizes HTML and blocks scripts, forms, and background network access.", "gallery.document.help"));
                content.Add(UI.Button("Create sample document", CreateDocument, "gallery.document.create").Busy(Operations.IsBusy("gallery.service")));
                if (state.Document is { } document)
                    content.Add(UI.ProviderContent(document, BrowserInteractionMode.ActivateToInteract, "gallery.document", "Sample provider document").Classes("gallery-live-surface"));
                break;
            case "capture":
                content.Add(UI.Text("Requires the optional capture permission. The host explains and confirms capture before hiding the overlay. Reopen it to review the result. Nothing is uploaded.", "gallery.capture.help"));
                content.Add(UI.Row("gallery.capture.permissions",
                    UI.Button("Check access", CheckPermission, "gallery.permission.check").Busy(Operations.IsBusy("gallery.service")),
                    UI.Button("Request access", RequestPermission, "gallery.permission.request").Busy(Operations.IsBusy("gallery.service"))));
                content.Add(UI.Text(_demo.Value.Status, "gallery.capture.status"));
                content.Add(UI.Button("Inspect capture options", CaptureCapabilities, "gallery.capture.capabilities").Busy(Operations.IsBusy("gallery.service")));
                if (state.CaptureCapabilities is { AudioModes.Count: > 0 } available)
                    content.Add(UI.SettingsField("gallery.capture.audio.row", "Recording audio",
                        UI.Select("Recording audio", available.AudioModes.Select(mode =>
                            (mode.ToString(), mode == CaptureAudioMode.None ? "No audio" : "Application audio")).ToArray(),
                            state.CaptureAudio.ToString(), SetCaptureAudio, "gallery.capture.audio").Busy(Operations.IsBusy("gallery.service")),
                        "Only host-advertised modes are offered. This demo records five seconds at 720p/15 fps."));
                content.Add(UI.Row("gallery.capture.actions",
                    UI.Button("Take screenshot", CaptureImage, "gallery.capture.image").Busy(Operations.IsBusy("gallery.service")),
                    UI.Button("Record five seconds", CaptureVideo, "gallery.capture.video").Busy(Operations.IsBusy("gallery.service"))));
                if (state.Capture is { } capture)
                {
                    content.Add(capture.ContentType == "video/mp4"
                        ? UI.MediaPlayer(MediaPlayerSource.FromCapture(capture), "gallery.capture.player", "Recorded clip").Classes("gallery-live-surface")
                        : UI.CapturedMedia(capture, "gallery.capture.image-preview", "Captured screenshot").Classes("gallery-live-surface"));
                    content.Add(UI.Button("Discard capture", DiscardCapture, "gallery.capture.discard").Busy(Operations.IsBusy("gallery.service")));
                }
                break;
        }
        return UI.Stack("gallery.surfaces", content.ToArray()).Classes("gallery-page");
    }

    private static WidgetIntentRequest WebRequest(string url, WidgetIntentRouting routing = WidgetIntentRouting.WidgetPreferred) =>
        WidgetIntentRequest.Create(WidgetIntentContracts.Web, WidgetIntentPayload.Web(url), routing,
            WidgetIntentPresentation.PreferExistingSurface) with { ReportsResult = true };

    private StackElement IntentExamples() => UI.Stack("gallery.intents",
        UI.SectionHeader("Intents and pins", "gallery.intents.header", description: "Launch another widget through declared contracts; prefer its existing pinned surface."),
        UI.Button("Browse catalogue", "unused", "gallery.intent.marketplace").OpenIntent(WidgetIntentContracts.Marketplace,
            JsonSerializer.SerializeToElement(new { }),WidgetIntentPresentation.OpenWidget).WithIntentFeedback(),
        UI.Row("gallery.intents.actions",
            UI.Button("Open example.com", "unused", "gallery.intent.web").OpenIntent(WidgetIntentContracts.Web,
                WidgetIntentPayload.Web("https://example.com")).WithIntentFeedback(),
            UI.Button("Open in Windows browser", "unused", "gallery.intent.windows").OpenIntent(WidgetIntentContracts.Web,
                WidgetIntentPayload.Web("https://example.com"), WidgetIntentRouting.Windows).WithIntentFeedback()),
        UI.Button("Open sample YouTube video", "unused", "gallery.intent.video").OpenIntent(WidgetIntentContracts.Video,
            WidgetIntentPayload.Video("youtube", "aqz-KE-bpKQ", 0)).WithIntentFeedback(),
        UI.Button("Search YouTube for controller tutorials", "unused", "gallery.intent.search").OpenIntent(WidgetIntentContracts.VideoSearch,
            WidgetIntentPayload.VideoSearch("youtube", "controller tutorials"))
            .WithIntentFeedback(WebRequest("https://www.youtube.com/results?search_query=controller%20tutorials")),
        UI.Text(_demo.Value.Status, "gallery.intent.status"),
        UI.Row("gallery.pin.actions",
            UI.Button("Pin summary", "gallery.pin.open.summary", "gallery.pin.open.summary"),
            UI.Button("Pin level controls", "gallery.pin.open.level", "gallery.pin.open.level"),
            UI.Button("Pin passive readout", "gallery.pin.open.readout", "gallery.pin.open.readout")),
        DemoCloseControl(_summaryPin,"gallery.pin.close.summary"),
        DemoCloseControl(_levelPin,"gallery.pin.close.level"),
        DemoCloseControl(_readoutPin,"gallery.pin.close.readout"),
        UI.Text("Open a layout directly, or use the tray menu to manage its placement. Pin controls share the main view’s state.", "gallery.pin.help"));

    private static string CloseDemoPinAction(WidgetPinCloseRequest target)=>"gallery.pin.close."+target.LayoutId+"."+target.SelectionId;
    private static string ManageDemoPinAction(WidgetPinCloseRequest target)=>"gallery.pin.manage."+target.LayoutId+"."+target.SelectionId;
    private static WidgetElement DemoCloseControl(PinnedLayoutHandle pin,string id)=>pin.Selection is { } target
        ?UI.Row(id+".controls",UI.Button("Unpin "+pin.Name,CloseDemoPinAction(target),id),
            UI.Button("Manage "+pin.Name,ManageDemoPinAction(target),id+".manage")):UI.Spacer(id);
    private async ValueTask RequestDemoManageAsync(WidgetPinCloseRequest target,CancellationToken token)
    {
        try{await HostServices.Pinning.RequestManageAsync(target,token);}
        catch(Exception error) when(error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        {_demo.Update(state=>state with{Status="Pin management requires a supporting WidgetRail host."});}
    }
    private async ValueTask RequestDemoCloseAsync(WidgetPinCloseRequest target,CancellationToken token)
    {
        try{await HostServices.Pinning.RequestCloseAsync(target,token);}
        catch(Exception error) when(error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        {_demo.Update(state=>state with{Status="This host could not close the pin."});}
    }

    private async ValueTask RequestDemoPinAsync(string layoutId,CancellationToken token)
    {
        try { await HostServices.Pinning.RequestOpenAsync(layoutId,token); }
        catch(WidgetCapabilityException) { _demo.Update(state=>state with{Status="This host could not accept the pin request."}); }
        catch(WidgetCapabilityUnavailableException) { _demo.Update(state=>state with{Status="Pin requests require a supporting WidgetRail host."}); }
    }

    private WidgetView ApplyDemoModal(WidgetView view)
    {
        var state = _demo.Value;
        if (!state.ModalOpen) return view;
        return view.WithModal(new("gallery.media.modal", "Native media preview", InitialFocusId: "gallery.media.modal.close", DismissActionId: "gallery.media.modal.close", Content:
            UI.MediaPlayer(state.MediaUrl.Length == 0 ? MediaPlayerSource.PackageAsset("payload/media/sample.mp4") : MediaPlayerSource.WebUrl(state.MediaUrl),
                "gallery.media.modal.player", "Modal media player", new(Loop: state.Loop), state.MediaRevision).Classes("gallery-live-surface")));
    }

    private WidgetElement SummaryBody()
    {
        var body = UI.Stack("gallery.pin.summary",
            UI.Text("SDK Gallery", "gallery.pin.title"),
            UI.Text($"Level: {_demo.Value.Level:0}%", "gallery.pin.value"),
            UI.Button("Show feedback", "gallery.summary.feedback", "gallery.pin.feedback"));
        return _summaryFeedback.Current is { } notice
            ? body with { Children = [.. body.Children, notice] } : body;
    }

    private IReadOnlyList<PinnedPresentationLayout> PinExamples() =>
    [
        _readoutPin.Present(UI.Stack("gallery.pin.readout",UI.Text("Passive readout","gallery.pin.readout.title"),
            UI.Text($"Level: {_demo.Value.Level:0}%","gallery.pin.readout.value"))) with {IndependentSelection=true},
        _summaryPin.Present(SummaryBody()) with {IndependentSelection=true},
        _levelPin.Present(UI.Stack("gallery.pin.controls",UI.Text("Shared level","gallery.pin.label"),
            UI.Slider(_demo.Value.Level,0,100,5,SetLevel,"gallery.pin.slider","Shared level"))) with {IndependentSelection=true},
    ];

    public override ValueTask<bool> OnIntentCompletedAsync(WidgetIntentFeedback feedback, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _demo.Update(s => s with { Status = $"Intent result: {feedback.Status}." });
        return ValueTask.FromResult(feedback.Request.Fallback is not null && feedback.Status is WidgetIntentStatus.Unavailable or WidgetIntentStatus.Rejected);
    }


    private void SetSurface(string mode) => _demo.Update(s => s with { Surface = mode });

    private void SetMediaUrl(string value)
    {
        var url = value.Trim();
        _demo.Update(s => url.Length == 0 || WebBrowserDocument.IsWebUrl(url)
            ? s with { MediaUrl = url, MediaRevision = s.MediaRevision + 1 }
            : s with { Status = "Use a direct HTTP(S) media URL." });
    }

    private void SetCaptureAudio(string value)
    {
        if (Enum.TryParse<CaptureAudioMode>(value, out var mode) &&
            _demo.Value.CaptureCapabilities?.AudioModes.Contains(mode) == true)
            _demo.Update(s => s with { CaptureAudio = mode });
    }

    private void ConfigureNotifications() => RunService(async token => { await HostServices.Notifications.ConfigureAsync("examples", token); });

    private void ShowNotification() => RunService(async token => { await HostServices.Notifications.ShowAsync(DemoNotification(), token); });

    private void UpdateNotification() => RunService(async token => { await HostServices.Notifications.UpdateAsync(DemoNotification() with { Body = "Content changed without extending the banner lifetime." }, token); });

    private void DismissNotification() => RunService(async token => { await HostServices.Notifications.DismissAsync("gallery-example", token); });

    private void CreateDocument() => RunService(CreateDocumentAsync);

    private void CheckPermission() => RunService(async token =>
    {
        var states = await HostServices.Permissions.CheckAsync([WidgetCaptureCapabilities.Permission], token);
        _demo.Update(s => s with { Status = "Capture access: " + states.Single().State + ". Checking never opens a dialog." });
    });

    private void RequestPermission() => RunService(async token =>
    {
        var outcome = await HostServices.Permissions.RequestAsync([WidgetCaptureCapabilities.Permission], token);
        _demo.Update(s => s with { Status = "Permission request: " + outcome + ". This does not start a capture." });
    });

    private void CaptureImage() => RunService(token => CaptureAsync(WindowCaptureKind.Screenshot, token));

    private void CaptureCapabilities() => RunService(async token =>
    {
        var capabilities = await ReadCaptureCapabilitiesAsync(token);
        _demo.Update(s => s with { Status = capabilities.Available ? $"{capabilities.RecordingProfiles.Count} video profiles available. Capture validates the chosen settings before starting." : "Capture is unavailable on this PC." });
    });

    private void CaptureVideo() => RunService(token => CaptureAsync(WindowCaptureKind.Video, token));

    private void DiscardCapture() => RunService(DiscardCaptureAsync);

    private bool TryDemoAction(WidgetActionEvent action)
    {
        switch (action.ActionId)
        {
            case "gallery.details.expand": _demo.Update(s => s with { Expanded = true }); break;
            case "gallery.details.collapse": _demo.Update(s => s with { Expanded = false }); break;
            case "gallery.media.modal.close": _demo.Update(s => s with { ModalOpen = false }); break;
            default: return false;
        }
        return true;
    }

    private static WidgetNotification DemoNotification() => new("gallery-example", "SDK Gallery")
    {
        CategoryId = "examples", Body = "A quiet, host-rendered banner.", Visibility = WidgetNotificationVisibility.Always,
        Retention = WidgetNotificationRetention.BannerOnly, Interaction = WidgetNotificationInteraction.Informational,
    };

    private void RunService(Func<CancellationToken, Task> work)
    {
        if (Operations.IsBusy("gallery.service")) return;
        Operations.RunLatest("gallery.service", async context =>
        {
            _demo.Update(s => s with { Status = "Waiting for the host..." });
            try { await work(context.CancellationToken); }
            catch (WidgetCapabilityException error) { _demo.Update(s => s with { Status = $"Host service unavailable ({error.ErrorCode}). Check the gallery permissions in Settings." }); }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            catch (Exception) { _demo.Update(s => s with { Status = "The demo could not complete. Try again." }); }
            finally { Invalidate(); }
        }, WidgetOperationLifetime.Widget);
    }

    private async Task CreateDocumentAsync(CancellationToken token)
    {
        if (_demo.Value.Document is { } prior)
        { _demo.Update(s => s with { Document = null }); await HostServices.Documents.DiscardAsync(prior, token); }
        var document = await HostServices.Documents.CreateAsync(["<h2>Provider document</h2><p>This is <strong>HTML</strong> with native host placement.</p><ul><li>Bounded, sanitized content</li><li>No browser toolbar</li></ul><p><a href='https://example.com'>Open an example page</a></p>"], token);
        _demo.Update(s => s with { Document = document, Status = "Document ready. Focus it, then press A to interact." });
    }

    private async Task DiscardCaptureAsync(CancellationToken token)
    {
        if (_demo.Value.Capture is not { } capture) return;
        await HostServices.Capture.DiscardAsync(capture, token);
        _demo.Update(s => s with { Capture = null, Status = "Capture discarded." });
    }

    private async Task CaptureAsync(WindowCaptureKind kind, CancellationToken token)
    {
        var capabilities = await ReadCaptureCapabilitiesAsync(token);
        var video = new RecordingOptions(Audio: _demo.Value.CaptureAudio);
        var hardware = video with { Encoder = CaptureEncoderMode.Hardware };
        if (capabilities.RecordingProfiles.Any(profile => profile.Supports(hardware))) video = hardware;
        var request = new CaptureSessionRequest { Screenshot = kind == WindowCaptureKind.Screenshot ? new() : null,
            Recording = kind == WindowCaptureKind.Video ? video : null, Preparation = new(5) };
        var validation = await HostServices.Capture.ValidateAsync(request, token);
        if (!validation.Supported)
        { _demo.Update(s => s with { Status = $"Capture settings unavailable ({validation.ErrorCode}). Your existing preview was kept." }); return; }
        await DiscardCaptureAsync(token);
        WindowCaptureTicket? ticket = null;
        var complete = false;
        try
        {
            ticket = await HostServices.Capture.StartAsync(request, token);
            while (true)
            {
                await Task.Delay(300, token);
                var status = await HostServices.Capture.GetStatusAsync(ticket, token);
                if (status.Phase == WindowCapturePhase.Ready)
                { complete = true; _demo.Update(s => s with { Capture = status.Attachment, Status = "Capture ready. This preview stays on your PC." }); return; }
                if (status.Phase is WindowCapturePhase.Failed or WindowCapturePhase.Cancelled)
                { _demo.Update(s => s with { Status = $"Capture {status.Phase.ToString().ToLowerInvariant()}. Try again when ready." }); return; }
            }
        }
        finally
        {
            if (!complete && ticket is not null)
                try { await HostServices.Capture.CancelAsync(ticket, WidgetLifetimeToken); }
                catch (Exception error) when (error is WidgetCapabilityException or OperationCanceledException) { }
        }
    }

    private async Task<CaptureCapabilities> ReadCaptureCapabilitiesAsync(CancellationToken token)
    {
        var available = await HostServices.Capture.GetCapabilitiesAsync(token);
        _demo.Update(s => s with { CaptureCapabilities = available });
        return available;
    }
}
