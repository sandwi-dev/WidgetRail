using WidgetRail.OverlayPlatformClient;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

/// <summary>Explicit test backend. Never loads the platform DLL or touches hardware.</summary>
internal sealed class ReplayNativePlatform : IOverlayPlatformNative
{
    private readonly Queue<ControllerFrame> frames = new();
    private readonly Queue<PlatformEvent> signals = new();
    internal uint ControllerPrerequisiteFlags { get; set; }
    internal PlatformControllerControlState ControlState { get; set; } = PlatformControllerControlState.Off;
    internal PlatformStatus ExclusiveControlResult { get; set; } = PlatformStatus.ControllerIsolationUnavailable;
    internal PlatformControllerControlState FailedControlState { get; set; } = PlatformControllerControlState.Failed;
    internal PlatformStatus PrepareVisibleResult { get; set; }
    internal int ExclusiveControlCalls { get; private set; }
    internal int ReadControllerCalls { get; private set; }
    internal int DestroyCalls { get; private set; }
    internal bool FastGuidePolling { get; set; } = true;
    internal int GuidePollCalls { get; private set; }
    internal List<uint> ExclusiveControlRequests { get; } = new();
    public void Move(NavigationDirection direction)
    {
        var frame = ControllerFrame.Create();
        frame.Connected = 1;
        frame.DpadNavigation = new() { Direction = direction, Phase = NavigationPhase.Pressed };
        frames.Enqueue(frame);
    }
    internal void Enqueue(ControllerFrame sample) => frames.Enqueue(sample);
    public void Activate()
    {
        var frame = ControllerFrame.Create();
        frame.Connected = 1;
        frame.PressedButtons = 0x1000;
        frames.Enqueue(frame);
    }
    public void Toggle()
    {
        var value = PlatformEvent.Create();
        value.Kind = PlatformEventKind.GuideToggleRequested;
        value.GuideSource = GuideSource.LegacyCompatibility;
        signals.Enqueue(value);
    }
    public uint GetAbiVersion() => PlatformAbi.Version;
    private PlatformCreateOptions callbacks;
    private readonly Queue<PlatformEvent> lifecycle = new();
    public PlatformStatus Create(in PlatformCreateOptions options, out nint handle)
    {
        callbacks = options;
        handle = 1;
        return PlatformStatus.Ok;
    }
    internal unsafe void ReportControllerEvent(PlatformEventKind kind, uint ticket = 0)
    {
        if (callbacks.EventAvailable == 0) throw new InvalidOperationException("No live event receiver.");
        var value = PlatformEvent.Create();
        value.Kind = kind;
        value.Value = ticket;
        lifecycle.Enqueue(value);
        ((delegate* unmanaged[Stdcall]<nint, void>)callbacks.EventAvailable)(callbacks.CallbackContext);
    }
    public PlatformStatus Initialize(nint handle) => PlatformStatus.Ok;
    public void Shutdown(nint handle) { callbacks = default; lifecycle.Clear(); frames.Clear(); signals.Clear(); }
    public void Destroy(nint handle) { DestroyCalls++; Shutdown(handle); }
    public uint HasGameInput(nint handle) => 0;
    public uint RequiresLegacyGuidePolling(nint handle) => FastGuidePolling ? 1U : 0U;
    public uint ControllerPrerequisites() => ControllerPrerequisiteFlags;
    public uint ControllerControlState(nint handle) => (uint)ControlState;
    public PlatformControllerOutput RequestedOutput { get; private set; }
    public string? PreferredKey { get; private set; }
    public bool RejectGameplayMap { get; set; }
    public ushort[] GameplayMap { get; private set; } = [];
    public PlatformStatus SetGameplayMap(nint handle, ReadOnlySpan<ushort> outputs)
    {
        if (RejectGameplayMap) return PlatformStatus.ControllerIsolationUnavailable;
        GameplayMap = outputs.ToArray();
        return PlatformStatus.Ok;
    }
    public bool TryGetSelectedControllerKey(nint handle, Span<byte> key)
    {
        key.Fill(0xAB);
        return true;
    }
    public PlatformStatus SetExclusiveControlOutput(nint handle, PlatformControllerOutput output, ReadOnlySpan<byte> preferred)
    {
        PreferredKey = preferred.IsEmpty ? null : Convert.ToHexString(preferred);
        RequestedOutput = output;
        return RecordExclusiveControl(output == PlatformControllerOutput.Off ? 0u : 1u);
    }
    public PlatformStatus SetExclusiveControl(nint handle, uint enabled)
    {
        // As in the native boolean ABI, enabling requests Xbox via ViGEmBus.
        PreferredKey = null;
        RequestedOutput = enabled == 0 ? PlatformControllerOutput.Off : PlatformControllerOutput.ViGEmXbox360;
        return RecordExclusiveControl(enabled);
    }
    private PlatformStatus RecordExclusiveControl(uint enabled)
    {
        ExclusiveControlCalls++; ExclusiveControlRequests.Add(enabled);
        var result = enabled == 0 ? PlatformStatus.Ok : ExclusiveControlResult;
        ControlState = result == PlatformStatus.Ok
            ? enabled == 0 ? PlatformControllerControlState.Off : PlatformControllerControlState.Active
            : FailedControlState;
        return result;
    }
    public PlatformStatus SetControllerSuspended(nint handle, uint suspended) => PlatformStatus.Ok;
    public PlatformStatus SetWindowState(nint handle, uint visible, uint focused) => PlatformStatus.Ok;
    public PlatformStatus PrepareVisible(nint handle) => PrepareVisibleResult;
    public PlatformStatus DrainEvent(nint handle, ulong nowMilliseconds, ref PlatformEvent value, out uint hasEvent)
    {
        hasEvent = lifecycle.TryDequeue(out var next) ? 1u : 0u;
        if (hasEvent != 0) value = next;
        return PlatformStatus.Ok;
    }
    public PlatformStatus PollLegacyGuide(nint handle, ulong nowMilliseconds, ref PlatformEvent value, out uint hasEvent)
    { GuidePollCalls++; hasEvent = signals.TryDequeue(out var signal) ? 1U : 0U; if (hasEvent != 0) value = signal; return PlatformStatus.Ok; }
    public PlatformStatus PrimeController(nint handle, uint foregroundConfirmed, ulong nowMilliseconds) => PlatformStatus.Ok;
    public PlatformStatus ReadController(nint handle, uint foregroundConfirmed, ulong nowMilliseconds, ref ControllerFrame frame)
    {
        ReadControllerCalls++;
        if (frames.TryDequeue(out var next)) frame = next;
        else frame.Connected = 1;
        if (ControlState == PlatformControllerControlState.Active) frame.ForegroundExclusive = 1;
        return PlatformStatus.Ok;
    }
    public PlatformStatus SetOwnedWindows(nint handle, nuint overlay, nuint backdrop) => PlatformStatus.Ok;
    public PlatformStatus AcquireForeground(nint handle, out uint confirmed)
    { confirmed = 1; return PlatformStatus.Ok; }
    public uint ObserveForegroundTarget(nint handle, nuint candidate, uint candidateIsValid) => 0;
    internal nuint PlacementTarget { get; set; }
    public nuint RememberedForegroundTarget(nint handle) => PlacementTarget;
    public nuint ResolveForegroundTarget(nint handle, nuint fallback, uint rememberedTargetIsValid) =>
        rememberedTargetIsValid != 0 && PlacementTarget != 0 ? PlacementTarget : fallback;
    public PlatformStatus ComputePlacement(in PlacementInput input, ref Placement output, out uint hasPlacement)
    { hasPlacement = 0; return PlatformStatus.Ok; }
    public NativeShortcutSource NativeShortcutButtons(nint handle, out ushort buttons)
    { buttons = 0; return NativeShortcutSource.Unavailable; }
    public PlatformStatus SetViewMenuShortcut(nint handle, uint enabled) => PlatformStatus.Ok;
    public PlatformStatus PollViewMenuShortcut(nint handle, out uint pressed, out uint consumed)
    { pressed = consumed = 0; return PlatformStatus.Ok; }
}
