using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>
/// One host-rendered icon. A package SVG is referenced only by its logical
/// manifest asset ID and always carries a semantic glyph fallback.
/// </summary>
public sealed record WidgetIcon
{
    private WidgetIcon(WidgetGlyph fallbackGlyph, WidgetPackageIcon? packageIcon)
    {
        if (!Enum.IsDefined(fallbackGlyph))
            throw new ArgumentOutOfRangeException(nameof(fallbackGlyph));
        FallbackGlyph = fallbackGlyph;
        PackageIcon = packageIcon;
    }

    public WidgetGlyph FallbackGlyph { get; }
    internal WidgetPackageIcon? PackageIcon { get; }

    public static WidgetIcon Glyph(WidgetGlyph glyph) => new(glyph, null);

    /// <summary>Reference a verified catalog icon from a trusted management view.
    /// Ordinary widgets cannot use catalog authority. No target worker is started.</summary>
    public static WidgetIcon CatalogSvg(WidgetCatalogIconSource source, string assetId,
        WidgetPackageIconColorMode colorMode, WidgetGlyph fallbackGlyph)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!WidgetCatalogIconValidation.IsValid(source)) throw new ArgumentException("Invalid catalog identity.", nameof(source));
        var icon = PackageSvg(assetId, colorMode, fallbackGlyph);
        return new(fallbackGlyph, icon.PackageIcon! with { Catalog = source });
    }

    public static WidgetIcon PackageSvg(
        string assetId,
        WidgetPackageIconColorMode colorMode,
        WidgetGlyph fallbackGlyph)
    {
        if (!WidgetManifestValidator.IsPackageIconAssetId(assetId))
            throw new ArgumentException("Package icon asset ID is invalid.", nameof(assetId));
        if (!Enum.IsDefined(colorMode))
            throw new ArgumentOutOfRangeException(nameof(colorMode));
        return new(fallbackGlyph, new WidgetPackageIcon(assetId, colorMode));
    }
}

/// <summary>Use the same package asset and semantic fallback for manifest dock controls as for widget content.</summary>
public static class DockIconExtensions
{
    public static DockActionPresentation WithIcon(this DockActionPresentation action, WidgetIcon icon) =>
        action with { Glyph = WidgetIconMaterializer.Glyph(icon), PackageIcon = LocalAsset(icon) };

    public static DockActionPresentation WithSelectedIcon(this DockActionPresentation action, WidgetIcon icon) =>
        action with { SelectedGlyph = WidgetIconMaterializer.Glyph(icon), SelectedPackageIcon = LocalAsset(icon) };

    public static DockActionPresentation WithPlayingIcon(this DockActionPresentation action, WidgetIcon icon) =>
        action with { PlayingGlyph = WidgetIconMaterializer.Glyph(icon), PlayingPackageIcon = LocalAsset(icon) };

    public static WidgetDockPanel WithIcon(this WidgetDockPanel panel, WidgetIcon icon) =>
        panel with { Icon = WidgetIconMaterializer.Glyph(icon), PackageIcon = LocalAsset(icon) };

    private static WidgetPackageIcon? LocalAsset(WidgetIcon icon) =>
        WidgetIconMaterializer.PackageIcon(icon) is { Catalog: not null }
            ? throw new ArgumentException("Dock icons must belong to the declaring package.", nameof(icon))
            : icon.PackageIcon;
}

internal static class WidgetIconMaterializer
{
    internal static WidgetGlyph Glyph(WidgetIcon icon) =>
        (icon ?? throw new ArgumentNullException(nameof(icon))).FallbackGlyph;

    internal static WidgetPackageIcon? PackageIcon(WidgetIcon icon) =>
        (icon ?? throw new ArgumentNullException(nameof(icon))).PackageIcon;

    internal static WidgetIcon? Resolve(WidgetIcon? icon, WidgetGlyph? glyph) =>
        icon ?? (glyph is { } fallback ? WidgetIcon.Glyph(fallback) : null);
}
