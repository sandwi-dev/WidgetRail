using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.PlatformBroker;

public sealed record ConsentEntry(
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] string PublisherId,
    [property: JsonRequired] string CapabilityId,
    [property: JsonRequired] ConsentDecision Decision);

public sealed record ConsentDocument(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] IReadOnlyList<ConsentEntry> Entries)
{
    public static ConsentDocument Empty { get; } = new(1, 0, []);
}

/// <summary>
/// Host-owned, strict, atomic consent persistence. Filesystem paths remain an
/// implementation detail and are never included in public DTOs or diagnostics.
/// </summary>
public sealed class ConsentStore
{
    public const int MaximumDocumentBytes = 128 * 1024;
    public const int MaximumEntries = 1024;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(25);
    // Capability IDs are immutable once published. When a capability is
    // retired, an exact tombstone lets older consent documents migrate without
    // treating arbitrary unknown authority as valid. Tombstoned decisions are
    // never returned to a broker and disappear on the next atomic write.
    private static readonly HashSet<string> RetiredCapabilities = new(StringComparer.Ordinal)
    {
        "external.spotify.authorization.v1",
        "external.spotify.configuration.v1",
        "external.spotify.local-playback.v1",
        "external.spotify.playback.control.v1",
        "external.spotify.playback.read.v1",
        "external.spotify.playlists.read.v1",
        "system.activity.recent.activate.v1",
        "network.gemini.game-help.v1",
    };
    private readonly string _root;
    private readonly string _documentFile;
    private readonly string _lockFile;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal string RootDirectory => _root;
    internal string DocumentFile => _documentFile;

    public ConsentStore(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Consent root is required.", nameof(rootDirectory));
        _root = Path.GetFullPath(rootDirectory);
        _documentFile = Path.Combine(_root, "consent-v1.json");
        _lockFile = Path.Combine(_root, ".consent.lock");
    }

    public async Task<ConsentDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_documentFile)) return ConsentDocument.Empty;
        EnsureSafeExistingPath(_root);
        RejectReparsePoint(_documentFile);
        var bytes = await ReadBoundedAsync(_documentFile, cancellationToken).ConfigureAwait(false);
        try
        {
            BrokerJson.RejectDuplicateProperties(bytes);
            var document = JsonSerializer.Deserialize<ConsentDocument>(
                bytes, BrokerJson.StrictOptions) ?? throw new JsonException("Consent was null.");
            return ValidateAndMigrate(document);
        }
        catch (BrokerException) { throw; }
        catch (JsonException exception)
        {
            throw new BrokerException("invalid_consent", "Consent document is invalid.", exception);
        }
    }

    public Task<ConsentDocument> SetDecisionAsync(
        BrokerWidgetIdentity identity,
        string capabilityId,
        ConsentDecision decision,
        CancellationToken cancellationToken = default) =>
        SetDecisionsAsync(identity, [capabilityId], decision, cancellationToken);

    public Task<ConsentDocument> SetDecisionsAsync(
        BrokerWidgetIdentity identity,
        IReadOnlyCollection<string> capabilityIds,
        ConsentDecision decision,
        CancellationToken cancellationToken = default) =>
        WriteDecisionsAsync(identity, capabilityIds, decision, onlyMissing: false, cancellationToken);

    // A host review may approve previously undecided permissions but never override a denial.
    internal Task<ConsentDocument> GrantReviewedMissingAsync(BrokerWidgetIdentity identity,
        IReadOnlyCollection<string> capabilityIds, CancellationToken token) =>
        WriteDecisionsAsync(identity, capabilityIds, ConsentDecision.Grant, onlyMissing: true, token);

    // The Bridge calls this only after admitting a sealed first-party bundled
    // package. Defaulting is atomic with user decisions in every store instance.
    internal Task<ConsentDocument> EnsureDefaultGrantsAsync(
        BrokerWidgetIdentity identity,
        IReadOnlyCollection<string> capabilityIds,
        CancellationToken cancellationToken = default) =>
        WriteDecisionsAsync(identity, capabilityIds, ConsentDecision.Grant, onlyMissing: true, cancellationToken);

    // Trusted reviewed-update flow only. A matching manifest label alone is not
    // authority to call this; the updater admits both exact package digests.
    internal async Task CopyUpdateDecisionsAsync(
        BrokerWidgetIdentity source, BrokerWidgetIdentity destination,
        IReadOnlyCollection<string> retainedCapabilities, CancellationToken cancellationToken)
    {
        source.Validate();
        destination.Validate();
        if (source.PackageId != destination.PackageId)
            throw new BrokerException("invalid_consent", "Permissions can only be kept for the same widget.");
        if (retainedCapabilities.Count > 256 || retainedCapabilities.Any(id => !PlatformCapabilities.IsManifestDeclarable(id)))
            throw new BrokerException("unsupported_capability", "Capability is unsupported.");
        if (source.PublisherId == destination.PublisherId || retainedCapabilities.Count == 0) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            EnsureSafeExistingPath(_root);
            await using var crossProcess = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var missing = retainedCapabilities.ToHashSet(StringComparer.Ordinal);
            missing.ExceptWith(current.Entries.Where(entry => entry.PackageId == destination.PackageId &&
                entry.PublisherId == destination.PublisherId).Select(entry => entry.CapabilityId));
            var additions = current.Entries.Where(entry => entry.PackageId == source.PackageId &&
                entry.PublisherId == source.PublisherId && missing.Contains(entry.CapabilityId))
                .Select(entry => entry with { PublisherId = destination.PublisherId }).ToArray();
            if (additions.Length == 0) return;
            if (current.Entries.Count + additions.Length > MaximumEntries)
                throw new BrokerException("consent_too_large", "Consent entries exceed their bound.");
            var entries = current.Entries.Concat(additions).ToList();
            entries.Sort(CompareEntries);
            var updated = ValidateAndMigrate(new ConsentDocument(1, checked(current.Revision + 1), entries));
            await SaveAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    // Only the catalog decides which exact unsigned package authorities are retired.
    // Re-read under the same lock as grants and revocations so an intervening
    // denial cannot be removed or replaced by an older snapshot.
    internal async Task<int> RemoveRetiredGrantsAsync(
        IReadOnlySet<(string PackageId, string PublisherId)> retired, CancellationToken cancellationToken)
    {
        if (retired.Count == 0 || !File.Exists(_documentFile)) return 0;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSafeExistingPath(_root);
            await using var crossProcess = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var kept = current.Entries.Where(entry => entry.Decision != ConsentDecision.Grant ||
                !retired.Contains((entry.PackageId, entry.PublisherId))).ToArray();
            int removed = current.Entries.Count - kept.Length;
            if (removed == 0) return 0;
            await SaveAtomicAsync(current with { Entries = kept, Revision = checked(current.Revision + 1) },
                cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally { _gate.Release(); }
    }

    private async Task<ConsentDocument> WriteDecisionsAsync(
        BrokerWidgetIdentity identity,
        IReadOnlyCollection<string> capabilityIds,
        ConsentDecision decision,
        bool onlyMissing,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        identity.Validate();
        ArgumentNullException.ThrowIfNull(capabilityIds);
        if (capabilityIds.Count is 0 or > 256 || capabilityIds.Any(id => !PlatformCapabilities.IsManifestDeclarable(id)))
            throw new BrokerException("unsupported_capability", "Capability is unsupported.");
        var capabilities = capabilityIds.ToHashSet(StringComparer.Ordinal);
        if (!Enum.IsDefined(decision))
            throw new BrokerException("invalid_consent", "Consent decision is invalid.");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            EnsureSafeExistingPath(_root);
            await using var crossProcess = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (onlyMissing)
            {
                capabilities.ExceptWith(current.Entries
                    .Where(entry => entry.PackageId == identity.PackageId &&
                                    entry.PublisherId == identity.PublisherId)
                    .Select(entry => entry.CapabilityId));
                if (capabilities.Count == 0) return current;
            }
            var entries = current.Entries
                .Where(entry => !(entry.PackageId == identity.PackageId &&
                                  entry.PublisherId == identity.PublisherId &&
                                  capabilities.Contains(entry.CapabilityId)))
                .ToList();
            entries.AddRange(capabilities.Select(id => new ConsentEntry(identity.PackageId, identity.PublisherId, id, decision)));
            entries.Sort(CompareEntries);
            var updated = new ConsentDocument(1, checked(current.Revision + 1), entries);
            updated = ValidateAndMigrate(updated);
            await SaveAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ConsentDecision?> GetDecisionAsync(
        BrokerWidgetIdentity identity,
        string capabilityId,
        CancellationToken cancellationToken = default)
    {
        identity.Validate();
        if (!PlatformCapabilities.IsManifestDeclarable(capabilityId)) return null;
        var document = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return document.Entries.FirstOrDefault(entry =>
            entry.PackageId == identity.PackageId &&
            entry.PublisherId == identity.PublisherId &&
            entry.CapabilityId == capabilityId)?.Decision;
    }

    internal void PrepareForMonitoring()
    {
        Directory.CreateDirectory(_root);
        EnsureSafeExistingPath(_root);
        RejectReparsePoint(_documentFile);
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                RejectReparsePoint(_lockFile);
                return new FileStream(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.Asynchronous | FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(LockRetry, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new BrokerException("consent_busy", "Consent store is busy.", exception);
            }
        }
    }

    private async Task SaveAtomicAsync(ConsentDocument document, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, BrokerJson.StrictOptions);
        if (bytes.Length > MaximumDocumentBytes)
            throw new BrokerException("consent_too_large", "Consent document exceeds its bound.");
        var temporary = Path.Combine(_root, $".consent.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 16 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _documentFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static ConsentDocument ValidateAndMigrate(ConsentDocument document)
    {
        if (document.SchemaVersion != 1 || document.Revision < 0 ||
            document.Entries is null || document.Entries.Count > MaximumEntries)
            throw new BrokerException("invalid_consent", "Consent document bounds are invalid.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var migrated = new List<ConsentEntry>(document.Entries.Count);
        foreach (var entry in document.Entries)
        {
            if (entry is null)
                throw new BrokerException("invalid_consent", "Consent entry is invalid.");
            new BrokerWidgetIdentity(entry.PackageId, entry.PublisherId, "consent").Validate();
            var retired = RetiredCapabilities.Contains(entry.CapabilityId) ||
                PlatformCapabilities.IsHostGranted(entry.CapabilityId);
            var supported = PlatformCapabilities.IsManifestDeclarable(entry.CapabilityId);
            if ((!supported && !retired) ||
                !Enum.IsDefined(entry.Decision) ||
                !keys.Add(entry.PackageId + "\n" + entry.PublisherId + "\n" + entry.CapabilityId))
                throw new BrokerException("invalid_consent", "Consent entry is invalid or duplicated.");
            // A tombstone always wins, even if a future code change
            // accidentally re-registers the retired ID.
            if (!retired) migrated.Add(entry);
        }
        return migrated.Count == document.Entries.Count
            ? document
            : document with { Entries = migrated };
    }

    private static int CompareEntries(ConsentEntry left, ConsentEntry right)
    {
        var comparison = StringComparer.Ordinal.Compare(left.PackageId, right.PackageId);
        if (comparison != 0) return comparison;
        comparison = StringComparer.Ordinal.Compare(left.PublisherId, right.PublisherId);
        return comparison != 0 ? comparison :
            StringComparer.Ordinal.Compare(left.CapabilityId, right.CapabilityId);
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total = checked(total + read);
            if (total > MaximumDocumentBytes)
                throw new BrokerException("consent_too_large", "Consent document exceeds its bound.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static void EnsureSafeExistingPath(string path)
    {
        var current = new DirectoryInfo(path);
        while (current is not null)
        {
            RejectReparsePoint(current.FullName);
            current = current.Parent;
        }
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new BrokerException("unsafe_consent_store", "Consent store path is unsafe.");
    }
}
