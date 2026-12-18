using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class ProtocolVersionRequirementsTests
{
    private const string InlinePng =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJ" +
        "AAAADUlEQVR42mP8z8BQDwAFgwJ/lK3Q7wAAAABJRU5ErkJggg==";

    public static Task ReplayTrayHintsFollowRecorderState()
    {
        var off = new CaptureReplayStatus(10, 0, new(), CaptureReplayPhase.Off);
        var idle = TrayReplayState.From(off);
        Equal(new TrayCaptureCommand("capture.replay.start", Revision: 10), idle.CommandFor("capture.replay.start")!);
        True(!idle.CanSave && !idle.CanStop, "Offered a save or stop while off.");
        var live = off with { Settings = new() { Enabled = true }, SessionId = "recording", Phase = CaptureReplayPhase.Recording };
        True(!TrayReplayState.From(live).CanSave, "An empty buffer was offered for saving.");
        live = live with { BufferedDurationSeconds = 2 };
        var buffered = TrayReplayState.From(live);
        Equal(new TrayCaptureCommand("capture.replay.save", "recording"), buffered.CommandFor("capture.replay.save")!);
        Equal(buffered, TrayReplayState.From(live with { Revision = 400, BufferedDurationSeconds = 60 }));
        True(TrayReplayState.From(live with { Phase = CaptureReplayPhase.Paused }).CanSave, "Paused buffer lost its save action.");
        True(!TrayReplayState.From(live with { Saving = true }).CanSave, "Offered a concurrent save.");
        True(!TrayReplayState.From(live with { Phase = CaptureReplayPhase.Stopping }).CanStop, "Offered a duplicate stop.");
        True(!TrayReplayState.From(off with { Issue = CaptureReplayIssue.HostUnavailable }).CanStart, "Unavailable recorder offers Start.");
        var transport = new TrayActionDefinition("play", "Play") { Dock = new(WidgetGlyph.Play, 0) { PlayingGlyph = WidgetGlyph.Pause } };
        True(TrayActionContract.ValidDefinitions([transport]), "Valid dock button rejected.");
        True(!TrayActionContract.ValidDefinitions([transport, transport with { Id = "other" }]), "Duplicate dock position.");
        True(!TrayActionContract.ValidDefinitions([transport with { Dock = new(WidgetGlyph.Save, 3) }]), "Unbounded control row.");
        True(!TrayActionContract.ValidDefinitions([transport with { Dock = new(WidgetGlyph.Save, 0) { Caption = "Invalid\ntext" } }]), "Invalid caption.");
        True(!TrayActionContract.ValidDefinitions([new("one", "One") { StatusOperation = "capture.replay.save" }]), "Resident action accepted a preparation hint.");
        True(!TrayActionContract.ValidDefinitions([new("one", "One") { WakeOnInvoke = true, StatusOperation = "invalid" }]), "Unknown status operation accepted.");
        return Task.CompletedTask;
    }

    public static Task SdkSnapshotsUseSharedMaximum()
    {
        var baseline = new WidgetView(UI.Text("Ready", "root"))
            .CreateSnapshot("requirements.baseline", 1);
        Equal(ProtocolConstants.BaselineVersion, baseline.ProtocolVersion);
        var live = new WidgetView(UI.Text("Ready for review", "status") with { AnnounceChanges = true })
            .CreateSnapshot("requirements.status", 1);
        Equal(ProtocolConstants.LiveStatusTextVersion, live.ProtocolVersion);
        True(SnapshotJson.Deserialize(SnapshotJson.Serialize(live)).Root.AnnounceChanges, "The status lost its announcement setting");
        True(ViewSnapshotValidator.Validate(live with { ProtocolVersion = live.ProtocolVersion - 1 }).Any(error => error.Code == "feature_requires_version"),
            "An older host was asked to render live status");
        var offered = new WidgetView(UI.Text("Ready", "root"), QuickActions:
            [new WidgetQuickAction(ControllerButton.X, "play", "Play") { TrayOffer = new("play", "current-device") }])
            .CreateSnapshot("requirements.tray", 1);
        Equal(ProtocolConstants.TrayActionOfferVersion, offered.ProtocolVersion);
        foreach (var state in new[]{false, true})
        {
            var toggle = new WidgetView(UI.Text("Ready","root"), QuickActions:
                [offered.QuickActions.Single() with { DockSelected = state }]).CreateSnapshot("requirements.toggle", 1);
            Equal(ProtocolConstants.DockSelectionVersion, toggle.ProtocolVersion);
            Equal(state, SnapshotJson.Deserialize(SnapshotJson.Serialize(toggle)).QuickActions.Single().DockSelected!.Value);
            True(ViewSnapshotValidator.Validate(toggle with { ProtocolVersion = ProtocolConstants.DockSelectionVersion - 1 })
                .Any(e => e.Code == "feature_requires_version"), "Unguarded dock action state");
            True(ViewSnapshotValidator.Validate(toggle with { QuickActions = [toggle.QuickActions.Single() with { TrayOffer = null }] })
                .Any(e => e.Code == "invalid_dock_selection"), "A toggle without a tray offer was accepted");
        }
        True(!TrayActionContract.ValidDefinitions([new("one", "One", "two"), new("two", "Two", "one")]), "Circular fallback accepted.");
        True(!TrayActionContract.ValidDefinitions([new("one", "One"), new("one", "Duplicate")]), "Duplicate tray action accepted.");

        var combined = new WidgetView(
            UI.Stack("root", UI.Text("Ready", "status")),
            QuickActions:
            [
                new(
                    ControllerButton.X,
                    "refresh",
                    "Refresh",
                    new("network.status", "refresh")),
            ],
            Surface: new()
            {
                WidthMode = WidgetSurfaceAxisMode.Content,
                HeightMode = WidgetSurfaceAxisMode.FillAvailable,
            }).CreateSnapshot("requirements.maximum", 2);
        Equal(ProtocolConstants.SurfaceAxisSizingVersion, combined.ProtocolVersion);

        var pinnedOnlySelect = new WidgetView(UI.Text("Ordinary", "ordinary"))
        {
            PinnedLayouts =
            [
                WidgetView.PinnedLayout(
                    "select", "Select", new WidgetSurfaceHints
                    {
                        PreferredWidth = 320,
                        PreferredHeight = 180,
                        MinimumWidth = 240,
                        MinimumHeight = ProtocolConstants.MinimumSurfaceHeight,
                    },
                    UI.Stack("select.root",
                        UI.Select("Output",
                            [new SelectOption("speakers", "Speakers", "output.speakers", true)],
                            "select.output")),
                    initialFocusId: "select.output"),
            ],
        };
        var dockView = pinnedOnlySelect with
        {
            PinnedLayouts = [pinnedOnlySelect.PinnedLayouts.Single() with { Dock = new(300) }],
        };
        var dockSnapshot = dockView.CreateSnapshot("requirements.dock", 4);
        Equal(ProtocolConstants.DockPresentationVersion, dockSnapshot.ProtocolVersion);
        Equal(0, ViewSnapshotValidator.Validate(dockSnapshot).Count);
        foreach (var width in new[] { double.NaN, double.PositiveInfinity, 200, 4096 })
        {
            var bad = dockSnapshot with { PinnedLayouts = [dockSnapshot.PinnedLayouts.Single() with { Dock = new(width) }] };
            Equal(true, ViewSnapshotValidator.Validate(bad).Any(issue => issue.Code == "invalid_dock_presentation"));
        }
        var pinnedSnapshot = pinnedOnlySelect.CreateSnapshot(
            "requirements.pinned-select", 3);
        Equal(ProtocolConstants.AnchoredSelectVersion, pinnedSnapshot.ProtocolVersion);
        Equal(0, ViewSnapshotValidator.Validate(pinnedSnapshot).Count,
            "A pinned-only Select did not admit at its calculated outer protocol version.");

        return Task.CompletedTask;
    }

    public static Task RawSnapshotsUseCompleteRequirementMatrix()
    {
        var cases = new RequirementCase[]
        {
            new("embedded media session", "embedded-media-session",
                ProtocolConstants.EmbeddedMediaSessionVersion,
                "$.embeddedMediaSession", snapshot => snapshot with
                {
                    EmbeddedMediaSession = new()
                    {
                        Id = "media",
                        AccessibleName = "Neutral media",
                        EntryAsset = "media/index.html",
                        Surface = new()
                        {
                            PreferredWidth = 760,
                            PreferredHeight = 425,
                            MinimumWidth = 320,
                            MinimumHeight = 180,
                        },
                        AspectRatio = 16.0 / 9.0,
                        Resources =
                        [
                            new() { Path = "media/index.html", ContentType = "text/html" },
                        ],
                    },
                }),
            new("surface hints", "surface-hints", ProtocolConstants.SurfaceHintsVersion,
                "$.surface", snapshot => snapshot with { Surface = new() }),
            new("surface width policy", "surface-axis-sizing", ProtocolConstants.SurfaceAxisSizingVersion,
                "$.surface", snapshot => snapshot with
                {
                    Surface = new() { WidthMode = WidgetSurfaceAxisMode.Content },
                }),
            new("surface height policy", "surface-axis-sizing", ProtocolConstants.SurfaceAxisSizingVersion,
                "$.surface", snapshot => snapshot with
                {
                    Surface = new() { HeightMode = WidgetSurfaceAxisMode.FillAvailable },
                }),
            new("dashboard capability", "dashboard-capability-authority",
                ProtocolConstants.DashboardGestureAuthorityVersion,
                "$.quickActions[0].capability", snapshot => snapshot with
                {
                    QuickActions =
                    [
                        new(ControllerButton.X, "refresh", "Refresh",
                            new("network.status", "refresh")),
                    ],
                }),
            NodeCase("scroll", "scroll-container", ProtocolConstants.ScrollContainerVersion,
                Scroll(Text("item"))),
            NodeCase("pagination near-start", "scroll-pagination",
                ProtocolConstants.ScrollPaginationVersion,
                Scroll(Text("item")) with { ScrollNearStartActionId = "load.before" }),
            NodeCase("pagination near-end", "scroll-pagination",
                ProtocolConstants.ScrollPaginationVersion,
                Scroll(Text("item")) with { ScrollNearEndActionId = "load.after" }),
            NodeCase("pagination threshold", "scroll-pagination",
                ProtocolConstants.ScrollPaginationVersion,
                Scroll(Text("item")) with { ScrollPaginationThreshold = 2 }),
            NodeCase("slider", "slider", ProtocolConstants.SliderVersion, Slider()),
            NodeCase("slider interaction", "slider-interaction-mode",
                ProtocolConstants.SliderActivationVersion,
                Slider() with { SliderInteractionMode = SliderInteractionMode.ActivateToAdjust },
                "$.root.children[0].sliderInteractionMode"),
            NodeCase("loading", "loading-indicator", ProtocolConstants.LoadingIndicatorVersion,
                new()
                {
                    Id = "loading",
                    Kind = ViewNodeKind.LoadingIndicator,
                    AccessibilityLabel = "Loading",
                    IndicatorSize = LoadingIndicatorSize.Standard,
                }),
            NodeCase("inline PNG image", "inline-png-image",
                ProtocolConstants.InlinePngImageVersion,
                new()
                {
                    Id = "image",
                    Kind = ViewNodeKind.Image,
                    AccessibilityLabel = "Artwork",
                    ImageSource = InlinePng,
                    ImageFit = ImageFit.Contain,
                }, "$.root.children[0].imageSource"),
            NodeCase("inline PNG button", "inline-png-image",
                ProtocolConstants.InlinePngImageVersion,
                Button() with { ImageSource = InlinePng, ImageFit = ImageFit.Contain },
                "$.root.children[0].imageSource"),
            NodeCase("action surface", "action-surface", ProtocolConstants.ActionSurfaceVersion,
                new()
                {
                    Id = "surface",
                    Kind = ViewNodeKind.ActionSurface,
                    ActionId = "open",
                    AccessibilityLabel = "Open item",
                    ActionSurfaceOrientation = ActionSurfaceOrientation.Horizontal,
                    Children = [Text("surface-text")],
                }),
            NodeCase("controller shortcut label", "controller-shortcut-label",
                ProtocolConstants.ControllerShortcutLabelVersion,
                new()
                {
                    Id = "shortcut.scope",
                    Kind = ViewNodeKind.Stack,
                    Shortcuts =
                    [
                        new ControllerShortcut(
                            ControllerButton.X, "shortcut.invoke", Label: "Invoke"),
                    ],
                }, "$.root.children[0].shortcuts[0].label"),
            NodeCase("poster tile", "poster-tile", ProtocolConstants.PosterTileVersion,
                new()
                {
                    Id = "poster",
                    Kind = ViewNodeKind.ActionSurface,
                    ActionId = "open.poster",
                    AccessibilityLabel = "Open poster",
                    ActionSurfaceOrientation = ActionSurfaceOrientation.Vertical,
                    ActionSurfacePresentation = ActionSurfacePresentation.Poster,
                    Children =
                    [
                        new ViewNode
                        {
                            Id = "poster.content",
                            Kind = ViewNodeKind.Stack,
                            Children = [Text("poster-title")],
                        },
                    ],
                }, "$.root.children[0].actionSurfacePresentation"),
            NodeCase("background surface", "background-surface",
                ProtocolConstants.BackgroundSurfaceVersion,
                new()
                {
                    Id = "background",
                    Kind = ViewNodeKind.BackgroundSurface,
                    Children = [Text("background-content")],
                }),
            NodeCase("focused background artwork", "focused-background-artwork",
                ProtocolConstants.FocusedBackgroundArtworkVersion,
                Button() with { FocusBackgroundArtworkHandle = "artwork.focused" },
                "$.root.children[0].focusBackgroundArtworkHandle"),
            NodeCase("focused background surface", "focused-background-artwork",
                ProtocolConstants.FocusedBackgroundArtworkVersion,
                new()
                {
                    Id = "focused-background",
                    Kind = ViewNodeKind.BackgroundSurface,
                    UsesFocusedDescendantArtwork = true,
                    Children = [Button()],
                }, "$.root.children[0].usesFocusedDescendantArtwork"),
            NodeCase("focus presentation surface", "focus-associated-presentation",
                ProtocolConstants.FocusAssociatedPresentationVersion,
                new()
                {
                    Id = "focus-surface",
                    Kind = ViewNodeKind.FocusPresentationSurface,
                    DefaultFocusPresentation = Text("focus-default"),
                    Children = [Button()],
                }),
            NodeCase("focus presentation source", "focus-associated-presentation",
                ProtocolConstants.FocusAssociatedPresentationVersion,
                new()
                {
                    Id = "focus-source-surface",
                    Kind = ViewNodeKind.FocusPresentationSurface,
                    DefaultFocusPresentation = Text("focus-source-default"),
                    Children =
                    [
                        Button() with
                        {
                            FocusPresentation = Text("focus-source-fragment"),
                        },
                    ],
                }, "$.root.children[0].children[0].focusPresentation"),
            NodeCase("scoped command menu", "scoped-command-menu", ProtocolConstants.ScopedCommandMenuVersion,
                new() { Id = "toolbar", Kind = ViewNodeKind.Select, Text = "Menu", IsCommandMenu = true,
                    ContextMenuButton = ControllerButton.Menu, SelectOptions = [new("settings", "Settings", "settings", false)] }),
            NodeCase("native-only row menu", "scoped-command-menu", ProtocolConstants.ScopedCommandMenuVersion,
                new() { Id = "card", Kind = ViewNodeKind.ActionSurface, AccessibilityLabel = "Capture", ActionId = "open",
                    ActionSurfaceOrientation = ActionSurfaceOrientation.Horizontal, Children = [Text("name")],
                    NativeContextMenuOnly = true, ContextActions = [new("favorite", "Favorite")] }),
            NodeCase("anchored select", "anchored-select",
                ProtocolConstants.AnchoredSelectVersion,
                new()
                {
                    Id = "density",
                    Kind = ViewNodeKind.Select,
                    Text = "Density: Compact",
                    AccessibilityValue = "Compact",
                    SelectOptions =
                    [
                        new WidgetSelectOption(
                            "compact", "Compact", "density.compact", true),
                    ],
                }),
            NodeCase("responsive grid", "responsive-grid", ProtocolConstants.ResponsiveGridVersion,
                new()
                {
                    Id = "grid",
                    Kind = ViewNodeKind.Grid,
                    GridMinimumColumnWidth = 100,
                    Children = [Text("grid-text")],
                }),
            NodeCase("responsive visibility", "responsive-visibility",
                ProtocolConstants.ResponsiveVisibilityVersion,
                Text("conditional") with { VisibleWhen = ResponsiveVisibility.ExpandedOnly },
                "$.root.children[0].visibleWhen"),
            NodeCase("repeat one icon", "repeat-one-glyph",
                ProtocolConstants.RepeatOneGlyphVersion,
                new()
                {
                    Id = "repeat",
                    Kind = ViewNodeKind.Icon,
                    Glyph = WidgetGlyph.RepeatOne,
                    AccessibilityLabel = "Repeat one",
                }, "$.root.children[0].glyph"),
            NodeCase("repeat one button", "repeat-one-glyph",
                ProtocolConstants.RepeatOneGlyphVersion,
                Button() with { Glyph = WidgetGlyph.RepeatOne },
                "$.root.children[0].glyph"),
            NodeCase("rewind icon", "semantic-seek-glyph",
                ProtocolConstants.SemanticSeekGlyphVersion,
                new()
                {
                    Id = "rewind",
                    Kind = ViewNodeKind.Icon,
                    Glyph = WidgetGlyph.Rewind,
                    AccessibilityLabel = "Rewind",
                }, "$.root.children[0].glyph"),
            NodeCase("fast forward button", "semantic-seek-glyph",
                ProtocolConstants.SemanticSeekGlyphVersion,
                Button() with { Glyph = WidgetGlyph.FastForward },
                "$.root.children[0].glyph"),
            NodeCase("fullscreen button", "fullscreen-glyph",
                ProtocolConstants.FullscreenGlyphVersion,
                Button() with { Glyph = WidgetGlyph.Fullscreen },
                "$.root.children[0].glyph"),
            NodeCase("share action glyph", "common-action-glyph", ProtocolConstants.CommonActionGlyphVersion,
                Button() with { Glyph = WidgetGlyph.Share }, "$.root.children[0].glyph"),
            NodeCase("navigation left chevron", "navigation-chevron-glyph", ProtocolConstants.TargetedCollectionPresentationVersion,
                Button() with { Glyph = WidgetGlyph.ChevronLeft }, "$.root.children[0].glyph"),
            NodeCase("headphones action glyph", "headphones-glyph", ProtocolConstants.HeadphonesGlyphVersion,
                Button() with { Glyph = WidgetGlyph.Headphones }, "$.root.children[0].glyph"),
            NodeCase("headphones Select action glyph", "headphones-glyph", ProtocolConstants.HeadphonesGlyphVersion,
                new() { Id = "audio-select", Kind = ViewNodeKind.Select, Text = "Output", ActionId = "output.changed",
                    AccessibilityLabel = "Output", SelectOptions = [new("headphones", "Headphones", "output.headphones", true, WidgetGlyph.Headphones)] },
                "$.root.children[0].selectOptions[0].glyph"),
            NodeCase("folder Select action glyph", "common-action-glyph", ProtocolConstants.CommonActionGlyphVersion,
                new() { Id = "folder-select", Kind = ViewNodeKind.Select, Text = "Folder", ActionId = "folder.changed",
                    AccessibilityLabel = "Folder", SelectOptions = [new("folder", "Folder", "folder.open", true, WidgetGlyph.Folder)] },
                "$.root.children[0].selectOptions[0].glyph"),
            NodeCase("fullscreen Select option", "fullscreen-glyph",
                ProtocolConstants.FullscreenGlyphVersion,
                new()
                {
                    Id = "fullscreen-select",
                    Kind = ViewNodeKind.Select,
                    Text = "Mode",
                    ActionId = "mode.changed",
                    AccessibilityLabel = "Mode",
                    SelectOptions =
                    [
                        new("fullscreen", "Fullscreen", "mode.fullscreen", true,
                            WidgetGlyph.Fullscreen),
                    ],
                }, "$.root.children[0].selectOptions[0].glyph"),
            NodeCase("focus persistence", "focus-persistence",
                ProtocolConstants.FocusPersistenceVersion,
                Button() with { FocusPersistenceId = "logical.primary" },
                "$.root.children[0].focusPersistenceId"),
            NodeCase("collection anchor", "cursor-collection-anchor",
                ProtocolConstants.CursorCollectionVersion,
                CursorCollection(), "$.root.children[0].collectionAnchorKey"),
            NodeCase("collection item", "cursor-collection-item",
                ProtocolConstants.CursorCollectionVersion,
                CursorCollection(), "$.root.children[0].children[0].collectionItemKey"),
            NodeCase("image artwork handle", "trusted-encoded-artwork",
                ProtocolConstants.TrustedEncodedArtworkVersion,
                new()
                {
                    Id = "artwork",
                    Kind = ViewNodeKind.Image,
                    ArtworkHandle = "artwork.1",
                    ImageFit = ImageFit.Cover,
                    AccessibilityLabel = "Artwork",
                }, "$.root.children[0].artworkHandle"),
            NodeCase("button artwork handle", "trusted-encoded-artwork",
                ProtocolConstants.TrustedEncodedArtworkVersion,
                Button() with { ArtworkHandle = "artwork.1", ImageFit = ImageFit.Contain },
                "$.root.children[0].artworkHandle"),
            NodeCase("text entry", "text-entry", ProtocolConstants.TextEntryVersion,
                new()
                {
                    Id = "entry",
                    Kind = ViewNodeKind.TextEntry,
                    ActionId = "entry.commit",
                    AccessibilityLabel = "Search",
                    TextEntryValue = "",
                    TextEntryPlaceholder = "Search",
                    TextEntryMaximumLength = 32,
                }),
            NodeCase("sensitive text entry", "sensitive-text-entry",
                ProtocolConstants.SensitiveTextEntryVersion,
                new()
                {
                    Id = "credential",
                    Kind = ViewNodeKind.TextEntry,
                    ActionId = "credential.commit",
                    AccessibilityLabel = "Enter access key",
                    TextEntryValue = "",
                    TextEntryPlaceholder = "Enter access key",
                    TextEntryMaximumLength = 64,
                    TextEntryInputKind = TextEntryInputKind.Sensitive,
                }, "$.root.children[0].textEntryInputKind"),
            NodeCase("virtual collection window", "virtual-collection-window",
                ProtocolConstants.VirtualCollectionWindowVersion,
                CursorCollection() with
                {
                    VirtualCollectionWindow = new()
                    {
                        RequestGeneration = 1,
                        Change = VirtualCollectionWindowChange.Replace,
                        FirstItemIndex = 0,
                        TotalItemCount = 1,
                        HasBefore = false,
                        HasAfter = false,
                        EstimatedItemExtent = 44,
                    },
                }, "$.root.children[0].virtualCollectionWindow"),
        };

        foreach (var requirementCase in cases)
        {
            var snapshot = requirementCase.Create(BaselineSnapshot());
            var requirements = ProtocolVersionRequirements.Calculate(snapshot);
            Equal(requirementCase.Version, requirements.RequiredVersion,
                $"{requirementCase.Name} chose the wrong maximum version.");
            True(requirements.Requirements.Any(requirement =>
                    requirement.Feature == requirementCase.Feature &&
                    requirement.Version == requirementCase.Version &&
                    requirement.Path == requirementCase.Path),
                $"{requirementCase.Name} omitted exact requirement provenance.");
            if (requirementCase.Feature == "anchored-select" &&
                snapshot.Root.Children.Any(node => node.Kind is ViewNodeKind.Select))
                Equal(1, requirements.Requirements.Count(requirement =>
                    requirement.Feature == "anchored-select"),
                    "valid Select emitted duplicate anchored-select requirements.");

            var tooOld = snapshot with { ProtocolVersion = requirementCase.Version - 1 };
            var oldErrors = ViewSnapshotValidator.Validate(tooOld);
            True(oldErrors.Any(error =>
                    error.Code == "feature_requires_version" &&
                    error.Path == requirementCase.Path &&
                    error.Message.Contains(
                        $"version {requirementCase.Version} or later", StringComparison.Ordinal)),
                $"{requirementCase.Name} did not fail at its exact raw-snapshot path.");

            var admitted = snapshot with { ProtocolVersion = requirementCase.Version };
            True(!ViewSnapshotValidator.Validate(admitted).Any(error =>
                    error.Code == "feature_requires_version"),
                $"{requirementCase.Name} did not pass version admission at its requirement.");
        }

        var baselineRequirements = ProtocolVersionRequirements.Calculate(BaselineSnapshot());
        Equal(ProtocolConstants.BaselineVersion, baselineRequirements.RequiredVersion);
        Equal(0, baselineRequirements.Requirements.Count);

        VerifyEveryContainerPath();
        VerifyMaximumOfMany();
        return Task.CompletedTask;
    }

    private static void VerifyEveryContainerPath()
    {
        var nested = new ViewNode
        {
            Id = "row",
            Kind = ViewNodeKind.Row,
            Children =
            [
                Scroll(new ViewNode
                {
                    Id = "grid",
                    Kind = ViewNodeKind.Grid,
                    GridMinimumColumnWidth = 100,
                    Children =
                    [
                        new ViewNode
                        {
                            Id = "surface",
                            Kind = ViewNodeKind.ActionSurface,
                            ActionId = "open",
                            AccessibilityLabel = "Open",
                            ActionSurfaceOrientation = ActionSurfaceOrientation.Vertical,
                            Children =
                            [
                                new ViewNode
                                {
                                    Id = "nested-loading",
                                    Kind = ViewNodeKind.LoadingIndicator,
                                    AccessibilityLabel = "Loading",
                                    IndicatorSize = LoadingIndicatorSize.Compact,
                                    VisibleWhen = ResponsiveVisibility.ExpandedOnly,
                                },
                            ],
                        },
                    ],
                }),
            ],
        };
        var requirements = ProtocolVersionRequirements.Calculate(SnapshotWith(nested));
        True(requirements.Requirements.Any(requirement =>
                requirement.Feature == "loading-indicator" &&
                requirement.Path ==
                    "$.root.children[0].children[0].children[0].children[0].children[0]"),
            "The shared traversal skipped a legal nested container path.");
        Equal(ProtocolConstants.ResponsiveVisibilityVersion, requirements.RequiredVersion);
    }

    private static void VerifyMaximumOfMany()
    {
        var snapshot = BaselineSnapshot() with
        {
            Surface = new() { WidthMode = WidgetSurfaceAxisMode.Content },
            QuickActions =
            [
                new(ControllerButton.X, "refresh", "Refresh",
                    new("network.status", "refresh")),
            ],
            Root = Root(
                Slider() with { SliderInteractionMode = SliderInteractionMode.ActivateToAdjust },
                CursorCollection() with
                {
                    VirtualCollectionWindow = new()
                    {
                        RequestGeneration = 1,
                        Change = VirtualCollectionWindowChange.Replace,
                        FirstItemIndex = 0,
                        TotalItemCount = 1,
                        HasBefore = false,
                        HasAfter = false,
                        EstimatedItemExtent = 44,
                    },
                }),
        };
        var requirements = ProtocolVersionRequirements.Calculate(snapshot);
        Equal(ProtocolConstants.VirtualCollectionWindowVersion, requirements.RequiredVersion);
        True(requirements.Requirements.Select(requirement => requirement.Version).Distinct().Count() >= 6,
            "The representative combined tree did not retain all lower-version provenance.");
    }

    private static RequirementCase NodeCase(
        string name,
        string feature,
        int version,
        ViewNode node,
        string path = "$.root.children[0]") =>
        new(name, feature, version, path, snapshot => snapshot with { Root = Root(node) });

    private static ViewSnapshot BaselineSnapshot() => new()
    {
        ProtocolVersion = ProtocolConstants.BaselineVersion,
        Sequence = 1,
        WidgetInstanceId = "requirements.raw",
        ActiveInputScopeId = "root",
        Root = Root(Text("baseline")),
    };

    private static ViewSnapshot SnapshotWith(ViewNode child) =>
        BaselineSnapshot() with { Root = Root(child) };

    private static ViewNode Root(params ViewNode[] children) => new()
    {
        Id = "root",
        Kind = ViewNodeKind.Stack,
        Children = children,
    };

    private static ViewNode Text(string id) => new()
    {
        Id = id,
        Kind = ViewNodeKind.Text,
        Text = "Text",
    };

    private static ViewNode Button() => new()
    {
        Id = "button",
        Kind = ViewNodeKind.Button,
        Text = "Button",
        ActionId = "button.invoke",
        AccessibilityLabel = "Button",
    };

    private static ViewNode Slider() => new()
    {
        Id = "slider",
        Kind = ViewNodeKind.Slider,
        AccessibilityLabel = "Volume",
        AccessibilityValue = "50 percent",
        Minimum = 0,
        Maximum = 100,
        Value = 50,
        Step = 1,
        ValueChangedActionId = "volume.change",
    };

    private static ViewNode Scroll(params ViewNode[] children) => new()
    {
        Id = "scroll",
        Kind = ViewNodeKind.Scroll,
        ScrollAxis = ScrollAxis.Vertical,
        Children = children,
    };

    private static ViewNode CursorCollection() => Scroll(
        Text("item") with { CollectionItemKey = "item.1" }) with
    {
        CollectionAnchorKey = "item.1",
    };

    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(
                message ?? $"Expected '{expected}', got '{actual}'.");
    }

    private sealed record RequirementCase(
        string Name,
        string Feature,
        int Version,
        string Path,
        Func<ViewSnapshot, ViewSnapshot> Create);
}
