using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

// Closed enum types preserve the wire naming and integer policy under Native AOT.
internal static class ProtocolEnumConverters
{
    internal static void Add(JsonSerializerOptions options, bool allowIntegers)
    {
        void AddEnum<T>() where T : struct, Enum =>
            options.Converters.Add(new JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegers));
        AddEnum<ActionSurfaceOrientation>();
        AddEnum<ActionSurfacePresentation>();
        AddEnum<AnchorPlacement>();
        AddEnum<BrowserBackgroundMode>();
        AddEnum<BrowserChrome>();
        AddEnum<BrowserExternalLinkMode>();
        AddEnum<BrowserInteractionMode>();
        AddEnum<BrowserPopupMode>();
        AddEnum<BrowserStorage>();
        AddEnum<CaptureAttachmentOrigin>();
        AddEnum<CaptureAudioMode>();
        AddEnum<CaptureContextReferenceRole>();
        AddEnum<CaptureContextSaveOutcome>();
        AddEnum<CaptureEncoderMode>();
        AddEnum<CaptureImageFormat>();
        AddEnum<CaptureImageResolution>();
        AddEnum<CaptureLibraryEditOutcome>();
        AddEnum<CaptureLibraryKnownLocation>();
        AddEnum<CaptureLibraryMediaKind>();
        AddEnum<CaptureLibrarySort>();
        AddEnum<CaptureOutputPurpose>();
        AddEnum<CaptureRecordingResolution>();
        AddEnum<CaptureReplayIssue>();
        AddEnum<CaptureReplayOutcome>();
        AddEnum<CaptureReplayPhase>();
        AddEnum<CaptureVideoCodec>();
        AddEnum<CaptureVideoPixelFormat>();
        AddEnum<CaptureVideoRateControl>();
        AddEnum<CollectionLayoutKind>();
        AddEnum<CollectionLoadingState>();
        AddEnum<ControllerActionRepeatPolicy>();
        AddEnum<ControllerButton>();
        AddEnum<ControllerEventPhase>();
        AddEnum<ControllerPrompt>();
        AddEnum<DiscoveredCollectionStatus>();
        AddEnum<EmbeddedMediaCommand>();
        AddEnum<EmbeddedMediaPlaybackCommandKind>();
        AddEnum<EmbeddedMediaPlaybackState>();
        AddEnum<FocusAnchorPoint>();
        AddEnum<GridCellAlignment>();
        AddEnum<GridTrackSizing>();
        AddEnum<ImageFit>();
        AddEnum<IndexedCollectionBoundary>();
        AddEnum<IndexedCollectionRequestKind>();
        AddEnum<IndexedDirectionalEntryMode>();
        AddEnum<IndexedSelectionGesture>();
        AddEnum<KeyModifiers>();
        AddEnum<LoadingIndicatorSize>();
        AddEnum<MediaPlayerPresentation>();
        AddEnum<MediaPlayerSourceKind>();
        AddEnum<MediaPresentationKind>();
        AddEnum<PinnedInteractionMode>();
        AddEnum<PresentationProperty>();
        AddEnum<PresentationPropertyImpact>();
        AddEnum<PresentationUpdateOperationKind>();
        AddEnum<ProtocolValidationIdentifierKind>();
        AddEnum<ProtocolValidationIdentifierState>();
        AddEnum<ResponsiveVisibility>();
        AddEnum<ScrollAxis>();
        AddEnum<SliderInteractionMode>();
        AddEnum<StickAction>();
        AddEnum<TextEntryInputKind>();
        AddEnum<ViewNodeKind>();
        AddEnum<VirtualCollectionWindowChange>();
        AddEnum<WebCaptureContentPreference>();
        AddEnum<WebCaptureStreamPhase>();
        AddEnum<WebSessionMicrophoneState>();
        AddEnum<WebSessionOperation>();
        AddEnum<WebSessionPageAdapterMode>();
        AddEnum<WebSessionPermissionKind>();
        AddEnum<WebSessionPermissionState>();
        AddEnum<WebSessionSourceKind>();
        AddEnum<WidgetContextActionStyle>();
        AddEnum<WidgetExecutionTrust>();
        AddEnum<WidgetGlyph>();
        AddEnum<WidgetIntentPresentation>();
        AddEnum<WidgetIntentResult>();
        AddEnum<WidgetIntentRouting>();
        AddEnum<WidgetIntentStatus>();
        AddEnum<WidgetNavigationOperation>();
        AddEnum<WidgetNotificationInteraction>();
        AddEnum<WidgetNotificationRetention>();
        AddEnum<WidgetNotificationVisibility>();
        AddEnum<WidgetPackageIconColorMode>();
        AddEnum<WidgetPermissionOutcome>();
        AddEnum<WidgetPermissionState>();
        AddEnum<WidgetResidencyMode>();
        AddEnum<WidgetSurfaceAppearance>();
        AddEnum<WidgetSurfaceAxisMode>();
        AddEnum<WidgetSurfaceMode>();
        AddEnum<WidgetTransitionKind>();
        AddEnum<WindowCaptureKind>();
        AddEnum<WindowCapturePhase>();
    }
}
