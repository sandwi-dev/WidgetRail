using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class WidgetTransitionTests
{
    internal static Task Run()
    {
        var page = UI.Stack("body", UI.Button("Play", "play", "play"))
            .InputScope("page.scope").TransitionContent("tabs", "home", 0);
        var first = new WidgetView(page, "play").CreateSnapshot("widget", 1);
        Check(first.ProtocolVersion == ProtocolConstants.WidgetTransitionVersion, "version advertisement");
        Check(first.ActiveInputScopeId == "page.scope", "wrapper preserves input scope");
        Check(SnapshotJson.Deserialize(SnapshotJson.Serialize(first)).Root.Transition == first.Root.Transition,
            "strict JSON round trip");
        var next = first with { Sequence = 2, Root = first.Root with
            { Transition = new("tabs", "library", 1) } };
        Check(ViewSnapshotValidator.Validate(next).Count == 0, "valid section change");
        Check(ViewSnapshotValidator.Validate(next with { ProtocolVersion = 57 }).Count != 0,
            "older hosts cannot silently drop transition contract");
        Check(ViewSnapshotValidator.Validate(next with { Root = next.Root with
            { Transition = new("tabs", "library", 2000) } }).Count != 0, "bounded order");
        Check(ViewSnapshotValidator.Validate(next with { Root = next.Root with
            { Transition = new("tabs", "library", 1, (WidgetTransitionKind)99) } }).Count != 0,
            "closed kind enumeration");
        var shell = UI.NavigationShellParts("tabs", "library", NavigationShellContentEntry.Unavailable, page,
            [new("home", "Home", "home", WidgetGlyph.Play),
             new("library", "Library", "library", WidgetGlyph.Music)]).WithTransitions();
        var navigation = new WidgetView(shell.CompactNavigation.VisibleWhen(ResponsiveVisibility.Always))
            .CreateSnapshot("nav", 1);
        Check(navigation.Root.Children.All(button => button.Transition is
            { GroupId: "tabs", Key: "library", Order: 1, Kind: WidgetTransitionKind.Selection }),
            "navigation shares one section key and direction");
        Check(navigation.Root.StyleClasses.Contains("wrail-navigation-shell__compact"),
            "animation wrappers preserve semantic theme classes");
        var separatelyPlaced = new WidgetView(shell.TransitionContent(UI.Stack("separate"), new("arrive")))
            .CreateSnapshot("separate", 2);
        Check(separatelyPlaced.Root.Transition is { GroupId: "tabs", Key: "library", Order: 1, Motion.Incoming: "arrive" },
            "separate content follows the actual destination order");
        var split = new WidgetView(UI.NavigationShellParts("split-tabs", "library", "split-play",
            UI.Button("Play", "play", "split-play"), [new("home", "Home", "home", WidgetGlyph.Play),
                new("library", "Library", "library", WidgetGlyph.Music)]).WithTransitions(new("content"), new("indicator")).Compose())
            .CreateSnapshot("split", 1);
        var members = Enumerate(split.Root).Where(node => node.Transition != null).ToArray();
        Check(members.Count(node => node.Transition!.Kind == WidgetTransitionKind.Selection) == 4 &&
            members.All(node => node.Transition!.Motion?.Incoming ==
                (node.Transition.Kind == WidgetTransitionKind.Content ? "content" : "indicator")),
            "compact and expanded indicators share the indicator recipe and the body has its own recipe");
        static IEnumerable<ViewNode> Enumerate(ViewNode root) =>
            root.Children.SelectMany(Enumerate).Prepend(root);
        var surface = UI.FocusPresentationSurface(UI.Button("Game", "game", "game"), UI.Text("Summary", "summary"), "surface")
            with { SelectionMotion = "arrive" };
        var inline = new WidgetView(surface).CreateSnapshot("inline", 1);
        Check(inline.ProtocolVersion == ProtocolConstants.NamedMotionVersion &&
            SnapshotJson.Deserialize(SnapshotJson.Serialize(inline)).Root.FocusSelectionMotion == "arrive",
            "an inline source entrance advertises its protocol version and round trips");
        Check(ViewSnapshotValidator.Validate(inline with { ProtocolVersion = ProtocolConstants.NamedMotionVersion - 1 }).Count != 0 &&
            ViewSnapshotValidator.Validate(inline with { Root = inline.Root with { FocusSelectionMotion = "bad name" } }).Count != 0,
            "older hosts and invalid recipe names reject the inline entrance");
        Check(ViewSnapshotValidator.Validate(inline with { Root = inline.Root with
            { DefaultFocusPresentation = inline.Root.DefaultFocusPresentation! with { Transition = new("cards", "one", 0) } } }).Count != 0,
            "passive summaries keep their navigation boundary");
        const string generation = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var refreshed = inline with { Sequence = 2, Root = inline.Root with { FocusSelectionMotion = "other" } };
        var delta = WidgetPresentationDiff.Create(inline, refreshed, generation, 1, PresentationUpdateCapabilities.Current,
            WidgetPresentationTransactionKind.IncrementalUpdate).Update;
        Check(delta != null && PresentationUpdateMaterializer.Apply(inline, delta, generation).Root.FocusSelectionMotion == "other",
            "an inline recipe change survives incremental publication");
        var shortcut = UI.PosterTile("Example", "Ready", "open", "poster")
            .Shortcut(ControllerButton.Y, "Launch", actionId: "launch").WithFocusBadge(ControllerButton.Y);
        var stationary = new WidgetView(UI.Stack("home")).WithModal(new("details", "Details",
            UI.Button("Done", "done", "done"), "done", "back") { FadeOnly = true }).CreateSnapshot("widget", 1);
        Check(stationary.Root.ModalFadeOnly == true && stationary.ProtocolVersion == ProtocolConstants.ModalFadeOnlyVersion &&
            ViewSnapshotValidator.Validate(stationary).Count == 0, "stationary modal transition is opt-in and versioned");
        var badged = new WidgetView(shortcut).CreateSnapshot("widget", 1);
        Check(badged.ProtocolVersion == ProtocolConstants.FocusedShortcutBadgeVersion &&
            !ViewSnapshotValidator.Validate(badged).Any() && badged.Root.Shortcuts.Single() is
                { ShowOnFocus: true, ActionId: "launch", Label: "Launch" }, "badge uses the declared shortcut");
        Check(ViewSnapshotValidator.Validate(badged with { ProtocolVersion = ProtocolConstants.NamedMotionVersion }).Count != 0,
            "older hosts cannot accept a focused shortcut badge");
        var plain = UI.Stack("plain", UI.Button("Play", "play", "play"));
        NavigationShellDestination[] destinations = [new("home", "Home", "home", WidgetGlyph.Play),
            new("library", "Library", "library", WidgetGlyph.Music)];
        var parts = UI.NavigationShellParts("composed", "home", "play", plain, destinations);
        var legacy = new WidgetView(UI.NavigationShell("composed", "home", "play", plain, destinations)).CreateSnapshot("same", 1);
        var composed = new WidgetView(parts.Compose()).CreateSnapshot("same", 1);
        Check(SnapshotJson.Serialize(legacy).SequenceEqual(SnapshotJson.Serialize(composed)), "Compose preserves the existing shell contract");
        var animated = new WidgetView(parts.WithTransitions().Compose()).CreateSnapshot("animated", 1);
        Check(ViewSnapshotValidator.Validate(animated).Count == 0, "composed animated shell validates");
        var selected = new WidgetView((UI.Button("Home", "home", "home") with { IsSelected = true })
            .TransitionSelection("custom", "home", 0)).CreateSnapshot("custom", 1);
        Check(selected.Root.Transition?.Kind == WidgetTransitionKind.Selection && selected.Root.IsSelected == true,
            "custom tab selection retains its selected state");
        var conflicting = new WidgetView(UI.Stack("root",
            UI.Stack("one").TransitionContent("tabs", "home", 0),
            UI.Stack("two").TransitionContent("tabs", "library", 1)));
        try { conflicting.CreateSnapshot("conflict", 1); throw new InvalidOperationException("conflicting group accepted"); }
        catch (ProtocolValidationException error) { Check(error.Errors.Any(item => item.Code == "transition_group_conflict"), "conflict diagnostic"); }
        var nested = new WidgetView(UI.Stack("outer",
            UI.Stack("inner").TransitionContent("inner.tabs", "home", 0)).TransitionContent("outer.tabs", "home", 0));
        try { nested.CreateSnapshot("nested", 1); throw new InvalidOperationException("nested captures accepted"); }
        catch (ProtocolValidationException error) { Check(error.Errors.Any(item => item.Code == "nested_content_transition"), "nested diagnostic"); }
        var route = new WidgetView(UI.Stack("page", UI.Button("Back", "back", "back"))
            .InputScope("preview").TransitionPage("navigation", "capture", WidgetNavigationOperation.Forward)).CreateSnapshot("widget", 1);
        Check(route.ProtocolVersion == ProtocolConstants.PageNavigationVersion && route.ActiveInputScopeId == "preview", "page contract version and scope");
        Check(SnapshotJson.Deserialize(SnapshotJson.Serialize(route)).Root.Transition == route.Root.Transition, "page JSON round trip");
        Check(ViewSnapshotValidator.Validate(route with { ProtocolVersion = 79 }).Count != 0, "old hosts reject page navigation");
        Check(ViewSnapshotValidator.Validate(route with { Root = route.Root with { Transition = route.Root.Transition! with { Navigation = null } } }).Count != 0, "page operation is required");
        Check(ViewSnapshotValidator.Validate(first with { Root = first.Root with { Transition = first.Root.Transition! with { Navigation = WidgetNavigationOperation.Back } } }).Count != 0, "section cannot masquerade as navigation");
        var tabbedPage = new WidgetView(UI.Stack("page",
            UI.Stack("tabs").TransitionContent("tabs", "songs", 0))
            .TransitionPage("pages", "library", WidgetNavigationOperation.Forward)).CreateSnapshot("widget", 1);
        Check(ViewSnapshotValidator.Validate(tabbedPage).Count == 0, "pages may contain sibling section regions");
        var scrollingPage = new WidgetView(UI.VerticalScroll("scrolling", UI.Button("Open", "open", "open"))
            .TransitionPage("pages", "library", WidgetNavigationOperation.Back)).CreateSnapshot("widget", 1);
        Check(ViewSnapshotValidator.Validate(scrollingPage).Count == 0, "page declarations preserve native scroll containers");
        return Task.CompletedTask;
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
    }
}
