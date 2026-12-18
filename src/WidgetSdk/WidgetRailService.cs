using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Publish passive elements on the rail without waking the widget or changing its main view.</summary>
public sealed class WidgetRailService
{
    private readonly WidgetActivityService activity;
    private readonly string? source;
    private readonly WidgetActivity? contribution;
    internal WidgetRailService(WidgetActivityService activity) => this.activity = activity;

    private WidgetRailService(WidgetActivityService activity, string source, WidgetActivity contribution)
        : this(activity) => (this.source, this.contribution) = (source, contribution);

    /// <summary>Return a publisher that commits this source's status and the worker's
    /// icon in a single report on each Set or Clear call. Creating it publishes nothing.
    /// Use a fresh publisher for each state. An empty activity clears only this source.
    /// Other sources and the ordinary Rail service are unaffected.</summary>
    public WidgetRailService WithActivity(string source, WidgetActivity status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(status);
        if (status.Icon != null) throw new ArgumentException("Supply the icon through the rail method.", nameof(status));
        return new(activity, source, status);
    }

    private ValueTask<WidgetActivityReceipt> PublishAsync(RailIcon? icon, CancellationToken token) =>
        activity.SetIconAsync(icon, token, source, contribution);

    /// <summary>Replace the icon for this worker. Images can use ordinary
    /// artwork handles, inline PNGs or HTTPS. The host checks resource authority separately.</summary>
    public ValueTask<WidgetActivityReceipt> SetIconAsync(WidgetElement content, string accessibleName,
        CancellationToken cancellationToken = default, bool advanceProgressInSeconds = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        return PublishAsync(new(content.ToProtocolNode(), accessibleName)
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
        return PublishAsync(new(compact.ToProtocolNode(), accessibleName)
        {
            WideRoot = wide.ToProtocolNode(), WideWidth = preferredWidth, ToolTip = toolTip,
            ProgressTimestamp = advanceProgressInSeconds ? Environment.TickCount64 : null
        }, cancellationToken);
    }

    /// <summary>Offer an additional passive layout for a desktop card. Heights are
    /// logical pixels for the body alone (44–132). Commands come from current tray
    /// offers. All three trees need distinct IDs. Older hosts retain the wide icon.</summary>
    public ValueTask<WidgetActivityReceipt> SetDockIconAsync(WidgetElement compact, WidgetElement wide,
        WidgetElement tall, string accessibleName, string? toolTip, int preferredWidth, int minimumHeight,
        int preferredHeight, CancellationToken cancellationToken = default) =>
        SetDockIconAsync(compact, wide, tall, accessibleName, toolTip, false, preferredWidth, minimumHeight,
            preferredHeight, cancellationToken);

    /// <summary>Optionally reuse the compact image behind the tall content. The host
    /// crops it to fill the card and shades the bottom for light caption text.</summary>
    public ValueTask<WidgetActivityReceipt> SetDockIconAsync(WidgetElement compact, WidgetElement wide,
        WidgetElement tall, string accessibleName, string? toolTip, bool useArtworkBackground, int preferredWidth,
        int minimumHeight, int preferredHeight, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compact);
        ArgumentNullException.ThrowIfNull(wide);
        ArgumentNullException.ThrowIfNull(tall);
        return PublishAsync(new(compact.ToProtocolNode(), accessibleName)
        {
            WideRoot = wide.ToProtocolNode(), WideWidth = preferredWidth, ToolTip = toolTip,
            TallRoot = tall.ToProtocolNode(), TallArtworkBackground = useArtworkBackground,
            MinimumHeight = minimumHeight, PreferredHeight = preferredHeight
        }, cancellationToken);
    }

    /// <summary>Restore the package icon. A publisher from WithActivity also commits its supplied status.</summary>
    public ValueTask<WidgetActivityReceipt> ClearIconAsync(CancellationToken cancellationToken = default) =>
        PublishAsync(null, cancellationToken);
}
