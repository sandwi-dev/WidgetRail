using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Alternative passive layouts. Tall dimensions exclude the host action row.</summary>
public sealed record WidgetRailLayout(WidgetElement Wide, int PreferredWidth = 160)
{
    public string? ToolTip { get; init; }
    public WidgetElement? Tall { get; init; }
    public int MinimumHeight { get; init; }
    public int PreferredHeight { get; init; }
    public bool UseArtworkBackground { get; init; }
}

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
        CancellationToken cancellationToken = default, bool advanceProgressInSeconds = false,
        WidgetRailLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (layout != null) ArgumentNullException.ThrowIfNull(layout.Wide);
        return PublishAsync(new(content.ToProtocolNode(), accessibleName)
        {
            ProgressTimestamp = advanceProgressInSeconds ? Environment.TickCount64 : null,
            WideRoot = layout?.Wide.ToProtocolNode(),
            WideWidth = layout?.PreferredWidth ?? 0,
            ToolTip = layout?.ToolTip,
            TallRoot = layout?.Tall?.ToProtocolNode(),
            TallArtworkBackground = layout?.UseArtworkBackground ?? false,
            MinimumHeight = layout?.MinimumHeight ?? 0,
            PreferredHeight = layout?.PreferredHeight ?? 0
        }, cancellationToken);
    }

    /// <summary>Restore the package icon. A publisher from WithActivity also commits its supplied status.</summary>
    public ValueTask<WidgetActivityReceipt> ClearIconAsync(CancellationToken cancellationToken = default) =>
        PublishAsync(null, cancellationToken);
}
