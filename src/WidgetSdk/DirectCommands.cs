using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Callbacks stay in the worker. The ordinary action ID defaults to the control ID.</summary>
public static partial class UI
{
    private static T RequireHandler<T>(T handler) where T : Delegate =>
        handler ?? throw new ArgumentNullException(nameof(handler));

    public static ButtonElement Button(string label, Action action, string id) =>
        Button(label, id, id) with { Command = RequireHandler(action) };

    public static ButtonElement Button(string label, Func<Task> action, string id) =>
        Button(label, id, id) with { Command = RequireHandler(action) };

    public static ButtonElement Button(string label, Func<CancellationToken, ValueTask> action, string id) =>
        Button(label, id, id) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetGlyph glyph, Action action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(glyph, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetGlyph glyph, Func<Task> action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(glyph, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetGlyph glyph, Func<CancellationToken, ValueTask> action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(glyph, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetIcon icon, Action action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(icon, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetIcon icon, Func<Task> action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(icon, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ButtonElement IconButton(WidgetIcon icon, Func<CancellationToken, ValueTask> action, string id, string accessibilityLabel,
        IconButtonVariant variant = IconButtonVariant.Default, IconButtonSize size = IconButtonSize.Medium) =>
        IconButton(icon, id, id, accessibilityLabel, variant, size) with { Command = RequireHandler(action) };

    public static ActionSurfaceElement ActionSurface(Action action, string id, string accessibilityLabel,
        ActionSurfaceOrientation orientation, params WidgetElement[] children) =>
        ActionSurface(id, id, accessibilityLabel, orientation, children) with { Command = RequireHandler(action) };

    public static ActionSurfaceElement ActionSurface(Func<Task> action, string id, string accessibilityLabel,
        ActionSurfaceOrientation orientation, params WidgetElement[] children) =>
        ActionSurface(id, id, accessibilityLabel, orientation, children) with { Command = RequireHandler(action) };

    public static ActionSurfaceElement ActionSurface(Func<CancellationToken, ValueTask> action, string id, string accessibilityLabel,
        ActionSurfaceOrientation orientation, params WidgetElement[] children) =>
        ActionSurface(id, id, accessibilityLabel, orientation, children) with { Command = RequireHandler(action) };

    public static ButtonElement Switch(string label, bool isOn, Action<bool> action, string id,
        bool isDisabled = false, bool showLabel = true) =>
        Switch(label, isOn, id, id, isDisabled, showLabel) with { Command = RequireHandler(action) };

    public static ButtonElement Switch(string label, bool isOn, Func<bool, Task> action, string id,
        bool isDisabled = false, bool showLabel = true) =>
        Switch(label, isOn, id, id, isDisabled, showLabel) with { Command = RequireHandler(action) };

    public static ButtonElement Switch(string label, bool isOn, Func<bool, CancellationToken, ValueTask> action, string id,
        bool isDisabled = false, bool showLabel = true) =>
        Switch(label, isOn, id, id, isDisabled, showLabel) with { Command = RequireHandler(action) };

    public static SliderElement Slider(double value, double minimum, double maximum, double step,
        Action<double> valueChanged, string id, string accessibilityLabel, string? accessibilityValue = null) =>
        Slider(value, minimum, maximum, step, id, id, accessibilityLabel, accessibilityValue)
            with { Command = RequireHandler(valueChanged) };

    public static SliderElement Slider(double value, double minimum, double maximum, double step,
        Func<double, Task> valueChanged, string id, string accessibilityLabel, string? accessibilityValue = null) =>
        Slider(value, minimum, maximum, step, id, id, accessibilityLabel, accessibilityValue)
            with { Command = RequireHandler(valueChanged) };

    public static SliderElement Slider(double value, double minimum, double maximum, double step,
        Func<double, CancellationToken, ValueTask> valueChanged, string id, string accessibilityLabel, string? accessibilityValue = null) =>
        Slider(value, minimum, maximum, step, id, id, accessibilityLabel, accessibilityValue)
            with { Command = RequireHandler(valueChanged) };

    public static TextEntryElement TextEntry(string value, string placeholder, Action<string> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        TextEntry(value, placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    public static TextEntryElement TextEntry(string value, string placeholder, Func<string, Task> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        TextEntry(value, placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    public static TextEntryElement TextEntry(string value, string placeholder, Func<string, CancellationToken, ValueTask> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        TextEntry(value, placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    public static TextEntryElement SensitiveTextEntry(string placeholder, Action<string> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        SensitiveTextEntry(placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    public static TextEntryElement SensitiveTextEntry(string placeholder, Func<string, Task> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        SensitiveTextEntry(placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    public static TextEntryElement SensitiveTextEntry(string placeholder, Func<string, CancellationToken, ValueTask> action, string id,
        int maximumLength = ProtocolConstants.MaximumTextEntryLength) =>
        SensitiveTextEntry(placeholder, id, id, maximumLength) with { Command = RequireHandler(action) };

    /// <summary>Receives the stable option ID, never a translated label or position.</summary>
    public static SelectElement Select(string label, IReadOnlyList<(string Id, string Label)> options,
        string selectedId, Action<string> changed, string id, string? accessibilityLabel = null) =>
        Select(label, options.Select(o => new SelectOption(o.Id, o.Label, o.Id, o.Id == selectedId)).ToArray(),
            id, accessibilityLabel) with { Command = RequireHandler(changed) };

    public static SelectElement Select(string label, IReadOnlyList<(string Id, string Label)> options,
        string selectedId, Func<string, Task> changed, string id, string? accessibilityLabel = null) =>
        Select(label, options.Select(o => new SelectOption(o.Id, o.Label, o.Id, o.Id == selectedId)).ToArray(),
            id, accessibilityLabel) with { Command = RequireHandler(changed) };

    public static SelectElement Select(string label, IReadOnlyList<(string Id, string Label)> options,
        string selectedId, Func<string, CancellationToken, ValueTask> changed, string id, string? accessibilityLabel = null) =>
        Select(label, options.Select(o => new SelectOption(o.Id, o.Label, o.Id, o.Id == selectedId)).ToArray(),
            id, accessibilityLabel) with { Command = RequireHandler(changed) };
}
