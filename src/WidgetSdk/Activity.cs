using WidgetRail.WidgetProtocol;
namespace WidgetRail.WidgetSdk;

public static class WidgetActivityCapabilities
{
    public const string Service = "widget.activity.v1";
    public static WidgetCapabilityOperation<WidgetBackgroundWork, WidgetActivityReceipt> BackgroundWork { get; } = new(Service, "activity.background-work");
    public static WidgetCapabilityOperation<WidgetActivity, WidgetActivityReceipt> Report { get; } = new(Service, "activity.report");
}

/// <summary>Package-scoped current activity, available while visible, interactive or background.
/// Each source owns an independent contribution; clearing it preserves other sources. Host retirement clears it automatically.
/// Identical reports share delivery and rapid changes coalesce to the latest snapshot. A replaced pending aggregate
/// completes with Superseded=true. Cancellation cancels the caller's wait, not an already submitted state change.
/// Prefer automatic host browser/media detection when using framework playback surfaces.</summary>
public sealed class WidgetActivityService
{
    private sealed record Pending(WidgetActivity Value, TaskCompletionSource<WidgetActivityReceipt> Completion);
    private readonly IWidgetCapabilityClient client;
    private readonly object gate = new();
    private Pending? pending, sending;
    private WidgetActivity? accepted;
    private RailIcon? icon;
    private byte[]? iconContent;
    private object? artworkDeclaration;
    internal object? ArtworkDeclaration(string handle)
    {
        lock (gate) return icon?.ImageNode()?.ArtworkHandle == handle ? artworkDeclaration : null;
    }

    internal ValueTask<WidgetActivityReceipt> SetIconAsync(RailIcon? value, CancellationToken token,
        string? source = null, WidgetActivity? contribution = null)
    {
        token.ThrowIfCancellationRequested();
        byte[]? content = null;
        if (value != null)
        {
            if (!value.IsValid()) throw new ArgumentException("Use a bounded, non-interactive rail icon.", nameof(value));
            content = SnapshotJson.Serialize(value.ToSnapshot());
            // The snapshot bounds the nodes and envelope, but does not include either label.
            // Only count escaped bytes when the worst case could cross the wire limit.
            if (content.Length + 6 * (value.AccessibleName.Length + (value.ToolTip?.Length ?? 0)) > RailIcon.MaximumBytes)
            {
                static int Bytes(string? label) => label == null ? 0 : System.Text.Json.JsonEncodedText.Encode(
                    label, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes.Length;
                if (content.Length + Bytes(value.AccessibleName) + Bytes(value.ToolTip) > RailIcon.MaximumBytes)
                    throw new ArgumentException("Rail icon too large.", nameof(value));
            }
            var frozen = SnapshotJson.Deserialize(content).Root.DefaultFocusPresentation!;
            value = value.WideRoot == null ? value with { Root = frozen } :
                value with { Root = frozen.Children[0], WideRoot = frozen.Children[1], TallRoot = value.TallRoot == null ? null : frozen.Children[2] };
        }
        return ChangeAsync(source ?? "rail", contribution, token, true, value, content);
    }
    internal bool Allows(WidgetPlayerRequest request)
    {
        lock (gate) return sources.Values.Any(source => source.Player?.Allows(request) == true);
    }

    private bool pumping, legacyHost, compactOnly, noTall, noPlayers;
    private long nextSend;
    internal WidgetActivityService(IWidgetCapabilityClient client) => this.client = client;
    private readonly Dictionary<string, WidgetActivity> sources = new(StringComparer.Ordinal);
    private long workRevision;
    private WidgetPlayerTimeline? playerTimeline;

    /// <summary>Renew this worker's single 90-second idle hold while useful work continues,
    /// or release it when finished. No lifecycle or capability promotion. Unsupported
    /// hosts and policies can decline. Coordinate concurrent work at widget scope.</summary>
    public async ValueTask<WidgetActivityReceipt> SetBackgroundWorkAsync(bool active, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = new WidgetBackgroundWork(Interlocked.Increment(ref workRevision), active);
        try
        {
            return await client.InvokeAsync(WidgetActivityCapabilities.BackgroundWork, request, cancellationToken)
                .ConfigureAwait(false) ?? new(false);
        }
        catch (Exception ex) when (ex is WidgetCapabilityException or WidgetCapabilityUnavailableException or NotSupportedException)
        {
            return new(false);
        }
    }
    /// <summary>Replace one component's contribution. Up to 16 stable source IDs per widget.</summary>
    public ValueTask<WidgetActivityReceipt> SetAsync(string source, WidgetActivity activity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return ChangeAsync(source, activity, cancellationToken);
    }
    /// <summary>Remove only this component's contribution; other activity remains active.</summary>
    public ValueTask<WidgetActivityReceipt> ClearAsync(string source, CancellationToken cancellationToken = default) =>
        ChangeAsync(source, null, cancellationToken);
    private ValueTask<WidgetActivityReceipt> ChangeAsync(string source, WidgetActivity? value, CancellationToken cancellationToken,
        bool publishIcon = false, RailIcon? nextIcon = null, byte[]? content = null)
    {
        if (string.IsNullOrEmpty(source) || source.Length > 64 || source.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new ArgumentException("Activity source must be 1–64 ASCII letters, digits, dots, hyphens or underscores.", nameof(source));
        if (value?.Player?.IsValid() == false)
            throw new ArgumentException("Invalid player declaration.", nameof(value));
        cancellationToken.ThrowIfCancellationRequested();
        Task<WidgetActivityReceipt> result;
        var start = false;
        lock (gate)
        {
            if (value?.Player != null && sources.Any(pair => pair.Key != source && pair.Value.Player != null))
                throw new InvalidOperationException("Only one source can publish a player.");
            if (value?.Player is { } player)
                value = value with { Player = (playerTimeline ??= new()).Observe(player) };
            else if ((!publishIcon || value != null) && sources.GetValueOrDefault(source)?.Player != null)
                playerTimeline = null;
            // Validate source capacity before committing either half. A rail-only
            // change leaves all contributions (including a source named "rail") intact.
            if (!publishIcon || value != null)
            {
                if (value is null || value == new WidgetActivity()) sources.Remove(source);
                else
                {
                    if (!sources.ContainsKey(source) && sources.Count >= 16) throw new InvalidOperationException("A widget can report at most 16 activity sources.");
                    sources[source] = value;
                }
            }
            if (publishIcon)
            {
                if (icon?.TallArtworkBackground != nextIcon?.TallArtworkBackground ||
                    icon?.ToolTip != nextIcon?.ToolTip || icon?.WideWidth != nextIcon?.WideWidth ||
                    icon?.PreferredHeight != nextIcon?.PreferredHeight || icon?.MinimumHeight != nextIcon?.MinimumHeight || icon?.AccessibleName != nextIcon?.AccessibleName || icon?.ProgressTimestamp != nextIcon?.ProgressTimestamp ||
                    !content.AsSpan().SequenceEqual(iconContent))
                {
                    if (icon?.ImageNode()?.ArtworkHandle != nextIcon?.ImageNode()?.ArtworkHandle)
                        artworkDeclaration = nextIcon?.ImageNode()?.ArtworkHandle is null ? null : new object();
                    (icon, iconContent) = (nextIcon, content);
                }
            }
            var activity = new WidgetActivity(sources.Values.Any(s => s.LocalAudio), sources.Values.Any(s => s.RemotePlayback), sources.Values.Any(s => s.Recording))
                { Icon = icon, Player = sources.Values.FirstOrDefault(s => s.Player != null)?.Player };
            if (pending?.Value == activity) result = pending.Completion.Task;
            else if (pending is null && sending?.Value == activity) result = sending.Completion.Task;
            else
            {
                pending?.Completion.TrySetResult(new(false, Superseded: true));
                pending = null;
                if (sending is null && accepted == activity) result = Task.FromResult(new WidgetActivityReceipt(true));
                else
                {
                    pending = new(activity, new(TaskCreationOptions.RunContinuationsAsynchronously));
                    result = pending.Completion.Task;
                    if (!pumping) { pumping = true; start = true; }
                }
            }
        }
        if (start) _ = PumpAsync();
        return new(cancellationToken.CanBeCanceled ? result.WaitAsync(cancellationToken) : result);
    }
    private async Task PumpAsync()
    {
        while (true)
        {
            // At most one delivery and one replaceable snapshot; never queue every playback tick.
            var delay = nextSend - Environment.TickCount64;
            if (delay > 0) await Task.Delay((int)Math.Min(delay, 100)).ConfigureAwait(false);
            Pending current;
            lock (gate)
            {
                if (pending is null) { pumping = false; return; }
                current = pending; pending = null;
                if (accepted == current.Value) { current.Completion.TrySetResult(new(true)); continue; }
                sending = current;
            }
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                async Task<WidgetActivityReceipt> Report(WidgetActivity value)
                {
                    async Task<WidgetActivityReceipt> Send(WidgetActivity report) =>
                        await client.InvokeAsync(WidgetActivityCapabilities.Report, report, deadline.Token).ConfigureAwait(false)
                            ?? throw new WidgetCapabilityException("malformed_response", "Activity response is invalid.");
                    if (value.Player == null) return await Send(value).ConfigureAwait(false);
                    if (!noPlayers)
                    {
                        try { return await Send(value).ConfigureAwait(false); }
                        catch (WidgetCapabilityException error) when (error.ErrorCode == "invalid_payload") { }
                    }
                    var result = await Send(value with { Player = null }).ConfigureAwait(false);
                    noPlayers = result.Accepted;
                    return result;
                }
                WidgetActivityReceipt receipt;
                WidgetActivity Compact()
                {
                    var report = current.Value.Icon!;
                    var label = report.AccessibleName;
                    // Compact-only hosts accept at most 96 UTF-16 units and no visual hint.
                    if (label.Length > 96) label = label[..(char.IsHighSurrogate(label[94]) ? 94 : 95)] + "…";
                    return current.Value with { Icon = report with
                        { AccessibleName = label, TallRoot = null, TallArtworkBackground = false, MinimumHeight = 0, PreferredHeight = 0, WideRoot = null, WideWidth = 0, ToolTip = null } };
                }
                try
                {
                    try
                    {
                        var payload = legacyHost ? current.Value with { Icon = null } :
                            compactOnly && current.Value.Icon != null ? Compact() : current.Value;
                        if (payload.Icon is { TallRoot: not null } card)
                        {
                            var fallback = payload with { Icon = card with { TallRoot = null, TallArtworkBackground = false, MinimumHeight = 0, PreferredHeight = 0 } };
                            try { receipt = await Report(noTall ? fallback : payload).ConfigureAwait(false); }
                            catch (WidgetCapabilityException ex) when (!noTall && ex.ErrorCode == "invalid_payload")
                            {
                                receipt = await Report(fallback).ConfigureAwait(false);
                                noTall = receipt.Accepted;
                            }
                        }
                        else receipt = await Report(payload).ConfigureAwait(false);
                    }
                    catch (WidgetCapabilityException ex) when (!legacyHost && !compactOnly &&
                        ex.ErrorCode == "invalid_payload" && current.Value.Icon?.WideRoot != null)
                    {
                        receipt = await Report(Compact()).ConfigureAwait(false);
                        compactOnly = receipt.Accepted;
                    }
                }
                catch (WidgetCapabilityException ex) when (!legacyHost && ex.ErrorCode == "invalid_payload" && current.Value.Icon != null)
                {
                    // Pre-icon hosts reject any optional property. Preserve their existing
                    // activity signals without continually retrying the larger payload.
                    receipt = await Report(current.Value with { Icon = null }).ConfigureAwait(false);
                    legacyHost = receipt.Accepted;
                }
                lock (gate) { if (receipt.Accepted) accepted = current.Value; }
                current.Completion.TrySetResult(receipt);
            }
            catch (Exception error) { current.Completion.TrySetException(error); }
            finally { lock (gate) sending = null; nextSend = Environment.TickCount64 + 100; }
        }
    }
}
