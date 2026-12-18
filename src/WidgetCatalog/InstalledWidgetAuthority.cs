namespace WidgetRail.WidgetCatalog;

/// <summary>
/// Signed installs use the verified signing key and package ID. A manifest's
/// publisher label alone is never proof of ownership. Executable integrity
/// and live authority remain tied to the exact build and worker generation.
/// </summary>
public static class InstalledWidgetAuthority
{
    public static string InstanceId(string packageId, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId); ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{packageId}@{version}"));
        return $"installed.{Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant()}";
    }
    public static string InstanceId(InstalledWidgetVersion version) =>
        InstanceId(version.Id, version.SignerFingerprint is null ? version.Version.ToString() : PublisherId(version));

    internal static WidgetRail.PlatformBroker.BrokerWidgetIdentity Identity(InstalledWidgetVersion version) =>
        new(version.Id, PublisherId(version), InstanceId(version));
    public static string PublisherId(InstalledWidgetVersion installedVersion)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);
        if (installedVersion.ContentDigest.Length != 64 ||
            !installedVersion.ContentDigest.All(Uri.IsHexDigit))
            throw new ArgumentException(
                "A verified package content digest is required.", nameof(installedVersion));
        return installedVersion.SignerFingerprint is { } fingerprint
            ? $"signed.{fingerprint}"
            : $"unsigned.{installedVersion.ContentDigest.ToLowerInvariant()}";
    }
}
