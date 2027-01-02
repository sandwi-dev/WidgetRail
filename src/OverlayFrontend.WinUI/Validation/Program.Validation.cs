namespace WidgetRail.OverlayFrontend.WinUI;

internal static partial class Program
{
    // Match ConfigureValidation's route precedence, not arbitrary --validate-* prefixes:
    // production switch/replay diagnostics still elect their real settings profile.
    static partial void IsValidationLaunch(IReadOnlyList<string> arguments, ref bool fixture)
    {
        if (arguments.Contains("--measure-hidden-presentation")) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validation-xaml-change") is { } change)
            Validation.XamlTrial.Configure(change);
        if (Shell.FrontendArguments.Value(arguments, "--validate-capture-reveal") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--capture-browser-source") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-web-session-capture") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-web-session-microphone") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-web-session-backend") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--discord-webview-prototype") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--discord-capture-probe") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-overlay-mouse") is not null) { fixture = true; return; }
        if (arguments.Contains("--validate-dialog-input")) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-line-graph") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-banner-style") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-desktop-acrylic") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-permission-dialog") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-context-capture") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-capture-delete-playback") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-captured-media") is not null || Shell.FrontendArguments.Value(arguments, "--validate-library-media") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-capture-discovery") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-provider-document") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-editing") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-spatial") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-files") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-site") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-sharing") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-dialogs") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-capabilities") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-popups") is not null) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--validate-webapp-background") is not null) { fixture = true; return; }
        string[] early = ["--validate-controller", "--replay-controller", "--validate-window-preview",
            "--validate-shell-status", "--validate-web-sessions", "--validate-production-shell", "--validate-gamepad-boundary",
            "--validate-embedded-media", "--validate-package-icons", "--validate-shell-sizing",
            "--validate-shell-appearance", "--validate-shell-chrome", "--validate-pinned-window",
            "--validate-slider", "--validate-context-menu"];
        if (arguments.Any(early.Contains)) { fixture = true; return; }
        if (Shell.FrontendArguments.Value(arguments, "--shell-config") is not null) return;
        string[] remaining = ["--validate-extensions", "--validate-text-entry", "--validate-styles", "--validate-glyphs",
            "--validate-modals", "--validate-motion", "--validate-select", "--validate-surfaces",
            "--validate-grouped", "--validate-grouped-flat", "--validate-grouped-adapted",
            "--validate-controls", "--validate-focus-policy", "--validate-indexed",
            "--validate-external-surface", "--validate-collection", "--validate-gridview", "--gallery"];
        fixture = arguments.Any(remaining.Contains) || Shell.FrontendArguments.Value(arguments, "--indexed-validation-pipe") is not null ||
            Shell.FrontendArguments.Value(arguments, "--widget-config") is not null;
    }
}
