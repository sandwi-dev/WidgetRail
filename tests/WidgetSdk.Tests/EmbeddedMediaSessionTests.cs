using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.Samples.EmbeddedMediaWidget;
using WidgetRail.EmbeddedMediaAdapterConformance;

internal static class EmbeddedMediaSessionTests
{
    internal static async Task Run()
    {
        await PlaybackEventPublicationComposesWithStateOwnersAsync();
        var media = Valid("primary-media");
        var view = new WidgetView(
            UI.Stack(
                "root",
                UI.Text("Fixture", "title"),
                UI.MediaViewport(media, "media-viewport"),
                UI.Text("Native controls", "controls")),
            ActiveInputScopeId: "root")
        {
            EmbeddedMediaSession = media,
        };
        var snapshot = view.CreateSnapshot("fixture.instance", 4);
        Equal(ProtocolConstants.EmbeddedMediaSessionVersion, snapshot.ProtocolVersion);
        Equal("primary-media", snapshot.EmbeddedMediaSession?.Id);
        Equal(ViewNodeKind.MediaViewport, snapshot.Root.Children[1].Kind);
        Equal("primary-media", snapshot.Root.Children[1].MediaSessionId);
        var roundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
        Equal("media/adapter.html", roundTrip.EmbeddedMediaSession?.EntryAsset);
        Equal(2, roundTrip.EmbeddedMediaSession?.Resources.Count);
        Equal("primary-media", roundTrip.Root.Children[1].MediaSessionId);
        var playback = Valid("primary-media") with
        {
            AllowedFrameOrigins = ["https://media-fixture.invalid"],
            PendingCommand = new()
            {
                Sequence = 7,
                Kind = EmbeddedMediaPlaybackCommandKind.Seek,
                MediaKey = "aurora-tone",
                PositionSeconds = 20,
            },
        };
        var playbackSnapshot = view with { EmbeddedMediaSession = playback };
        var playbackWire = playbackSnapshot.CreateSnapshot("fixture.instance", 5);
        Equal(ProtocolConstants.EmbeddedMediaSessionVersion, playbackWire.ProtocolVersion);
        Equal(7L, playbackWire.EmbeddedMediaSession?.PendingCommand?.Sequence);
        var preference = Valid("primary-media") with
        {
            PendingCommand = new()
            {
                Sequence = 8,
                Kind = EmbeddedMediaPlaybackCommandKind.SetPlaybackRate,
                MediaKey = "aurora-tone",
                PlaybackRate = 1.5,
            },
        };
        var preferenceWire = (view with { EmbeddedMediaSession = preference })
            .CreateSnapshot("fixture.instance", 6);
        Equal(ProtocolConstants.EmbeddedMediaSessionVersion,
            preferenceWire.ProtocolVersion);
        var preferenceRoundTrip = SnapshotJson.Deserialize(
            SnapshotJson.Serialize(preferenceWire)).EmbeddedMediaSession!.PendingCommand!;
        Equal(EmbeddedMediaPlaybackCommandKind.SetPlaybackRate,
            preferenceRoundTrip.Kind);
        Equal(1.5D, preferenceRoundTrip.PlaybackRate);
        var familyMedia = Valid("primary-media") with
        {
            AllowedFrameDomainFamilies = ["example.com"],
        };
        var familyWire = (view with { EmbeddedMediaSession = familyMedia })
            .CreateSnapshot("fixture.instance", 6);
        Equal(ProtocolConstants.EmbeddedMediaSessionVersion,
            familyWire.ProtocolVersion);
        Equal("example.com", familyWire.EmbeddedMediaSession?.AllowedFrameDomainFamilies.Single());
        using (var document = System.Text.Json.JsonDocument.Parse(SnapshotJson.Serialize(snapshot)))
        {
            var mediaDocument = document.RootElement.GetProperty("embeddedMediaSession");
            var commands = mediaDocument.GetProperty("commands")
                .EnumerateArray().Select(command => command.GetString()).ToArray();
            Equal(
                "navigatePrevious,navigateNext,activate,back,togglePlayback,seekBackward,seekForward",
                string.Join(',', commands));
            Equal(0, mediaDocument.GetProperty("supportedPresentations").GetArrayLength());
        }

        // The additive property must not change the established positional API.
        var (root, initialFocus, quickActions, activeScope, surface) = view;
        Equal("root", root.Id);
        Equal(null, initialFocus);
        Equal(null, quickActions);
        Equal("root", activeScope);
        Equal(null, surface);

        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                EntryAsset = "../outside.html",
            },
        }, "invalid_package_asset_path");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                Resources =
                [
                    new() { Path = "media/adapter.html", ContentType = "text/html" },
                    new() { Path = "media/adapter.html", ContentType = "text/html" },
                ],
            },
        }, "duplicate_resource");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with { AspectRatio = double.NaN },
        }, "out_of_range");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                Surface = new WidgetSurfaceHints
                {
                    PreferredWidth = 760,
                    PreferredHeight = 425,
                },
            },
        }, "complete_bounds_required");
        Error(snapshot with
        {
            ProtocolVersion = ProtocolConstants.EmbeddedMediaSessionVersion - 1,
        }, "feature_requires_version");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                AllowedFrameOrigins = ["http://not-secure.invalid"],
            },
        }, "invalid_origin");
        foreach (var origin in new[]
        {
            "https://media-fixture.invalid/",
            "HTTPS://media-fixture.invalid",
            "https://user@media-fixture.invalid",
            "https://*.media-fixture.invalid",
        })
        {
            Error(snapshot with
            {
                EmbeddedMediaSession = Valid("primary-media") with
                {
                    AllowedFrameOrigins = [origin],
                },
            }, "invalid_origin");
        }
        foreach (var family in new[]
        {
            "com", "co.uk", "deep.example.com", "Example.com",
            "https://example.com", "example.com:443", "*.example.com",
            "user@example.com", "127.0.0.1", "éxample.com",
        })
        {
            Error(snapshot with
            {
                EmbeddedMediaSession = Valid("primary-media") with
                {
                    AllowedFrameDomainFamilies = [family],
                },
            }, "invalid_domain_family");
        }
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                AllowedFrameDomainFamilies = Enumerable.Repeat("example.com", 5).ToArray(),
            },
        }, "too_many");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                AllowedFrameDomainFamilies = [new string('a', 254)],
            },
        }, "invalid_domain_family");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                AllowedFrameDomainFamilies =
                    Enumerable.Range(0, 4).Select(_ => new string('a', 130)).ToArray(),
            },
        }, "aggregate_too_large");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                PendingCommand = new()
                {
                    Sequence = 1,
                    Kind = EmbeddedMediaPlaybackCommandKind.Seek,
                    MediaKey = "fixture-media",
                },
            },
        }, "required");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                PendingCommand = new()
                {
                    Sequence = 2,
                    Kind = EmbeddedMediaPlaybackCommandKind.SetPlaybackRate,
                    MediaKey = "fixture-media",
                    PlaybackRate = 2.01,
                },
            },
        }, "out_of_range");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                PendingCommand = new()
                {
                    Sequence = 2,
                    Kind = EmbeddedMediaPlaybackCommandKind.SetMuted,
                    MediaKey = "fixture-media",
                },
            },
        }, "required");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                PendingCommand = new()
                {
                    Sequence = 2,
                    Kind = EmbeddedMediaPlaybackCommandKind.Play,
                    MediaKey = "fixture-media",
                    Loop = true,
                },
            },
        }, "unexpected");
        var parked = snapshot with
        {
            Root = snapshot.Root with
            {
                Children = snapshot.Root.Children.Where(
                    child => child.Kind is not ViewNodeKind.MediaViewport).ToArray(),
            },
        };
        Equal(0, ViewSnapshotValidator.Validate(parked).Count);
        var parkedRoundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(parked));
        Equal("primary-media", parkedRoundTrip.EmbeddedMediaSession?.Id);
        Equal(0, Nodes(parkedRoundTrip.Root).Count(
            node => node.Kind is ViewNodeKind.MediaViewport));
        Error(parked with
        {
            ProtocolVersion = ProtocolConstants.EmbeddedMediaSessionVersion - 1,
        }, "feature_requires_version");
        var overlayFullscreen = snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                SupportedPresentations = [MediaPresentationKind.OverlayFullscreen],
            },
        };
        Equal(0, ViewSnapshotValidator.Validate(overlayFullscreen).Count);
        Equal(MediaPresentationKind.OverlayFullscreen, SnapshotJson.Deserialize(
            SnapshotJson.Serialize(overlayFullscreen)).EmbeddedMediaSession?
            .SupportedPresentations.Single());
        Error(overlayFullscreen with
        {
            ProtocolVersion = ProtocolConstants.EmbeddedMediaSessionVersion - 1,
        }, "feature_requires_version");
        // The seek step drives overlay fullscreen as well as the compact pinned
        // player, so a fullscreen-capable session may declare one without opting
        // into an unrelated pinned presentation to do it.
        var fullscreenSeekStep = snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                SupportedPresentations = [MediaPresentationKind.OverlayFullscreen],
                MediaSeekStepSeconds = 5,
            },
        };
        Equal(0, ViewSnapshotValidator.Validate(fullscreenSeekStep).Count);
        Equal(5.0, SnapshotJson.Deserialize(SnapshotJson.Serialize(fullscreenSeekStep))
            .EmbeddedMediaSession?.MediaSeekStepSeconds);
        // A step still needs some presentation that seeks on the widget's behalf.
        Error(fullscreenSeekStep with
        {
            EmbeddedMediaSession = Valid("primary-media") with { MediaSeekStepSeconds = 5 },
        }, "seek_presentation_required");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                SupportedPresentations =
                [
                    MediaPresentationKind.CompactPinned,
                    MediaPresentationKind.CompactPinned,
                ],
            },
        }, "duplicate_presentation");
        Error(snapshot with
        {
            EmbeddedMediaSession = Valid("primary-media") with
            {
                SupportedPresentations = [(MediaPresentationKind)99],
            },
        }, "unsupported_presentation");
        Error(snapshot with
        {
            Root = snapshot.Root with
            {
                Children =
                [
                    .. snapshot.Root.Children,
                    snapshot.Root.Children[1] with { Id = "second-viewport" },
                ],
            },
        }, "duplicate_media_viewport");
        Error(snapshot with
        {
            Root = snapshot.Root with
            {
                Children =
                [
                    snapshot.Root.Children[0],
                    snapshot.Root.Children[1] with { MediaSessionId = "wrong-media" },
                    snapshot.Root.Children[2],
                ],
            },
        }, "media_viewport_session_mismatch");
        Error(snapshot with { EmbeddedMediaSession = null }, "media_viewport_without_session");

        var requests = 0;
        var pinSample = WidgetTestHost.Attach(new EmbeddedMediaSampleWidget(),
            new WidgetTestHostServicesBuilder().WithHandler(WidgetPinningCapabilities.Manage, (_, _) =>
            {
                requests++;
                return ValueTask.FromResult(new WidgetPinReceipt(true));
            }).Build());
        await WidgetTestHost.SetLifecycleStateAsync(pinSample, WidgetLifecycleState.Interactive);
        try
        {
            var page = pinSample.RenderSnapshot("media.test", 1);
            Equal(true, await pinSample.OnControllerInputAsync(new(ControllerButton.A, ControllerEventPhase.Pressed,
                ControllerInputContext.OpenWidget, "media-shell.manage", SnapshotSequence: page.Sequence,
                ActiveInputScopeId: page.ActiveInputScopeId)));
            await WidgetTestHost.WaitForActionsAsync(pinSample);
            Equal(1, requests);
        }
        finally { await WidgetTestHost.DestroyAsync(pinSample); }

        var sample = new EmbeddedMediaSampleWidget();
        var initialSample = sample.Render();
        Equal(null, initialSample.EmbeddedMediaSession?.PendingCommand);
        var initialSampleSnapshot = sample.RenderSnapshot(
            "embedded-media-sample.instance", 1);
        Equal(0D, Find(initialSampleSnapshot.Root, "media-shell.timeline.slider").Value);
        await EmbeddedMediaAdapterConformanceGate.VerifyAsync(
            initialSampleSnapshot,
            Path.Combine(AppContext.BaseDirectory, "media",
                "embedded-media-sample-adapter.html"),
            EmbeddedMediaFakePlayerProfile.HtmlMediaElement,
            Enum.GetValues<EmbeddedMediaPlaybackCommandKind>());

        await sample.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.togglePlayback", "media-shell.play"));
        var playCommand = sample.Render().EmbeddedMediaSession?.PendingCommand;
        Equal(EmbeddedMediaPlaybackCommandKind.Play, playCommand?.Kind);
        Equal("aurora-video-0", playCommand?.MediaKey);
        await sample.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = "embedded-media-sample.primary",
            Sequence = 1,
            CommandSequence = playCommand!.Sequence + 1,
            MediaKey = playCommand.MediaKey,
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 7,
            DurationSeconds = 60,
            Volume = 1,
        });
        Equal(playCommand, sample.Render().EmbeddedMediaSession?.PendingCommand);
        await sample.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = "embedded-media-sample.primary",
            Sequence = 1,
            CommandSequence = playCommand.Sequence,
            MediaKey = "cedar-tone-0",
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 7,
            DurationSeconds = 60,
            Volume = 1,
        });
        Equal(playCommand, sample.Render().EmbeddedMediaSession?.PendingCommand);
        await sample.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = "embedded-media-sample.primary",
            Sequence = 1,
            CommandSequence = playCommand!.Sequence,
            MediaKey = playCommand.MediaKey,
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 7,
            DurationSeconds = 60,
            Volume = 1,
        });
        var playingSample = sample.Render();
        Equal(null, playingSample.EmbeddedMediaSession?.PendingCommand);
        Equal(7D, Find(playingSample.CreateSnapshot(
            "embedded-media-sample.instance", 2).Root, "media-shell.timeline.slider").Value);

        await sample.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.seekForward", "media-shell.seek-forward"));
        var seekCommand = sample.Render().EmbeddedMediaSession?.PendingCommand;
        Equal(EmbeddedMediaPlaybackCommandKind.Seek, seekCommand?.Kind);
        Equal(9D, seekCommand?.PositionSeconds);
        await sample.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = "embedded-media-sample.primary",
            Sequence = 2,
            CommandSequence = seekCommand!.Sequence,
            MediaKey = seekCommand.MediaKey,
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 9,
            DurationSeconds = 60,
            Volume = 1,
        });
        await sample.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.next", "media-shell.next"));
        var nextCommand = sample.Render().EmbeddedMediaSession?.PendingCommand;
        Equal(EmbeddedMediaPlaybackCommandKind.Load, nextCommand?.Kind);
        Equal("horizon-video-1", nextCommand?.MediaKey);

        var preferences = new EmbeddedMediaSampleWidget();
        await preferences.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.playbackRate", "media-shell.rate"));
        var rateCommand = preferences.Render().EmbeddedMediaSession!.PendingCommand!;
        Equal(EmbeddedMediaPlaybackCommandKind.SetPlaybackRate, rateCommand.Kind);
        Equal(1.25D, rateCommand.PlaybackRate);
        await preferences.OnEmbeddedMediaPlaybackEventAsync(PreferenceEvent(
            1, rateCommand, playbackRate: 1.25, muted: false, loop: true));
        Equal(null, preferences.Render().EmbeddedMediaSession?.PendingCommand);
        Equal("1.25x", Find(preferences.Render().CreateSnapshot(
            "embedded-media-sample.instance", 3).Root, "media-shell.rate").Text);

        await preferences.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.muted", "media-shell.mute"));
        var muteCommand = preferences.Render().EmbeddedMediaSession!.PendingCommand!;
        Equal(true, muteCommand.Muted);
        await preferences.OnEmbeddedMediaPlaybackEventAsync(PreferenceEvent(
            2, muteCommand, playbackRate: 1.25, muted: true, loop: true,
            volume: 0.8));
        Equal("Unmute", Find(preferences.Render().CreateSnapshot(
            "embedded-media-sample.instance", 4).Root, "media-shell.mute").Text);

        await preferences.OnActionAsync(new WidgetActionEvent(
            "host.embeddedMediaSession.loop", "media-shell.loop"));
        var loopCommand = preferences.Render().EmbeddedMediaSession!.PendingCommand!;
        Equal(false, loopCommand.Loop);
        await preferences.OnEmbeddedMediaPlaybackEventAsync(PreferenceEvent(
            3, loopCommand, playbackRate: 1.25, muted: true, loop: false,
            volume: 0.8));
        Equal("Loop off", Find(preferences.Render().CreateSnapshot(
            "embedded-media-sample.instance", 5).Root, "media-shell.loop").Text);
    }

    private static async Task PlaybackEventPublicationComposesWithStateOwnersAsync()
    {
        var fieldBacked = new PlaybackPublicationWidget(useModel: false);
        await WidgetTestHost.InitializeAsync(fieldBacked);
        var fieldInvalidations = 0;
        fieldBacked.Invalidated += (_, _) => fieldInvalidations++;
        await fieldBacked.ApplyEmbeddedMediaPlaybackEventAsync(
            PublicationEvent(), CancellationToken.None);
        Equal(1, fieldBacked.Value);
        Equal(1, fieldInvalidations);
        await WidgetTestHost.DestroyAsync(fieldBacked);

        var modelBacked = new PlaybackPublicationWidget(useModel: true);
        await WidgetTestHost.InitializeAsync(modelBacked);
        var modelInvalidations = 0;
        modelBacked.Invalidated += (_, _) => modelInvalidations++;
        await modelBacked.ApplyEmbeddedMediaPlaybackEventAsync(
            PublicationEvent(), CancellationToken.None);
        Equal(1, modelBacked.Value);
        Equal(2, modelInvalidations);
        await WidgetTestHost.DestroyAsync(modelBacked);
    }

    private static EmbeddedMediaPlaybackEvent PublicationEvent() => new()
    {
        SessionId = "publication.primary",
        Sequence = 1,
        CommandSequence = 0,
        MediaKey = "publication-media",
        State = EmbeddedMediaPlaybackState.Playing,
        PositionSeconds = 1,
        DurationSeconds = 10,
        Volume = 1,
    };

    private static EmbeddedMediaSession Valid(string id) => new()
    {
        Id = id,
        AccessibleName = "Provider-neutral media",
        EntryAsset = "media/adapter.html",
        Surface = new WidgetSurfaceHints
        {
            PreferredWidth = 760,
            PreferredHeight = 425,
            MinimumWidth = 320,
            MinimumHeight = 180,
        },
        AspectRatio = 16.0 / 9.0,
        Resources =
        [
            new() { Path = "media/adapter.html", ContentType = "text/html" },
            new() { Path = "media/sample.wav", ContentType = "audio/wav" },
        ],
        Commands =
        [
            EmbeddedMediaCommand.Previous,
            EmbeddedMediaCommand.Next,
            EmbeddedMediaCommand.Activate,
            EmbeddedMediaCommand.Back,
            EmbeddedMediaCommand.TogglePlayback,
            EmbeddedMediaCommand.SeekBackward,
            EmbeddedMediaCommand.SeekForward,
        ],
    };

    private sealed class PlaybackPublicationWidget : Widget
    {
        private readonly WidgetModel<int>? _model;
        private int _value;

        internal PlaybackPublicationWidget(bool useModel)
        {
            if (useModel) _model = CreateModel(0);
        }

        internal int Value => _model?.Value ?? _value;

        public override WidgetView Render() => new(
            UI.Text(Value.ToString(System.Globalization.CultureInfo.InvariantCulture), "root"));

        public override ValueTask OnEmbeddedMediaPlaybackEventAsync(
            EmbeddedMediaPlaybackEvent playbackEvent,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_model is null)
                _value++;
            else
                _model.Update(value => value + 1);
            return ValueTask.CompletedTask;
        }
    }

    private static ViewNode Find(ViewNode node, string id)
    {
        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
        foreach (var child in node.Children)
        {
            var match = FindOrNull(child, id);
            if (match is not null) return match;
        }
        throw new InvalidOperationException($"Missing node '{id}'.");
    }

    private static EmbeddedMediaPlaybackEvent PreferenceEvent(
        long eventSequence,
        EmbeddedMediaPlaybackCommand command,
        double playbackRate,
        bool muted,
        bool loop,
        double volume = 0.8) => new()
    {
        SessionId = "embedded-media-sample.primary",
        Sequence = eventSequence,
        CommandSequence = command.Sequence,
        MediaKey = command.MediaKey,
        State = EmbeddedMediaPlaybackState.Ready,
        PositionSeconds = 0,
        DurationSeconds = 60,
        Volume = volume,
        PlaybackRate = playbackRate,
        Muted = muted,
        Loop = loop,
    };

    private static ViewNode? FindOrNull(ViewNode node, string id)
    {
        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
        foreach (var child in node.Children)
        {
            var match = FindOrNull(child, id);
            if (match is not null) return match;
        }
        return null;
    }

    private static IEnumerable<ViewNode> Nodes(ViewNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        foreach (var descendant in Nodes(child))
            yield return descendant;
    }

    private static void Error(ViewSnapshot snapshot, string code)
    {
        if (!ViewSnapshotValidator.Validate(snapshot).Any(error => error.Code == code))
            throw new InvalidOperationException($"Expected validation error '{code}'.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }
}
