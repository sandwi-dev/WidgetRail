using WidgetRail.FirstPartyWidgets.Settings;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class SettingsUsabilityScenarios
{
    public static Task PagesHaveConsistentOwnershipAndFocus()
    {
        var pages = new Dictionary<SettingsPage, ViewSnapshot>();
        foreach (var page in new[] { SettingsPage.Appearance, SettingsPage.Overlay, SettingsPage.Accessibility,
            SettingsPage.Controllers, SettingsPage.ControllerHelp, SettingsPage.About, SettingsPage.Diagnostics })
        {
            var state = new SettingsPresentationState(page, PlatformSettingsDocument.Default,
                new([]), PlatformDiagnosticsSnapshot.Unavailable(), null, "Ready", true, false, false,
                Display: new("test-display", "Test display"));
            if (!SettingsPresentation.TryRender(state, out var view)) throw new Exception("Page missing: " + page);
            var snapshot = view.CreateSnapshot("settings", 1);
            var errors = ViewSnapshotValidator.Validate(snapshot);
            if (errors.Count != 0) throw new Exception(string.Join("; ", errors));
            var nodes = Walk(snapshot.Root).ToDictionary(node => node.Id);
            if (nodes.ContainsKey("settings.quit") || nodes.ContainsKey("settings.restart") || nodes.ContainsKey("settings.restart-silently"))
                throw new Exception("App actions leaked into subpage focus.");
            if (nodes["settings.back"].ActionId != "back") throw new Exception("Subpage lacks header Back.");
            foreach (var node in nodes.Values)
                foreach (var target in new[] { node.Focus?.Up, node.Focus?.Down, node.Focus?.Left, node.Focus?.Right }.OfType<string>())
                    if (!nodes.TryGetValue(target, out var destination) || destination.Kind is not (ViewNodeKind.Button or ViewNodeKind.Select or ViewNodeKind.ActionSurface))
                        throw new Exception($"{page}: {node.Id} points to missing/noninteractive {target}");
            pages.Add(page, snapshot);
        }
        bool Has(SettingsPage page, string id) => Walk(pages[page].Root).Any(node => node.Id == id);
        if (Walk(pages[SettingsPage.About].Root).Single(node => node.Id == "settings.back").Focus?.Down != "about.updates")
            throw new Exception("About Back must reach App updates before Diagnostics.");
        if (!Has(SettingsPage.Appearance, "interface.stepper") || !Has(SettingsPage.Appearance, "overlay.focus-animation") ||
            Has(SettingsPage.Overlay, "interface.stepper") || Has(SettingsPage.Overlay, "overlay.position") || !Has(SettingsPage.Appearance, "overlay.position"))
            throw new Exception("Category ownership overlaps.");
        if (Has(SettingsPage.Accessibility, "motion.system") || Has(SettingsPage.Accessibility, "contrast.high"))
            throw new Exception("Competing switches survived.");
        if (Has(SettingsPage.Controllers, "controllers.exclusive-control") || Has(SettingsPage.Controllers, "controllers.hidhide") ||
            !Has(SettingsPage.ControllerHelp, "controllers.hidhide") || !Has(SettingsPage.ControllerHelp, "controllers.exclusive-control"))
            throw new Exception("Driver details must be available on the help page.");
        return Task.CompletedTask;
    }

    public static Task ExplicitChoicesAreIdempotent()
    {
        foreach (var action in new[] { "motion.choose.system", "motion.choose.full", "motion.choose.reduced",
            "contrast.choose.system", "contrast.choose.standard", "contrast.choose.high", "position.choose.center",
            "position.choose.left", "position.choose.right" })
        {
            if (!SettingsPreferencePolicy.TryCreate(action, out var mutation)) throw new Exception("Missing choice " + action);
            var once = mutation.Apply(PlatformSettingsDocument.Default);
            if (mutation.Apply(once) != once) throw new Exception("Repeated selection toggled " + action);
            if (once.Controllers != PlatformSettingsDocument.Default.Controllers) throw new Exception("Appearance changed input settings.");
        }
        return Task.CompletedTask;
    }

    public static Task SettingRowKeepsControlSemantics()
    {
        var select = UI.Select("Mode", [new("a", "Alpha", "set.alpha", IsSelected: true)], "mode") with { ShowLabel = false };
        var view = new WidgetView(UI.SettingsField("mode.row", "Mode", select, "Choose a mode."), "mode");
        var snapshot = view.CreateSnapshot("row", 1);
        var nodes = Walk(snapshot.Root).ToArray();
        if (ViewSnapshotValidator.Validate(snapshot).Count != 0 || nodes.Count(node => node.Kind == ViewNodeKind.Select) != 1)
            throw new Exception("Setting row duplicated control authority.");
        var control = nodes.Single(node => node.Id == "mode");
        if (control.AccessibilityLabel != "Mode" || control.AccessibilityValue != "Alpha" || control.Text != "Alpha")
            throw new Exception("External label lost accessibility or remained duplicated.");
        if (nodes[0].Kind != ViewNodeKind.Grid || nodes[0].GridMaximumColumns != 2)
            throw new Exception("Setting row must use native responsive layout.");
        return Task.CompletedTask;
    }

    public static Task LabelsDoNotDetermineFieldStructure()
    {
        const string wording = "Action: keep  both spaces";
        var ordinary = SettingsPresentation.View(UI.Stack("header", UI.Button("Back", "back", "settings.back")),
            SettingsPresentation.PageScope("appearance.page", UI.Button(wording, "test", "test")), "test", "appearance.page");
        var nodes = Walk(ordinary.CreateSnapshot("wording", 1).Root).ToArray();
        if (nodes.Single(node => node.Id == "test").Text != wording || nodes.Any(node => node.Id == "test.row.label"))
            throw new Exception("Button punctuation was interpreted as form structure.");
        var toggle = UI.Switch(wording, true, "toggle", "toggle", isDisabled: false, showLabel: false);
        var stepper = UI.Stepper(wording, "120%", "less", "more", "step", true, false, showLabel: false);
        var view = new WidgetView(UI.Stack("root", SettingsPresentation.Field(wording, toggle, "Description: exact  spacing"),
            SettingsPresentation.Field(wording, stepper)), "toggle").CreateSnapshot("external-labels", 1);
        nodes = Walk(view.Root).ToArray();
        if (ViewSnapshotValidator.Validate(view).Count != 0 || nodes.Single(node => node.Id == "toggle").Text != "On" ||
            nodes.Single(node => node.Id == "toggle").AccessibilityLabel != wording + ", On" ||
            nodes.Single(node => node.Id == "toggle.row.label").Text != wording ||
            nodes.Any(node => node.Id == "step.label") || nodes.Single(node => node.Id == "step.increment").IsDisabled != true ||
            nodes.Single(node => node.Id == "step.decrement").AccessibilityLabel != "Decrease " + wording)
            throw new Exception("External labels changed control identity, state, or accessibility.");
        return Task.CompletedTask;
    }

    private static IEnumerable<ViewNode> Walk(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Walk));
}
