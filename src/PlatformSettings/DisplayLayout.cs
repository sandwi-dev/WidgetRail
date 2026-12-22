namespace WidgetRail.PlatformSettings;

/// <summary>The global pair remains the upgrade default and last deliberately saved layout.</summary>
public sealed record DisplayLayout(OverlayPosition Alignment, bool RailAtTop)
{
    public static AppearanceSettings ApplyTo(AppearanceSettings saved, string? displayId) =>
        displayId is not null && saved.DisplayLayouts.TryGetValue(displayId, out var layout)
            ? saved with { OverlayPosition = layout.Alignment, RailAtTop = layout.RailAtTop }
            : saved;

    public static AppearanceSettings Save(AppearanceSettings saved, string displayId,
        OverlayPosition alignment, bool top)
    {
        if (!DisplayScalePolicy.IsValidId(displayId) || !Enum.IsDefined(alignment))
            throw new PlatformSettingsException("display_unavailable", "The current display is unavailable.");
        var next = new DisplayLayout(alignment, top);
        if (saved.DisplayLayouts.TryGetValue(displayId, out var prior) && next == prior) return saved;
        if (prior is null && saved.DisplayLayouts.Count >= DisplayScalePolicy.MaximumDisplays)
            throw new PlatformSettingsException("display_limit", "Too many saved display layouts.");
        return saved with
        {
            OverlayPosition = alignment, RailAtTop = top,
            DisplayLayouts = new Dictionary<string, DisplayLayout>(saved.DisplayLayouts, StringComparer.Ordinal)
            {
                [displayId] = next
            }
        };
    }
}
