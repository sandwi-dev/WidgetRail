using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.AudioMixer;

internal enum AudioMixerPreferredFocusTarget
{
    MasterOutput,
    Microphone,
    Session,
    OutputDevice,
    InputDevice,
    Spatial,
}

internal sealed record AudioMixerSessionPresentation(
    WidgetAudioSession Session,
    AudioMixerSessionControlIds Controls,
    bool Starred = false);

internal sealed record AudioMixerPresentationState(
    AudioMixerViewState ViewState,
    IReadOnlyList<AudioMixerSessionPresentation> Sessions,
    WidgetAudioOutput? Output,
    IReadOnlyList<WidgetAudioDevice> Devices,
    WidgetAudioInput? Input,
    AudioOptionalSectionState DeviceState,
    AudioOptionalSectionState InputState,
    AudioMixerPreferredFocusTarget PreferredFocusTarget,
    string? SelectedSessionId,
    string Status,
    bool StatusIsError,
    bool DeviceSwitchPending = false,
    WidgetAudioSpatial? Spatial = null,
    AudioOptionalSectionState SpatialState = AudioOptionalSectionState.Initial,
    bool SpatialPending = false,
    ToastElement? SpatialFeedback = null);

internal static class AudioMixerPresentation
{
    private const double VolumeStep = AudioMixerWidget.VolumeStep;
    private static readonly WidgetQuickActionCapability DashboardOutputVolume = new(
        WidgetAudioCapabilities.SetOutputVolume.CapabilityId,
        WidgetAudioCapabilities.SetOutputVolume.OperationId);
    private static readonly WidgetQuickActionCapability DashboardOutputMute = new(
        WidgetAudioCapabilities.SetOutputMuted.CapabilityId,
        WidgetAudioCapabilities.SetOutputMuted.OperationId);
    private static readonly WidgetSurfaceHints CompactSurface = new()
    {
        Mode = WidgetSurfaceMode.Compact,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = 520,
        PreferredHeight = 580,
        MinimumWidth = 320,
        MinimumHeight = 360,
    };

    internal static WidgetView Render(AudioMixerPresentationState state)
    {
        var view = RenderContent(state);
        var children = new List<WidgetElement> { view.Root };
        if (state.SpatialFeedback is { } feedback) children.Add(feedback.Classes("audio-toast"));
        return view with
        {
            PinnedLayouts = [Panel(state, true), Panel(state, false)],
            Root = UI.Stack("audio.shell", children.ToArray())
                .InputScope("audio-mixer").Classes("audio-shell"),
        };
    }

    // Projections only read the model and target the same device/session
    // commands as the main mixer. They never create another audio reader.
    private static PinnedPresentationLayout Panel(AudioMixerPresentationState state, bool sessions)
    {
        var id = sessions ? "mixer.levels" : "mixer.output";
        var rows = new List<WidgetElement>();
        var master = id + ".master";
        string? initial = null;
        if (state.Output is { } output && state.ViewState is AudioMixerViewState.Ready or AudioMixerViewState.Empty)
        {
            initial = master + ".slider";
            if (state.Devices.Any(d => d.Direction == WidgetAudioDeviceDirection.Output))
                rows.Add(DeviceSelector(state, WidgetAudioDeviceDirection.Output, "Output", null, initial));
            rows.Add(Level(master, "Master volume", output.Volume, output.IsMuted, "output.volume.set", "output.mute.toggle"));
            if (sessions)
            {
                foreach (var item in state.Sessions.OrderByDescending(s => s.Starred).ThenByDescending(s => s.Session.IsActive).Take(4))
                    rows.Add(Level(item.Controls.Row, item.Session.IsSharedWebView ? "WidgetRail WebView · Shared" : item.Session.DisplayName, item.Session.Volume,
                        item.Session.IsMuted, item.Controls.VolumeSet, item.Controls.Mute));
            }
        }
        else rows.Add(UI.Text(state.Status, id + ".status").Classes("audio-help"));

        var content = UI.Stack(id + ".root", rows.ToArray()).InputScope(id).Classes("audio-dock-body");
        return WidgetView.PinnedLayout(id, sessions ? "Mixer levels" : "Master output",
            new() { PreferredWidth = 358, PreferredHeight = sessions ? 458 : 180,
                MinimumWidth = 280, MinimumHeight = 180 }, content, initial, id)
            with { IndependentSelection = true };

        WidgetElement Level(string key, string label, double value, bool muted, string set, string toggle)
        {
            var percent = VolumePercent(value) + "%";
            var mute = (muted ? "Unmute " : "Mute ") + label;
            return UI.Stack(key + ".level",
                UI.Text(label, key + ".name").Classes("audio-dock-name"),
                UI.Row(key + ".controls",
                    UI.Button("", toggle, key + ".mute").Icon(muted ? WidgetGlyph.Muted : WidgetGlyph.Volume, mute)
                        .Busy(state.DeviceSwitchPending).Classes("audio-dock-mute") with { AccessibilityLabel = mute },
                    UI.Slider(value, 0, 1, VolumeStep, set, key + ".slider", label, accessibilityValue: percent, activationAction: toggle)
                        .Busy(state.DeviceSwitchPending).Classes("audio-volume-slider"),
                    UI.Text(percent, key + ".percent").Classes("audio-volume-value")).Classes("audio-volume-control-row"))
                .Classes("audio-dock-level");
        }
    }

    private static WidgetView RenderContent(AudioMixerPresentationState state)
    {
        var header = UI.Stack("audio.header",
            UI.Text("CONTROL CENTER", "audio.eyebrow", "Control Center").Classes("audio-eyebrow"),
            UI.Text("Audio Mixer", "audio.title", "Audio Mixer").Classes("audio-title"),
            UI.Text(state.Status, "audio.status", state.Status).Classes(
                "audio-status",
                state.StatusIsError ? "is-error" : state.ViewState == AudioMixerViewState.Ready ? "is-live" : "is-neutral"))
            .Classes("audio-header");

        if (state.ViewState is not (AudioMixerViewState.Ready or AudioMixerViewState.Empty) ||
            state.Output is null)
            return RenderNonSessionState(header, state.ViewState);

        var starredSessions = state.Sessions.Where(session => session.Starred).ToArray();
        var ordinarySessions = state.Sessions.Where(session => !session.Starred).ToArray();
        var sessionControls = ordinarySessions.Select(session => session.Controls).ToArray();
        var controlsBySessionId = state.Sessions.ToDictionary(
            item => item.Session.SessionId,
            item => item.Controls,
            StringComparer.Ordinal);
        var firstControls = sessionControls.FirstOrDefault();
        var deviceRetryId = IsRetryable(state.DeviceState) ? "audio.devices.retry" : null;
        var inputFocusId = state.Input is not null
            ? "audio.input.volume.slider"
            : IsRetryable(state.InputState) ? "audio.input.retry" : null;
        var firstSessionFocusId = firstControls?.VolumeSlider;
        var outputDeviceId = state.Devices.Any(device => device.Direction == WidgetAudioDeviceDirection.Output)
            ? "audio.devices.output.select" : null;
        var inputDeviceId = state.Devices.Any(device => device.Direction == WidgetAudioDeviceDirection.Input)
            ? "audio.devices.input.select" : null;
        var currentOutputId = state.Devices.FirstOrDefault(device => device.Direction == WidgetAudioDeviceDirection.Output && device.IsDefault)?.DeviceId;
        var spatial = state.Spatial?.DeviceId == currentOutputId ? state.Spatial : null;
        var spatialId = outputDeviceId is null ? null : spatial is not null ? "audio.spatial.select" : "audio.spatial.retry";
        var lastDeviceId = inputDeviceId ?? spatialId ?? outputDeviceId ?? deviceRetryId;
        var emptyRetryId = state.Sessions.Count == 0 ? "audio.retry" : null;
        var firstFocusAfterMaster = outputDeviceId ?? inputDeviceId ?? deviceRetryId ?? inputFocusId ?? firstSessionFocusId ?? emptyRetryId;
        var initialFocusId = state.PreferredFocusTarget switch
        {
            AudioMixerPreferredFocusTarget.Spatial when spatialId is not null => spatialId,
            AudioMixerPreferredFocusTarget.OutputDevice when outputDeviceId is not null => outputDeviceId,
            AudioMixerPreferredFocusTarget.InputDevice when inputDeviceId is not null => inputDeviceId,
            AudioMixerPreferredFocusTarget.Microphone when state.Input is not null => "audio.input.volume.slider",
            AudioMixerPreferredFocusTarget.Microphone when inputFocusId is not null => inputFocusId,
            AudioMixerPreferredFocusTarget.Microphone when firstSessionFocusId is not null => firstSessionFocusId,
            AudioMixerPreferredFocusTarget.Session when state.SelectedSessionId is not null &&
                controlsBySessionId.TryGetValue(state.SelectedSessionId, out var selectedControls) =>
                selectedControls.VolumeSlider,
            _ => "audio.master.volume.slider",
        };

        var output = state.Output;
        var masterPercent = VolumePercent(output.Volume);
        var quickActions = MasterQuickActions(output, masterPercent);
        var masterMute = UI.Icon(
                output.IsMuted ? WidgetGlyph.Muted : WidgetGlyph.Volume,
                "audio.master.mute.icon",
                output.IsMuted ? "Master output muted" : "Master output audible")
            .Classes("audio-mute-icon", "audio-master-mute", output.IsMuted ? "is-muted" : "is-audible");
        var masterSlider = UI.Slider(
                output.Volume, 0, 1, VolumeStep,
                "output.volume.set",
                "audio.master.volume.slider",
                $"Master output volume, {(output.IsMuted ? "muted" : "audible")}. Select to {(output.IsMuted ? "unmute" : "mute")}",
                accessibilityValue: $"{masterPercent}%",
                activationAction: "output.mute.toggle")
            .Busy(state.DeviceSwitchPending)
            .Classes("audio-volume-slider", "audio-master-slider") with
            { FocusNeighbors = new() { Up = starredSessions.LastOrDefault()?.Controls.VolumeSlider, Down = firstFocusAfterMaster } };
        var masterCard = UI.Stack("audio.master.card",
                UI.Row("audio.master.heading",
                    UI.Text("MASTER OUTPUT", "audio.master.label", "Master output").Classes("audio-master-label"),
                    UI.Text(output.IsMuted ? "MUTED" : "LIVE", "audio.master.state",
                        output.IsMuted ? "Master output muted" : "Master output audible")
                        .Classes("audio-master-state", output.IsMuted ? "is-muted" : "is-live"))
                    .Classes("audio-master-heading"),
                UI.Row("audio.master.controls",
                    masterMute,
                    masterSlider,
                    UI.Text($"{masterPercent}%", "audio.master.volume.value",
                            $"Master output volume {masterPercent} percent")
                        .Classes("audio-volume-value"))
                    .Classes("audio-volume-control-row", "audio-master-controls"))
            .Classes("audio-master-card");

        var supplemental = new List<WidgetElement>();
        if (state.Devices.Count > 0)
        {
            supplemental.Add(UI.Stack("audio.devices.card",
                    DeviceSelector(state, WidgetAudioDeviceDirection.Output, "Output device",
                        "audio.master.volume.slider", spatialId ?? inputDeviceId ?? inputFocusId ?? firstSessionFocusId ?? emptyRetryId),
                    SpatialControl(state, spatial, outputDeviceId,
                        inputDeviceId ?? inputFocusId ?? firstSessionFocusId ?? emptyRetryId),
                    DeviceSelector(state, WidgetAudioDeviceDirection.Input, "Microphone",
                        spatialId ?? outputDeviceId ?? "audio.master.volume.slider", inputFocusId ?? firstSessionFocusId ?? emptyRetryId))
                .Classes("audio-device-card"));
        }
        else if (IsRetryable(state.DeviceState))
        {
            supplemental.Add(RenderOptionalState(
                "devices", "DEVICE NAMES", OptionalStateCopy(state.DeviceState, "device names"),
                "devices.retry", NeedsAccess(state.DeviceState) ? "Review mixer access" : "Retry device names", "audio.master.volume.slider",
                inputFocusId ?? firstSessionFocusId ?? emptyRetryId));
        }
        else if (state.DeviceState is AudioOptionalSectionState.Loading or AudioOptionalSectionState.Empty)
        {
            supplemental.Add(RenderOptionalInfo(
                "devices", "DEVICE NAMES", OptionalStateCopy(state.DeviceState, "device names")));
        }

        if (state.Input is { } input)
        {
            var inputPercent = VolumePercent(input.Volume);
            var inputSlider = UI.Slider(
                    input.Volume, 0, 1, VolumeStep,
                    "input.volume.set", "audio.input.volume.slider",
                    $"Microphone volume, {(input.IsMuted ? "muted" : "live")}. Select to {(input.IsMuted ? "unmute" : "mute")}",
                    accessibilityValue: $"{inputPercent}%",
                    activationAction: "input.mute.toggle")
                .Busy(state.DeviceSwitchPending)
                .Classes("audio-volume-slider", "audio-input-slider")
                with { FocusNeighbors = new() { Up = lastDeviceId ?? "audio.master.volume.slider", Down = firstSessionFocusId ?? emptyRetryId } };
            supplemental.Add(UI.Stack("audio.input.card",
                    UI.Row("audio.input.heading",
                        UI.Text("MICROPHONE LEVEL", "audio.input.label", "Microphone input level")
                            .Classes("audio-master-label"),
                        UI.Text(input.IsMuted ? "MUTED" : "LIVE", "audio.input.state",
                                input.IsMuted ? "Microphone muted" : "Microphone live")
                            .Classes("audio-master-state", input.IsMuted ? "is-muted" : "is-live"))
                        .Classes("audio-master-heading"),
                    UI.Row("audio.input.controls",
                        UI.Icon(input.IsMuted
                                ? WidgetIcon.PackageSvg("audio-mixer.microphone-off", WidgetPackageIconColorMode.ThemeTint, WidgetGlyph.Microphone)
                                : WidgetIcon.Glyph(WidgetGlyph.Microphone),
                                "audio.input.mute.icon", input.IsMuted ? "Microphone muted" : "Microphone live")
                            .Classes("audio-mute-icon", input.IsMuted ? "is-muted" : "is-audible"),
                        inputSlider,
                        UI.Text($"{inputPercent}%", "audio.input.volume.value", $"Microphone volume {inputPercent} percent")
                            .Classes("audio-volume-value"))
                        .Classes("audio-volume-control-row"))
                .Classes("audio-master-card", "audio-input-card"));
        }
        else if (IsRetryable(state.InputState))
        {
            supplemental.Add(RenderOptionalState(
                "input", "MICROPHONE", OptionalStateCopy(state.InputState, "microphone controls"),
                "input.retry", NeedsAccess(state.InputState) ? "Review mixer access" : "Retry microphone", lastDeviceId ?? "audio.master.volume.slider",
                firstSessionFocusId ?? emptyRetryId));
        }
        else if (state.InputState is AudioOptionalSectionState.Loading or AudioOptionalSectionState.Empty)
        {
            supplemental.Add(RenderOptionalInfo(
                "input", "MICROPHONE", OptionalStateCopy(state.InputState, "microphone")));
        }

        if (state.Sessions.Count == 0)
        {
            var retry = UI.Button("Check again", "retry", "audio.retry")
                .Icon(WidgetGlyph.Refresh, "Check for application audio")
                .FocusUp(inputFocusId ?? lastDeviceId ?? "audio.master.volume.slider")
                .Classes("audio-retry-action");
            var emptyChildren = new List<WidgetElement> { header, masterCard };
            emptyChildren.AddRange(supplemental);
            emptyChildren.Add(UI.Stack("audio.state.card",
                        UI.Text("No application audio yet", "audio.state.title", "No application audio yet")
                            .Classes("audio-state-title"),
                        UI.Text("Start playback in an application. New sessions appear here automatically.",
                                "audio.state.help", "Start playback to create an application audio session")
                            .Classes("audio-help", "is-neutral"),
                        retry).Classes("audio-state-card"));
            var emptyRoot = UI.VerticalScroll("audio.root", emptyChildren.ToArray())
                .Classes("audio-mixer-widget", "has-master", "has-state") with { ShowScrollbar = false };
            return new WidgetView(emptyRoot, InitialFocusId: initialFocusId,
                QuickActions: quickActions, Surface: CompactSurface);
        }

        var sessionRows = new WidgetElement[ordinarySessions.Length];
        for (var index = 0; index < ordinarySessions.Length; index++)
        {
            var previous = index == 0 ? null : sessionControls[index - 1];
            var next = index + 1 == ordinarySessions.Length ? null : sessionControls[index + 1];
            sessionRows[index] = RenderSessionRow(
                ordinarySessions[index], previous?.VolumeSlider, next?.VolumeSlider,
                inputFocusId ?? lastDeviceId ?? "audio.master.volume.slider");
        }

        var rootChildren = new List<WidgetElement> { header };
        if (starredSessions.Length > 0)
        {
            rootChildren.Add(UI.Row("audio.starred.heading",
                UI.Text("STARRED", "audio.starred.label", "Starred applications").Classes("audio-sessions-label"),
                UI.Text($"{starredSessions.Length} apps", "audio.starred.count").Classes("audio-sessions-count"))
                .Classes("audio-sessions-heading"));
            rootChildren.Add(UI.Stack("audio.starred.list", starredSessions.Select((item, index) => RenderSessionRow(item,
                index == 0 ? null : starredSessions[index - 1].Controls.VolumeSlider,
                index + 1 < starredSessions.Length ? starredSessions[index + 1].Controls.VolumeSlider : "audio.master.volume.slider",
                null)).ToArray()).Classes("audio-session-list"));
        }
        rootChildren.Add(masterCard);
        rootChildren.AddRange(supplemental);
        if (ordinarySessions.Length > 0) rootChildren.Add(UI.Row("audio.sessions.heading",
                    UI.Text("APPLICATIONS", "audio.sessions.label", "Application volume mixer")
                        .Classes("audio-sessions-label"),
                    UI.Text($"{ordinarySessions.Length} apps", "audio.sessions.count",
                            $"{ordinarySessions.Length} application audio sessions")
                        .Classes("audio-sessions-count"))
                    .Classes("audio-sessions-heading"));
        if (ordinarySessions.Length > 0) rootChildren.Add(UI.Stack("audio.sessions.list", sessionRows)
            .Classes("audio-session-list"));
        var root = UI.VerticalScroll("audio.root", rootChildren.ToArray())
            .Classes("audio-mixer-widget", "has-sessions") with { ShowScrollbar = false };
        return new WidgetView(root, InitialFocusId: initialFocusId,
            QuickActions: quickActions, Surface: CompactSurface);
    }

    private static IReadOnlyList<WidgetQuickAction> MasterQuickActions(
        WidgetAudioOutput output,
        int currentPercent)
    {
        var lowerPercent = VolumePercent(Math.Clamp(output.Volume - VolumeStep, 0, 1));
        var higherPercent = VolumePercent(Math.Clamp(output.Volume + VolumeStep, 0, 1));
        return
        [
            new(ControllerButton.LeftBumper,
                AudioMixerWidget.DecreaseOutputVolumeActionId,
                lowerPercent == currentPercent
                    ? $"Master output is at minimum ({currentPercent}%)"
                    : $"Lower master output: {currentPercent}% to {lowerPercent}%",
                DashboardOutputVolume),
            new(ControllerButton.X,
                "output.mute.toggle",
                output.IsMuted
                    ? $"Unmute master output at {currentPercent}%"
                    : $"Mute master output at {currentPercent}%",
                DashboardOutputMute),
            new(ControllerButton.RightBumper,
                AudioMixerWidget.IncreaseOutputVolumeActionId,
                higherPercent == currentPercent
                    ? $"Master output is at maximum ({currentPercent}%)"
                    : $"Raise master output: {currentPercent}% to {higherPercent}%",
                DashboardOutputVolume),
        ];
    }

    private static StackElement RenderSessionRow(
        AudioMixerSessionPresentation item,
        string? previous,
        string? next,
        string? firstFocusUp)
    {
        var session = item.Session;
        var controls = item.Controls;
        var percent = VolumePercent(session.Volume);
        var mute = UI.Icon(
                session.IsMuted ? WidgetGlyph.Muted : WidgetGlyph.Volume,
                controls.MuteIcon,
                session.IsMuted ? $"{session.DisplayName} muted" : $"{session.DisplayName} audible")
            .Classes("audio-mute-icon", "audio-session-mute",
                session.IsMuted ? "is-muted" : "is-audible");
        var slider = UI.Slider(
                session.Volume, 0, 1, VolumeStep,
                controls.VolumeSet,
                controls.VolumeSlider,
                (session.IsSharedWebView ? "Shared volume for all players on this WebView session. " : "") +
                $"{session.DisplayName} volume, {(session.IsMuted ? "muted" : "audible")}. Select to {(session.IsMuted ? "unmute" : "mute")}",
                accessibilityValue: $"{percent}%",
                activationAction: controls.Mute)
            .Classes("audio-volume-slider", "audio-session-slider") with
            { FocusNeighbors = new() { Up = previous ?? firstFocusUp, Down = next } };

        return UI.Stack(controls.Row,
                UI.Row(controls.Heading, [
                    .. (item.Starred ? new WidgetElement[] {
                        UI.Text("★", controls.Row + ".star", $"{session.DisplayName} starred")
                            .Classes("audio-star")
                    } : []),
                    UI.Text(session.DisplayName, controls.Name, session.DisplayName)
                        .Classes("audio-session-name"),
                    UI.Text(session.IsSharedWebView ? "SHARED" : session.IsActive ? "ACTIVE" : "IDLE", controls.State,
                            session.IsActive ? $"{session.DisplayName} audio is active" : $"{session.DisplayName} audio is idle")
                        .Classes("audio-session-state", session.IsActive ? "is-active" : "is-idle")])
                    .Classes("audio-session-heading"),
                UI.Row(controls.Controls,
                    mute,
                    slider,
                    UI.Text($"{percent}%", controls.Value, $"{session.DisplayName} volume {percent} percent")
                        .Classes("audio-volume-value"))
                    .Classes("audio-volume-control-row", "audio-session-controls"))
            .Shortcut(ControllerButton.Y, controls.Star, item.Starred ? "Unstar" : "Star")
            .Classes("audio-session-card", "is-ready");
    }

    private static WidgetElement SpatialControl(AudioMixerPresentationState state, WidgetAudioSpatial? spatial,
        string? outputId, string? down)
    {
        if (outputId is null) return UI.Text("Connect an output device to configure spatial sound.", "audio.spatial.unavailable").Classes("audio-help");
        var children = new List<WidgetElement>();
        if (spatial is not null)
        {
            children.Add(UI.Select("Spatial sound", spatial.Formats.Select(format => new SelectOption(
                format.FormatId, format.DisplayName, $"spatial.set.{spatial.DeviceId}.{format.FormatId}",
                IsSelected: format.FormatId == spatial.SelectedFormatId,
                IsDisabled: format.FormatId == "other" || (!spatial.IsSupported && format.FormatId != "off"),
                IsBusy: state.SpatialPending || state.DeviceSwitchPending)).ToArray(), "audio.spatial.select")
                .Classes("audio-device-selector") with { FocusNeighbors = new() { Up = outputId, Down = down } });
            if (spatial.ActiveFormatId != spatial.SelectedFormatId)
            {
                var active = spatial.Formats.FirstOrDefault(format => format.FormatId == spatial.ActiveFormatId)?.DisplayName ?? "another format";
                children.Add(UI.Text($"Currently active: {active}", "audio.spatial.active").Classes("audio-help"));
            }
            if (!spatial.IsSupported) children.Add(UI.Text("Spatial sound isn't supported by this output.", "audio.spatial.unsupported").Classes("audio-help"));
        }
        else
        {
            var blocked = NeedsAccess(state.SpatialState);
            var copy = blocked
                ? "Review access to read and control spatial sound."
                : state.SpatialState is AudioOptionalSectionState.Initial or AudioOptionalSectionState.Loading
                    ? "Loading spatial sound…"
                    : "Spatial sound information is unavailable. Other audio controls still work.";
            children.Add(UI.Text(copy, "audio.spatial.help").Classes("audio-help"));
            children.Add(UI.Button(blocked ? "Review spatial access" : "Check spatial sound", "spatial.retry", "audio.spatial.retry")
                .Classes("audio-retry-action") with { FocusNeighbors = new() { Up = outputId, Down = down } });
        }
        return UI.Stack("audio.spatial.card", children.ToArray()).Classes("audio-device-copy");
    }

    private static WidgetElement DeviceSelector(AudioMixerPresentationState state,
        WidgetAudioDeviceDirection direction, string label, string? up, string? down)
    {
        var suffix = direction == WidgetAudioDeviceDirection.Output ? "output" : "input";
        var devices = state.Devices.Where(device => device.Direction == direction).ToArray();
        var selected = devices.FirstOrDefault(device => device.IsDefault)?.DeviceId;
        var options = devices.Take(selected is null ? 127 : 128).Select(device => new SelectOption(
            device.DeviceId, device.DisplayName, $"device.{suffix}.{device.DeviceId}",
            IsSelected: device.DeviceId == selected, IsBusy: state.DeviceSwitchPending || state.SpatialPending)).ToList();
        if (selected is null)
            options.Insert(0, new SelectOption($"device.{suffix}.none", devices.Length == 0 ? "No device connected" : "Choose a device",
                $"device.{suffix}.none", IsSelected: true, IsDisabled: true));
        return UI.Select(label, options, $"audio.devices.{suffix}.select", label)
            .Disabled(devices.Length == 0)
            .Classes("audio-device-selector") with { FocusNeighbors = new() { Up = up, Down = down } };
    }

    private static StackElement RenderOptionalState(
        string suffix, string label, string copy, string action, string buttonLabel,
        string focusUp, string? focusDown) =>
        UI.Stack($"audio.{suffix}.state.card",
                UI.Text(label, $"audio.{suffix}.state.label", label).Classes("audio-device-label"),
                UI.Text(copy, $"audio.{suffix}.state.help", copy).Classes("audio-help", "is-neutral"),
                UI.Button(buttonLabel, action, $"audio.{suffix}.retry")
                    .Icon(WidgetGlyph.Refresh, buttonLabel)
                    .Classes("audio-retry-action") with { FocusNeighbors = new() { Up = focusUp, Down = focusDown } })
            .Classes("audio-state-card", $"audio-{suffix}-state");

    private static StackElement RenderOptionalInfo(string suffix, string label, string copy) =>
        UI.Stack($"audio.{suffix}.state.card",
                UI.Text(label, $"audio.{suffix}.state.label", label).Classes("audio-device-label"),
                UI.Text(copy, $"audio.{suffix}.state.help", copy).Classes("audio-help", "is-neutral"))
            .Classes("audio-state-card", $"audio-{suffix}-state", "is-informational");

    private static WidgetView RenderNonSessionState(StackElement header, AudioMixerViewState state)
    {
        var (title, help, buttonLabel, error) = state switch
        {
            AudioMixerViewState.Initial => ("Ready when you are", "Open the widget to load application audio sessions.", "Load audio sessions", false),
            AudioMixerViewState.Loading => ("Finding application audio", "The host audio provider is loading one current snapshot.", "Loading…", false),
            AudioMixerViewState.Empty => ("No application audio yet", "Start playback in an application. New sessions appear here automatically.", "Check again", false),
            AudioMixerViewState.PermissionDenied => ("Audio access is off", "Review access to audio sessions, devices and microphone controls.", "Review mixer access", true),
            AudioMixerViewState.LifecycleDenied => ("Audio paused by lifecycle", "Return this widget to the foreground before requesting audio sessions.", "Try again", true),
            AudioMixerViewState.ChannelClosed => ("Audio service disconnected", "The protected host channel closed. Reopen or retry the widget.", "Reconnect", true),
            AudioMixerViewState.ServiceUnavailable => ("Audio service unavailable", "This worker was not given the host audio service.", "Try again", true),
            _ => ("Audio could not be loaded", "The provider returned an unexpected error. No system details were exposed.", "Try again", true),
        };
        var retry = UI.Button(buttonLabel, "retry", "audio.retry")
            .Icon(WidgetGlyph.Refresh, buttonLabel)
            .Busy(state == AudioMixerViewState.Loading)
            .Disabled(state == AudioMixerViewState.Loading)
            .Classes("audio-retry-action");
        var root = UI.VerticalScroll("audio.root",
                header,
                UI.Stack("audio.state.card",
                    UI.Text(title, "audio.state.title", title).Classes("audio-state-title"),
                    UI.Text(help, "audio.state.help", help).Classes("audio-help", error ? "is-error" : "is-neutral"),
                    retry).Classes("audio-state-card"))
            .Classes("audio-mixer-widget", error ? "has-error" : "has-state") with { ShowScrollbar = false };
        return new WidgetView(root, InitialFocusId: "audio.retry", Surface: CompactSurface);
    }

    private static bool NeedsAccess(AudioOptionalSectionState state) =>
        state is AudioOptionalSectionState.PermissionDenied or AudioOptionalSectionState.Revoked;

    private static bool IsRetryable(AudioOptionalSectionState state) =>
        NeedsAccess(state) || state == AudioOptionalSectionState.Unavailable;

    private static string OptionalStateCopy(AudioOptionalSectionState state, string subject) => state switch
    {
        AudioOptionalSectionState.Loading => $"Loading {subject}…",
        AudioOptionalSectionState.Empty => subject == "microphone"
            ? "No default microphone is currently available."
            : "No default audio device names are currently available.",
        AudioOptionalSectionState.PermissionDenied =>
            $"Access to {subject} is off. Review mixer access to restore it.",
        AudioOptionalSectionState.Revoked =>
            $"Access to {subject} was revoked. Review mixer access to restore it.",
        _ => $"{subject[..1].ToUpperInvariant()}{subject[1..]} are temporarily unavailable. Retry this section.",
    };

    private static int VolumePercent(double value) =>
        (int)Math.Round(Math.Clamp(value, 0, 1) * 100, MidpointRounding.AwayFromZero);
}
