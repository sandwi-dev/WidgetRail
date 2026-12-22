using System.Text.Json;
using WidgetRail.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Browser;

internal sealed partial class BrowserOwner
{
    internal IDisposable? SubscribeMotion(WidgetPresentationAuthority owner, string key, int channel, Action<double?> sample)
    {
        if (retired) return null;
        foreach (var (id, entry) in entries)
            if (id.Widget == owner.WidgetId && entry.Hosted != null && entry.Surface.MotionKey == key &&
                entry.Authority.WidgetInstanceId == owner.WidgetInstanceId &&
                (entry.Authority.RuntimeGeneration.Length == 0 || entry.Authority.RuntimeGeneration == owner.RuntimeGeneration))
                return entry.Surface.SubscribeMotion(channel, sample);
        return null;
    }
}

internal sealed partial class BrowserSurface
{
    internal string? MotionKey => IsHostedPackage ? hostedDefinition?.Key : null;
    private sealed class Listener(BrowserSurface source, int channel, Action<double?> apply) : IDisposable
    {
        internal void Sample(double[]? values) => apply(values?[channel]);
        public void Dispose()
        {
            if (source.motionListeners.Remove(this) && source.motionListeners.Count == 0)
                source.ChangeMotionDemand(false);
        }
    }

    private readonly List<Listener> motionListeners = [];
    private string? motionToken;
    private long nextSample;
    private bool hasMotionSample;
    internal IDisposable? SubscribeMotion(int channel, Action<double?> apply)
    {
        if (!IsHostedPackage || retired || faulted || documentLeasesStopping || core == null ||
            !hostedNavigation.Task.IsCompletedSuccessfully || channel is < 0 or > 3 || motionListeners.Count >= 64) return null;
        var listener = new Listener(this, channel, apply);
        motionListeners.Add(listener);
        if (motionListeners.Count == 1) ChangeMotionDemand(true);
        return listener;
    }

    private void ChangeMotionDemand(bool enabled)
    {
        nextSample = 0;
        hasMotionSample = false;
        motionToken = enabled ? Guid.NewGuid().ToString("N") : null;
        try
        {
            if (!retired && !faulted && core != null && IsHostedDocument(core.Source))
                core.PostWebMessageAsJson(motionToken == null ? "{\"widgetRailMotion\":null}" :
                    "{\"widgetRailMotion\":\"" + JsonEncodedText.Encode(motionToken) + "\"}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        { motionToken = null; }
    }

    // Exact packaged document already checked by the caller. Frames are lossy,
    // widget-local and never enter the worker's reliable RPC/message queue.
    private bool ConsumeMotionFrame(string json)
    {
        if (!json.StartsWith("{\"widgetRailMotion\":", StringComparison.Ordinal)) return false;
        if (motionToken == null || json.Length > 256) return true;
        // A source can stop supplying levels immediately after a frame. The
        // one reset must reach the listener even inside the sample interval.
        var throttled = Environment.TickCount64 < nextSample;
        if (throttled && (!hasMotionSample || !json.Contains("null", StringComparison.Ordinal))) return true;
        try
        {
            using var doc = JsonDocument.Parse(json, new() { MaxDepth = 3 });
            var root = doc.RootElement;
            if (root.GetProperty("widgetRailMotion").ValueKind != JsonValueKind.String ||
                root.GetProperty("widgetRailMotion").GetString() != motionToken ||
                !root.TryGetProperty("values", out var values)) return true;
            double[]? frame = null;
            if (values.ValueKind == JsonValueKind.Null)
            {
                if (!hasMotionSample) return true;
            }
            else
            {
                if (throttled || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != 4) return true;
                frame = new double[4];
                for (int i = 0; i < frame.Length; ++i)
                    if (values[i].ValueKind != JsonValueKind.Number || !values[i].TryGetDouble(out frame[i]) ||
                        frame[i] is not (>= 0 and <= 1)) return true;
            }
            hasMotionSample = frame != null;
            if (hasMotionSample) nextSample = Environment.TickCount64 + 30;
            foreach (var listener in motionListeners) listener.Sample(frame);
        }
        catch (JsonException) { }
        return true;
    }

    private void RetireMotion()
    {
        if (motionToken != null) ChangeMotionDemand(false);
        foreach (var listener in motionListeners) listener.Sample(null);
        motionListeners.Clear();
    }
}
