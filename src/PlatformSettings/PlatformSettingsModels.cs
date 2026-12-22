using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WidgetRail.PlatformSettings;

[JsonConverter(typeof(JsonStringEnumConverter<MotionPreference>))]
public enum MotionPreference
{
    System,
    Full,
    Reduced,
}

[JsonConverter(typeof(JsonStringEnumConverter<ContrastPreference>))]
public enum ContrastPreference
{
    System,
    Standard,
    High,
}

[JsonConverter(typeof(JsonStringEnumConverter<TransparencyPreference>))]
public enum TransparencyPreference
{
    Full,
    Reduced,
}

[JsonConverter(typeof(JsonStringEnumConverter<WidgetSurfaceAppearanceOverride>))]
public enum WidgetSurfaceAppearanceOverride
{
    Widget,
    Theme,
    Transparent,
    Solid,
}


[JsonConverter(typeof(JsonStringEnumConverter<OverlayPosition>))]
public enum OverlayPosition { Center, BottomLeft, BottomRight }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetFocusAnimation>))]
public enum WidgetFocusAnimation { Fade = 0, None = 2, Settle = 3 }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetSectionAnimation>))]
public enum WidgetSectionAnimation { Paging, Slide, None, VerticalSlide, Reveal, CoverSlide }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetPageAnimation>))]
public enum WidgetPageAnimation { Slide, VerticalSlide, Fade, Reveal, CoverSlide, None }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetModalAnimation>))]
public enum WidgetModalAnimation { Lift, Zoom }

public sealed record AppearanceSettings
{
    public const double MinimumInterfaceScale = 0.5;
    public const double MaximumInterfaceScale = 1.25;
    public const double MinimumTextScale = 0.85;
    public const double MaximumTextScale = 1.5;
    public const double MinimumBackdropOpacity = 0;
    public const double MaximumBackdropOpacity = 0.8;
    public const double MinimumWidgetAnimationSpeed = 0.5;
    public const double MaximumWidgetAnimationSpeed = 2;

    [JsonRequired]
    public required string ThemeId { get; init; }

    [JsonRequired]
    public required string ThemeVersion { get; init; }

    [JsonRequired]
    public required double InterfaceScale { get; init; }

    [JsonRequired]
    public required double TextScale { get; init; }

    [JsonRequired]
    public required double BackdropOpacity { get; init; }

    [JsonRequired]
    public required MotionPreference Motion { get; init; }

    /// <summary>
    /// Host-owned contrast policy. This is intentionally additive to schema
    /// version 1 so settings written by older builds remain readable.
    /// </summary>
    public ContrastPreference Contrast { get; init; } = ContrastPreference.System;

    /// <summary>
    /// Raises rendered text to at least semibold after WRSS resolution.
    /// Existing settings that omit this value retain the legacy disabled behavior.
    /// Fresh installations use the explicit value in Default.
    /// </summary>
    public bool BoldText { get; init; }

    /// <summary>Removes blur, translucent surfaces, and partial node opacity.</summary>
    public TransparencyPreference Transparency { get; init; } = TransparencyPreference.Full;

    /// <summary>Disables acrylic blur without changing intentionally transparent surfaces or content opacity.</summary>
    public bool AcrylicEffects { get; init; } = true;

    /// <summary>Enables the host's overlay entrance and exit animation.</summary>
    public bool AnimateOverlayVisibility { get; init; } = true;

    /// <summary>
    /// Controls only host-owned transitions between tray-selected widgets.
    /// Existing settings that omit this value retain the legacy disabled behavior.
    /// Fresh installations use the explicit value in Default.
    /// </summary>
    public bool AnimateWidgetSwitching { get; init; }
    /// <summary>Host-owned transitions between sections within a widget.</summary>
    public WidgetFocusAnimation FocusAnimation { get; init; } = WidgetFocusAnimation.Settle;
    public WidgetSectionAnimation SectionAnimation { get; init; } = WidgetSectionAnimation.Slide;
    public WidgetPageAnimation PageAnimation { get; init; } = WidgetPageAnimation.Slide;
    /// <summary>Host-owned opening and closing motion for widget dialogs.</summary>
    public bool AnimateWidgetModals { get; init; } = true;
    /// <summary>Motion recipe used when widget dialog animations are enabled.</summary>
    public WidgetModalAnimation ModalAnimation { get; init; } = WidgetModalAnimation.Zoom;
    /// <summary>Shared speed multiplier for widget sections, navigation and dialogs.</summary>
    public double WidgetAnimationSpeed { get; init; } = 1;

    /// <summary>Screen anchor for the widget and its guide and tray.</summary>
    public OverlayPosition OverlayPosition { get; init; } = OverlayPosition.Center;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RailAtTop { get; init; }
    public IReadOnlyDictionary<string, DisplayLayout> DisplayLayouts { get; init; } =
        new Dictionary<string, DisplayLayout>(StringComparer.Ordinal);

    /// <summary>Global host-owned override; Widget preserves each declaration.</summary>
    public WidgetSurfaceAppearanceOverride WidgetSurfaceAppearance { get; init; } =
        WidgetSurfaceAppearanceOverride.Widget;

    /// <summary>Bounded exact widget-ID overrides applied ahead of the global value.</summary>
    public IReadOnlyDictionary<string, WidgetSurfaceAppearanceOverride>
        WidgetSurfaceAppearanceOverrides { get; init; } =
            new Dictionary<string, WidgetSurfaceAppearanceOverride>(StringComparer.Ordinal);

    /// <summary>Per-monitor sizing; the global pair remains the fallback for unseen displays.</summary>
    public IReadOnlyDictionary<string, DisplayScaleSettings> DisplayScales { get; init; } =
        new Dictionary<string, DisplayScaleSettings>(StringComparer.Ordinal);

    public static AppearanceSettings Default { get; } = new()
    {
        ThemeId = ThemeIdentity.BuiltInMonoInk,
        ThemeVersion = ThemeIdentity.BuiltInMonoInkVersion,
        InterfaceScale = 1,
        TextScale = 1,
        BackdropOpacity = 0.64,
        Motion = MotionPreference.System,
        Contrast = ContrastPreference.System,
        BoldText = true,
        Transparency = TransparencyPreference.Full,
        AnimateWidgetSwitching = true,
        WidgetSurfaceAppearance = WidgetSurfaceAppearanceOverride.Widget,
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<ControllerOpenShortcut>))]
public enum ControllerOpenShortcut { Guide, ViewMenu }

[JsonConverter(typeof(JsonStringEnumConverter<ControllerBackend>))]
public enum ControllerBackend { ViGEmBus, Automatic, Viiper }

[JsonConverter(typeof(JsonStringEnumConverter<EmulatedController>))]
public enum EmulatedController { Xbox360, DualSense }

public enum ControllerOutputRoute { Unavailable, ViGEmXbox360, ViiperXbox360, ViiperDualSense }

public sealed record ControllerSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreferredController { get; init; }
    public static bool IsControllerKey(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') && value.Any(c => c != '0');

    // Default-valued fields stay absent in existing profile files.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ControllerBackend Backend { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public EmulatedController Emulation { get; init; }

    public ControllerOutputRoute ResolveOutput(bool viGEmReady, bool viiperReady) =>
        (Backend, Emulation) switch
        {
            (ControllerBackend.Viiper or ControllerBackend.Automatic, EmulatedController.DualSense)
                when viiperReady => ControllerOutputRoute.ViiperDualSense,
            (ControllerBackend.Viiper or ControllerBackend.Automatic, EmulatedController.Xbox360)
                when viiperReady => ControllerOutputRoute.ViiperXbox360,
            (ControllerBackend.ViGEmBus or ControllerBackend.Automatic, EmulatedController.Xbox360)
                when viGEmReady => ControllerOutputRoute.ViGEmXbox360,
            _ => ControllerOutputRoute.Unavailable,
        };

    /// <summary>Legacy F1 preference, read only when OverlayShortcut is absent.</summary>
    public bool F1ShortcutEnabled { get; init; }
    public OverlayShortcutSettings? OverlayShortcut { get; init; }
    public OverlayShortcutSettings? ReplaySaveShortcut { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrayKeyboardShortcuts? TrayShortcuts { get; init; }

    public OverlayShortcutSettings GetShortcut(HostKeyboardShortcutKind kind) => kind switch
    {
        HostKeyboardShortcutKind.Overlay => EffectiveOverlayShortcut,
        HostKeyboardShortcutKind.SaveReplay => EffectiveReplaySaveShortcut,
        HostKeyboardShortcutKind.TrayUp => TrayShortcuts?.Up ?? OverlayShortcutSettings.DefaultFor(kind),
        HostKeyboardShortcutKind.TrayRight => TrayShortcuts?.Right ?? OverlayShortcutSettings.DefaultFor(kind),
        HostKeyboardShortcutKind.TrayDown => TrayShortcuts?.Down ?? OverlayShortcutSettings.DefaultFor(kind),
        HostKeyboardShortcutKind.TrayLeft => TrayShortcuts?.Left ?? OverlayShortcutSettings.DefaultFor(kind),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    public ControllerSettings WithShortcut(HostKeyboardShortcutKind kind, OverlayShortcutSettings shortcut)
    {
        var slots = TrayShortcuts ?? new();
        return kind switch {
            HostKeyboardShortcutKind.Overlay => this with { OverlayShortcut = shortcut, F1ShortcutEnabled = false },
            HostKeyboardShortcutKind.SaveReplay => this with { ReplaySaveShortcut = shortcut },
            HostKeyboardShortcutKind.TrayUp => this with { TrayShortcuts = slots with { Up = shortcut } },
            HostKeyboardShortcutKind.TrayRight => this with { TrayShortcuts = slots with { Right = shortcut } },
            HostKeyboardShortcutKind.TrayDown => this with { TrayShortcuts = slots with { Down = shortcut } },
            HostKeyboardShortcutKind.TrayLeft => this with { TrayShortcuts = slots with { Left = shortcut } },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
    [JsonIgnore]
    public OverlayShortcutSettings EffectiveOverlayShortcut => OverlayShortcut ?? new() { Enabled = F1ShortcutEnabled };
    [JsonIgnore]
    public OverlayShortcutSettings EffectiveReplaySaveShortcut => ReplaySaveShortcut ?? OverlayShortcutSettings.ReplayDefault;
    public bool ExclusiveControl { get; init; }
    public long Revision { get; init; }
    public ControllerOpenShortcut OpenShortcut { get; init; } = ControllerOpenShortcut.ViewMenu;
    /// <summary>Opt-in continuous vertical scrolling after holding the D-pad; taps retain ordinary focus navigation.</summary>
    public bool HoldDpadToScroll { get; init; }
}

public sealed record BuiltInWidgetSettings
{
    public const string SettingsWidgetId = "widgetrail.firstparty.settings";
    public IReadOnlyList<string> DisabledIds { get; init; } = [];
    public bool IsEnabled(string id) => id is "settings" or SettingsWidgetId || !DisabledIds.Contains(id, StringComparer.Ordinal);
}

public sealed record PlatformSettingsDocument
{
    public const int CurrentSchemaVersion = 3;
    public const string DefaultHomeWidgetId = "settings";

    [JsonRequired]
    public required int SchemaVersion { get; init; }

    [JsonRequired]
    public required AppearanceSettings Appearance { get; init; }

    public ControllerSettings Controllers { get; init; } = new();
    public string HomeWidgetId { get; init; } = DefaultHomeWidgetId;
    public BuiltInWidgetSettings BuiltInWidgets { get; init; } = new();
    public CaptureConfirmationSettings CaptureConfirmations { get; init; } = new();
    public CaptureReplayPreferences ReplayCapture { get; init; } = new();

    public static PlatformSettingsDocument Default { get; } = new()
    {
        SchemaVersion = CurrentSchemaVersion,
        Appearance = AppearanceSettings.Default,
        Controllers = new() { OverlayShortcut = OverlayShortcutSettings.Default },
    };
}

public static partial class ThemeIdentity
{
    public const string BuiltInDefault = "builtin.default";
    public const string BuiltInDefaultVersion = "1.0.0";
    public const string BuiltInCoolSlate = "widgetrail.builtin.cool-slate";
    public const string BuiltInCoolSlateVersion = "1.0.0";
    public const string BuiltInNeonCircuit = "widgetrail.builtin.neon-circuit";
    public const string BuiltInNeonCircuitVersion = "1.0.0";
    public const string BuiltInArcadeRush = "widgetrail.builtin.arcade-rush";
    public const string BuiltInArcadeRushVersion = "1.0.0";
    public const string BuiltInRedline = "widgetrail.builtin.redline";
    public const string BuiltInRedlineVersion = "1.0.0";
    public const string BuiltInMineralLight = "widgetrail.builtin.mineral-light";
    public const string BuiltInMineralLightVersion = "1.0.0";
    public const string BuiltInCanopy = "widgetrail.builtin.canopy";
    public const string BuiltInCanopyVersion = "1.0.0";
    public const string BuiltInAmberSignal = "widgetrail.builtin.amber-signal";
    public const string BuiltInAmberSignalVersion = "1.0.0";
    public const string BuiltInVelvetDusk = "widgetrail.builtin.velvet-dusk";
    public const string BuiltInVelvetDuskVersion = "1.0.0";
    public const string BuiltInMonoInk = "widgetrail.builtin.mono-ink";
    public const string BuiltInMonoInkVersion = "1.0.0";
    public const int MaximumLength = 128;

    public static bool IsBuiltIn(string? value) =>
        value is BuiltInDefault or BuiltInCoolSlate or BuiltInNeonCircuit or BuiltInArcadeRush
             or BuiltInRedline
             or BuiltInMineralLight or BuiltInCanopy or BuiltInAmberSignal or BuiltInVelvetDusk or BuiltInMonoInk;

    public static bool IsValid(string? value) =>
        value is { Length: > 0 and <= MaximumLength } &&
        value is not "." and not ".." &&
        ThemeIdRegex().IsMatch(value);

    public static bool IsValidPublisher(string? value) =>
        value is { Length: > 0 and <= MaximumLength } && PublisherIdRegex().IsMatch(value);

    public static bool TryParseCanonicalVersion(string? value, out Version? version)
    {
        version = null;
        return value is { Length: > 0 and <= 64 } &&
               Version.TryParse(value, out version) &&
               string.Equals(version.ToString(), value, StringComparison.Ordinal);
    }

    [GeneratedRegex("\\A[a-z0-9](?:[a-z0-9._-]{0,127})\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ThemeIdRegex();

    [GeneratedRegex("\\A[a-z][a-z0-9_]*(?:\\.[a-z][a-z0-9_]*)+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PublisherIdRegex();
}

public static class PlatformSettingsValidator
{
    public static IReadOnlyList<PlatformSettingsValidationError> Validate(PlatformSettingsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<PlatformSettingsValidationError>();
        if (!ThemeIdentity.IsValid(document.HomeWidgetId))
            Add("$.homeWidgetId", "invalid_home_widget_id", "Home widget must be a valid widget identifier.");
        if (document.ReplayCapture?.IsWellFormed() != true)
            Add("$.replayCapture", "invalid_replay_preferences", "Replay capture preferences or approved application are invalid.");
        if (document.BuiltInWidgets?.DisabledIds is not { } disabled || disabled.Count > 64 ||
            disabled.Any(id => id is "settings" or BuiltInWidgetSettings.SettingsWidgetId || !ThemeIdentity.IsValid(id)) ||
            disabled.Distinct(StringComparer.Ordinal).Count() != disabled.Count)
            Add("$.builtInWidgets.disabledIds", "invalid_widget_ids", "Disabled widget IDs must be unique supported identifiers; Settings cannot be disabled.");
        if (document.CaptureConfirmations is not { Widgets: { } confirmations } capture ||
            capture.ResetVersion < 0 || capture.ResetVersion > CaptureConfirmationSettings.MaximumResetVersion ||
            confirmations.Count > CaptureConfirmationSettings.MaximumWidgets ||
            confirmations.Any(pair => !ThemeIdentity.IsValid(pair.Key) || pair.Value is null))
            Add("$.captureConfirmations", "invalid_capture_confirmations", "Capture confirmations must contain bounded valid widget choices and a valid reset version.");
        if (document.SchemaVersion != PlatformSettingsDocument.CurrentSchemaVersion)
            Add("$.schemaVersion", "unsupported_version",
                $"Expected settings schema version {PlatformSettingsDocument.CurrentSchemaVersion}.");
        if (document.Controllers is null)
            Add("$.controllers", "required", "Controller settings are required.");
        else if (document.Controllers.Revision < 0 || document.Controllers.Revision > 9_007_199_254_740_990L)
            Add("$.controllers.revision", "invalid_revision", "Controller settings revision is invalid.");
        if (document.Controllers?.PreferredController is { } preferred && !ControllerSettings.IsControllerKey(preferred))
            Add("$.controllers.preferredController", "invalid_controller", "Invalid preferred controller.");
        if (document.Controllers is { } controls &&
            (!Enum.IsDefined(controls.Backend) || !Enum.IsDefined(controls.Emulation) ||
             controls.Backend == ControllerBackend.ViGEmBus && controls.Emulation != EmulatedController.Xbox360))
            Add("$.controllers.backend", "invalid_output", "Select a compatible controller backend and emulation.");
        if (document.Controllers is not null && !Enum.IsDefined(document.Controllers.OpenShortcut))
            Add("$.controllers.openShortcut", "invalid_enum", "Controller shortcut is invalid.");
        if (document.Controllers?.OverlayShortcut is { } shortcut && !shortcut.IsWellFormed())
            Add("$.controllers.overlayShortcut", "invalid_shortcut", "Keyboard shortcut requires a supported key and modifier combination.");
        if (document.Controllers?.TrayShortcuts is { } slots && !slots.IsWellFormed())
            Add("$.controllers.trayShortcuts", "invalid_shortcut", "Tray shortcut requires a supported key and modifier combination.");
        if (document.Controllers?.ReplaySaveShortcut is { } replayShortcut && !replayShortcut.IsWellFormed())
            Add("$.controllers.replaySaveShortcut", "invalid_shortcut", "Replay shortcut requires a supported key and modifier combination.");
        if (document.Appearance is null)
        {
            Add("$.appearance", "required", "Appearance settings are required.");
            return errors;
        }
        var appearance = document.Appearance;
        if (!ThemeIdentity.IsValid(appearance.ThemeId))
            Add("$.appearance.themeId", "invalid_theme_id",
                "Theme ID must be a lowercase portable identifier of at most 128 characters.");
        if (!ThemeIdentity.TryParseCanonicalVersion(appearance.ThemeVersion, out _))
            Add("$.appearance.themeVersion", "invalid_theme_version",
                "Theme version must use canonical dotted numeric notation.");
        Range(appearance.InterfaceScale, AppearanceSettings.MinimumInterfaceScale,
            AppearanceSettings.MaximumInterfaceScale, "$.appearance.interfaceScale");
        Range(appearance.TextScale, AppearanceSettings.MinimumTextScale,
            AppearanceSettings.MaximumTextScale, "$.appearance.textScale");
        if (appearance.DisplayLayouts is null || appearance.DisplayLayouts.Count > DisplayScalePolicy.MaximumDisplays ||
            appearance.DisplayLayouts.Any(pair => !DisplayScalePolicy.IsValidId(pair.Key) ||
                pair.Value is null || !Enum.IsDefined(pair.Value.Alignment)))
            Add("$.appearance.displayLayouts", "invalid_display_layouts", "Invalid display layout.");
        if (appearance.DisplayScales is null || appearance.DisplayScales.Count > DisplayScalePolicy.MaximumDisplays)
            Add("$.appearance.displayScales", "invalid_display_scales", "Display sizes must be a bounded map.");
        else foreach (var pair in appearance.DisplayScales)
        {
            if (!DisplayScalePolicy.IsValidId(pair.Key) || pair.Value is null)
            {
                Add("$.appearance.displayScales", "invalid_display_scales", "Invalid display size entry.");
                continue;
            }
            Range(pair.Value.InterfaceScale, AppearanceSettings.MinimumInterfaceScale,
                AppearanceSettings.MaximumInterfaceScale, "$.appearance.displayScales.interfaceScale");
            Range(pair.Value.TextScale, AppearanceSettings.MinimumTextScale,
                AppearanceSettings.MaximumTextScale, "$.appearance.displayScales.textScale");
        }
        Range(appearance.BackdropOpacity, AppearanceSettings.MinimumBackdropOpacity,
            AppearanceSettings.MaximumBackdropOpacity, "$.appearance.backdropOpacity");
        if (!Enum.IsDefined(appearance.Motion))
            Add("$.appearance.motion", "invalid_enum", "Motion preference is invalid.");
        if (!Enum.IsDefined(appearance.ModalAnimation))
            Add("$.appearance.modalAnimation", "invalid_enum", "Dialog animation is invalid.");
        if (!Enum.IsDefined(appearance.FocusAnimation))
            Add("$.appearance.focusAnimation", "invalid_enum", "Focus animation is invalid.");
        if (!Enum.IsDefined(appearance.PageAnimation))
            Add("$.appearance.pageAnimation", "invalid_enum", "Page animation is invalid.");
        if (!Enum.IsDefined(appearance.SectionAnimation))
            Add("$.appearance.sectionAnimation", "invalid_enum", "Section animation is invalid.");
        Range(appearance.WidgetAnimationSpeed, AppearanceSettings.MinimumWidgetAnimationSpeed,
            AppearanceSettings.MaximumWidgetAnimationSpeed, "$.appearance.widgetAnimationSpeed");
        if (!Enum.IsDefined(appearance.OverlayPosition))
            Add("$.appearance.overlayPosition", "invalid_enum", "Overlay position is invalid.");
        if (!Enum.IsDefined(appearance.Contrast))
            Add("$.appearance.contrast", "invalid_enum", "Contrast preference is invalid.");
        if (!Enum.IsDefined(appearance.Transparency))
            Add("$.appearance.transparency", "invalid_enum", "Transparency preference is invalid.");
        if (!Enum.IsDefined(appearance.WidgetSurfaceAppearance))
            Add("$.appearance.widgetSurfaceAppearance", "invalid_enum",
                "Widget surface appearance preference is invalid.");
        if (appearance.WidgetSurfaceAppearanceOverrides is null)
            Add("$.appearance.widgetSurfaceAppearanceOverrides", "required",
                "Widget surface appearance overrides are required.");
        else
        {
            if (appearance.WidgetSurfaceAppearanceOverrides.Count > 256)
                Add("$.appearance.widgetSurfaceAppearanceOverrides", "too_many",
                    "At most 256 widget surface appearance overrides are allowed.");
            foreach (var (widgetId, value) in appearance.WidgetSurfaceAppearanceOverrides)
            {
                if (!ThemeIdentity.IsValid(widgetId))
                    Add("$.appearance.widgetSurfaceAppearanceOverrides", "invalid_widget_id",
                        "Widget surface override IDs must be lowercase portable identifiers.");
                if (!Enum.IsDefined(value))
                    Add($"$.appearance.widgetSurfaceAppearanceOverrides.{widgetId}", "invalid_enum",
                        "Widget surface appearance override is invalid.");
            }
        }
        return errors;

        void Range(double value, double minimum, double maximum, string path)
        {
            if (!double.IsFinite(value) || value < minimum || value > maximum)
                Add(path, "out_of_range", $"Value must be between {minimum} and {maximum}.");
        }

        void Add(string path, string code, string message) =>
            errors.Add(new PlatformSettingsValidationError(path, code, message));

    }
}

public sealed record PlatformSettingsValidationError(string Path, string Code, string Message);

public sealed class PlatformSettingsException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}
