using System.Reflection;

namespace WidgetRail.WidgetProtocol;

/// <summary>Immutable distribution policy shared by the host, broker and CLI.
/// Only a public fingerprint is embedded. Packages and profile files cannot
/// supply a release authority or switch a signed host into development mode.</summary>
public static class WidgetPackagePolicy
{
    public static string? ReleaseFingerprint { get; } = ReadFingerprint();
    public static string CatalogFolder => ReleaseFingerprint == null ? "widgets" : "signed-widgets";

    private static string? ReadFingerprint()
    {
#if WRAIL_SIGNED_WIDGETS
        var value = typeof(WidgetPackagePolicy).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "WidgetRailReleaseKey").Value;
        if (value is not { Length: 64 } || value.AsSpan().IndexOfAnyExcept("0123456789abcdef") >= 0)
            throw new InvalidOperationException("Invalid WidgetRail public release fingerprint.");
        return value;
#else
        return null;
#endif
    }
}
