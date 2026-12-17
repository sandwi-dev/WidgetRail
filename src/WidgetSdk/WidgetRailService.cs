using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Publish passive elements on the rail without waking the widget or changing its main view.</summary>
public sealed class WidgetRailService
{
    private readonly WidgetActivityService activity;
    internal WidgetRailService(WidgetActivityService activity) => this.activity = activity;

    /// <summary>Replace the icon for this worker. Images can use ordinary
    /// artwork handles, inline PNGs or HTTPS. The host checks resource authority separately.</summary>
    public ValueTask<WidgetActivityReceipt> SetIconAsync(WidgetElement content, string accessibleName,
        CancellationToken cancellationToken = default, bool advanceProgressInSeconds = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        return activity.SetIconAsync(new(content.ToProtocolNode(), accessibleName)
            { ProgressTimestamp = advanceProgressInSeconds ? Environment.TickCount64 : null }, cancellationToken);
    }

    /// <summary>Offer an alternative wide layout. IDs must be distinct across both fragments.
    /// The dock places the compact image beside wide content and owns the final width.</summary>
    public ValueTask<WidgetActivityReceipt> SetAdaptiveIconAsync(WidgetElement compact, WidgetElement wide,
        string accessibleName, int preferredWidth = 160, CancellationToken cancellationToken = default,
        bool advanceProgressInSeconds = false) =>
        SetAdaptiveIconAsync(compact, wide, accessibleName, null, preferredWidth, cancellationToken, advanceProgressInSeconds);

    /// <summary>Provide a spoken name and a separate visual detail for compact or truncated tiles.
    /// Omit the app name in both. The host supplies it and the audio/notification state.</summary>
    public ValueTask<WidgetActivityReceipt> SetAdaptiveIconAsync(WidgetElement compact, WidgetElement wide,
        string accessibleName, string? toolTip, int preferredWidth = 160, CancellationToken cancellationToken = default,
        bool advanceProgressInSeconds = false)
    {
        ArgumentNullException.ThrowIfNull(compact);
        ArgumentNullException.ThrowIfNull(wide);
        return activity.SetIconAsync(new(compact.ToProtocolNode(), accessibleName)
        {
            WideRoot = wide.ToProtocolNode(), WideWidth = preferredWidth, ToolTip = toolTip,
            ProgressTimestamp = advanceProgressInSeconds ? Environment.TickCount64 : null
        }, cancellationToken);
    }

    /// <summary>Restore the package icon without clearing audio, recording or other host status.</summary>
    public ValueTask<WidgetActivityReceipt> ClearIconAsync(CancellationToken cancellationToken = default) =>
        activity.SetIconAsync(null, cancellationToken);
}
