using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Publish passive elements on the rail without waking the widget or changing its main view.</summary>
public sealed class WidgetRailService
{
    private readonly WidgetActivityService activity;
    internal WidgetRailService(WidgetActivityService activity) => this.activity = activity;

    /// <summary>Replace the icon for this worker. A remote image can only reuse already displayed pixels.</summary>
    public ValueTask<WidgetActivityReceipt> SetIconAsync(WidgetElement content, string accessibleName,
        CancellationToken cancellationToken = default, bool advanceProgressInSeconds = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        return activity.SetIconAsync(new(content.ToProtocolNode(), accessibleName)
            { ProgressTimestamp = advanceProgressInSeconds ? Environment.TickCount64 : null }, cancellationToken);
    }

    /// <summary>Restore the package icon without clearing audio, recording or other host status.</summary>
    public ValueTask<WidgetActivityReceipt> ClearIconAsync(CancellationToken cancellationToken = default) =>
        activity.SetIconAsync(null, cancellationToken);
}
