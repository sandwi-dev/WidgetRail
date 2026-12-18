using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetCatalog;

internal sealed record SigningHead(SigningIdentity Current, string? RetainedDigest);

internal sealed record CatalogState
{
    public int Version { get; init; } = 2;
    public IReadOnlyList<CatalogStateEntry> Widgets { get; init; } = [];
    // An uninstall or catalogue reorder must not reset established trust.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? SignerPins { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, SigningHead>? SigningHeads { get; init; }
    // Package identities supplied by an initial application bundle. Retained
    // after uninstall so a later application update never reinstalls a removal.
    public IReadOnlyList<string> SeededPackageIds { get; init; } = [];
}

internal sealed record CatalogStateEntry
{
    public required string Id { get; init; }
    public bool Enabled { get; init; }
    public required int Order { get; init; }
    public string? ActiveVersion { get; init; }
}

internal sealed class CatalogStateStore
{
    private static readonly TimeSpan CrossProcessLockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CrossProcessLockRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan AtomicReplaceTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AtomicReplaceRetryDelay = TimeSpan.FromMilliseconds(10);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    private readonly string _root;
    private readonly string _path;
    private readonly string _lockPath;
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public CatalogStateStore(string root)
    {
        _root = root;
        _path = Path.Combine(root, "catalog-state.json");
        _lockPath = Path.Combine(root, ".catalog-state.lock");
    }

    public async Task<CatalogState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path)) return new CatalogState();
        try
        {
            // Readers keep a stable handle to the old atomic document while a
            // writer replaces the directory entry. Delete sharing prevents a
            // bridge/catalog read from transiently blocking File.Move on Windows.
            await using var stream = new FileStream(
                _path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var state = await JsonSerializer.DeserializeAsync<CatalogState>(stream, JsonOptions, cancellationToken)
                ?? throw new JsonException("Catalog state was null.");
            ValidateState(state);
            return state.Version == 1
                ? state with
                {
                    Version = 2,
                    Widgets = state.Widgets.Select(entry => entry with { ActiveVersion = null }).ToArray(),
                }
                : state;
        }
        catch (JsonException exception)
        {
            throw new WidgetPackageException("invalid_catalog_state", $"Catalog state is invalid: {exception.Message}", exception);
        }
    }

    public async Task MutateAsync(Func<CatalogState, CatalogState> mutation, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            await using var crossProcessLock = await AcquireCrossProcessLockAsync(cancellationToken);
            var current = await LoadAsync(cancellationToken);
            var updated = mutation(current);
            ValidateState(updated);
            await SaveAtomicAsync(updated, cancellationToken);
        }
        finally
        {
            _mutex.Release();
        }
    }

    private async Task<FileStream> AcquireCrossProcessLockAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);
        FileSystemSafety.EnsureNoReparsePoints(_root, _root);
        var deadline = DateTime.UtcNow + CrossProcessLockTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous | FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(CrossProcessLockRetryDelay, cancellationToken);
            }
            catch (IOException exception)
            {
                throw new WidgetPackageException(
                    "catalog_busy",
                    "The widget catalog is busy in another process. Wait for the other operation to finish and retry.",
                    exception);
            }
        }
    }

    private async Task SaveAtomicAsync(CatalogState state, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);
        FileSystemSafety.EnsureNoReparsePoints(_root, _root);
        var temporary = Path.Combine(_root, $".catalog-state.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, state, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            await ReplaceStateFileAsync(temporary, cancellationToken);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private async Task ReplaceStateFileAsync(string temporary, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + AtomicReplaceTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, _path, overwrite: true);
                return;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException &&
                DateTime.UtcNow < deadline)
            {
                // Windows can transiently deny replacement while a lock-free
                // reader or filesystem observer still holds the old file.
                await Task.Delay(AtomicReplaceRetryDelay, cancellationToken);
            }
        }
    }

    private static void ValidateState(CatalogState state)
    {
        if (state.Version is not (1 or 2))
            throw new JsonException($"Unsupported catalog state version {state.Version}.");
        if (state.Widgets is null) throw new JsonException("Widget state list cannot be null.");
        if (state.SeededPackageIds is null || state.SeededPackageIds.Count > 64 ||
            state.SeededPackageIds.Any(id => !WidgetManifestValidator.IsValidPackageIdentity(id)) ||
            state.SeededPackageIds.Distinct(StringComparer.Ordinal).Count() != state.SeededPackageIds.Count)
            throw new JsonException("Initial bundle receipts must be bounded unique package IDs.");
        if (state.SignerPins is { } pins && (pins.Count > 10000 || pins.Any(pair =>
                !WidgetManifestValidator.IsValidPackageIdentity(pair.Key) ||
                !WidgetPackageSignature.IsFingerprint(pair.Value))))
            throw new JsonException("Invalid catalogue signing key.");
        if (state.SigningHeads is { } heads && (heads.Count > 10000 || heads.Any(pair =>
            pair.Value?.Current is not { Valid: true, Generation: > 0 } current ||
            state.SignerPins?.GetValueOrDefault(pair.Key) != current.Root ||
            pair.Value.RetainedDigest is { } digest && !WidgetPackageSignature.IsFingerprint(digest))))
            throw new JsonException("Invalid release key history.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var orders = new HashSet<int>();
        foreach (var entry in state.Widgets)
        {
            if (!WidgetManifestValidator.IsValidPackageIdentity(entry.Id) || !ids.Add(entry.Id))
                throw new JsonException("Widget state IDs must be canonical package IDs and unique.");
            if (entry.Order < 0 || !orders.Add(entry.Order))
                throw new JsonException("Widget state order values must be non-negative and unique.");
            if (state.Version == 1 && entry.ActiveVersion is not null)
                throw new JsonException("Catalog state version 1 cannot pin an active widget version.");
            if (entry.ActiveVersion is not null &&
                (!System.Version.TryParse(entry.ActiveVersion, out var version) ||
                 !string.Equals(version.ToString(), entry.ActiveVersion, StringComparison.Ordinal)))
                throw new JsonException("Pinned widget versions must use canonical dotted numeric notation.");
        }
    }
}
