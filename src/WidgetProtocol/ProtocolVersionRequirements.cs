namespace WidgetRail.WidgetProtocol;

internal sealed record ProtocolVersionRequirement(
    string Feature,
    int Version,
    string Path,
    string Message);

internal sealed class ProtocolVersionRequirements
{
    private ProtocolVersionRequirements(List<ProtocolVersionRequirement> requirements)
    {
        Requirements = requirements.AsReadOnly();
        RequiredVersion = requirements.Count == 0
            ? ProtocolConstants.BaselineVersion
            : requirements.Max(requirement => requirement.Version);
    }

    public int RequiredVersion { get; }
    public IReadOnlyList<ProtocolVersionRequirement> Requirements { get; }

    public static ProtocolVersionRequirements Calculate(ViewSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var requirements = new List<ProtocolVersionRequirement>();
        var nodes = 0;
        long drawingLayers = 0, drawingCommands = 0;
        bool extendedDrawings = false;
        if (snapshot.ScrollRevealRequest is not null)
            Add("scroll-reveal", ProtocolConstants.ScrollRevealVersion, "$.scrollRevealRequest",
                "Scroll reveal requires protocol version 70 or later.");
        if (snapshot.ScrollRevealRequest?.IndexedItem is not null)
            Add("indexed-scroll-reveal", ProtocolConstants.IndexedScrollRevealVersion, "$.scrollRevealRequest.indexedItem",
                "Scroll-only reveal of an indexed occurrence requires protocol version 90 or later.");
        if(snapshot.ScrollRevealRequest?.DeferredSource is not null)
            Add("deferred-indexed-reveal",ProtocolConstants.TargetedCollectionPresentationVersion,"$.scrollRevealRequest.deferredSource",
                "Deferred indexed reveal requires protocol version 122 or later.");

        if (snapshot.FocusGroupEntryRequest is not null)
        {
            Add(
                "focus-group-entry-request",
                ProtocolConstants.FocusGroupEntryRequestVersion,
                "$.focusGroupEntryRequest",
                $"Focus-group entry requests require protocol version {ProtocolConstants.FocusGroupEntryRequestVersion} or later.");
        }

        if (snapshot.FocusGroupEntryRequest?.IndexedItem is not null)
            Add("indexed-focus-target", ProtocolConstants.IndexedCollectionFocusVersion, "$.focusGroupEntryRequest.indexedItem",
                "Logical indexed focus targets require protocol version 61 or later.");

        if (snapshot.FocusGroupEntryRequest?.TargetId is not null)
            Add("exact-focus-target", ProtocolConstants.ExactFocusTargetVersion, "$.focusGroupEntryRequest.targetId",
                "Exact declared focus targets require protocol version 99 or later.");

        if (snapshot.FocusGroupEntryRequest?.RestoreViewport == true)
            Add("collection-return-viewport", ProtocolConstants.CollectionReturnViewportVersion, "$.focusGroupEntryRequest.restoreViewport",
                "Indexed return viewport requests require protocol version 101 or later.");

        if (snapshot.Surface is not null)
        {
            Add(
                "surface-hints",
                ProtocolConstants.SurfaceHintsVersion,
                "$.surface",
                $"Surface hints require protocol version {ProtocolConstants.SurfaceHintsVersion} or later.");
            if (snapshot.Surface.WidthMode != WidgetSurfaceAxisMode.Preferred ||
                snapshot.Surface.HeightMode != WidgetSurfaceAxisMode.Preferred)
            {
                Add(
                    "surface-axis-sizing",
                    ProtocolConstants.SurfaceAxisSizingVersion,
                    "$.surface",
                    $"Surface axis sizing requires protocol version {ProtocolConstants.SurfaceAxisSizingVersion} or later.");
            }
            if (snapshot.Surface.Appearance != WidgetSurfaceAppearance.Theme)
            {
                Add(
                    "surface-appearance",
                    ProtocolConstants.SurfaceAppearanceVersion,
                    "$.surface.appearance",
                    $"Surface appearance requires protocol version {ProtocolConstants.SurfaceAppearanceVersion} or later.");
            }
        }

        if ((snapshot.PinnedLayouts?.Count ?? 0) != 0)
            Add(
                "pinned-presentation-layouts",
                ProtocolConstants.PinnedPresentationLayoutsVersion,
                "$.pinnedLayouts",
                $"Pinned presentation layouts require protocol version {ProtocolConstants.PinnedPresentationLayoutsVersion} or later.");
        if (snapshot.PinnedLayouts?.Any(layout =>
                layout?.Surface.Appearance != WidgetSurfaceAppearance.Theme) == true)
            Add(
                "surface-appearance",
                ProtocolConstants.SurfaceAppearanceVersion,
                "$.pinnedLayouts",
                $"Surface appearance requires protocol version {ProtocolConstants.SurfaceAppearanceVersion} or later.");
        if (snapshot.Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic ||
            snapshot.PinnedLayouts?.Any(layout => layout?.Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic) == true)
            Add("desktop-acrylic", ProtocolConstants.DesktopAcrylicVersion, "$.surface",
                "Desktop acrylic requires protocol version 108 or later.");
        if (snapshot.PinnedLayouts?.Any(layout => layout?.Dock != null) == true)
            Add("dock-presentation", ProtocolConstants.DockPresentationVersion, "$.pinnedLayouts",
                "Dock presentations require protocol version 153 or later.");
        if (snapshot.PinnedLayouts?.Any(layout => layout?.Interaction == PinnedInteractionMode.Passive) == true)
            Add("passive-pinned-layout", ProtocolConstants.PinnedInteractionVersion, "$.pinnedLayouts",
                "Passive pin interaction policy requires protocol version 108 or later.");
        if(snapshot.PinnedLayouts?.Any(layout=>layout?.IndependentSelection==true)==true)
            Add("independent-pinned-selection",ProtocolConstants.PinnedSelectionIdentityVersion,"$.pinnedLayouts",
                "Independent pin selection requires protocol version 107 or later.");
        if(snapshot.PinnedLayouts?.Any(layout=>layout?.RestoreWhenAvailable==true)==true)
            Add("restorable-pinned-selection",ProtocolConstants.PinnedRestoreVersion,"$.pinnedLayouts",
                "Remembered pin selection requires protocol version 109 or later.");
        if (snapshot.PinnedLayouts?.Any(layout => layout?.Root is not null) == true)
            Add(
                "pinned-presentation-projections",
                ProtocolConstants.PinnedPresentationProjectionsVersion,
                "$.pinnedLayouts",
                $"Pinned presentation projections require protocol version {ProtocolConstants.PinnedPresentationProjectionsVersion} or later.");

        if (snapshot.EmbeddedMediaSession?.Commands?.Contains(EmbeddedMediaCommand.ToggleMute) == true)
            Add("embedded-toggle-mute", ProtocolConstants.EmbeddedGalleryVersion, "$.embeddedMediaSession.commands",
                "Mute commands for embedded players require protocol version 141 or later.");
        if (snapshot.EmbeddedMediaSession?.PendingCommand?.Kind == EmbeddedMediaPlaybackCommandKind.Resume)
            Add("embedded-resume", ProtocolConstants.EmbeddedResumeVersion, "$.embeddedMediaSession.pendingCommand.kind",
                "Provider resume requires protocol version 155 or later.");
        if (snapshot.EmbeddedMediaSession is not null)
            Add(
                "embedded-media-session",
                ProtocolConstants.EmbeddedMediaSessionVersion,
                "$.embeddedMediaSession",
                $"Embedded media sessions require protocol version {ProtocolConstants.EmbeddedMediaSessionVersion} or later.");

        Visit(snapshot.Root, "$.root", 1,
            snapshot.Root?.InputScopeId ?? snapshot.Root?.Id ?? string.Empty,
            inferDeferredFocusGroupEntry: true);
        var pinnedLayouts = snapshot.PinnedLayouts ?? [];
        for (var index = 0; index < Math.Min(
                 pinnedLayouts.Count, ProtocolConstants.MaximumPinnedPresentationLayoutCount); index++)
        {
            if (pinnedLayouts[index]?.Root is { } pinnedRoot)
                Visit(pinnedRoot, $"$.pinnedLayouts[{index}].root", 1,
                    pinnedRoot.InputScopeId ?? pinnedRoot.Id,
                    inferDeferredFocusGroupEntry: false);
        }

        if (snapshot.UnavailableTrayActions is not null)
            Add("tray-action-reasons", ProtocolConstants.TrayActionOfferVersion, "$.unavailableTrayActions",
                $"Tray action explanations require protocol version {ProtocolConstants.TrayActionOfferVersion} or later.");
        var quickActions = snapshot.QuickActions ?? [];
        for (var index = 0; index < quickActions.Count; index++)
        {
            if (quickActions[index]?.DockSelected is not null)
                Add("dock-selection", ProtocolConstants.DockSelectionVersion, $"$.quickActions[{index}].dockSelected",
                    $"Dock action state requires protocol version {ProtocolConstants.DockSelectionVersion} or later.");
            if (quickActions[index]?.TrayOffer is not null)
                Add("tray-action-offer", ProtocolConstants.TrayActionOfferVersion, $"$.quickActions[{index}].trayOffer",
                    $"Tray action offers require protocol version {ProtocolConstants.TrayActionOfferVersion} or later.");
            if (quickActions[index]?.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld)
                Add(
                    "held-button-action-repeat",
                    ProtocolConstants.HeldButtonActionRepeatVersion,
                    $"$.quickActions[{index}].repeatPolicy",
                    $"Held-button action repeat requires protocol version {ProtocolConstants.HeldButtonActionRepeatVersion} or later.");
            if (quickActions[index]?.Capability is null) continue;
            Add(
                "dashboard-capability-authority",
                ProtocolConstants.DashboardGestureAuthorityVersion,
                $"$.quickActions[{index}].capability",
                $"Dashboard capability authority requires protocol version {ProtocolConstants.DashboardGestureAuthorityVersion} or later.");
        }

        return new(requirements);

        void Visit(
            ViewNode? node,
            string path,
            int depth,
            string inheritedScope,
            bool inferDeferredFocusGroupEntry, bool inReadingGroup = false)
        {
            if (node is null) return;
            if (inReadingGroup && ReadingGroupContentContract.IsSavedPreview(node.MediaPlayer))
                Add("reading-group-saved-preview", ProtocolConstants.ReadingGroupViewportVersion, path,
                    "Expanded saved capture previews in reading groups require protocol version 139 or later.");
            if (!extendedDrawings && node.Drawing?.Layers is { } layers)
            {
                long count = 0;
                if (layers.Count <= 16)
                    foreach (var layer in layers) count += layer?.Commands?.Count ?? 0;
                drawingLayers += layers.Count;
                drawingCommands += count;
                extendedDrawings = layers.Count > 16 || count > 512 || drawingLayers > 128 || drawingCommands > 4096;
                if (extendedDrawings)
                    Add("extended-drawing", ProtocolConstants.NativePresentationVersion, path, "The larger drawing budget requires protocol version 158.");
            }
            if (node.Drawing is { Stretch: not DrawingStretch.Uniform } or { FixedStroke: true } or { SliderTrack: not null } ||
                node.MediaChrome != null || node.PlaybackBinding != null || node.MediaPlayer?.SystemTitle != null)
                Add("native-presentation", ProtocolConstants.NativePresentationVersion, path,
                    "Responsive drawings and custom native playback require protocol version 158 or later.");
            if (node.MediaChrome?.ShowSkipButtons == true || node.PlaybackBinding?.Role is NativeMediaRole.Back10 or NativeMediaRole.Forward10 or NativeMediaRole.VideoOverlay)
                Add("native-skip-buttons", ProtocolConstants.MediaLibraryVersion, path,
                    "Native skip buttons and video overlays require protocol version 159 or later.");
            if (node.MediaPlayer?.Options.EnableAudioSignals == true || node.Drawing?.UsesAudio == true)
                Add("native-audio-signals", ProtocolConstants.AudioSignalsVersion, path,
                    "Playback-driven audio drawings require protocol version 164 or later.");
            if (node.MediaPlayer?.Options.ReportAudioDetails == true)
                Add("native-audio-details", ProtocolConstants.NativeAudioDetailsVersion, path,
                    "Native audio details require protocol version 161 or later.");
            if (node.PlaybackBinding?.Role is NativeMediaRole.PreviousCue or NativeMediaRole.NextCue)
                Add("native-cue-navigation", ProtocolConstants.MediaCueNavigationVersion, path,
                    "Native cue navigation requires protocol version 165 or later.");
            if (node.PlaybackBinding?.Role == NativeMediaRole.TimedText)
                Add("timed-text", ProtocolConstants.TimedTextVersion, path,
                    "Native timed text requires protocol version 160 or later.");
            if (node.PlaybackBinding?.Role == NativeMediaRole.AudioEnvelope)
                Add("native-audio-envelope", ProtocolConstants.AudioEnvelopeVersion, path,
                    "Measured native playback waveforms require protocol version 163 or later.");
            if (node.PlaybackBinding?.Role == NativeMediaRole.DrawingMotion)
                Add("drawing-playback-motion", ProtocolConstants.MediaLibraryVersion, path,
                    "Playback-controlled drawing motion requires protocol version 159 or later.");
            if (node.MediaPlayer is { Source.Kind: MediaPlayerSourceKind.PickedFile or MediaPlayerSourceKind.StreamReference } or { Options.StartPositionMilliseconds: > 0 } or { Options.ReportPlayback: true })
                Add("media-library", ProtocolConstants.MediaLibraryVersion, path,
                    "Referenced media and playback resume require protocol version 159 or later.");
            if (node.MediaPlayer?.Presentation == MediaPlayerPresentation.Persistent)
                Add("persistent-media", ProtocolConstants.PersistentMediaVersion, path,
                    "Persistent native media requires protocol version 157 or later.");
            if (node.MediaPlayer?.Presentation == MediaPlayerPresentation.Inline)
                Add("inline-video", ProtocolConstants.InlineVideoVersion, path,
                    "On-demand inline video requires protocol version 134 or later.");
            if (node.ImageIsPublicMedia || node.MediaPlayer?.Source.IsPublicMedia == true ||
                node.MediaPlayer?.Gallery?.Any(item => item?.Source.IsPublicMedia == true) == true)
                Add("public-media", ProtocolConstants.PublicMediaVersion, path,
                    "Anonymous same-origin media requires protocol version 133 or later.");
            if (node.MediaPlayer is { } media && (media.Presentation == MediaPlayerPresentation.Animation ||
                media.Options?.IsAnimation == true || media.Gallery?.Any(item => item?.Options?.IsAnimation == true) == true || node.ImageSource is not null))
                Add("inline-animation", ProtocolConstants.InlineAnimationVersion, path,
                    "Passive media, decorative video motion and URL posters require protocol version 131 or later.");
            if (node.MediaPlayer?.Source.Kind == MediaPlayerSourceKind.WebImage)
                Add("remote-image-player", ProtocolConstants.RemoteImagePlayerVersion, path,
                    "Remote image viewers require protocol version 129 or later.");
            if (node.MediaPlayer?.Gallery is not null)
                Add("media-player-gallery", ProtocolConstants.MediaPlayerGalleryVersion, path,
                    "Media galleries require protocol version 129 or later.");
            if (node.MediaPlayer?.InlineCarousel == true)
                Add("inline-carousel", ProtocolConstants.InlineCarouselVersion, path, "Inline media carousels require protocol version 142 or later.");
            if (node.MediaPlayer?.Source.Kind == MediaPlayerSourceKind.EmbeddedSession ||
                node.MediaPlayer?.Gallery?.Any(item => item?.Source?.Kind == MediaPlayerSourceKind.EmbeddedSession) == true)
                Add("embedded-gallery", ProtocolConstants.EmbeddedGalleryVersion, path, "Embedded session galleries require protocol version 141 or later.");
            if (node.MediaPlayer?.Gallery?.Any(item => item?.PublicThumbnail is not null) == true)
                Add("gallery-thumbnails", ProtocolConstants.GalleryThumbnailVersion, path,
                    "Public gallery thumbnails require protocol version 140 or later.");
            if (node.MediaPlayer?.Source.IsAdaptiveDash == true || node.MediaPlayer?.Gallery?.Any(item => item?.Source.IsAdaptiveDash == true) == true)
                Add("adaptive-dash", ProtocolConstants.GalleryThumbnailVersion, path, "Checked DASH playback requires protocol version 140 or later.");
            if (node.FocusPreview?.AllowMedia == true || node.MediaPlayer?.Source.Kind == MediaPlayerSourceKind.SavedCapture ||
                node.Kind == ViewNodeKind.MediaPlayer && node.ArtworkHandle is not null)
                Add("preview-media", ProtocolConstants.PreviewMediaVersion, path, "Saved capture sources and native preview media require protocol version 116 or later.");
            if (node.AnnounceChanges)
                Add("live-status-text", ProtocolConstants.LiveStatusTextVersion, path + ".announceChanges",
                    "Live status announcements require protocol version 148 or later.");
            if (node.Disclosure is not null)
                Add("controlled-disclosure", ProtocolConstants.DisclosureVersion, path + ".disclosure",
                    "Controlled disclosure requires protocol version 100 or later.");
            if (node.FocusPreviewSource is not null || node.FocusPreviewKey is not null ||
                node.Kind == ViewNodeKind.RichText && (path.Contains(".focusPresentation",StringComparison.Ordinal)||path.Contains(".defaultFocusPresentation",StringComparison.Ordinal)))
                Add("deferred-focus-preview",ProtocolConstants.DeferredFocusPreviewVersion,path,"Deferred or rich read-only previews require protocol version 95 or later.");
            if (node.Kind == ViewNodeKind.Slider && (path.Contains(".focusPresentation", StringComparison.Ordinal) ||
                path.Contains(".defaultFocusPresentation", StringComparison.Ordinal)))
                Add("interactive-preview-values", ProtocolConstants.InteractivePreviewValuesVersion, path,
                    "Sliders in rich previews require protocol version 110 or later.");
            if (node.FocusPreview?.EnterButton == ControllerButton.A)
                Add("primary-preview-entry", ProtocolConstants.PrimaryPreviewEntryVersion, path,
                    "Primary activation entering a preview requires protocol version 115 or later.");
            if (node.FocusPreview?.EnterButton is not null)
                Add("interactive-preview", ProtocolConstants.InteractivePreviewVersion, path,
                    "Interactive rich previews require protocol version 94 or later.");
            if (node.FocusPreview?.SizeToContentHeight == true || node.AnchoredPresentation?.SizeToContentHeight == true)
                Add("content-sized-presentation", ProtocolConstants.ContentSizedPresentationVersion, path,
                    "Content-sized presentations require protocol version 93 or later.");
            if (node.FocusPreview?.Placement == AnchorPlacement.CenterOnAnchor || node.AnchoredPresentation?.Placement == AnchorPlacement.CenterOnAnchor)
                Add("centered-anchor-placement", ProtocolConstants.CenteredAnchorPlacementVersion, path,
                    "Centering a presentation over its anchor requires protocol version 123 or later.");
            if (node.FocusPreview is not null)
                Add("focus-preview", ProtocolConstants.AnchoredPresentationVersion, path + ".focusPreview",
                    "Anchored focus previews require protocol version 92 or later.");
            if (node.FocusPreview?.DelayMilliseconds > FocusPreviewContract.LegacyMaximumDelayMilliseconds)
                Add("extended-focus-preview-delay", ProtocolConstants.ExtendedFocusPreviewDelayVersion, path + ".focusPreview.delayMilliseconds",
                    "Focus preview delays above 1500 ms require protocol version 146 or later.");
            if (node.AnchoredPresentation is not null)
                Add("anchored-presentation", ProtocolConstants.AnchoredPresentationVersion, path + ".anchoredPresentation",
                    "Anchored presentations require protocol version 92 or later.");
            if (node.ModalDismissal is not null)
                Add("modal-dismissal", ProtocolConstants.ModalDismissalVersion, path + ".modalDismissal",
                    $"Explicit modal dismissal requires protocol version {ProtocolConstants.ModalDismissalVersion} or later.");
            if (node.OverlayModal is not null)
                Add("overlay-modal", ProtocolConstants.OverlayModalVersion, path + ".overlayModal",
                    "Overlay-relative modals require protocol version 135 or later.");
            if (node.GridLayout is not null || node.GridCell is not null)
                Add("grid-layout", ProtocolConstants.GridLayoutVersion, path,
                    $"Explicit Grid layout and cell placement require protocol version {ProtocolConstants.GridLayoutVersion} or later.");
            if(node.GridCell is {HorizontalAlignment:not null} or {VerticalAlignment:not null})
                Add("grid-cell-alignment",ProtocolConstants.TargetedCollectionPresentationVersion,path+".gridCell",
                    $"Grid cell content alignment requires protocol version {ProtocolConstants.TargetedCollectionPresentationVersion} or later.");
            if (node.GridLayout?.RevealBodyOnFocus == true)
                Add("focus-reveal-grid", ProtocolConstants.FocusRevealGridVersion, path + ".gridLayout.revealBodyOnFocus",
                    $"Focus-driven header reveal requires protocol version {ProtocolConstants.FocusRevealGridVersion} or later.");
            nodes++;
            if (nodes > ProtocolConstants.MaximumNodeCount ||
                depth > ProtocolConstants.MaximumTreeDepth)
                return;

            var scope = node.InputScopeId ?? inheritedScope;
            if (node.Kind == ViewNodeKind.Drawing || node.Drawing is not null)
                Add("drawing", ProtocolConstants.DrawingVersion, path, "Drawings require protocol version 156 or later.");
            if (node.Kind == ViewNodeKind.LineGraph || node.Graph is not null)
                Add("line-graph", ProtocolConstants.LineGraphVersion, path, "Line graphs require protocol version 78 or later.");
            if (node.Graph?.EmptyText is not null)
                Add("line-graph-empty-text", ProtocolConstants.LineGraphEmptyTextVersion, path,
                    "Authored graph empty text requires protocol version 111 or later.");
            var capture = node.CapturedMedia ?? node.MediaPlayer?.Source?.Attachment;
            if (capture?.Origin == CaptureAttachmentOrigin.LibraryRecordingDraft)
                Add("library-recording-draft", ProtocolConstants.LibraryRecordingDraftVersion, path,
                    "Staged library recordings require protocol version 124 or later.");
            // The wire shape predates library playback, but earlier validators
            // admit only capture-sized video and require native encoder telemetry
            // outside their small legacy envelope. Negotiate the widened meaning.
            if (capture is { Origin: CaptureAttachmentOrigin.SavedLibrary, ContentType: "video/mp4" } &&
                (capture.ByteLength > CaptureLimits.MaximumAttachmentBytes || capture.DurationSeconds > CaptureLimits.MaximumRecordingSeconds + .25 ||
                 capture.Properties is null && (capture.Width > 1280 || capture.Height > 720 || capture.ByteLength > CaptureLimits.MaximumContextBytes ||
                    capture.DurationSeconds > CaptureLimits.VideoSeconds + .25)))
                Add("extended-saved-media", ProtocolConstants.ExtendedSavedMediaVersion, path,
                    "Extended saved-video metadata requires protocol version 114 or later.");
            if (capture?.Properties is not null)
                Add("configurable-capture", ProtocolConstants.ConfigurableCaptureVersion, path, "Configured capture metadata requires protocol version 79 or later.");
            if (capture is not null && (capture.Origin == CaptureAttachmentOrigin.SavedLibrary || capture.Width > 1920 || capture.Height > 1080 || capture.ByteLength > 8 * 1024 * 1024))
                Add("full-resolution-capture", ProtocolConstants.FullResolutionCaptureVersion, path, "Full-resolution captures require protocol version 77 or later.");
            if (node.CapturedMedia?.SourceApplication is not null)
                Add("capture-application-context", ProtocolConstants.CaptureApplicationContextVersion, $"{path}.capturedMedia",
                    "Capture application context requires protocol version 74 or later.");
            if (node.WebBrowser?.Url == WebBrowserDocument.StartPage)
                Add("browser-start-page", ProtocolConstants.BrowserStartPageVersion, $"{path}.webBrowser",
                    "Browser start pages require protocol version 73 or later.");
            if (node.WebBrowser?.Url.Length > 2048 || node.Intent is { ContractId: WidgetIntentContracts.OpenWebPage, Version: 2 } ||
                node.Intent?.Fallback is { ContractId: WidgetIntentContracts.OpenWebPage, Version: 2 })
                Add("extended-web-links", ProtocolConstants.ExtendedWebLinksVersion, path, "Extended web links require protocol version 84 or later.");
            if (node.Intent is not null)
                Add("widget-intent", ProtocolConstants.WidgetIntentVersion, $"{path}.intent",
                    "Declarative widget intents require protocol version 65 or later.");
            if (node.SummaryProviderPackage is not null || node.Intent?.Presentation == WidgetIntentPresentation.StayInSource || node.Intent?.Fallback?.Presentation == WidgetIntentPresentation.StayInSource)
                Add("background-intent", ProtocolConstants.BackgroundIntentVersion, $"{path}.intent", "Background intent delivery requires protocol version 147 or later.");
            if (node.Intent?.PreparationKey is not null || node.Intent?.Fallback?.PreparationKey is not null)
                Add("intent-preparation", ProtocolConstants.IntentPreparationVersion, $"{path}.intent.preparationKey",
                    "Asynchronous intent preparation requires protocol version 85 or later.");
            if (node.Intent?.Routing == WidgetIntentRouting.Windows)
                Add("windows-intent-routing", ProtocolConstants.WindowsIntentRoutingVersion, $"{path}.intent.routing",
                    "Windows intent routing requires protocol version 71 or later.");
            if (node.Intent is { ReportsResult: true } or { ContractId: WidgetIntentContracts.SearchVideo })
                Add("intent-feedback", ProtocolConstants.IntentFeedbackVersion, $"{path}.intent",
                    "Intent feedback and search require protocol version 72 or later.");
            if (inferDeferredFocusGroupEntry &&
                snapshot.FocusGroupEntryRequest is { } groupEntry &&
                string.Equals(node.Id, groupEntry.GroupId, StringComparison.Ordinal) &&
                string.Equals(scope, snapshot.ActiveInputScopeId, StringComparison.Ordinal) &&
                node.InitialChildFocusId is null)
                Add(
                    "deferred-focus-group-entry",
                    ProtocolConstants.DeferredFocusGroupEntryVersion,
                    "$.focusGroupEntryRequest",
                    $"Deferred focus-group entry requires protocol version {ProtocolConstants.DeferredFocusGroupEntryVersion} or later.");

            if (node.Kind == ViewNodeKind.IndexedCollection || node.IndexedCollection is not null)
                Add("indexed-collection", ProtocolConstants.IndexedCollectionVersion, path,
                    "Indexed collection sources require protocol version 60 or later.");
            if (node.IndexedCollection?.Move != null)
                Add("indexed-move",ProtocolConstants.IndexedMoveVersion,path+".indexedCollection.move",
                    "Single-occurrence move continuity requires protocol version 162 or later.");
            if (node.IndexedCollection?.CanLocateItems == true)
                Add("indexed-lookup", ProtocolConstants.IndexedLookupVersion, path + ".indexedCollection.canLocateItems",
                    "Indexed lookup requires protocol version 113 or later.");
            if(node.IndexedCollection?.RefreshFromQuery is not null)
                Add("indexed-query-refresh",ProtocolConstants.IndexedQueryRefreshVersion,path+".indexedCollection.refreshFromQuery",
                    "Same-query refresh continuity requires protocol version 127 or later.");
            if (node.IndexedCollection?.EndFollowingEpoch is not null)
                Add("indexed-end-following", ProtocolConstants.IndexedEndFollowingVersion, path + ".indexedCollection.endFollowingEpoch",
                    "Indexed end following requires protocol version 118 or later.");
            if (node.IndexedSelection is not null)
                Add("indexed-selection", ProtocolConstants.IndexedSelectionVersion, path + ".indexedSelection",
                    "Indexed selection requires protocol version 112 or later.");
            if(node.IndexedSelection?.SupportsHeldSelection==true)
                Add("held-indexed-selection",ProtocolConstants.HeldCollectionSelectionVersion,path+".indexedSelection.supportsHeldSelection",
                    "Held indexed selection requires protocol version 128 or later.");
            if (node.IndexedOccurrenceKeys is not null)
                Add("indexed-continuity", ProtocolConstants.IndexedContinuityVersion, path + ".indexedOccurrenceKeys",
                    "Indexed occurrence continuity requires protocol version 91 or later.");
            if (node.IndexedGroups is not null)
                Add("indexed-collection-groups", ProtocolConstants.IndexedCollectionGroupsVersion, path,
                    "Grouped indexed collections require protocol v62.");
            if (node.IndexedCollection?.Discovery is not null)
                Add("discovered-collection", ProtocolConstants.DiscoveredCollectionVersion, path,
                    "Discovered collection prefixes require protocol v63.");
            if (node.Kind == ViewNodeKind.IndexedCollection && snapshot.FocusGroupEntryRequest?.GroupId == node.Id)
                Add("indexed-focus-entry", ProtocolConstants.IndexedCollectionFocusVersion, "$.focusGroupEntryRequest",
                    "Indexed collection entry requires protocol version 61 or later.");
            if (node.VisibleWhen is not null)
                Add(
                    "responsive-visibility",
                    ProtocolConstants.ResponsiveVisibilityVersion,
                    $"{path}.visibleWhen",
                    $"Responsive visibility requires protocol version {ProtocolConstants.ResponsiveVisibilityVersion} or later.");
            if (node.FocusPersistenceId is not null)
                Add(
                    "focus-persistence",
                    ProtocolConstants.FocusPersistenceVersion,
                    $"{path}.focusPersistenceId",
                    $"Focus persistence requires protocol version {ProtocolConstants.FocusPersistenceVersion} or later.");
            if (node.InitialChildFocusId is not null)
                Add(
                    "remembered-child-focus-group",
                    ProtocolConstants.RememberedChildFocusGroupVersion,
                    $"{path}.initialChildFocusId",
                    $"Remembered-child focus groups require protocol version {ProtocolConstants.RememberedChildFocusGroupVersion} or later.");
            if (node.ContextMenuButton is not null)
                Add("context-menu-trigger", ProtocolConstants.ContextMenuTriggerVersion,
                    $"{path}.contextMenuButton", "Context menu triggers require protocol version 51 or later.");
            if (node.NativeContextMenuOnly.HasValue || node.Kind == ViewNodeKind.Select && node.ContextMenuButton.HasValue)
                Add("scoped-command-menu", ProtocolConstants.ScopedCommandMenuVersion, path,
                    "Scoped command menus and native-only context actions require protocol version 137 or later.");
            if ((node.ContextActions?.Count ?? 0) != 0)
                Add(
                    "context-actions",
                    ProtocolConstants.ContextActionsVersion,
                    $"{path}.contextActions",
                    $"Context actions require protocol version {ProtocolConstants.ContextActionsVersion} or later.");
            if (node.IsCommandMenu is not null)
                Add("command-menu", ProtocolConstants.CommandMenuVersion, $"{path}.isCommandMenu",
                    "Command dropdowns require protocol version 115 or later.");
            if (node.Kind is not ViewNodeKind.Select &&
                (node.SelectOptions?.Count ?? 0) != 0)
                Add(
                    "anchored-select",
                    ProtocolConstants.AnchoredSelectVersion,
                    path,
                    $"Anchored Select requires protocol version {ProtocolConstants.AnchoredSelectVersion} or later.");
            if (node.ActionSurfacePresentation is not null)
                Add(
                    "poster-tile",
                    ProtocolConstants.PosterTileVersion,
                    $"{path}.actionSurfacePresentation",
                    $"Poster tiles require protocol version {ProtocolConstants.PosterTileVersion} or later.");
            var shortcuts = node.Shortcuts ?? [];
            for (var shortcutIndex = 0; shortcutIndex < shortcuts.Count; shortcutIndex++)
            {
                var shortcut = shortcuts[shortcutIndex];
                if (shortcut?.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld)
                    Add(
                        "held-button-action-repeat",
                        ProtocolConstants.HeldButtonActionRepeatVersion,
                        $"{path}.shortcuts[{shortcutIndex}].repeatPolicy",
                        $"Held-button action repeat requires protocol version {ProtocolConstants.HeldButtonActionRepeatVersion} or later.");
                if (shortcut?.Label is not null)
                    Add(
                        "controller-shortcut-label",
                        ProtocolConstants.ControllerShortcutLabelVersion,
                        $"{path}.shortcuts[{shortcutIndex}].label",
                        $"Controller shortcut labels require protocol version {ProtocolConstants.ControllerShortcutLabelVersion} or later.");
            }

            switch (node.Kind)
            {
                case ViewNodeKind.LoadingIndicator:
                    Add(
                        "loading-indicator",
                        ProtocolConstants.LoadingIndicatorVersion,
                        path,
                        $"LoadingIndicator requires protocol version {ProtocolConstants.LoadingIndicatorVersion} or later.");
                    break;
                case ViewNodeKind.Scroll:
                    if (node.ShowScrollbar is not null)
                        Add("scrollbar-visibility", ProtocolConstants.ScrollbarVisibilityVersion,
                            $"{path}.showScrollbar", "Scrollbar visibility requires protocol version 53 or later.");
                    Add(
                        "scroll-container",
                        ProtocolConstants.ScrollContainerVersion,
                        path,
                        $"Scroll requires protocol version {ProtocolConstants.ScrollContainerVersion} or later.");
                    if (node.ScrollNearStartActionId is not null ||
                        node.ScrollNearEndActionId is not null ||
                        node.ScrollPaginationThreshold is not null)
                    {
                        Add(
                            "scroll-pagination",
                            ProtocolConstants.ScrollPaginationVersion,
                            path,
                            $"Scroll pagination requires protocol version {ProtocolConstants.ScrollPaginationVersion} or later.");
                    }
                    if (node.CollectionResetGeneration is not null)
                        Add("collection-reset-generation", ProtocolConstants.CollectionResetGenerationVersion,
                            $"{path}.collectionResetGeneration", "Collection reset generations require protocol version 50 or later.");
                    if (node.CollectionGeneration is not null)
                        Add("collection-generation", ProtocolConstants.CollectionGenerationVersion,
                            $"{path}.collectionGeneration", "Collection generations require protocol version 49 or later.");
                    if (node.CollectionLoading is not null)
                        Add("collection-loading", ProtocolConstants.CollectionLoadingVersion,
                            $"{path}.collectionLoading", "Collection loading indicators require protocol version 48 or later.");
                    if (node.CollectionStartIndex is not null || node.CollectionNavigation is not null)
                        Add("collection-position", ProtocolConstants.CollectionPositionVersion,
                            $"{path}.collectionStartIndex", "Collection positions require protocol version 47 or later.");
                    if (node.CollectionAnchorKey is not null)
                        Add(
                            "cursor-collection-anchor",
                            ProtocolConstants.CursorCollectionVersion,
                            $"{path}.collectionAnchorKey",
                            $"Cursor collections require protocol version {ProtocolConstants.CursorCollectionVersion} or later.");
                    if (node.VirtualCollectionWindow is not null)
                        Add(
                            "virtual-collection-window",
                            ProtocolConstants.VirtualCollectionWindowVersion,
                            $"{path}.virtualCollectionWindow",
                            $"Virtual collection windows require protocol version {ProtocolConstants.VirtualCollectionWindowVersion} or later.");
                    break;
                case ViewNodeKind.RichText:
                    Add("rich-text", ProtocolConstants.RichTextVersion, path, "RichText requires protocol version 76 or later.");
                    if (node.Children?.Any(child => child?.Kind == ViewNodeKind.Image) == true)
                        Add("rich-text-images", ProtocolConstants.InlineRichImageVersion, path,
                            $"Inline rich-text images require protocol version {ProtocolConstants.InlineRichImageVersion} or later.");
                    break;
                case ViewNodeKind.Grid:
                    Add(
                        "responsive-grid",
                        ProtocolConstants.ResponsiveGridVersion,
                        path,
                        $"Grid requires protocol version {ProtocolConstants.ResponsiveGridVersion} or later.");
                    break;
                case ViewNodeKind.ActionSurface:
                    if (node.ActionId is null)
                        Add("reading-surface", ProtocolConstants.ReadingSurfaceVersion, path,
                            $"Read-only focus surfaces require protocol version {ProtocolConstants.ReadingSurfaceVersion} or later.");
                    if (ActionSurfaceContentBudget.RequiresExpandedBudget(node))
                        Add("action-surface-rich-text-budget", ProtocolConstants.ActionSurfaceRichTextBudgetVersion,
                            path, $"Expanded action-surface rich text requires protocol version {ProtocolConstants.ActionSurfaceRichTextBudgetVersion} or later.");
                    Add(
                        "action-surface",
                        ProtocolConstants.ActionSurfaceVersion,
                        path,
                        $"ActionSurface requires protocol version {ProtocolConstants.ActionSurfaceVersion} or later.");
                    break;
                case ViewNodeKind.Slider:
                    Add(
                        "slider",
                        ProtocolConstants.SliderVersion,
                        path,
                        $"Slider requires protocol version {ProtocolConstants.SliderVersion} or later.");
                    if (node.SliderInteractionMode is not null)
                        Add(
                            "slider-interaction-mode",
                            ProtocolConstants.SliderActivationVersion,
                            $"{path}.sliderInteractionMode",
                            $"Slider interaction modes require protocol version {ProtocolConstants.SliderActivationVersion} or later.");
                    break;
                case ViewNodeKind.TextEntry:
                    if (node.TextEntrySuggestions is not null)
                        Add("text-suggestions", ProtocolConstants.TextSuggestionsVersion, path, "Text suggestions require protocol 88 or later.");
                    if (node.TextEntrySuggestions is { } suggestions && TextSuggestionContract.UsesCustomTiming(suggestions))
                        Add("text-suggestion-timing", ProtocolConstants.TextSuggestionTimingVersion, path, "Configurable suggestion timing requires protocol 89 or later.");
                    if (node.TextEntryMaximumLength > ProtocolConstants.MaximumTextEntryLength)
                        Add("extended-text-entry", ProtocolConstants.ExtendedTextEntryVersion, path,
                            $"Extended text entry requires protocol version {ProtocolConstants.ExtendedTextEntryVersion} or later.");
                    Add(
                        "text-entry",
                        ProtocolConstants.TextEntryVersion,
                        path,
                        $"Text entry requires protocol version {ProtocolConstants.TextEntryVersion} or later.");
                    if (node.TextEntryInputKind is TextEntryInputKind.Integer or TextEntryInputKind.Decimal or TextEntryInputKind.Url or TextEntryInputKind.Email or TextEntryInputKind.Prose)
                        Add("text-entry-purpose",ProtocolConstants.TextEntryPurposeVersion,path,"Text-entry purposes require protocol 96 or later.");
                    if (node.TextEntryInputKind is not null)
                        Add(
                            "sensitive-text-entry",
                            ProtocolConstants.SensitiveTextEntryVersion,
                            $"{path}.textEntryInputKind",
                            $"Sensitive text entry requires protocol version {ProtocolConstants.SensitiveTextEntryVersion} or later.");
                    break;
                case ViewNodeKind.ModalLayer:
                    Add("modal-layer", ProtocolConstants.ModalLayerVersion, path,
                        "Widget modal layers require protocol version 55 or later.");
                    break;
                case ViewNodeKind.ControllerGlyph:
                    Add("controller-glyph", ProtocolConstants.ControllerGlyphVersion, path,
                        "Controller glyphs require protocol version 54 or later.");
                    break;
                case ViewNodeKind.WindowPreview:
                    Add("window-preview", ProtocolConstants.WindowPreviewVersion, path,
                        "WindowPreview requires protocol version 52 or later.");
                    break;
                case ViewNodeKind.MediaViewport:
                    Add(
                        "media-viewport",
                        ProtocolConstants.MediaViewportVersion,
                        path,
                        $"MediaViewport requires protocol version {ProtocolConstants.MediaViewportVersion} or later.");
                    break;
                case ViewNodeKind.MediaPlayer:
                    Add("media-player", ProtocolConstants.MediaPlayerVersion, path, "MediaPlayer requires protocol version 75 or later.");
                    break;
                case ViewNodeKind.CapturedMedia:
                    Add("captured-media", ProtocolConstants.CapturedMediaVersion, path, "CapturedMedia requires protocol version 67 or later.");
                    break;
                case ViewNodeKind.WebBrowser:
                    if (node.WebBrowser?.HostedSession is not null)
                        Add("web-session", ProtocolConstants.WebSessionVersion, path, "Hosted web session views require protocol version 83 or later.");
                    if (node.WebBrowser?.Options is { } browserOptions && browserOptions != new WebBrowserOptions())
                        Add("webapp", ProtocolConstants.WebAppVersion, path, "Webapp options require protocol version 81 or later.");
                    if (node.WebBrowser?.ProviderDocument is not null)
                        Add("provider-document", ProtocolConstants.ProviderDocumentVersion, path, "Restricted documents require protocol version 69 or later.");
                    Add("web-browser", ProtocolConstants.WebBrowserVersion, path,
                        "WebBrowser requires protocol version 66 or later.");
                    break;
                case ViewNodeKind.BackgroundSurface:
                    Add(
                        "background-surface",
                        ProtocolConstants.BackgroundSurfaceVersion,
                        path,
                        $"BackgroundSurface requires protocol version {ProtocolConstants.BackgroundSurfaceVersion} or later.");
                    break;
                case ViewNodeKind.FocusPresentationSurface:
                    Add(
                        "focus-associated-presentation",
                        ProtocolConstants.FocusAssociatedPresentationVersion,
                        path,
                        $"Focus-associated presentation requires protocol version {ProtocolConstants.FocusAssociatedPresentationVersion} or later.");
                    break;
                case ViewNodeKind.Select:
                    Add(
                        "anchored-select",
                        ProtocolConstants.AnchoredSelectVersion,
                        path,
                        $"Select requires protocol version {ProtocolConstants.AnchoredSelectVersion} or later.");
                    break;
            }

            if (node.FocusPresentation is not null)
                Add(
                    "focus-associated-presentation",
                    ProtocolConstants.FocusAssociatedPresentationVersion,
                    $"{path}.focusPresentation",
                    $"Focus-associated presentation requires protocol version {ProtocolConstants.FocusAssociatedPresentationVersion} or later.");
            if (node.DefaultFocusPresentation is not null)
                Add(
                    "focus-associated-presentation",
                    ProtocolConstants.FocusAssociatedPresentationVersion,
                    $"{path}.defaultFocusPresentation",
                    $"Focus-associated presentation requires protocol version {ProtocolConstants.FocusAssociatedPresentationVersion} or later.");

            if (node.CollectionItemKey is not null)
                Add(
                    "cursor-collection-item",
                    ProtocolConstants.CursorCollectionVersion,
                    $"{path}.collectionItemKey",
                    $"Cursor collection item keys require protocol version {ProtocolConstants.CursorCollectionVersion} or later.");
            if (node.ArtworkHandle is not null)
                Add(
                    "trusted-encoded-artwork",
                    ProtocolConstants.TrustedEncodedArtworkVersion,
                    $"{path}.artworkHandle",
                    $"Trusted encoded artwork handles require protocol version {ProtocolConstants.TrustedEncodedArtworkVersion} or later.");
            if (node.RetainLastPresentation is not null)
                Add("focus-presentation-retention", ProtocolConstants.FocusPresentationRetentionVersion,
                    $"{path}.retainLastPresentation", "Explicit focus-presentation retention requires protocol version 56 or later.");
            if (node.Transition is not null)
                Add("widget-transition", ProtocolConstants.WidgetTransitionVersion,
                    $"{path}.transition", "Widget transitions require protocol version 58 or later.");
            if (node.Transition?.Kind == WidgetTransitionKind.Page)
                Add("page-navigation", ProtocolConstants.PageNavigationVersion,
                    $"{path}.transition", "Page navigation requires protocol version 80 or later.");
            if (node.ModalFadeOnly is not null)
                Add("stationary-modal-fade", ProtocolConstants.ModalFadeOnlyVersion, path, "Stationary modal fades require protocol version 151 or later.");
            if (shortcuts.Any(shortcut => shortcut?.ShowOnFocus == true))
                Add("focused-shortcut-badge", ProtocolConstants.FocusedShortcutBadgeVersion, path, "Focused shortcut badges require protocol version 150 or later.");
            if (node.FocusSelectionMotion is not null)
                Add("focus-selection-motion", ProtocolConstants.NamedMotionVersion, $"{path}.focusSelectionMotion", "Inline selection motion requires protocol version 149 or later.");
            if (node.Transition?.Motion != null)
                Add("named-motion", ProtocolConstants.NamedMotionVersion, $"{path}.transition.motion", "Named motion requires protocol version 149 or later.");
            if (node.CollectionLayout is not null)
                Add("collection-layout", ProtocolConstants.CollectionLayoutVersion,
                    $"{path}.collectionLayout", "Collection realization requires protocol version 59 or later.");
            if (node.ForegroundBackgroundProcessKey is not null)
                Add("foreground-background", ProtocolConstants.ForegroundBackgroundVersion, path,
                    "A conditional foreground background requires protocol version 144 or later.");
            if (node.FocusBackgroundArtworkHandle is not null ||
                node.UsesFocusedDescendantArtwork is true)
                Add(
                    "focused-background-artwork",
                    ProtocolConstants.FocusedBackgroundArtworkVersion,
                    node.FocusBackgroundArtworkHandle is not null
                        ? $"{path}.focusBackgroundArtworkHandle"
                        : $"{path}.usesFocusedDescendantArtwork",
                    $"Focused descendant background artwork requires protocol version {ProtocolConstants.FocusedBackgroundArtworkVersion} or later.");
            if (ViewSnapshotValidator.IsValidInlinePng(node.ImageSource))
                Add(
                    "inline-png-image",
                    ProtocolConstants.InlinePngImageVersion,
                    $"{path}.imageSource",
                    $"Inline PNG images require protocol version {ProtocolConstants.InlinePngImageVersion} or later.");
            if (node.PackageIcon?.Catalog is not null || (node.SelectOptions ?? []).Any(option => option?.PackageIcon?.Catalog is not null))
                Add("catalog-svg-icon", ProtocolConstants.CatalogIconVersion, $"{path}.packageIcon", "Catalog icons require protocol version 82 or later.");
            if (node.PackageIcon is not null)
                Add(
                    "package-svg-icon",
                    ProtocolConstants.PackageSvgIconVersion,
                    $"{path}.packageIcon",
                    $"Package SVG icons require protocol version {ProtocolConstants.PackageSvgIconVersion} or later.");
            var selectOptions = node.SelectOptions ?? [];
            for (var index = 0; index < selectOptions.Count; index++)
                if (selectOptions[index]?.PackageIcon is not null)
                    Add(
                        "package-svg-icon",
                        ProtocolConstants.PackageSvgIconVersion,
                        $"{path}.selectOptions[{index}].packageIcon",
                        $"Package SVG icons require protocol version {ProtocolConstants.PackageSvgIconVersion} or later.");
            if (node.Glyph == WidgetGlyph.Headphones)
                Add("headphones-glyph", ProtocolConstants.HeadphonesGlyphVersion, $"{path}.glyph",
                    "Headphones require protocol version 152 or later.");
            if (node.Glyph == WidgetGlyph.RepeatOne)
                Add(
                    "repeat-one-glyph",
                    ProtocolConstants.RepeatOneGlyphVersion,
                    $"{path}.glyph",
                    $"Repeat One requires protocol version {ProtocolConstants.RepeatOneGlyphVersion} or later.");
            if (node.Glyph is { } actionGlyph && actionGlyph >= WidgetGlyph.Back)
                Add("common-action-glyph", ProtocolConstants.CommonActionGlyphVersion, $"{path}.glyph",
                    $"Common action icons require protocol version {ProtocolConstants.CommonActionGlyphVersion} or later.");
            if (node.Glyph is WidgetGlyph.ChevronLeft or WidgetGlyph.ChevronRight)
                Add("navigation-chevron-glyph", ProtocolConstants.TargetedCollectionPresentationVersion, $"{path}.glyph",
                    "Navigation chevrons require protocol version 122 or later.");
            if (node.FocusVisualTargetId is not null)
                Add("focus-visual-target", ProtocolConstants.TargetedCollectionPresentationVersion, $"{path}.focusVisualTargetId",
                    "Targeted focus decorations require protocol version 122 or later.");
            if(node.IsReadingGroup)
                Add("reading-group",ProtocolConstants.ReadingGroupVersion,path,
                    "Reading groups require protocol version 132 or later.");
            if (node.IsReadingGroup && node.Children?.Any(ReadingGroupContentContract.IsHorizontalViewport) == true)
                Add("reading-group-viewport", ProtocolConstants.ReadingGroupViewportVersion, path,
                    "Horizontally scrollable reading groups require protocol version 139 or later.");
            if(node.IndexedPreferredEntryKey is not null)
                Add("indexed-preferred-entry",ProtocolConstants.PreferredCollectionEntryVersion,$"{path}.indexedPreferredEntryKey",
                    "Preferred occurrence entry requires protocol version 130 or later.");
            if(node.IndexedDirectionalEntry!=IndexedDirectionalEntryMode.Remembered)
                Add("indexed-directional-entry",ProtocolConstants.DirectionalCollectionEntryVersion,$"{path}.indexedDirectionalEntry",
                    "Visible-edge indexed entry requires protocol version 125 or later.");
            if (node.DirectionalAnchor is not null && node.Kind == ViewNodeKind.Scroll)
                Add("scroll-container-anchor", ProtocolConstants.ScrollContainerAnchorVersion, path,
                    "Anchoring directional moves in a scroll container requires protocol version 145 or later.");
            else if (node.DirectionalAnchor is not null)
                Add("directional-scroll-anchor", ProtocolConstants.DirectionalScrollAnchorVersion, path,
                    "Directional scroll anchors require protocol version 143 or later.");
            if (node.IndexedCollection?.ObservesBoundaries==true || node.CollectionBoundaries is not null)
                Add("indexed-boundary-observation", ProtocolConstants.TargetedCollectionPresentationVersion, $"{path}.collectionBoundaries",
                    "Indexed boundary observation requires protocol version 122 or later.");
            for (var index = 0; index < selectOptions.Count; index++)
                if (selectOptions[index]?.Glyph is { } optionGlyph && optionGlyph >= WidgetGlyph.Back)
                    Add("common-action-glyph", ProtocolConstants.CommonActionGlyphVersion, $"{path}.selectOptions[{index}].glyph",
                        $"Common action icons require protocol version {ProtocolConstants.CommonActionGlyphVersion} or later.");
            for (var index = 0; index < selectOptions.Count; index++)
                if (selectOptions[index]?.Glyph == WidgetGlyph.Headphones)
                    Add("headphones-glyph", ProtocolConstants.HeadphonesGlyphVersion, $"{path}.selectOptions[{index}].glyph",
                        "Headphones require protocol version 152 or later.");
            for (var index = 0; index < selectOptions.Count; index++)
                if (selectOptions[index]?.Glyph is WidgetGlyph.ChevronLeft or WidgetGlyph.ChevronRight)
                    Add("navigation-chevron-glyph", ProtocolConstants.TargetedCollectionPresentationVersion, $"{path}.selectOptions[{index}].glyph",
                        "Navigation chevrons require protocol version 122 or later.");
            if (node.Glyph is WidgetGlyph.Rewind or WidgetGlyph.FastForward)
                Add(
                    "semantic-seek-glyph",
                    ProtocolConstants.SemanticSeekGlyphVersion,
                    $"{path}.glyph",
                    $"Rewind and Fast Forward require protocol version {ProtocolConstants.SemanticSeekGlyphVersion} or later.");
            if (node.Glyph == WidgetGlyph.Fullscreen)
                Add(
                    "fullscreen-glyph",
                    ProtocolConstants.FullscreenGlyphVersion,
                    $"{path}.glyph",
                    $"Fullscreen requires protocol version {ProtocolConstants.FullscreenGlyphVersion} or later.");
            for (var index = 0; index < selectOptions.Count; index++)
                if (selectOptions[index]?.Glyph == WidgetGlyph.Fullscreen)
                    Add(
                        "fullscreen-glyph",
                        ProtocolConstants.FullscreenGlyphVersion,
                        $"{path}.selectOptions[{index}].glyph",
                        $"Fullscreen requires protocol version {ProtocolConstants.FullscreenGlyphVersion} or later.");

            var children = node.Children ?? [];
            if (node.FocusPresentation is not null)
                Visit(node.FocusPresentation, $"{path}.focusPresentation", depth + 1,
                    scope, inferDeferredFocusGroupEntry);
            if (node.DefaultFocusPresentation is not null)
                Visit(node.DefaultFocusPresentation, $"{path}.defaultFocusPresentation", depth + 1,
                    scope, inferDeferredFocusGroupEntry);
            for (var index = 0; index < children.Count; index++)
                Visit(children[index], $"{path}.children[{index}]", depth + 1,
                    scope, inferDeferredFocusGroupEntry, inReadingGroup || node.IsReadingGroup);
        }

        void Add(string feature, int version, string path, string message) =>
            requirements.Add(new(feature, version, path, message));
    }
}
