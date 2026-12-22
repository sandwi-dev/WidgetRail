using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

public sealed partial class CaptureLibraryStore
{
    private sealed record SourceGrant(string Id, string Label, string Directory, BrokerWidgetIdentity Owner, bool Enabled = true)
    {
        // A reviewed repair changes management authority, never capture provenance.
        public BrokerWidgetIdentity? Manager { get; init; }
    }
    private sealed class SourceWatch : IDisposable
    {
        internal readonly object Gate = new();
        internal bool Stopped;
        internal FileSystemWatcher? Watcher;
        internal readonly ConcurrentDictionary<string, byte> Pending = new(StringComparer.OrdinalIgnoreCase);
        // Only the source worker touches retries. A busy writer cannot starve fresh events.
        internal readonly Dictionary<string, (byte Attempts, long Due)> Retries = new(StringComparer.OrdinalIgnoreCase);
        internal int Rescan = 1;
        internal readonly ConcurrentDictionary<string, byte> Unsupported = new(StringComparer.OrdinalIgnoreCase);
        public void Dispose() { lock (Gate) { Stopped = true; Watcher?.Dispose(); } }
    }
    private readonly ConcurrentDictionary<string, SourceGrant> sourceGrants = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SourceWatch> sourceWatches = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource sourceStop = new();
    private readonly Channel<bool> sourceWake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private readonly object sourceLifetime = new();
    private Task? sourceTask;
    private bool sourcesStopped;
    private bool startupRecoveryPending;
    internal Action<string, long>? StartupPhase { get; init; }
    private const string ContextSuffix = ".widgetrail-context.json";

    /// <summary>Starts bounded discovery for persisted grants independently of widget residency.</summary>
    public void StartSources()
    {
        lock (sourceLifetime)
        {
            if (!sourcesStopped) sourceTask ??= SourceLoopAsync();
        }
    }
    private void StopSources()
    {
        lock (sourceLifetime)
        {
            if (sourcesStopped) return;
            sourcesStopped = true;
        }
        sourceStop.Cancel();
        try { sourceTask?.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        foreach (var watcher in sourceWatches.Values) watcher.Dispose();
        sourceStop.Dispose();
    }
    private string SourceFile(string id) { DemandId(id); return Path.Combine(root, "source-" + id + ".grant"); }
    private SourceGrant ReadSource(string id, bool reload = false)
    {
        DemandId(id);
        if (!reload && sourceGrants.TryGetValue(id, out var cached)) return cached;
        var path = SourceFile(id); PlainPath(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) throw Error("capture_library_source_unavailable");
        var source = JsonSerializer.Deserialize<SourceGrant>(File.ReadAllText(path));
        if (source is null || source.Owner is null || source.Id != id || !CaptureLibrarySourceLimits.ValidLabel(source.Label) || !Path.IsPathFullyQualified(source.Directory))
            throw Error("capture_library_source_unavailable");
        source.Owner.Validate(); source.Manager?.Validate(); sourceGrants[id] = source; return source;
    }
    private string ResolveSourcePath(SourceGrant source, string relative)
    {
        if (!SourceEnabled(source) || !CaptureLibrarySourceLimits.ValidRelativePath(relative)) throw Error("capture_library_source_unavailable");
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Directory));
        var path = Path.GetFullPath(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(DirectoryPrefix(directory), StringComparison.OrdinalIgnoreCase)) throw Error("invalid_payload");
        PlainPath(path); return path;
    }
    private static string DirectoryPrefix(string directory) => Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
    private static long? FileModifiedTime(DateTime value)
    {
        var timestamp = new DateTimeOffset(value).ToUnixTimeMilliseconds();
        return CaptureContextLimits.Timestamp(timestamp) ? timestamp : null;
    }
    private static bool Overlaps(string first, string second) => first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        first.StartsWith(DirectoryPrefix(second), StringComparison.OrdinalIgnoreCase) || second.StartsWith(DirectoryPrefix(first), StringComparison.OrdinalIgnoreCase);
    private void WriteSource(SourceGrant source)
    {
        var path = SourceFile(source.Id); PlainPath(path); PlainPath(path + ".pending");
        File.WriteAllText(path + ".pending", JsonSerializer.Serialize(source)); File.Move(path + ".pending", path, true);
        sourceGrants[source.Id] = source;
    }
    private static bool SameOwner(BrokerWidgetIdentity first, BrokerWidgetIdentity second) => first.PackageId == second.PackageId &&
        first.PublisherId == second.PublisherId && first.InstanceId == second.InstanceId;
    private static CaptureSaveContext SourceContext(string sourceId, CaptureSaveContext context) => context with
    {
        IdempotencyKey = "source-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceId + "/" + context.IdempotencyKey))).ToLowerInvariant()
    };
    private void LoadSources(bool reload = false)
    {
        foreach (var path in Directory.EnumerateFiles(root, "source-*.grant"))
        {
            var id = Path.GetFileNameWithoutExtension(path)[7..];
            try
            {
                if (!CaptureLimits.ValidToken(id)) continue;
                var source = ReadSource(id, reload);
                if (!source.Enabled && SourceRows(id, 0).Length == 0 && DeleteOwned(path)) sourceGrants.TryRemove(id, out _);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or BrokerException)
            {
                if (reload) sourceGrants.TryRemove(id, out _);
            }
        }
    }
    /// <summary>Host-only grant creation: directory must come from native user selection.</summary>
    internal async Task<CaptureLibrarySource> AddSourceAsync(string directory, string label, BrokerWidgetIdentity owner, CancellationToken token)
    {
        owner.Validate();
        if (!CaptureLibrarySourceLimits.ValidLabel(label) || !Path.IsPathFullyQualified(directory)) throw Error("invalid_payload");
        directory = Path.GetFullPath(directory); PlainPath(directory);
        directory = Path.TrimEndingDirectorySeparator(directory);
        if (Overlaps(directory, Path.TrimEndingDirectorySeparator(root)) || captureDirectory.Length > 0 && Overlaps(directory, Path.TrimEndingDirectorySeparator(captureDirectory)))
            throw Error("capture_library_source_overlap");
        if (!Directory.Exists(directory)) throw Error("capture_library_source_unavailable");
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own(); LoadSources(reload: true);
            var source = sourceGrants.Values.FirstOrDefault(s => HasSourceAccess(s, owner) && s.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                if (sourceGrants.Values.Any(s => SourceEnabled(s) && (s.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
                    s.Directory.StartsWith(DirectoryPrefix(directory), StringComparison.OrdinalIgnoreCase) ||
                    directory.StartsWith(DirectoryPrefix(Path.TrimEndingDirectorySeparator(s.Directory)), StringComparison.OrdinalIgnoreCase))))
                    throw Error("capture_library_source_overlap");
                if (sourceGrants.Values.Count(SourceEnabled) >= CaptureLibrarySourceLimits.MaximumSources) throw Error("capture_library_source_limit");
                source = new(Guid.NewGuid().ToString("N"), label, directory, owner);
                token.ThrowIfCancellationRequested();
                WriteSource(source);
            }
            StartSources(); sourceWake.Writer.TryWrite(true); NotifyChanged(); return SourceView(source);
        }
        finally { gate.Release(); }
    }
    public async Task<CaptureLibrarySources> SourcesAsync(BrokerWidgetIdentity owner, CancellationToken token)
    {
        owner.Validate(); await gate.WaitAsync(token).ConfigureAwait(false);
        try { using var ownership = Own(); LoadSources(reload: true); return new(sourceGrants.Values.Where(s => HasSourceAccess(s, owner)).Select(SourceView).ToArray()); }
        finally { gate.Release(); }
    }
    private CaptureLibrarySource SourceView(SourceGrant source)
    {
        using var query = Command("SELECT count(*) FROM captures WHERE json_extract(data,'$.Item.SourceId')=$id AND " +
            (hiddenStateAvailable ? "NOT EXISTS (SELECT 1 FROM userstate.hidden h WHERE h.id=captures.id)" : "0"), ("$id", source.Id));
        return new(source.Id, source.Label, SourceEnabled(source) && Directory.Exists(source.Directory), Convert.ToInt32(query.ExecuteScalar()),
            sourceWatches.TryGetValue(source.Id, out var watch) ? watch.Unsupported.Count : 0, source.Directory);
    }
    public async Task RemoveSourceAsync(string id, BrokerWidgetIdentity owner, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own(); var source = ReadSource(id, reload: true);
            if (!HasSourceAccess(source, owner)) throw Error("permission_denied");
            token.ThrowIfCancellationRequested();
            DisconnectSource(source, token);
        }
        finally { gate.Release(); }
    }
    private void DisconnectSource(SourceGrant source, CancellationToken token)
    {
        var id = source.Id;
        // Persist revocation before cleanup. A cancelled/failed cleanup resumes
        // in the broker, without reauthorizing or rediscovering provider files.
        WriteSource(source with { Enabled = false });
        WriteSourceMarker(SourceRetiredPath(root, id));
        if (sourceWatches.TryRemove(id, out var watch)) watch.Dispose();
        while (true)
        {
            var batch = SourceRows(id, 0);
            if (batch.Length == 0) break;
            foreach (var saved in batch) { token.ThrowIfCancellationRequested(); RemoveLinkedMetadata(saved); }
        }
        if (DeleteOwned(SourceFile(id))) sourceGrants.TryRemove(id, out _);
        NotifyChanged();
    }

    public async Task RemoveLinkAsync(CaptureLibraryMutationReference reference, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(reference); DemandId(reference.Id);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own(); DemandHiddenState(); var saved = Read(reference.Id);
            if (saved.Item.SourceId is null) throw Error("capture_library_not_linked");
            if (saved.Item.Revision != reference.ContentRevision || saved.Item.MetadataRevision != reference.MetadataRevision) throw Error("capture_library_metadata_conflict");
            using var original = File.Exists(MediaPath(saved)) ? CapturePinnedFile.Open(MediaPath(saved)) : null;
            if (original is not null && saved.ExternalIdentity != original.Identity) throw Error("capture_library_metadata_conflict");
            if (HiddenRecord(reference.Id).Exists) throw Error("capture_library_already_hidden");
            token.ThrowIfCancellationRequested();
            var updated = saved with { Item = saved.Item with { MetadataRevision = checked(saved.Item.MetadataRevision + 1) } };
            Execute("INSERT INTO userstate.hidden(id,legacy,snapshot) VALUES($id,$legacy,$snapshot)",
                ("$id",reference.Id),("$legacy", HasStableFileIdentity(saved.ExternalIdentity) ? 0 : 1),("$snapshot",JsonSerializer.Serialize(updated)));
            DiscoveryChanged();
            try { WriteMetadata(updated); IndexPut(updated, updated.Item.Available ? updated.Item.Media.ByteLength : 0); }
            catch { Interlocked.Exchange(ref rescan, 1); throw; }
        }
        finally { gate.Release(); }
    }
    private void RemoveLinkedMetadata(Saved saved)
    {
        // Provider files and context receipts are deliberately untouched.
        if (!DeleteOwned(MetadataPath(saved.Item.Id))) throw Error("capture_library_io_failed");
        DeleteThumbnails(saved.Item.Id);
        IndexRemove(saved.Item.Id); verified.Remove(saved.Item.Id);
    }
    private Saved[] SourceRows(string sourceId, int offset) => IndexRows("WHERE json_extract(data,'$.Item.SourceId')=$source ORDER BY id LIMIT 64 OFFSET $offset", ("$source", sourceId), ("$offset", offset));
    private async Task RefreshSourceRowsAsync(SourceGrant source, CancellationToken token)
    {
        var after = string.Empty;
        while (true)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var ownership = Own();
                if (!SourceEnabled(source)) return;
                var batch = IndexRows("WHERE json_extract(data,'$.Item.SourceId')=$source AND id>$after ORDER BY id LIMIT 32",
                    ("$source", source.Id), ("$after", after));
                if (batch.Length == 0) return;
                foreach (var saved in batch) { token.ThrowIfCancellationRequested(); RefreshEntry(saved.Item.Id); }
                after = batch[^1].Item.Id;
            }
            finally { gate.Release(); }
        }
    }
    // A directory moved out of a watched source can produce only one deletion event.
    // The half-open prefix range uses the source/path index, including literal '%' and '_' names.
    private void MarkSourcePathUnavailable(string sourceId, string relative)
    {
        var before = ChangeCount();
        Execute("""
            UPDATE captures SET available=0, bytes=0, data=json_set(data,'$.Item.Available',json('false'))
            WHERE available=1 AND id IN (
              SELECT id FROM captures WHERE json_extract(data,'$.Item.SourceId')=$source AND json_extract(data,'$.RelativePath')=$path COLLATE NOCASE
              UNION ALL
              SELECT id FROM captures WHERE json_extract(data,'$.Item.SourceId')=$source AND
                json_extract(data,'$.RelativePath') >= $lower COLLATE NOCASE AND json_extract(data,'$.RelativePath') < $upper COLLATE NOCASE)
            """, ("$source", sourceId), ("$path", relative), ("$lower", relative + "/"), ("$upper", relative + "0"));
        if (ChangeCount() != before) NotifyChanged();
    }

    public async Task<CaptureLibraryLinkResult> LinkAsync(CaptureLibraryLinkRequest request, BrokerWidgetIdentity owner, CancellationToken token)
    {
        if (request is null || !CaptureLimits.ValidToken(request.SourceId) || !CaptureLibrarySourceLimits.ValidRelativePath(request.RelativePath) ||
            request.Context is not null && !request.Context.IsWellFormed()) throw Error("invalid_payload");
        var item = await LinkFileAsync(request.SourceId, request.RelativePath, owner, token).ConfigureAwait(false);
        if (request.Context is { } context)
        {
            var attached = await AttachContextAsync(item.Id, ReadSource(request.SourceId).Owner, SourceContext(request.SourceId, context), token).ConfigureAwait(false);
            if (attached.Association.CaptureId != item.Id) throw Error("capture_library_context_conflict");
            item = attached.Item ?? item;
        }
        return new(item);
    }
    private static string LinkedId(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant();

    private async Task<CaptureLibraryItem> LinkFileAsync(string sourceId, string relative, BrokerWidgetIdentity owner, CancellationToken token, bool trustedScan = false)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own(); var source = ReadSource(sourceId, reload: !trustedScan);
            if (!SourceEnabled(source) || !trustedScan && !HasSourceAccess(source, owner)) throw Error("permission_denied");
            var path = ResolveSourcePath(source, relative);
            var pathKey = source.Id + "/" + relative.Replace('\\', '/').ToUpperInvariant();
            var legacyId = LinkedId(pathKey);
            DemandHiddenState();
            var file = new FileInfo(path);
            if (!file.Exists) throw Error("capture_library_not_found");
            if (!ValidName(file.Name)) throw Error("capture_library_unsupported_media");
            using var pinned = CapturePinnedFile.Open(path);
            var identity = pinned.Identity;
            var id = HasStableFileIdentity(identity)
                ? LinkedId($"{pathKey}/{identity.VolumeSerialNumber:x16}/{identity.FileIdHigh:x16}{identity.FileIdLow:x16}") : legacyId;

            // Existing libraries used a path-derived key. Keep that key, including its
            // game links, when the original is still present or restored from recycling.
            foreach (var candidate in new[] { legacyId, id }.Distinct())
                if (File.Exists(Path.Combine(root, candidate + ".recycled"))) RefreshRecycled(candidate);
            var siblings = IndexRows("WHERE json_extract(data,'$.Item.SourceId')=$source AND json_extract(data,'$.RelativePath')=$path COLLATE NOCASE",
                ("$source", source.Id), ("$path", relative.Replace('\\', '/')));
            var legacyHidden = HiddenRecord(legacyId);
            if (legacyHidden.Legacy || siblings.Any(row => row.Item.Id == legacyId && SamePhysicalFile(row.ExternalIdentity, identity)))
                id = legacyId;
            var legacyExclusion = siblings.FirstOrDefault(row => HiddenRecord(row.Item.Id).Legacy);
            if (legacyExclusion is not null) id = legacyExclusion.Item.Id;
            foreach (var sibling in siblings)
            {
                if (sibling.Item.Id == id) continue;
                if (ReleaseReplacedHidden(sibling.Item.Id, identity)) continue;
                if (sibling.Item.Available)
                    IndexPut(sibling with { Item = sibling.Item with { Available = false } }, 0);
            }
            var previous = siblings.FirstOrDefault(row => row.Item.Id == id);
            if (previous is not null && previous.ExternalIdentity == pinned.Identity)
            { RefreshEntry(id); if (!trustedScan && HiddenRecord(id).Exists) throw Error("capture_library_link_removed"); return ItemView(Read(id)); }
            if (inspect is null) throw Error("capture_library_codec_unavailable");
            var contentType = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "image/png", ".mp4" => "video/mp4", _ => throw Error("capture_library_unsupported_media") };
            if (file.Length <= 0 || file.Length > (contentType == "video/mp4" ? CaptureLibraryLimits.MaximumVideoBytes : CaptureLimits.MaximumAttachmentBytes)) throw Error("capture_library_unsupported_media");
            var stream = pinned.Stream;
            var seed = new CaptureAttachment(id, contentType, 1, 1, file.Length, contentType == "image/png" ? 0 : 1, long.MaxValue) { Origin = CaptureAttachmentOrigin.SavedLibrary };
            var media = await inspect(path, seed, token).ConfigureAwait(false);
            if (!media.IsWellFormed() || media.Id != id || media.Origin != CaptureAttachmentOrigin.SavedLibrary || media.ByteLength != stream.Length || media.ContentType != contentType)
                throw Error("capture_library_unsupported_media");
            // External originals are bound to a verified file incarnation, not
            // deduplicated by hashing potentially hours of recording on discovery.
            var hash = contentType == "video/mp4" ? new string('0', 64) : Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            var stamp = file.LastWriteTimeUtc.Ticks;
            var item = previous?.Item ?? new(id, media, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                { Origin = OriginFor(source.Owner), SourceId = source.Id, FileName = file.Name };
            item = item with { Media = media, Available = true, Revision = pinned.Identity.ChangeTime, FileModifiedAtUnixMilliseconds = FileModifiedTime(file.LastWriteTimeUtc) };
            var saved = RevalidatedImage(previous, pinned.Identity, hash) ??
                new Saved(2, item, hash, file.Name, stamp) { RelativePath = relative.Replace('\\', '/'), ExternalIdentity = pinned.Identity };
            token.ThrowIfCancellationRequested(); WriteMetadata(saved); IndexPut(saved, file.Length);
            if (!trustedScan && HiddenRecord(id).Exists) throw Error("capture_library_link_removed");
            return ItemView(saved);
        }
        finally { gate.Release(); }
    }
    private async Task SourceLoopAsync()
    {
        var token = sourceStop.Token;
        try
        {
            // Queue ahead of the first request, even when StartSources is called
            // while adding a grant under this gate. Never run disk work inline.
            await gate.WaitAsync(token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            var started = Stopwatch.GetTimestamp();
            try
            {
                token.ThrowIfCancellationRequested();
                startupRecoveryPending = true;
                using var ownership = Own(token);
                LoadSources();
                StartupPhase?.Invoke("capture-library-ready", (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or BrokerException or Microsoft.Data.Sqlite.SqliteException)
            {
                StartupPhase?.Invoke("capture-library-unavailable", (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            finally { gate.Release(); }
            while (!token.IsCancellationRequested)
            {
                foreach (var source in sourceGrants.Values.Where(s => !SourceEnabled(s)).ToArray())
                {
                    if (sourceWatches.TryRemove(source.Id, out var retiredWatch)) retiredWatch.Dispose();
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        using var ownership = Own(); var batch = SourceRows(source.Id, 0);
                        foreach (var saved in batch) RemoveLinkedMetadata(saved);
                        if (batch.Length == 0 && DeleteOwned(SourceFile(source.Id))) sourceGrants.TryRemove(source.Id, out _);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or BrokerException) { }
                    finally { gate.Release(); }
                }
                foreach (var source in sourceGrants.Values.Where(SourceEnabled).ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    try { await ScanSourceAsync(source, token).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or BrokerException) { }
                }
                // Keep a low-frequency check for folders that have gone offline or returned.
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(2));
                try { await sourceWake.Reader.ReadAsync(idle.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    private async Task ScanSourceAsync(SourceGrant source, CancellationToken token)
    {
        PlainPath(source.Directory);
        if (!Directory.Exists(source.Directory))
        {
            if (sourceWatches.TryRemove(source.Id, out var missing))
            {
                missing.Dispose();
                await RefreshSourceRowsAsync(source, token).ConfigureAwait(false);
            }
            return;
        }
        var watch = sourceWatches.GetOrAdd(source.Id, _ => new());
        lock (watch.Gate)
        {
            if (watch.Stopped || !sourceGrants.TryGetValue(source.Id, out var currentGrant) || !SourceEnabled(currentGrant)) return;
            if (watch.Watcher is null)
            {
                var watcher = new FileSystemWatcher(source.Directory) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                void RequestScan()
                {
                    Interlocked.Exchange(ref watch.Rescan, 1);
                    sourceWake.Writer.TryWrite(true);
                }
                void Queue(string path, bool removed)
                {
                    if (!removed && Directory.Exists(path)) { RequestScan(); return; }
                    if (path.EndsWith(ContextSuffix, StringComparison.OrdinalIgnoreCase)) path = path[..^ContextSuffix.Length];
                    if (!removed && Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".mp4")) return;
                    var relative = Path.GetRelativePath(source.Directory, path);
                    if (!CaptureLibrarySourceLimits.ValidRelativePath(relative)) return;
                    if (watch.Pending.Count >= 1024) { RequestScan(); return; }
                    watch.Pending[relative] = 0;
                    sourceWake.Writer.TryWrite(true);
                }
                watcher.Created += (_, e) => Queue(e.FullPath, false);
                watcher.Changed += (_, e) => { if (!Directory.Exists(e.FullPath)) Queue(e.FullPath, false); };
                watcher.Deleted += (_, e) => Queue(e.FullPath, true);
                watcher.Renamed += (_, e) => { Queue(e.OldFullPath, true); Queue(e.FullPath, false); };
                watcher.Error += (_, _) => RequestScan();
                watch.Watcher = watcher; watcher.EnableRaisingEvents = true;
            }
        }
        if (Interlocked.Exchange(ref watch.Rescan, 0) != 0)
        {
            watch.Unsupported.Clear();
            var count = 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 16 };
            foreach (var path in Directory.EnumerateFiles(source.Directory, "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (!SourceEnabled(source)) return;
                if (++count > 100_000) { watch.Unsupported.TryAdd("<scan-limit>", 0); break; }
                if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".mp4") await TryLinkAsync(path).ConfigureAwait(false);
                if (count % 32 == 0) await Task.Delay(10, token).ConfigureAwait(false);
            }
            // Overflow recovery also observes deletions that no longer enumerate.
            await RefreshSourceRowsAsync(source, token).ConfigureAwait(false);
        }
        foreach (var retry in watch.Retries.Where(entry => entry.Value.Due <= Environment.TickCount64).ToArray())
        {
            watch.Retries.Remove(retry.Key);
            watch.Pending.TryAdd(retry.Key, retry.Value.Attempts);
        }
        var missingPaths = new List<string>();
        foreach (var entry in watch.Pending.Take(32))
        {
            if (!SourceEnabled(source)) return;
            if (!watch.Pending.TryRemove(entry.Key, out var attempts)) continue;
            watch.Retries.Remove(entry.Key);
            var path = Path.Combine(source.Directory, entry.Key);
            if (!File.Exists(path)) missingPaths.Add(entry.Key);
            else await TryLinkAsync(path, attempts).ConfigureAwait(false);
        }
        if (missingPaths.Count > 0)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var ownership = Own();
                if (!SourceEnabled(source)) return;
                // Commit a burst of deletes together. Recheck after waiting for the gate.
                Execute("SAVEPOINT source_deletions");
                try
                {
                    foreach (var relative in missingPaths)
                    {
                        token.ThrowIfCancellationRequested();
                        var path = Path.Combine(source.Directory, relative);
                        if (!File.Exists(path) && !Directory.Exists(path))
                            MarkSourcePathUnavailable(source.Id, relative.Replace(Path.DirectorySeparatorChar, '/'));
                    }
                    Execute("RELEASE source_deletions");
                }
                catch { Execute("ROLLBACK TO source_deletions"); Execute("RELEASE source_deletions"); throw; }
            }
            finally { gate.Release(); }
        }
        if (!watch.Pending.IsEmpty) sourceWake.Writer.TryWrite(true);

        void Retry(string relative, byte attempts)
        {
            if (watch.Retries.Count < 1024 || watch.Retries.ContainsKey(relative))
                watch.Retries[relative] = (attempts, Environment.TickCount64 + 2000);
            else Interlocked.Exchange(ref watch.Rescan, 1);
        }
        async Task TryLinkAsync(string path, byte attempts = 0)
        {
            var relative = Path.GetRelativePath(source.Directory, path);
            if (!CaptureLibrarySourceLimits.ValidRelativePath(relative)) return;
            try
            {
                if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddSeconds(-2)) { Retry(relative, attempts); return; }
                if (!File.Exists(path))
                {
                    watch.Pending.TryAdd(relative, 0);
                    return;
                }
                var item = await LinkFileAsync(source.Id, relative, source.Owner, token, trustedScan: true).ConfigureAwait(false);
                watch.Unsupported.TryRemove(relative, out _);
                var contextFile = path + ContextSuffix; PlainPath(contextFile);
                if (File.Exists(contextFile))
                {
                    using var contextLease = CapturePinnedFile.Open(contextFile);
                    if (contextLease.Stream.Length is <= 0 or > 8192) return;
                    var bytes = new byte[(int)contextLease.Stream.Length];
                    await contextLease.Stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    var context = JsonSerializer.Deserialize<CaptureSaveContext>(bytes, BrokerJson.StrictOptions);
                    if (context?.IsWellFormed() == true)
                    {
                        var attached = await AttachContextAsync(item.Id, source.Owner, SourceContext(source.Id, context), token).ConfigureAwait(false);
                        if (attached.Association.CaptureId != item.Id) throw Error("capture_library_context_conflict");
                    }
                }
            }
            catch (IOException)
            {
                if (attempts < 5) Retry(relative, (byte)(attempts + 1));
                else if (watch.Unsupported.Count < 1024) watch.Unsupported.TryAdd(relative, 0);
            }
            catch (Exception error) when (error is BrokerException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or JsonException)
            { if (error is not JsonException and not BrokerException { Code: "capture_library_link_removed" } && watch.Unsupported.Count < 1024) watch.Unsupported.TryAdd(relative, 0); }
        }
    }
}
