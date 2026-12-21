using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

internal enum BridgeRequestKind
{
    ListWidgets,
    GetPlatformAppearance,
    PreviewCatalogueTheme,
    ControllerControl,
    ControllerMapping,
    ApplicationControl,
    CompleteTaskActivation,
    ActivateHostTaskWindow,
    WindowPreviewPermissions,
    Capture,
    WebSessions,
    Permissions,
    FilePicker,
    GetSnapshot,
    ReadIndexedRange,
    SuggestText,
    CancelTextSuggestions,
    CancelIndexedRange,
    AcquireIndexedRange,
    ReleaseIndexedLease,
    RefreshIndexedStyles,
    RefreshPresentationStyles,
    IndexedInput,
    ResolveIndexedArtwork,
    CancelIndexedArtwork,
    ResolveArtwork,
    ResolvePackageIcon,
    ResolveEmbeddedMedia,
    EmbeddedMediaPlaybackEvent,
    NativePlayback,
    RestartWidget,
    StopWidget,
    StartWidget,
    SetWidgetLifecycle,
    BrowserRetention,
    Action,
    PrepareIntent,
    CommitIntent,
    CancelIntent,
    ControllerInput,
    ConnectProtectedWifi,
    InstallLocalWidgetPackage,
    CancelLocalWidgetPackageInstall,
    ApproveLocalWidgetPackageInstall,
    QuickAction,
    Stop,
    Malformed,
    Unknown,
}

internal readonly record struct BridgeRequestKey
{
    private BridgeRequestKey(BridgeRequestKind kind, string? widgetId)
    {
        Kind = kind;
        WidgetId = widgetId;
    }

    internal BridgeRequestKind Kind { get; }
    internal string? WidgetId { get; }
    internal BridgeIndexedRangeRequest? IndexedRange { get; private init; }
    internal BridgeIndexedArtworkRequest? IndexedArtwork { get; private init; }
    internal bool IsIndependent => Kind is BridgeRequestKind.CancelTextSuggestions or BridgeRequestKind.SuggestText or BridgeRequestKind.ReadIndexedRange or BridgeRequestKind.CancelIndexedRange or
        // Preparation validates source authority under the registry operation gate,
        // then awaits author code on its own bounded lane. Do not hold the widget
        // FIFO while it runs: progress snapshots and cancellation must stay live.
        BridgeRequestKind.PrepareIntent or BridgeRequestKind.CancelIntent or BridgeRequestKind.NativePlayback or
        BridgeRequestKind.AcquireIndexedRange or BridgeRequestKind.ReleaseIndexedLease or
        BridgeRequestKind.ResolveIndexedArtwork or BridgeRequestKind.CancelIndexedArtwork;
    internal bool IsIndexedProvider => Kind is BridgeRequestKind.SuggestText or BridgeRequestKind.ReadIndexedRange or BridgeRequestKind.AcquireIndexedRange or BridgeRequestKind.ResolveIndexedArtwork;
    internal bool IsKnown => Kind is not (BridgeRequestKind.Malformed or
        BridgeRequestKind.Unknown);

    internal static BridgeRequestKey Global(BridgeRequestKind kind)
    {
        if (kind is BridgeRequestKind.CompleteTaskActivation or BridgeRequestKind.GetSnapshot or
            BridgeRequestKind.CancelTextSuggestions or BridgeRequestKind.SuggestText or BridgeRequestKind.ReadIndexedRange or
            BridgeRequestKind.CancelIndexedRange or
            BridgeRequestKind.AcquireIndexedRange or BridgeRequestKind.ReleaseIndexedLease or BridgeRequestKind.IndexedInput or
            BridgeRequestKind.RefreshIndexedStyles or BridgeRequestKind.RefreshPresentationStyles or
            BridgeRequestKind.ResolveIndexedArtwork or BridgeRequestKind.CancelIndexedArtwork or
            BridgeRequestKind.ResolveArtwork or
            BridgeRequestKind.ResolvePackageIcon or
            BridgeRequestKind.ResolveEmbeddedMedia or
            BridgeRequestKind.EmbeddedMediaPlaybackEvent or BridgeRequestKind.NativePlayback or
            BridgeRequestKind.RestartWidget or BridgeRequestKind.StopWidget or BridgeRequestKind.StartWidget or
            BridgeRequestKind.SetWidgetLifecycle or BridgeRequestKind.BrowserRetention or
            BridgeRequestKind.PrepareIntent or BridgeRequestKind.CommitIntent or BridgeRequestKind.CancelIntent or BridgeRequestKind.Action or
            BridgeRequestKind.ControllerInput or
            BridgeRequestKind.ConnectProtectedWifi or
            BridgeRequestKind.QuickAction)
            throw new ArgumentOutOfRangeException(nameof(kind));
        return new BridgeRequestKey(kind, null);
    }

    internal static BridgeRequestKey Widget(BridgeRequestKind kind, string? widgetId)
    {
        if (kind is not (BridgeRequestKind.CompleteTaskActivation or BridgeRequestKind.GetSnapshot or
            BridgeRequestKind.CancelTextSuggestions or BridgeRequestKind.SuggestText or BridgeRequestKind.ReadIndexedRange or
            BridgeRequestKind.CancelIndexedRange or
            BridgeRequestKind.AcquireIndexedRange or BridgeRequestKind.ReleaseIndexedLease or BridgeRequestKind.IndexedInput or
            BridgeRequestKind.RefreshIndexedStyles or BridgeRequestKind.RefreshPresentationStyles or
            BridgeRequestKind.ResolveIndexedArtwork or BridgeRequestKind.CancelIndexedArtwork or
            BridgeRequestKind.ResolveArtwork or
            BridgeRequestKind.ResolvePackageIcon or
            BridgeRequestKind.ResolveEmbeddedMedia or
            BridgeRequestKind.EmbeddedMediaPlaybackEvent or BridgeRequestKind.NativePlayback or
            BridgeRequestKind.RestartWidget or BridgeRequestKind.StopWidget or BridgeRequestKind.StartWidget or
            BridgeRequestKind.SetWidgetLifecycle or BridgeRequestKind.BrowserRetention or
            BridgeRequestKind.PrepareIntent or BridgeRequestKind.CommitIntent or BridgeRequestKind.CancelIntent or BridgeRequestKind.Action or
            BridgeRequestKind.ControllerInput or
            BridgeRequestKind.ConnectProtectedWifi or
            BridgeRequestKind.QuickAction))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!IsIdentifier(widgetId))
            throw new BridgeProtocolException("Bridge request widget ID is invalid.");
        return new BridgeRequestKey(kind, widgetId);
    }

    internal static BridgeRequestKey Indexed(BridgeRequestKind kind, BridgeIndexedRangeRequest request) =>
        Widget(kind, request.WidgetId) with { IndexedRange = request };
    internal static BridgeRequestKey IndexedArtworkDemand(BridgeRequestKind kind, BridgeIndexedArtworkRequest request) =>
        Widget(kind, request.WidgetId) with { IndexedArtwork = request };

    private static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) ||
            character is '-' or '_' or '.');

    internal static bool IsBoundedIdentifier(string? value) => IsIdentifier(value);
}

/// <summary>
/// Converts the closed post-handshake request vocabulary into the one typed
/// scheduling key consumed by <see cref="BridgeRequestDispatcher"/>.
/// </summary>
internal static class BridgeRequestClassifier
{
    private static BridgeRequestKey WindowPreviewPermissions(JsonElement payload)
    {
        var request = BridgeJson.FromElement<WidgetIdRequest>(payload);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.WidgetId))
            throw new BridgeProtocolException("Preview widget ID is invalid.");
        return BridgeRequestKey.Global(BridgeRequestKind.WindowPreviewPermissions);
    }

    private static BridgeRequestKey ControllerControl(JsonElement payload)
    {
        var status = BridgeJson.FromElement<WidgetRail.PlatformDiagnostics.ControllerControlStatus>(payload);
        if (!Enum.IsDefined(status.State)) throw new BridgeProtocolException("Invalid controller status.");
        return BridgeRequestKey.Global(BridgeRequestKind.ControllerControl);
    }

    internal static BridgeRequestKey Classify(BridgeEnvelope request)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return request.Type switch
            {
                BridgeMessageTypes.TakeWebSessions or BridgeMessageTypes.CompleteWebSession or BridgeMessageTypes.WebSessionMessages or BridgeMessageTypes.CheckWebSessionView => BridgeRequestKey.Global(BridgeRequestKind.WebSessions),
                BridgeMessageTypes.CompleteTaskActivation => TaskActivation(request.Payload),
                BridgeMessageTypes.ActivateHostTaskWindow => HostTaskActivation(request.Payload),
                BridgeMessageTypes.ListWidgets => request.Payload.ValueKind == JsonValueKind.Object &&
                    request.Payload.TryGetProperty("includeIntentHandlers", out var include) &&
                    include.ValueKind is JsonValueKind.True or JsonValueKind.False && request.Payload.EnumerateObject().Count() == 1
                    ? BridgeRequestKey.Global(BridgeRequestKind.ListWidgets) : Empty(request.Payload, BridgeRequestKind.ListWidgets),
                BridgeMessageTypes.GetPlatformAppearance => Appearance(request.Payload),
                BridgeMessageTypes.PreviewCatalogueTheme => BridgeRequestKey.Global(BridgeRequestKind.PreviewCatalogueTheme),
                BridgeMessageTypes.ControllerControl => ControllerControl(request.Payload),
                BridgeMessageTypes.ControllerMapping => BridgeRequestKey.Global(BridgeRequestKind.ControllerMapping),
                BridgeMessageTypes.GetReplayStatus or BridgeMessageTypes.TakeReplayWork or BridgeMessageTypes.CheckReplayCommand or BridgeMessageTypes.CompleteReplayCommand or
                    BridgeMessageTypes.SaveReplay or BridgeMessageTypes.StopReplay or BridgeMessageTypes.ReplayPowerState or
                    BridgeMessageTypes.ReleaseMediaPlayer or BridgeMessageTypes.CaptureCapabilities or BridgeMessageTypes.TakeCapture or BridgeMessageTypes.CheckCapture or BridgeMessageTypes.RecordingCapture or
                    BridgeMessageTypes.CompleteReplayApproval or BridgeMessageTypes.CheckCaptureEdit or BridgeMessageTypes.CompleteCaptureEdit or BridgeMessageTypes.CancelCaptureEdit or BridgeMessageTypes.CompleteCapture or BridgeMessageTypes.DecideCaptureDestination or BridgeMessageTypes.CompleteCaptureFolder or BridgeMessageTypes.CheckCaptureFolder or BridgeMessageTypes.CompleteCaptureSource or BridgeMessageTypes.CheckCaptureSource or BridgeMessageTypes.CompleteCaptureCopy or BridgeMessageTypes.CheckCaptureCopy or BridgeMessageTypes.ResolveMediaPlayer or BridgeMessageTypes.ResolveCaptureAttachment or BridgeMessageTypes.ResolveProviderDocument => BridgeRequestKey.Global(BridgeRequestKind.Capture),
                BridgeMessageTypes.TakePermission or BridgeMessageTypes.CheckPermission or BridgeMessageTypes.CompletePermission => BridgeRequestKey.Global(BridgeRequestKind.Permissions),
                BridgeMessageTypes.TakeFilePicker or BridgeMessageTypes.CheckFilePicker or BridgeMessageTypes.CompleteFilePicker => BridgeRequestKey.Global(BridgeRequestKind.FilePicker),
                BridgeMessageTypes.WindowPreviewPermissions => WindowPreviewPermissions(request.Payload),
                BridgeMessageTypes.ApplicationControl => BridgeRequestKey.Global(BridgeRequestKind.ApplicationControl),
                BridgeMessageTypes.CancelTextSuggestions => Widget(BridgeJson.FromElement<BridgeTextSuggestionsRequest>(request.Payload).WidgetId, BridgeRequestKind.CancelTextSuggestions),
                BridgeMessageTypes.SuggestText => Widget(BridgeJson.FromElement<BridgeTextSuggestionsRequest>(request.Payload).WidgetId, BridgeRequestKind.SuggestText),
                BridgeMessageTypes.ReadIndexedRange => IndexedRange(request.Payload, BridgeRequestKind.ReadIndexedRange),
                BridgeMessageTypes.CancelIndexedRange => IndexedRange(request.Payload, BridgeRequestKind.CancelIndexedRange),
                BridgeMessageTypes.AcquireIndexedRange => IndexedRange(request.Payload, BridgeRequestKind.AcquireIndexedRange),
                BridgeMessageTypes.ReleaseIndexedLease => IndexedLease(request.Payload),
                BridgeMessageTypes.RefreshIndexedStyles => IndexedLease(request.Payload, BridgeRequestKind.RefreshIndexedStyles),
                BridgeMessageTypes.RefreshPresentationStyles => PresentationStyles(request.Payload),
                BridgeMessageTypes.IndexedInput => IndexedInput(request.Payload),
                BridgeMessageTypes.ResolveIndexedArtwork => IndexedArtwork(request.Payload, BridgeRequestKind.ResolveIndexedArtwork),
                BridgeMessageTypes.CancelIndexedArtwork => IndexedArtwork(request.Payload, BridgeRequestKind.CancelIndexedArtwork),
                BridgeMessageTypes.GetSnapshot => Widget(
                    BridgeJson.FromElement<BridgePresentationRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.GetSnapshot),
                BridgeMessageTypes.ResolveArtwork => Artwork(request.Payload),
                BridgeMessageTypes.ResolvePinnedArtwork => PinnedArtwork(request.Payload),
                BridgeMessageTypes.PinnedAction => PinnedAction(request.Payload),
                BridgeMessageTypes.ResolvePackageIcon => PackageIcon(request.Payload),
                BridgeMessageTypes.ResolveEmbeddedMedia => EmbeddedMedia(request.Payload),
                BridgeMessageTypes.EmbeddedMediaPlaybackEvent => EmbeddedMediaEvent(request.Payload),
                BridgeMessageTypes.NativePlayback => Widget(BridgeJson.FromElement<BridgeNativePlayback>(request.Payload).Origin.WidgetId, BridgeRequestKind.NativePlayback),
                BridgeMessageTypes.StopWidget => Widget(BridgeJson.FromElement<WidgetIdRequest>(request.Payload).WidgetId, BridgeRequestKind.StopWidget),
                BridgeMessageTypes.StartWidget => Widget(BridgeJson.FromElement<WidgetIdRequest>(request.Payload).WidgetId, BridgeRequestKind.StartWidget),
                BridgeMessageTypes.RestartWidget => Widget(
                    BridgeJson.FromElement<WidgetIdRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.RestartWidget),
                BridgeMessageTypes.SetWidgetLifecycle => Widget(
                    BridgeJson.FromElement<BridgeWidgetLifecycleRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.SetWidgetLifecycle),
                BridgeMessageTypes.BrowserRetention => Widget(
                    BridgeJson.FromElement<BridgeBrowserRetention>(request.Payload).WidgetId, BridgeRequestKind.BrowserRetention),
                BridgeMessageTypes.Action => Widget(
                    BridgeJson.FromElement<BridgeActionRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.Action),
                BridgeMessageTypes.PrepareIntent => Widget(
                    BridgeJson.FromElement<BridgeIntentPrepareRequest>(request.Payload).WidgetId, BridgeRequestKind.PrepareIntent),
                BridgeMessageTypes.PrepareNotificationIntent => NotificationIntent(request.Payload, BridgeRequestKind.PrepareIntent),
                BridgeMessageTypes.PrepareWebNotificationIntent => WebNotificationIntent(request.Payload),
                BridgeMessageTypes.ReleaseNotificationIntent => NotificationIntent(request.Payload, BridgeRequestKind.CancelIntent),
                BridgeMessageTypes.PrepareWidgetSettingsIntent => Widget(BridgeJson.FromElement<BridgeWidgetManagementRequest>(request.Payload).WidgetId, BridgeRequestKind.PrepareIntent),
                BridgeMessageTypes.PrepareAppUpdateIntent or BridgeMessageTypes.PrepareAppearanceIntent or BridgeMessageTypes.StartAppUpdateCheck => Empty(request.Payload, BridgeRequestKind.ApplicationControl),
                BridgeMessageTypes.CommitIntent => IntentCommit(request.Payload),
                BridgeMessageTypes.CancelIntent => IntentCancel(request.Payload),
                BridgeMessageTypes.ControllerInput => Widget(
                    BridgeJson.FromElement<BridgeControllerInputRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.ControllerInput),
                BridgeMessageTypes.ConnectProtectedWifi => Widget(
                    BridgeJson.FromElement<BridgeProtectedWifiRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.ConnectProtectedWifi),
                BridgeMessageTypes.InstallLocalWidgetPackage => LocalPackageInstall(
                    request.Payload),
                BridgeMessageTypes.CancelLocalWidgetPackageInstall => LocalPackageCancel(
                    request.Payload),
                BridgeMessageTypes.ApproveLocalWidgetPackageInstall => LocalPackageApproval(request.Payload),
                BridgeMessageTypes.QuickAction => Widget(
                    BridgeJson.FromElement<BridgeQuickActionRequest>(request.Payload).WidgetId,
                    BridgeRequestKind.QuickAction),
                BridgeMessageTypes.Stop => Empty(request.Payload, BridgeRequestKind.Stop),
                _ => BridgeRequestKey.Global(BridgeRequestKind.Unknown),
            };
        }
        catch (Exception exception) when (exception is JsonException or
            NotSupportedException or BridgeProtocolException or ArgumentException)
        {
            return BridgeRequestKey.Global(BridgeRequestKind.Malformed);
        }
    }

    private static void IndexedIdentity(string widget, string instance, string runtime, string presentation)
    {
        if (!new[] { widget, instance, runtime, presentation }.All(BridgeRequestKey.IsBoundedIdentifier))
            throw new BridgeProtocolException("Indexed identity is invalid.");
    }

    private static BridgeRequestKey WebNotificationIntent(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeWebNotificationIntentPrepare>(payload);
        if (request.Notification?.IsWellFormed() != true) throw new BridgeProtocolException("Invalid native notification intent.");
        return Widget(request.WidgetId, BridgeRequestKind.PrepareIntent);
    }
    private static BridgeRequestKey NotificationIntent(JsonElement payload, BridgeRequestKind kind)
    {
        var request = BridgeJson.FromElement<BridgeNotificationIntentPrepare>(payload);
        if (!Guid.TryParseExact(request.IntentToken, "N", out _)) throw new BridgeProtocolException("Invalid notification intent token.");
        return Widget(request.WidgetId, kind);
    }
    private static BridgeRequestKey IntentCommit(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeIntentCommitRequest>(payload);
        if (!Guid.TryParseExact(request.TicketId, "N", out _)) throw new BridgeProtocolException("Invalid intent ticket.");
        return Widget(request.WidgetId, BridgeRequestKind.CommitIntent);
    }
    private static BridgeRequestKey IntentCancel(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeIntentCancelRequest>(payload);
        if (!Guid.TryParseExact(request.TicketId, "N", out _)) throw new BridgeProtocolException("Invalid intent ticket.");
        return Widget(request.WidgetId, BridgeRequestKind.CancelIntent);
    }

    private static BridgeRequestKey IndexedLease(JsonElement payload, BridgeRequestKind kind = BridgeRequestKind.ReleaseIndexedLease)
    {
        var request = BridgeJson.FromElement<BridgeIndexedLeaseRequest>(payload);
        IndexedIdentity(request.WidgetId, request.InstanceId, request.RuntimeGeneration, request.PresentationGeneration);
        if (!Guid.TryParseExact(request.LeaseId, "N", out _)) throw new BridgeProtocolException("Indexed lease ID is invalid.");
        return Widget(request.WidgetId, kind);
    }

    private static BridgeRequestKey PresentationStyles(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgePresentationStylesRequest>(payload);
        IndexedIdentity(request.WidgetId, request.InstanceId, request.RuntimeGeneration, request.PresentationGeneration);
        if (request.SnapshotSequence < 1) throw new BridgeProtocolException("Style snapshot sequence is invalid.");
        return Widget(request.WidgetId, BridgeRequestKind.RefreshPresentationStyles);
    }

    private static BridgeRequestKey IndexedInput(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeIndexedInputRequest>(payload);
        IndexedIdentity(request.WidgetId, request.InstanceId, request.RuntimeGeneration, request.PresentationGeneration);
        IndexedCollectionInputContract.ValidateInput(request.Input);
        IndexedCollectionInputContract.ValidateContext(request.Context);
        return Widget(request.WidgetId, BridgeRequestKind.IndexedInput);
    }

    private static BridgeRequestKey IndexedArtwork(JsonElement payload, BridgeRequestKind kind)
    {
        var request = BridgeJson.FromElement<BridgeIndexedArtworkRequest>(payload);
        IndexedIdentity(request.WidgetId, request.InstanceId, request.RuntimeGeneration, request.PresentationGeneration);
        IndexedCollectionInputContract.ValidateReference(request.Item);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.ArtworkHandle) || !BridgeRequestKey.IsBoundedIdentifier(request.DemandId) || request.DemandId.Length > 64)
            throw new BridgeProtocolException("Indexed artwork demand is invalid.");
        return BridgeRequestKey.IndexedArtworkDemand(kind, request);
    }

    private static BridgeRequestKey Appearance(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Any(p => p.Name != "display"))
            return BridgeRequestKey.Global(BridgeRequestKind.Malformed);
        if (payload.TryGetProperty("display", out var value))
        {
            BridgeJson.FromElement<BridgeDisplayContextRequest>(value).Validate();
        }
        return BridgeRequestKey.Global(BridgeRequestKind.GetPlatformAppearance);
    }

    private static BridgeRequestKey TaskActivation(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeTaskActivationRequest>(payload);
        if (request.Sequence <= 0 || !BridgeRequestKey.IsBoundedIdentifier(request.RuntimeGeneration))
            throw new BridgeProtocolException("Invalid task activation completion.");
        return BridgeRequestKey.Widget(BridgeRequestKind.CompleteTaskActivation, request.WidgetId);
    }

    private static BridgeRequestKey HostTaskActivation(JsonElement payload)
    {
        BridgeJson.FromElement<BridgeHostTaskActivationRequest>(payload).Validate();
        return BridgeRequestKey.Global(BridgeRequestKind.ActivateHostTaskWindow);
    }

    private static BridgeRequestKey Empty(JsonElement payload, BridgeRequestKind kind) =>
        payload.ValueKind == JsonValueKind.Object && !payload.EnumerateObject().Any()
            ? BridgeRequestKey.Global(kind)
            : BridgeRequestKey.Global(BridgeRequestKind.Malformed);

    private static BridgeRequestKey Widget(string widgetId, BridgeRequestKind kind) =>
        BridgeRequestKey.Widget(kind, widgetId);

    private static BridgeRequestKey IndexedRange(JsonElement payload, BridgeRequestKind kind)
    {
        var request = BridgeJson.FromElement<BridgeIndexedRangeRequest>(payload);
        BridgeIndexedRangeValidation.Validate(request);
        return BridgeRequestKey.Indexed(kind, request);
    }

    private static BridgeRequestKey PinnedAction(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgePinnedActionRequest>(payload);
        BridgePinnedRequestValidation.Validate(request);
        return BridgeRequestKey.Widget(BridgeRequestKind.Action, request.WidgetId);
    }
    private static BridgeRequestKey PinnedArtwork(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgePinnedArtworkRequest>(payload);
        BridgePinnedRequestValidation.Validate(request);
        return BridgeRequestKey.Widget(BridgeRequestKind.ResolveArtwork, request.WidgetId);
    }

    private static BridgeRequestKey Artwork(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeArtworkRequest>(payload);
        _ = BridgeRequestKey.Widget(BridgeRequestKind.GetSnapshot, request.WidgetId);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.ArtworkHandle))
            throw new BridgeProtocolException("Artwork handle is invalid.");
        if (request.DemandId is { } demandId &&
            (demandId.Length > 64 || !BridgeRequestKey.IsBoundedIdentifier(demandId)))
            throw new BridgeProtocolException("Artwork demand identifier is invalid.");
        if ((request.RuntimeGeneration is null) !=
                (request.PresentationGeneration is null) ||
            (request.RuntimeGeneration is not null &&
             (!BridgeRequestKey.IsBoundedIdentifier(request.RuntimeGeneration) ||
              !BridgeRequestKey.IsBoundedIdentifier(request.PresentationGeneration))))
            throw new BridgeProtocolException("Artwork generation authority is invalid.");
        return BridgeRequestKey.Widget(BridgeRequestKind.ResolveArtwork, request.WidgetId);
    }

    private static BridgeRequestKey PackageIcon(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgePackageIconRequest>(payload);
        var key = BridgeRequestKey.Widget(
            BridgeRequestKind.ResolvePackageIcon, request.WidgetId);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.RuntimeGeneration) ||
            !BridgeRequestKey.IsBoundedIdentifier(request.PresentationGeneration) ||
            !WidgetManifestValidator.IsPackageIconAssetId(request.AssetId) ||
            (request.Catalog is null
                ? !IsSha256(request.PackageContentDigest) || !IsSha256(request.SourceSha256) || !IsSha256(request.NormalizedSha256)
                : !WidgetCatalogIconValidation.IsValid(request.Catalog)))
            throw new BridgeProtocolException(
                "Package icon request authority is invalid.");
        return key;
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static BridgeRequestKey EmbeddedMedia(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeEmbeddedMediaRequest>(payload);
        var key = BridgeRequestKey.Widget(
            BridgeRequestKind.ResolveEmbeddedMedia, request.WidgetId);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.InstanceId) ||
            !BridgeRequestKey.IsBoundedIdentifier(request.RuntimeGeneration) ||
            !BridgeRequestKey.IsBoundedIdentifier(request.PresentationGeneration) ||
            request.Sequence <= 0 ||
            !BridgeRequestKey.IsBoundedIdentifier(request.SessionId))
            throw new BridgeProtocolException(
                "Embedded media request authority is invalid.");
        return key;
    }

    private static BridgeRequestKey EmbeddedMediaEvent(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeEmbeddedMediaPlaybackEventRequest>(payload);
        var key = BridgeRequestKey.Widget(
            BridgeRequestKind.EmbeddedMediaPlaybackEvent, request.WidgetId);
        if (!BridgeRequestKey.IsBoundedIdentifier(request.InstanceId) ||
            !BridgeRequestKey.IsBoundedIdentifier(request.RuntimeGeneration) ||
            !BridgeRequestKey.IsBoundedIdentifier(request.PresentationGeneration) ||
            request.Sequence <= 0 || request.Event is null ||
            !BridgeRequestKey.IsBoundedIdentifier(request.Event.SessionId))
            throw new BridgeProtocolException(
                "Embedded media event authority is invalid.");
        return key;
    }

    private static BridgeRequestKey LocalPackageInstall(JsonElement payload)
    {
        var request = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallRequest>(payload);
        _ = BridgeRequestKey.Widget(
            BridgeRequestKind.GetSnapshot, request.Origin.WidgetId);
        return BridgeRequestKey.Global(BridgeRequestKind.InstallLocalWidgetPackage);
    }

    private static BridgeRequestKey LocalPackageCancel(JsonElement payload)
    {
        _ = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallCancelRequest>(payload);
        return BridgeRequestKey.Global(BridgeRequestKind.CancelLocalWidgetPackageInstall);
    }

    private static BridgeRequestKey LocalPackageApproval(JsonElement payload)
    {
        _ = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallApprovalRequest>(payload);
        return BridgeRequestKey.Global(BridgeRequestKind.ApproveLocalWidgetPackageInstall);
    }
}
