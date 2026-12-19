using System.Text.Json;
using WidgetRail.WidgetProtocol;
namespace WidgetRail.PlatformBroker;

internal sealed class ActivityCapabilityDomain(Func<WidgetActivity, CancellationToken, ValueTask<WidgetActivityReceipt>>? report,
    Func<WidgetBackgroundWork, bool>? backgroundWork)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private WidgetActivity? last;
    private long nextAllowed;
    internal async Task<JsonElement> ExecuteAsync(string operation, JsonElement payload, CancellationToken token)
    {
        if (operation == "activity.background-work")
        {
            if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Count() != 2 ||
                !payload.TryGetProperty("revision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                !revision.TryGetInt64(out var sequence) || sequence <= 0 ||
                !payload.TryGetProperty("active", out var active) || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new BrokerException("invalid_payload", "Invalid background work request.");
            token.ThrowIfCancellationRequested();
            return BrokerJson.ToElement(new WidgetActivityReceipt(backgroundWork?.Invoke(new(sequence, active.GetBoolean())) == true));
        }
        if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Any(property =>
            property.Name == "player" ? property.Value.ValueKind != JsonValueKind.Object || property.Value.GetRawText().Length > 4096 :
            property.Name == "icon" ? property.Value.ValueKind != JsonValueKind.Object ||
                System.Text.Encoding.UTF8.GetByteCount(property.Value.GetRawText()) > RailIcon.MaximumBytes :
            property.Name is not ("localAudio" or "remotePlayback" or "recording") || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            throw new BrokerException("invalid_payload", "Invalid activity report.");
        var activity = BrokerJson.ParsePayload<WidgetActivity>(payload);
        if (activity is null || activity.Icon?.IsValid() == false || activity.Player?.IsValid() == false) throw new BrokerException("invalid_payload", "Activity is invalid.");
        // No unbounded publication queue. Identical reports do not cross the bridge.
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false)) return BrokerJson.ToElement(new WidgetActivityReceipt(false));
        try
        {
            if (report is null) return BrokerJson.ToElement(new WidgetActivityReceipt(false));
            if (activity == last) return BrokerJson.ToElement(new WidgetActivityReceipt(true));
            if (activity != new WidgetActivity() && Environment.TickCount64 < nextAllowed) return BrokerJson.ToElement(new WidgetActivityReceipt(false));
            nextAllowed = Environment.TickCount64 + 50;
            var result = await report(activity, token).ConfigureAwait(false);
            if (result.Accepted) last = activity;
            return BrokerJson.ToElement(result);
        }
        finally { gate.Release(); }
    }
}
