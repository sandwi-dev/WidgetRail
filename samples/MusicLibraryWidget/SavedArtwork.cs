using System.Security.Cryptography;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

// Only this widget owns the encoded files. Decode and pixel lifetime remain with the host.
// The handle includes the installation scope and a digest, never a provider URI.
internal sealed class SavedArtwork(string directory)
{
    private readonly string folder = Path.Combine(directory, "covers");
    private readonly object sync = new();
    private readonly Dictionary<string, Entry> files = new(StringComparer.Ordinal);
    private sealed record Entry(long Size, long Access);
    private long bytes;
    private long limit;
    private const int MaxCoverBytes = 1048576;
    private long TrimTarget => limit - limit / 20;
    // Trimming can undershoot the target by at most one image. In that band a
    // bulk refill of known covers would chase its own evictions. New artwork
    // and actual display demand still use the full budget and ordinary LRU.
    internal bool HasBackfillRoom
    {
        get { lock (sync) return bytes <= TrimTarget - MaxCoverBytes && files.Count < Library.Capacity; }
    }
    private int generation;
    private string? mostRecent;
    internal long Bytes { get { lock (sync) return bytes; } }
    internal int Generation { get { lock (sync) return generation; } }
    internal bool Contains(string id) { lock (sync) return files.ContainsKey(id); }
    internal static bool Valid(string? key) => key is { Length: 97 } && key[32] == '-' &&
        key.AsSpan(0,32).IndexOfAnyExcept("0123456789ABCDEF") < 0 &&
        key.AsSpan(33).IndexOfAnyExcept("0123456789ABCDEF") < 0;
    private string FilePath(string key) => Path.Combine(folder, key + ".art");
    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException;
    internal void Open(int mib, HashSet<string>? installed = null)
    {
        lock (sync)
        {
            limit = mib * 1048576L;
            try
            {
                if (!Directory.Exists(folder)) return;
                var abandonedBefore=DateTime.UtcNow.AddDays(-1);
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint)!=0) continue;
                    var id = Path.GetFileNameWithoutExtension(file.Name);
                    if (file.Extension==".tmp" && Guid.TryParseExact(id,"N",out _) &&
                        file.LastWriteTimeUtc < abandonedBefore)
                    {
                        try { file.Delete(); } catch(Exception e) when(StorageError(e)) { }
                        continue;
                    }
                    if (file.Extension!=".art" || !Valid(id)) continue;
                    if (installed != null && !installed.Contains(id[..32]))
                    {
                        try { file.Delete(); } catch (Exception e) when (StorageError(e)) { }
                        continue;
                    }
                    long access=Math.Max(file.LastAccessTimeUtc.Ticks,file.LastWriteTimeUtc.Ticks);
                    if (files.TryAdd(id,new(file.Length,access))) bytes+=file.Length;
                }
                Trim();
            }
            catch (Exception e) when (StorageError(e)) { }
        }
    }

    internal void Configure(int mib, bool clear = false, string? removeScope = null)
    {
        lock (sync)
        {
            generation++;
            limit = mib * 1048576L;
            if (clear || removeScope != null)
                foreach (var id in files.Keys.Where(id => clear || id.StartsWith(removeScope?.ToUpperInvariant() + "-", StringComparison.Ordinal)).ToArray())
                    Remove(id);
            Trim();
        }
    }

    private void Trim()
    {
        if (bytes <= limit && files.Count <= Library.Capacity) return;
        // Evict a small batch rather than repeatedly sorting a full cache.
        var target = TrimTarget;
        foreach (var pair in files.OrderBy(p => p.Value.Access).ToArray())
        {
            if (bytes <= target && files.Count <= Library.Capacity) break;
            Remove(pair.Key);
        }
    }

    private void Remove(string id)
    {
        if (!files.TryGetValue(id, out var file)) return;
        try { File.Delete(FilePath(id)); }
        catch (Exception e) when (StorageError(e)) { return; }
        files.Remove(id);
        bytes -= file.Size;
    }

    private static WidgetArtworkContentType? Identify(ReadOnlySpan<byte> bytes) =>
        bytes.Length is >= 20 and <= MaxCoverBytes ? AudioArtwork.Identify(bytes) : null;

    internal static WidgetEncodedArtwork? Decode(ReadOnlyMemory<byte> image) =>
        Identify(image.Span) is { } type ? new(type, image) : null;

    internal async Task<string?> PutAsync(string source, WidgetEncodedArtwork artwork, int epoch, CancellationToken token)
    {
        if (!Guid.TryParseExact(source, "N", out _) || Identify(artwork.Bytes.Span) != artwork.ContentType) return null;
        var key = source.ToUpperInvariant() + "-" + Convert.ToHexString(SHA256.HashData(artwork.Bytes.Span));
        bool indexed;
        lock (sync)
        {
            if (epoch != generation || artwork.Bytes.Length > limit) return null;
            indexed = files.ContainsKey(key);
        }
        // A refresh can rediscover the same cover before it is ever displayed.
        // Verify just this hit outside the lock. ReadAsync evicts a damaged copy.
        if (indexed)
        {
            var intact = await ReadAsync(key, token).ConfigureAwait(false) != null;
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                if (epoch != generation) return null;
                if (files.ContainsKey(key)) return intact ? key : null;
            }
        }
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(temp, artwork.Bytes, token).ConfigureAwait(false);
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                if (epoch != generation) return null;
                if (files.ContainsKey(key)) return key;
                File.Move(temp, FilePath(key), true);
                files.Add(key,new(artwork.Bytes.Length,DateTime.UtcNow.Ticks));
                mostRecent=key;
                bytes += artwork.Bytes.Length;
                Trim();
                return files.ContainsKey(key) ? key : null;
            }
        }
        catch (Exception e) when (StorageError(e)) { return null; }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (StorageError(e)) { }
        }
    }

    internal async Task<WidgetEncodedArtwork?> ReadAsync(string key, CancellationToken token)
    {
        Entry? before;
        lock (sync) if (!files.TryGetValue(key, out before)) return null;
        try
        {
            await using var input = new FileStream(FilePath(key), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length == before.Size && input.Length is >= 20 and <= MaxCoverBytes)
            {
                var data = new byte[(int)input.Length];
                await input.ReadExactlyAsync(data,token).ConfigureAwait(false);
                if (key.EndsWith(Convert.ToHexString(SHA256.HashData(data)),StringComparison.Ordinal) && Decode(data) is { } image)
                {
                    // Windows may defer or disable automatic access timestamps. Preserve
                    // recency explicitly on promotion, without touching the content stamp.
                    bool promote;
                    var now=DateTime.UtcNow;
                    lock (sync)
                    {
                        if (!files.ContainsKey(key)) return null;
                        promote=mostRecent!=key;
                        mostRecent=key;
                        files[key] = before with { Access = now.Ticks };
                    }
                    if (promote)
                    {
                        try { File.SetLastAccessTimeUtc(FilePath(key),now); }
                        catch (Exception e) when (StorageError(e)) { }
                    }
                    return image;
                }
            }
        }
        catch (Exception e) when (StorageError(e)) { }
        lock (sync) if (files.GetValueOrDefault(key) == before) Remove(key);
        return null;
    }
}
