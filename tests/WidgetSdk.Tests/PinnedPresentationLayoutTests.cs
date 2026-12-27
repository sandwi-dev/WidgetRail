using System.Threading.Channels;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class PinnedPresentationLayoutTests
{
    private const string Generation = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    internal static async Task Run()
    {
        Equal("host.full-widget", PinnedSurfaceContract.FullWidgetLayoutId);
        ExistingWidgetViewApiRemainsAdditive();
        CatalogIsBoundedAndVersioned();
        ProjectionIsDeclarativeBoundedAndVersioned();
        await SelectionDemandIsExplicitAndRevocable();
        await TypedHandleAndPublicTestHostOwnSelection();
        await IndependentHandleLifetimes();
        await DockHandleLifetime();
        await SelectionSurvivesPublicationButNotRetiredLayout();
        await PinnedBackUsesOnlyTheSelectedProjection();
        await PinnedInputResolvesOnlyTheSelectedRoot();
        await PassiveInputIsExplicitAndVersioned();
        CatalogChangesRequireCheckpointFallback();
        RememberedSelectionIsExplicitAndVersioned();
    }

    private static void RememberedSelectionIsExplicitAndVersioned()
    {
        var layout=WidgetView.PinnedLayout("voice","Voice",new(),UI.Text("People","people")) with
            {IndependentSelection=true,RestoreWhenAvailable=true};
        var snapshot=new WidgetView(UI.Text("Main","main")){PinnedLayouts=[layout]}.CreateSnapshot("remembered.test",1);
        Equal(ProtocolConstants.PinnedRestoreVersion,snapshot.ProtocolVersion);
        True(ViewSnapshotValidator.Validate(snapshot with{ProtocolVersion=108}).Any(),"Older protocol accepted remembered pin behavior.");
        True(ViewSnapshotValidator.Validate(snapshot with{PinnedLayouts=[layout with{IndependentSelection=false}]}).Any(),
            "Remembered layout must be independently selected.");
        True(!WidgetView.PinnedLayout("ordinary","Ordinary",new()).RestoreWhenAvailable,"Ordinary pins opted into reopening by default.");
    }

    private static async Task SelectionSurvivesPublicationButNotRetiredLayout()
    {
        var widget = new HandleWidget();
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        try
        {
            widget.RenderSnapshot("pin.race", 1);
            widget.RenderSnapshot("pin.race", 2);
            ControllerInputEvent Selection(long sequence, string? id, bool selected = true) =>
                new(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: sequence)
                { PinnedLayoutId = id, IsPinnedLayoutSelected = selected };

            True(await widget.OnControllerInputAsync(Selection(1, "compact")),
                "A content publication lost the still-current layout demand.");
            True(widget.Compact.IsSelected, "The selected handle did not receive demand.");
            var lifetime = widget.Compact.SelectionCancellationToken;
            True(await widget.OnControllerInputAsync(Selection(1, "compact")),
                "Duplicate selection was not idempotent.");
            Equal(1, widget.SelectionObservations.Count);
            widget.RenderSnapshot("pin.race", 3);
            True(await widget.OnControllerInputAsync(Selection(2, null, false)),
                "A content publication lost demand revocation.");
            True(lifetime.IsCancellationRequested, "Revocation did not cancel demand.");
            True(!await widget.OnControllerInputAsync(Selection(1, "compact")),
                "A superseded notification restored old demand.");

            widget.IncludeCompact = false;
            widget.RenderSnapshot("pin.race", 4);
            widget.IncludeCompact = true;
            widget.RenderSnapshot("pin.race", 5);
            True(!await widget.OnControllerInputAsync(Selection(3, "compact")),
                "Removing and reintroducing a layout revived old authority.");
            True(!await widget.OnControllerInputAsync(Selection(6, "compact")),
                "A future snapshot acquired demand.");
            True(await widget.OnControllerInputAsync(Selection(5, "compact")),
                "The reintroduced layout could not acquire fresh demand.");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    private static void ProjectionIsDeclarativeBoundedAndVersioned()
    {
        var view = new WidgetView(UI.Text("Full", "full"), ActiveInputScopeId: "full")
        {
            PinnedLayouts =
            [
                WidgetView.PinnedLayout(
                    "compact", "Compact", Surface(360, 240),
                    UI.Stack("compact.root",
                        UI.Button("Play", "play", "compact.play")),
                    initialFocusId: "compact.play"),
            ],
        };
        var snapshot = view.CreateSnapshot("layouts.projection", 2);
        Equal(ProtocolConstants.PinnedPresentationProjectionsVersion,
            snapshot.ProtocolVersion);
        Equal("compact.root", snapshot.PinnedLayouts[0].Root?.Id);
        Equal("compact.root", snapshot.PinnedLayouts[0].ActiveInputScopeId);
        Equal("compact.play", snapshot.PinnedLayouts[0].InitialFocusId);

        AssertError(Baseline() with
        {
            ProtocolVersion = ProtocolConstants.PinnedPresentationProjectionsVersion,
            PinnedLayouts =
            [
                Layout("compact", "Compact", 360, 240) with
                {
                    Root = new ViewNode
                    {
                        Id = "projection.root",
                        Kind = ViewNodeKind.Stack,
                        Children = Enumerable.Range(
                                0, ProtocolConstants.MaximumPinnedPresentationAggregateNodeCount)
                            .Select(index => new ViewNode
                            {
                                Id = $"projection.item.{index}",
                                Kind = ViewNodeKind.Text,
                            }).ToArray(),
                    },
                    ActiveInputScopeId = "projection.root",
                },
            ],
        }, "$.pinnedLayouts", "aggregate_tree_too_large");

        AssertError(Baseline() with
        {
            ProtocolVersion = ProtocolConstants.PinnedPresentationProjectionsVersion,
            PinnedLayouts =
            [
                Layout("compact", "Compact", 360, 240) with
                {
                    Root = new ViewNode
                    {
                        Id = "projection.root",
                        Kind = ViewNodeKind.Stack,
                        Children = Enumerable.Range(0, 65)
                            .Select(index => new ViewNode
                            {
                                Id = $"projection.text.{index}",
                                Kind = ViewNodeKind.Text,
                                Text = new string('T', ProtocolConstants.MaximumStringLength),
                            }).ToArray(),
                    },
                    ActiveInputScopeId = "projection.root",
                },
            ],
        }, "$.pinnedLayouts", "aggregate_strings_too_large");

        var selectOptions = Enumerable.Range(0, ProtocolConstants.MaximumSelectOptionCount)
            .Select(index => new WidgetSelectOption(
                $"option.{index}",
                new string('L', ProtocolConstants.MaximumStringLength - 96),
                $"option.{index}.choose",
                index == 0,
                AccessibilityLabel: new string('A', ProtocolConstants.MaximumStringLength)))
            .ToArray();
        AssertError(Baseline() with
        {
            ProtocolVersion = ProtocolConstants.AnchoredSelectVersion,
            PinnedLayouts =
            [
                Layout("select", "Select", 360, 240) with
                {
                    Root = new ViewNode
                    {
                        Id = "select.root",
                        Kind = ViewNodeKind.Stack,
                        Children =
                        [
                            new ViewNode
                            {
                                Id = "select.output",
                                Kind = ViewNodeKind.Select,
                                Text = $"Output: {selectOptions[0].Label}",
                                AccessibilityLabel = "Output",
                                AccessibilityValue = selectOptions[0].Label,
                                SelectOptions = selectOptions,
                            },
                        ],
                    },
                    ActiveInputScopeId = "select.root",
                    InitialFocusId = "select.output",
                },
            ],
        }, "$.pinnedLayouts", "aggregate_strings_too_large");

        AssertError(Baseline() with
        {
            ProtocolVersion = ProtocolConstants.PinnedPresentationProjectionsVersion,
            PinnedLayouts =
            [
                Layout("compact", "Compact", 360, 240) with
                {
                    Root = new ViewNode
                    {
                        Id = "projection.root",
                        Kind = ViewNodeKind.Stack,
                        Children = Enumerable.Range(
                                0, ProtocolConstants.MaximumPinnedPresentationAggregateResourceCount + 1)
                            .Select(index => new ViewNode
                            {
                                Id = $"projection.image.{index}",
                                Kind = ViewNodeKind.Image,
                                ArtworkHandle = $"artwork-{index}",
                            }).ToArray(),
                    },
                    ActiveInputScopeId = "projection.root",
                },
            ],
        }, "$.pinnedLayouts", "aggregate_resources_too_large");
    }

    private static async Task SelectionDemandIsExplicitAndRevocable()
    {
        var widget = new SelectionWidget();
        var selected = new ControllerInputEvent(
            ControllerButton.View,
            ControllerEventPhase.Pressed,
            ControllerInputContext.PinnedLayoutSelection)
        {
            PinnedLayoutId = "compact",
            IsPinnedLayoutSelected = true,
        };
        True(await widget.OnControllerInputAsync(selected),
            "A valid selected-layout notification was not handled.");
        Equal("compact", widget.LayoutId);
        True(await widget.OnControllerInputAsync(selected with
        {
            PinnedLayoutId = null,
            IsPinnedLayoutSelected = false,
        }), "A selected-layout revocation was not handled.");
        Equal<string?>(null, widget.LayoutId);
    }

    private static async Task TypedHandleAndPublicTestHostOwnSelection()
    {
        var widget = new HandleWidget();
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Visible);
        var invalidations = 0;
        widget.Invalidated += (_, _) => invalidations++;
        var host = WidgetTestHost.CreatePinnedLayoutHost(
            widget, "layouts.handle", initialSequence: 7);
        var duplicateRejected = false;
        try
        {
            widget.CreatePinnedLayoutHandle(
                "compact", "Duplicate", Surface(360, 240));
        }
        catch (InvalidOperationException)
        {
            duplicateRejected = true;
        }
        True(duplicateRejected,
            "One widget registered duplicate typed pinned-layout identities.");

        var compactPresentation = host.CurrentSnapshot.PinnedLayouts.Single(
            layout => layout.Id == "compact");
        Equal("Compact", widget.Compact.Name);
        Equal<double?>(360D, widget.Compact.Surface.PreferredWidth);
        Equal("compact.root", compactPresentation.Root?.Id);
        Equal("compact.scope", compactPresentation.ActiveInputScopeId);
        Equal("compact.action", compactPresentation.InitialFocusId);
        True(!widget.Compact.IsSelected &&
             widget.Compact.SelectionCancellationToken.IsCancellationRequested,
            "An unselected handle exposed active demand.");

        True(!await host.SelectDockAsync("compact") && host.SelectedLayoutId == null,
            "A pin without a dock presentation was selected as a flyout.");
        True(await host.SelectAsync("compact"),
            "The public host did not select a current authored layout.");
        Equal("compact", host.SelectedLayoutId);
        True(widget.Compact.IsSelected && !widget.Details.IsSelected,
            "SDK selection was not visible before the author callback.");
        Equal(
            new SelectionObservation("compact", true, false),
            widget.SelectionObservations.Single());
        Equal(1, invalidations);
        var firstSelection = widget.Compact.SelectionCancellationToken;
        True(!firstSelection.IsCancellationRequested,
            "Current selection token was already canceled.");

        True(await host.SelectAsync("compact"),
            "An idempotent current selection was rejected.");
        Equal(1, widget.SelectionObservations.Count);
        Equal(1, invalidations);
        Equal(firstSelection, widget.Compact.SelectionCancellationToken);

        await host.ReplaceSnapshotAsync();
        var stale = await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.View,
            ControllerEventPhase.Pressed,
            ControllerInputContext.PinnedLayoutSelection,
            SnapshotSequence: host.CurrentSnapshot.Sequence + 1)
        {
            PinnedLayoutId = "details",
            IsPinnedLayoutSelected = true,
        });
        True(!stale && widget.Compact.IsSelected && !widget.Details.IsSelected,
            "An unpublished layout notification replaced current handle authority.");
        Equal(1, invalidations);

        True(await host.SelectAsync(PinnedSurfaceContract.FullWidgetLayoutId),
            "Full widget did not revoke package-authored demand.");
        True(firstSelection.IsCancellationRequested &&
             !widget.Compact.IsSelected && host.SelectedLayoutId is null,
            "Full widget retained package-authored selection authority.");
        Equal(2, invalidations);

        True(await host.RestoreAsync("compact"),
            "Persisted authored selection was not restored.");
        var restoredSelection = widget.Compact.SelectionCancellationToken;
        True(!restoredSelection.IsCancellationRequested &&
             !restoredSelection.Equals(firstSelection),
            "Restored selection did not receive a fresh scoped token.");
        Equal(3, invalidations);

        widget.IncludeCompact = false;
        await host.ReplaceSnapshotAsync();
        True(restoredSelection.IsCancellationRequested &&
             !widget.Compact.IsSelected && host.SelectedLayoutId is null,
            "Removing a selected layout did not revoke its scoped demand.");
        Equal(4, invalidations);
        True(!await host.SelectAsync("missing"),
            "The public host selected a layout absent from the current snapshot.");
        Equal(4, invalidations);

        widget.IncludeCompact = true;
        await host.ReplaceSnapshotAsync();
        True(await host.SelectAsync("legacy"),
            "A low-level layout could not coexist with typed handles.");
        True(!widget.Compact.IsSelected && !widget.Details.IsSelected &&
             widget.SelectionObservations[^1] ==
             new SelectionObservation("legacy", false, false),
            "Mixed low-level selection incorrectly acquired typed handle state.");
        True(await host.SelectAsync("details"),
            "The public host did not select the replacement projection.");
        var destroyingSelection = widget.Details.SelectionCancellationToken;
        True(await host.RouteActionAsync(
                ControllerButton.A, "details.action"),
            "Pinned projection action was not admitted through its exact root.");
        var action = await widget.Action.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Equal("details.play", action.ActionId);
        Equal("details.scope", action.InputScopeId);

        await WidgetTestHost.DestroyAsync(widget);
        True(destroyingSelection.IsCancellationRequested && !widget.Details.IsSelected,
            "Widget teardown retained pinned-layout demand authority.");
    }

    private static async Task PinnedInputResolvesOnlyTheSelectedRoot()
    {
        var widget = new PinnedRoutingWidget();
        _ = widget.RenderSnapshot("pinned.routing", 17);
        await widget.SetActiveAsync(true, CancellationToken.None);

        True(await widget.OnControllerInputAsync(PinnedInput(
            "compact", "compact.root", "compact.play", 17)),
            "The selected pinned projection did not resolve its focused action.");
        Equal("compact-play", (await widget.NextActionAsync()).ActionId);

        True(await widget.OnControllerInputAsync(PinnedInput(
            PinnedSurfaceContract.FullWidgetLayoutId,
            "full.root", "full.play", 17)),
            "The host Full widget fallback did not resolve the ordinary root.");
        Equal("full-play", (await widget.NextActionAsync()).ActionId);

        True(!await widget.OnControllerInputAsync(PinnedInput(
            "compact", "full.root", "full.play", 17)),
            "A selected projection searched the unselected full-widget root.");
        True(!await widget.OnControllerInputAsync(PinnedInput(
            "compact", "expanded.root", "expanded.play", 17)),
            "A selected projection searched a sibling layout root.");
        True(!await widget.OnControllerInputAsync(PinnedInput(
            "retired", "compact.root", "compact.play", 17)),
            "A retired pinned layout identity resolved input.");
        True(!await widget.OnControllerInputAsync(PinnedInput(
            "compact", "compact.root", "compact.play", 16)),
            "A stale pinned snapshot sequence resolved input.");
    }

    private static async Task PassiveInputIsExplicitAndVersioned()
    {
        var widget = new PinnedRoutingWidget { Interaction = PinnedInteractionMode.Passive };
        var snapshot = widget.RenderSnapshot("pinned.passive", 1);
        Equal(ProtocolConstants.PinnedInteractionVersion,snapshot.ProtocolVersion);
        Equal(PinnedInteractionMode.Passive,SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot)).PinnedLayouts[0].Interaction);
        True(ViewSnapshotValidator.Validate(snapshot with {ProtocolVersion=107}).Count>0,"Old hosts must reject passive policy.");
        var invalid = snapshot with {PinnedLayouts=[snapshot.PinnedLayouts[0] with {Interaction=(PinnedInteractionMode)999}]};
        AssertError(invalid,"$.pinnedLayouts[0].interaction","invalid_enum");
        await widget.SetActiveAsync(true,CancellationToken.None);
        try
        {
            True(!await widget.OnControllerInputAsync(PinnedInput("compact","compact.root","compact.play",1)),
                "A passive declaration containing a button must reject controller input.");
            widget.Interaction= PinnedInteractionMode.Interactive;
            widget.RenderSnapshot("pinned.passive",2);
            True(await widget.OnControllerInputAsync(PinnedInput("compact","compact.root","compact.play",2)),
                "An explicit interactive declaration should restore input.");
            await widget.NextActionAsync();
            widget.Interaction= PinnedInteractionMode.Passive;
            widget.RenderSnapshot("pinned.passive",3);
            True(!await widget.OnControllerInputAsync(PinnedInput("compact","compact.root","compact.play",2)),
                "An old interactive snapshot cannot bypass a later passive declaration.");
            var handle=widget.CreatePinnedLayoutHandle("passive","Readout",Surface(360,240), interaction: PinnedInteractionMode.Passive);
            Equal(PinnedInteractionMode.Passive,handle.Present(UI.Text("Readout","readout")).Interaction);
            var acrylic=new WidgetView(UI.Text("Glass","glass"),Surface:Surface(360,240) with {Appearance=WidgetSurfaceAppearance.DesktopAcrylic})
                .CreateSnapshot("desktop.acrylic",1);
            Equal(ProtocolConstants.DesktopAcrylicVersion,acrylic.ProtocolVersion);
            True(ViewSnapshotValidator.Validate(acrylic with {ProtocolVersion=107}).Count>0,"Old hosts must reject desktop acrylic.");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    private static ControllerInputEvent PinnedInput(
        string layoutId,
        string scopeId,
        string focusedElementId,
        long snapshotSequence) => new(
            ControllerButton.A,
            ControllerEventPhase.Pressed,
            ControllerInputContext.PinnedSurface,
            focusedElementId,
            Sequence: 1,
            ActiveInputScopeId: scopeId,
            SnapshotSequence: snapshotSequence)
        {
            PinnedLayoutId = layoutId,
        };

    private static void ExistingWidgetViewApiRemainsAdditive()
    {
        var root = UI.Text("Ready", "root");
        var legacy = new WidgetView(root, null, null, "root", null);
        var (deconstructedRoot, initialFocus, quickActions, activeScope, surface) = legacy;
        True(ReferenceEquals(root, deconstructedRoot) && initialFocus is null &&
             quickActions is null && activeScope == "root" && surface is null,
            "The accepted five-value WidgetView constructor/Deconstruct API changed.");

        var additive = legacy with
        {
            PinnedLayouts =
            [
                Layout("compact", "Compact", 360, 240),
            ],
        };
        var snapshot = additive.CreateSnapshot("layouts.additive", 1);
        Equal(ProtocolConstants.PinnedPresentationLayoutsVersion, snapshot.ProtocolVersion);
        var restored = SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
        Equal(1, restored.PinnedLayouts.Count);
        Equal("compact", restored.PinnedLayouts[0].Id);
        Equal("Compact", restored.PinnedLayouts[0].Name);
    }

    private static async Task PinnedBackUsesOnlyTheSelectedProjection()
    {
        var widget = new BackWidget();
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Visible);
        var host = WidgetTestHost.CreatePinnedLayoutHost(
            widget, "layouts.back", initialSequence: 3);
        True(await host.SelectAsync("compact"),
            "The Back fixture could not select its authored projection.");

        var rootAction = widget.ExpectAction();
        True(await host.RouteActionAsync(ControllerButton.B, "back.action"),
            "Pinned root B was not delivered to the selected projection.");
        var rootBack = await rootAction.WaitAsync(TimeSpan.FromSeconds(2));
        Equal("back.root.action", rootBack.ActionId);
        Equal("back.root", rootBack.InputScopeId);

        widget.Mode = BackMode.Nested;
        await host.ReplaceSnapshotAsync();
        var nestedAction = widget.ExpectAction();
        True(await host.RouteActionAsync(ControllerButton.B, "back.nested.action"),
            "Pinned nested B was not delivered to the selected projection.");
        var nestedBack = await nestedAction.WaitAsync(TimeSpan.FromSeconds(2));
        Equal("back.nested.action", nestedBack.ActionId);
        Equal("back.nested", nestedBack.InputScopeId);

        widget.Mode = BackMode.UnhandledRoot;
        await host.ReplaceSnapshotAsync();
        True(!await host.RouteActionAsync(ControllerButton.B, "back.action"),
            "An unhandled pinned root B escaped as a host fallback.");

        await WidgetTestHost.DestroyAsync(widget);
    }

    private static void CatalogIsBoundedAndVersioned()
    {
        var snapshot = Baseline() with { PinnedLayouts = [Layout("compact", "Compact", 360, 240)] };
        var requirements = ProtocolVersionRequirements.Calculate(snapshot);
        Equal(ProtocolConstants.PinnedPresentationLayoutsVersion, requirements.RequiredVersion);
        True(requirements.Requirements.Any(requirement =>
                requirement.Feature == "pinned-presentation-layouts" &&
                requirement.Path == "$.pinnedLayouts"),
            "Pinned layouts omitted exact protocol-v20 requirement provenance.");
        True(ViewSnapshotValidator.Validate(snapshot with
            { ProtocolVersion = ProtocolConstants.PinnedPresentationLayoutsVersion - 1 })
            .Any(error => error.Code == "feature_requires_version" &&
                          error.Path == "$.pinnedLayouts"),
            "A pre-v20 snapshot admitted a pinned layout catalog.");

        AssertError(Baseline() with
        {
            PinnedLayouts = Enumerable.Range(0, ProtocolConstants.MaximumPinnedPresentationLayoutCount + 1)
                .Select(index => Layout($"layout.{index}", "Layout", 360, 240)).ToArray(),
        }, "$.pinnedLayouts", "too_many");
        AssertError(Baseline() with
        {
            PinnedLayouts = [Layout("same", "First", 360, 240), Layout("same", "Second", 480, 270)],
        }, "$.pinnedLayouts[1].id", "duplicate_identifier");
        AssertError(Baseline() with
        {
            PinnedLayouts = [Layout("not valid", "Invalid identity", 360, 240)],
        }, "$.pinnedLayouts[0].id", "invalid_identifier");
        AssertError(Baseline() with
        {
            PinnedLayouts = [Layout("compact", new string('N',
                ProtocolConstants.MaximumPinnedPresentationLayoutNameLength + 1), 360, 240)],
        }, "$.pinnedLayouts[0].name", "too_long");
        AssertError(Baseline() with
        {
            PinnedLayouts =
            [
                new()
                {
                    Id = "compact",
                    Name = "Compact",
                    Surface = new() { PreferredWidth = 360 },
                },
            ],
        }, "$.pinnedLayouts[0].surface.preferredWidth", "incomplete_surface_size");
    }

    private static void CatalogChangesRequireCheckpointFallback()
    {
        var previous = Baseline() with { Sequence = 9, ProtocolVersion = 20 };
        var current = previous with
        {
            Sequence = 10,
            PinnedLayouts = [Layout("compact", "Compact", 360, 240)],
        };
        var publication = WidgetPresentationDiff.Create(
            previous, current, Generation, 9,
            PresentationUpdateCapabilities.Current,
            WidgetPresentationTransactionKind.IncrementalUpdate);
        True(!publication.IsUpdate && publication.Update is null &&
             publication.FallbackReason == "pinned_layout_catalog_changed",
            "A changed pinned layout catalog escaped complete-checkpoint fallback.");
    }

    private static ViewSnapshot Baseline() => new()
    {
        ProtocolVersion = 20,
        Sequence = 1,
        WidgetInstanceId = "layouts.contract",
        ActiveInputScopeId = "root",
        Root = new() { Id = "root", Kind = ViewNodeKind.Stack },
    };

    private static PinnedPresentationLayout Layout(
        string id, string name, double width, double height) => new()
    {
        Id = id,
        Name = name,
        Surface = new()
        {
            Mode = WidgetSurfaceMode.Compact,
            PreferredWidth = width,
            PreferredHeight = height,
            MinimumWidth = 240,
            MinimumHeight = 180,
        },
    };

    private static WidgetSurfaceHints Surface(double width, double height) => new()
    {
        Mode = WidgetSurfaceMode.Compact,
        PreferredWidth = width,
        PreferredHeight = height,
        MinimumWidth = 240,
        MinimumHeight = 180,
    };

    private sealed class SelectionWidget : Widget
    {
        internal string? LayoutId { get; private set; }
        public override WidgetView Render() => new(UI.Text("Ready", "root"));
        public override ValueTask OnPinnedLayoutSelectionChangedAsync(
            string? layoutId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LayoutId = layoutId;
            return ValueTask.CompletedTask;
        }
    }

    private enum BackMode { Root, Nested, UnhandledRoot }

    private sealed class BackWidget : Widget
    {
        private TaskCompletionSource<WidgetActionEvent>? _nextAction;

        internal BackMode Mode { get; set; }

        internal Task<WidgetActionEvent> ExpectAction()
        {
            _nextAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _nextAction.Task;
        }

        public override WidgetView Render()
        {
            WidgetElement root;
            string scope;
            string focus;
            if (Mode == BackMode.Nested)
            {
                scope = "back.nested";
                focus = "back.nested.action";
                root = UI.Stack("back.root",
                    UI.Stack("back.nested.root",
                            UI.Button("Nested", "noop", focus))
                        .InputScope(scope)
                        .Shortcut(ControllerButton.B, "back.nested.action"));
            }
            else
            {
                scope = "back.root";
                focus = "back.action";
                var stack = UI.Stack("back.root",
                        UI.Button("Root", "noop", focus))
                    .InputScope(scope);
                root = Mode == BackMode.Root
                    ? stack.Shortcut(ControllerButton.B, "back.root.action")
                    : stack;
            }
            return new WidgetView(UI.Text("Full", "full"))
            {
                PinnedLayouts =
                [
                    WidgetView.PinnedLayout(
                        "compact", "Compact", Surface(360, 240),
                        root, focus, scope),
                ],
            };
        }

        public override ValueTask OnActionAsync(
            WidgetActionEvent action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _nextAction?.TrySetResult(action);
            return ValueTask.CompletedTask;
        }
    }

    private static async Task DockHandleLifetime()
    {
        var widget = new HandleWidget { Dock = true };
        WidgetTestHost.Attach(widget, new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(widget);
        try
        {
            var snapshot = widget.RenderSnapshot("dock-handle", 1);
            ControllerInputEvent Select(string? id, bool dock) => new(ControllerButton.View, ControllerEventPhase.Pressed,
                ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:snapshot.Sequence)
                { PinnedLayoutId = id, IsPinnedLayoutSelected = id != null, IsDockPanel = dock };
            True(widget.DockBodies == 0 && widget.PinBodies == 1, "Publishing an idle widget built the dock body.");
            True(!await widget.OnControllerInputAsync(Select("details", true)), "Undeclared variant accepted.");
            True(await widget.OnControllerInputAsync(Select("compact", true)), "Dock selection rejected.");
            var token = widget.Compact.SelectionCancellationToken;
            snapshot = widget.RenderSnapshot("dock-handle", 2);
            True(widget.DockBodies == 1 && widget.PinBodies == 1 &&
                snapshot.PinnedLayouts.First().Dock?.Active == true, "Selecting the dock must publish only its body.");
            True(!await widget.OnControllerInputAsync(Select(null, true)), "Dock flag accepted on deselection.");
            True(await widget.OnControllerInputAsync(Select(null, false)) && token.IsCancellationRequested,
                "Dismissing a dock variant did not release its layout.");
            snapshot = widget.RenderSnapshot("dock-handle", 3);
            True(await widget.OnControllerInputAsync(Select("compact", false)), "Pin could not reclaim its slot.");
            snapshot = widget.RenderSnapshot("dock-handle", 4);
            True(widget.DockBodies == 1 && widget.PinBodies == 3 &&
                snapshot.PinnedLayouts.First().Dock?.Active == false, "Ordinary pin inherited the dock variant.");
            var pin = widget.Compact.SelectionCancellationToken;
            True(await widget.OnControllerInputAsync(Select("compact", true)) && pin.IsCancellationRequested,
                "Direct handoff to dock retained pin authority.");
            var dock = widget.Compact.SelectionCancellationToken;
            snapshot = widget.RenderSnapshot("dock-handle", 5);
            True(snapshot.PinnedLayouts.First().Dock?.Active == true, "Handoff rendered the old pin body.");
            True(await widget.OnControllerInputAsync(Select("compact", true)) && !dock.IsCancellationRequested,
                "Duplicate dock notification restarted its selection.");
            True(await widget.OnControllerInputAsync(Select("compact", false)) && dock.IsCancellationRequested,
                "Direct handoff to pin retained dock authority.");
            True(widget.RenderSnapshot("dock-handle", 6).PinnedLayouts.First().Dock?.Active == false,
                "Handoff rendered the old dock body.");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    private static async Task IndependentHandleLifetimes()
    {
        var widget=new HandleWidget{Independent=true};
        WidgetTestHost.Attach(widget,new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(widget);
        try
        {
            var snapshot=widget.RenderSnapshot("independent-pins",1);
            var first=Guid.NewGuid().ToString("N");
            ControllerInputEvent Select(string layout,string identity,bool selected=true)=>new(
                ControllerButton.View,ControllerEventPhase.Pressed,ControllerInputContext.PinnedLayoutSelection,SnapshotSequence:snapshot.Sequence)
                {PinnedLayoutId=layout,PinnedSelectionId=identity,IsPinnedLayoutSelected=selected};
            True(await widget.OnControllerInputAsync(Select("compact",first)),"First independent pin was rejected.");
            var token=widget.Compact.SelectionCancellationToken;
            var second=Guid.NewGuid().ToString("N");
            True(await widget.OnControllerInputAsync(Select("details",second)),"Second independent pin was rejected.");
            True(widget.Compact.IsSelected&&widget.Details.IsSelected&&!token.IsCancellationRequested,"Sibling demand was cancelled.");
            True(widget.Compact.Selection?.SelectionId==first,"Close target lost its exact identity.");
            True(await widget.OnControllerInputAsync(Select("compact",first,false)),"Exact revoke was rejected.");
            True(token.IsCancellationRequested&&widget.Details.IsSelected,"Revocation affected the wrong handle.");
            var replacement=Guid.NewGuid().ToString("N");
            True(await widget.OnControllerInputAsync(Select("compact",replacement)),"Reopen failed.");
            True(!await widget.OnControllerInputAsync(Select("compact",first,false))&&widget.Compact.Selection?.SelectionId==replacement,
                "Stale revoke closed a reopened pin.");
            var withdrawn=widget.Compact.SelectionCancellationToken;
            widget.IncludeCompact=false;
            widget.RenderSnapshot("independent-pins",2);
            True(withdrawn.IsCancellationRequested&&!widget.Compact.IsSelected&&widget.Details.IsSelected,
                "Withdrawing one layout must retire only its own bounded demand.");
        }
        finally {await WidgetTestHost.DestroyAsync(widget);}
        True(widget.Compact.SelectionCancellationToken.IsCancellationRequested&&widget.Details.SelectionCancellationToken.IsCancellationRequested,
            "Destroy did not cancel every independent pin.");
    }

    private sealed class HandleWidget : Widget
    {
        internal HandleWidget()
        {
            Compact = CreatePinnedLayoutHandle(
                "compact", "Compact", Surface(360, 240),
                "compact.action", "compact.scope");
            Details = CreatePinnedLayoutHandle(
                "details", "Details", Surface(480, 300),
                "details.action", "details.scope");
        }

        internal PinnedLayoutHandle Compact { get; }
        internal PinnedLayoutHandle Details { get; }
        internal bool IncludeCompact { get; set; } = true;
        internal bool Independent { get; init; }
        internal bool Dock { get; init; }
        internal int DockBodies, PinBodies;
        internal List<SelectionObservation> SelectionObservations { get; } = [];
        internal TaskCompletionSource<WidgetActionEvent> Action { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override WidgetView Render()
        {
            var layouts = new List<PinnedPresentationLayout>();
            if (Dock)
                layouts.Add(Compact.PresentWithDock(
                    () => { PinBodies++; return UI.Stack("compact.root", UI.Button("Play", "compact.play", "compact.action")).InputScope("compact.scope"); },
                    () => { DockBodies++; return UI.Row("compact.row", UI.Button("Play", "compact.play", "compact.action")).InputScope("compact.scope"); },
                    new(300)));
            else if (IncludeCompact)
                layouts.Add(Compact.Present(
                    UI.Stack("compact.root",
                            UI.Button("Play", "compact.play", "compact.action"))
                        .InputScope("compact.scope")));
            layouts.Add(Details.Present(
                UI.Stack("details.root",
                        UI.Button("Play", "details.play", "details.action"))
                    .InputScope("details.scope")));
            layouts.Add(WidgetView.PinnedLayout(
                "legacy", "Legacy", Surface(320, 220),
                UI.Stack("legacy.root",
                        UI.Button("Play", "legacy.play", "legacy.action"))
                    .InputScope("legacy.scope"),
                "legacy.action", "legacy.scope"));
            return new WidgetView(
                UI.Text("Full", "full"), ActiveInputScopeId: "full")
            {
                PinnedLayouts = layouts.Select(layout=>layout with{IndependentSelection=Independent}).ToArray(),
            };
        }

        public override ValueTask OnPinnedLayoutSelectionChangedAsync(
            string? layoutId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SelectionObservations.Add(new SelectionObservation(
                layoutId, Compact.IsSelected, Details.IsSelected));
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnActionAsync(
            WidgetActionEvent action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Action.TrySetResult(action);
            return ValueTask.CompletedTask;
        }
    }

    private sealed record SelectionObservation(
        string? LayoutId,
        bool CompactSelected,
        bool DetailsSelected);

    private sealed class PinnedRoutingWidget : Widget
    {
        internal PinnedInteractionMode Interaction;
        private readonly Channel<WidgetActionEvent> _actions =
            Channel.CreateUnbounded<WidgetActionEvent>();

        public override WidgetView Render() => new(
            UI.Stack("full.root", UI.Button("Play full", "full-play", "full.play")),
            InitialFocusId: "full.play",
            ActiveInputScopeId: "full.root")
        {
            PinnedLayouts =
            [
                WidgetView.PinnedLayout(
                    "compact", "Compact", Surface(360, 240),
                    UI.Stack("compact.root",
                        UI.Button("Play compact", "compact-play", "compact.play")),
                    initialFocusId: "compact.play") with {Interaction=Interaction},
                WidgetView.PinnedLayout(
                    "expanded", "Expanded", Surface(560, 360),
                    UI.Stack("expanded.root",
                        UI.Button("Play expanded", "expanded-play", "expanded.play")),
                    initialFocusId: "expanded.play"),
            ],
        };

        public override ValueTask OnActionAsync(
            WidgetActionEvent action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _actions.Writer.TryWrite(action);
            return ValueTask.CompletedTask;
        }

        public ValueTask<WidgetActionEvent> NextActionAsync() =>
            _actions.Reader.ReadAsync();
    }

    private static void AssertError(ViewSnapshot snapshot, string path, string code)
    {
        True(ViewSnapshotValidator.Validate(snapshot).Any(error =>
                error.Path == path && error.Code == code),
            $"Expected {code} at {path}.");
    }

    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }
}
