using WidgetRail.PlatformBroker;

namespace WidgetRail.WidgetCatalog;

public sealed partial class WidgetCatalog
{
    // A custom catalog can share a settings root with another profile. Only the
    // profile's own widgets directory is authoritative for unattended cleanup.
    // A signed catalogue cannot determine which unsigned builds still exist
    // in the separate development catalogue, so it must not prune their grants.
    private ConsentStore? ProfileConsent => _options.ReleaseFingerprint == null &&
        string.Equals(Path.TrimEndingDirectorySeparator(_root),
        Path.Combine(_dataSettingsRoot, "widgets"), OperatingSystem.IsWindows() ?
            StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
        ? new ConsentStore(Path.Combine(_dataSettingsRoot, "consent")) : null;

    // Run in the deferred catalog lane once per bridge, never before the handshake.
    // A stale or incomplete discovery must never justify removing any decisions.
    internal async Task<int> RecoverConsentCapacityAsync(Action<string> warning, CancellationToken token)
    {
        if (ProfileConsent is not { } store || !File.Exists(store.DocumentFile)) return 0;
        try
        {
            if (new FileInfo(store.DocumentFile).Length < ConsentStore.MaximumDocumentBytes * 3 / 4 &&
                (await store.LoadAsync(token).ConfigureAwait(false)).Entries.Count < ConsentStore.MaximumEntries * 3 / 4)
                return 0;
            await using var operation = await _operationLock.AcquireAsync(token).ConfigureAwait(false);
            var snapshot = await DiscoverAsync(token).ConfigureAwait(false);
            return await PruneRetiredGrantsAsync(store, snapshot.Widgets.SelectMany(widget => widget.Versions),
                null, token).ConfigureAwait(false);
        }
        catch (Exception error) when (MaintenanceUnavailable(error))
        {
            warning("Permission cleanup was deferred because the catalog or permission store could not be verified.");
            return 0;
        }
    }

    private static bool MaintenanceUnavailable(Exception error) => error is
        BrokerException or WidgetPackageException or IOException or UnauthorizedAccessException or OverflowException;

    // Both paths hold the catalog operation lock through the atomic consent write.
    // Include disabled and rollback packages. Keep decisions for uninstalled
    // packages, which may have been uninstalled with their local data retained.
    private static async Task<int> PruneRetiredGrantsAsync(ConsentStore store,
        IEnumerable<InstalledWidgetVersion> installed, InstalledWidgetVersion? incoming, CancellationToken token)
    {
        var protectedKeys = installed.Select(item => (item.Id, InstalledWidgetAuthority.PublisherId(item))).ToHashSet();
        if (protectedKeys.Count == 0) return 0;
        var managed = protectedKeys.Select(key => key.Id).ToHashSet(StringComparer.Ordinal);
        if (incoming != null) protectedKeys.Add((incoming.Id, InstalledWidgetAuthority.PublisherId(incoming)));
        var document = await store.LoadAsync(token).ConfigureAwait(false);
        var retired = document.Entries.Where(entry => entry.Decision == ConsentDecision.Grant &&
            managed.Contains(entry.PackageId) && entry.PublisherId.Length == 73 &&
            entry.PublisherId.StartsWith("unsigned.", StringComparison.Ordinal) &&
            entry.PublisherId.AsSpan(9).IndexOfAnyExcept("0123456789abcdef") < 0 &&
            !protectedKeys.Contains((entry.PackageId, entry.PublisherId)))
            .Select(entry => (entry.PackageId, entry.PublisherId)).ToHashSet();
        return await store.RemoveRetiredGrantsAsync(retired, token).ConfigureAwait(false);
    }
}
