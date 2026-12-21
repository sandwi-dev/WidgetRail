using System.Security.Cryptography;
using WidgetRail.RemoteMediaTransport;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.MusicLibrary;

// Private, evictable playback files. Never index these as user-owned tracks.
// The two-part key binds the delivery account and the precise provider item.
// Only a completed, verified response can receive a playable filename.
internal sealed class OfflineAudio(string directory) : IDisposable
{
    internal const int MaximumFile = 96 * 1024 * 1024;
    private static readonly PublicMediaClient Client = new(new()
        { MaximumRedirects=0, MaximumConcurrentRequests=2, OverallTimeout=TimeSpan.FromSeconds(45) });
    private const string Package = "widgetrail.samples.music-library";
    private readonly string? profile = WidgetRail.Shared.AudioPeakFiles.OwnerProfile(directory, Package);
    private readonly string folder = Path.Combine(directory,"audio-cache");
    private readonly object sync = new();
    private sealed record Entry(string Path,long Size,long Used,string Hash);
    private readonly Dictionary<string,Entry> entries = [];
    // The worker owns this directory. Hold a bounded number of verified
    // Windows files open read-only, denying writes and replacement until
    // eviction. Never trust length or timestamps alone to skip integrity checks.
    private readonly Dictionary<string,FileStream> verified = [];
    private const int VerifiedLimit = 16;
    // A decoder can keep a song open after Clear. Retire it immediately,
    // but charge its bytes to the quota until Windows accepts deletion.
    private readonly Dictionary<string,long> retiring = new(StringComparer.Ordinal);
    internal bool CleanupPending { get { lock(sync) return retiring.Count != 0; } }
    private int generation;
    private long limit,bytes;
    internal long Bytes { get { lock(sync) return bytes; } }
    internal int Generation { get { lock(sync) return generation; } }
    internal static string Scope(MusicAddon provider,string? account) =>
        provider.Key == "torbox" ? Library.Id(provider.Key, account ?? "") : ProviderScope(provider.Key);
    private static string ProviderScope(string key) => Library.Id(key, "");
    // The Windows media decoder can reject paths at MAX_PATH even when
    // .NET can read the file. Keep a short eviction prefix, but include
    // the entire provider/account scope in the playback lookup key.
    internal static string Key(string scope,string id,string revision) => scope[..16]+"-"+Library.Id(scope,id,revision);
    internal long VerifiedLength(string key)
    {
        lock (sync) return verified.ContainsKey(key) && entries.TryGetValue(key, out var entry) ? entry.Size : 0;
    }
    internal bool Contains(string key) { lock(sync) return entries.ContainsKey(key); }
    private static bool Storage(Exception e) => e is IOException or UnauthorizedAccessException;
    private static bool Hex(string s,int count) => s.Length==count && s.AsSpan().IndexOfAnyExcept("0123456789ABCDEF")<0;
    private static bool Valid(string key) => key.Length==49 && key[16]=='-' && Hex(key[..16],16) && Hex(key[17..],32);
    private static string? Extension(ReadOnlySpan<byte> header) => PublicMediaFormat.Identify(header) switch
    {
        "audio/mpeg"=>".mp3", "audio/flac"=>".flac", "audio/wav"=>".wav",
        "audio/aac"=>".aac", "video/mp4"=>".m4a", "audio/ogg"=>".ogg", _=>null
    };
    private static bool Delete(string path)
    {
        try { File.Delete(path); return true; }
        catch(Exception e) when(Storage(e)) { return false; }
    }

    private void Retire(string path, long size, bool marked = false)
    {
        WidgetRail.Shared.AudioPeakFiles.Forget(profile, Package, path);
        if (Delete(path))
        {
            if (marked) Delete(path + ".remove");
            return;
        }
        if (!retiring.TryAdd(path,size)) return;
        bytes+=size;
        if (marked) return;
        // Empty marker beside a validated cache filename. Never read a path
        // from disk or follow a link to decide which file to remove.
        try
        {
            using var marker = File.Open(path + ".remove", FileMode.CreateNew, FileAccess.Write);
            WidgetRail.Shared.AudioPeakFiles.Forget(profile, Package, path);
        }
        catch(Exception e) when(Storage(e)) { }
    }

    private void RetryCleanup()
    {
        if (retiring.Count==0) return;
        foreach(var (path,size) in retiring.ToArray())
        {
            if (!Delete(path)) continue;
            WidgetRail.Shared.AudioPeakFiles.Forget(profile, Package, path);
            Delete(path + ".remove");
            retiring.Remove(path);
            bytes-=size;
        }
    }

    // Only remove audio whose add-on installation is known to have gone.
    // Unknown prefixes can belong to a temporarily unavailable TorBox account.
    internal void Open(int mib, IEnumerable<string>? removedAddons = null)
    {
        lock(sync)
        {
            limit=LimitBytes(mib);
            if (!Directory.Exists(folder)) return;
            try
            {
                var removed = removedAddons?.Distinct(StringComparer.Ordinal)
                    .Select(id => ProviderScope(id)[..16]).ToHashSet(StringComparer.Ordinal);
                foreach(var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint)!=0) continue;
                    if (file.Extension==".part" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"N",out _))
                    { Delete(file.FullName); continue; }
                    if (file.Name.Split('.') is not [var key,var digest,var type] || !Valid(key) ||
                        !Hex(digest,64) || type is not ("mp3" or "flac" or "wav" or "aac" or "m4a" or "ogg")) continue;
                    bool marked = File.Exists(file.FullName + ".remove");
                    if (marked || removed is { Count: > 0 } && removed.Contains(key[..16]))
                    { Retire(file.FullName,file.Length,marked); continue; }
                    if (file.Length is <=0 or >MaximumFile || !entries.TryAdd(key,new(file.FullName,file.Length,
                        file.LastWriteTimeUtc.Ticks,digest))) { Delete(file.FullName); continue; }
                    bytes+=file.Length;
                }
                Trim(0);
            }
            catch(Exception e) when(Storage(e)) { }
        }
    }

    private void Remove(string key)
    {
        if (verified.Remove(key,out var handle)) handle.Dispose();
        if (entries.Remove(key,out var entry)) { bytes-=entry.Size; Retire(entry.Path,entry.Size); }
    }

    internal static long LimitBytes(int mib) => mib * 1048576L;
    internal static bool HasSaveSpace(long available) => available >= LimitBytes(256) + MaximumFile;

    private void Trim(long incoming)
    {
        if (bytes+incoming<=limit) return;
        foreach(var row in entries.OrderBy(e=>e.Value.Used).ToArray())
        {
            if (bytes+incoming<=limit) break;
            Remove(row.Key);
        }
    }

    internal void Configure(int mib,bool clear=false,string? removeScope=null)
    {
        lock(sync)
        {
            var next = LimitBytes(mib);
            // Increasing a ceiling does not revoke any pending writes or prepared tracks.
            if (next > limit && !clear && removeScope == null)
            {
                limit = next;
                return;
            }
            generation++;
            RetryCleanup();
            limit = next;
            if (clear || removeScope!=null)
                foreach (var key in entries.Keys.Where(k=>clear || k.StartsWith(removeScope![..16]+"-",StringComparison.Ordinal)).ToArray())
                    Remove(key);
            Trim(0);
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            generation++;
            foreach (var handle in verified.Values) handle.Dispose();
            verified.Clear();
            RetryCleanup();
            retiring.Clear();
            entries.Clear();
            limit=bytes=0;
        }
    }

    internal void Invalidate(string key) { lock(sync) Remove(key); }

    internal MediaPlayerSource? VerifiedSource(string key)
    {
        lock (sync)
        {
            if (!verified.ContainsKey(key) || !entries.TryGetValue(key,out var entry)) return null;
            entries[key]=entry with { Used=DateTime.UtcNow.Ticks };
            return MediaPlayerSource.LocalFile(entry.Path);
        }
    }

    internal async Task<MediaPlayerSource?> ReadAsync(string key,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Entry? entry;
        if (VerifiedSource(key) is { } known) return known;
        lock(sync) if (!entries.TryGetValue(key,out entry)) return null;
        FileStream? input=null;
        try
        {
            if ((File.GetAttributes(entry.Path)&FileAttributes.ReparsePoint)==0)
            {
                input=new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.Read,
                    65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
                var header=new byte[64];
                if (input.Length==entry.Size && input.Length>=header.Length)
                {
                    await input.ReadExactlyAsync(header,token).ConfigureAwait(false);
                    input.Position=0;
                    if (Extension(header)==Path.GetExtension(entry.Path) &&
                        Convert.ToHexString(await SHA256.HashDataAsync(input,token).ConfigureAwait(false))==entry.Hash)
                    {
                        lock(sync)
                        {
                            token.ThrowIfCancellationRequested();
                            if (entries.GetValueOrDefault(key)?.Path!=entry.Path) return null;
                            if (OperatingSystem.IsWindows() && !verified.ContainsKey(key))
                            {
                                if (verified.Count>=VerifiedLimit)
                                {
                                    var oldest=verified.Keys.MinBy(k=>entries[k].Used)!;
                                    verified[oldest].Dispose();
                                    verified.Remove(oldest);
                                }
                                verified.Add(key,input);
                                input=null;
                            }
                            entries[key]=entry with { Used=DateTime.UtcNow.Ticks };
                            return MediaPlayerSource.LocalFile(entry.Path);
                        }
                    }
                }
            }
        }
        catch(Exception e) when(Storage(e)) { }
        finally { input?.Dispose(); }
        lock(sync) if (entries.GetValueOrDefault(key)==entry) Remove(key);
        return null;
    }

    internal delegate Task Transfer(Uri uri,Stream output,Action<long,long?> progress,CancellationToken cancellation);
    internal Transfer Download { get; set; } = (uri,output,progress,ct)=>
        Client.CopyForOfflineAsync(uri,PublicMediaPolicy.SameOrigin(uri),output,MaximumFile,progress,ct);

    internal async Task<MediaPlayerSource?> StoreAsync(string key,Uri source,int epoch,
        Action<long,long?> progress,CancellationToken token)
    {
        lock(sync) if (epoch!=generation || limit==0 || !Valid(key)) return null;
        if (Path.Combine(folder,key).Length+1+64+".flac".Length >= 260) return null;
        string temporary=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
        try
        {
            if (!HasSaveSpace(new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace)) return null;
            Directory.CreateDirectory(folder);
            string hash,ext;
            long length;
            await using (var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true))
            {
                await Download(source,output,progress,token).ConfigureAwait(false);
                length=output.Length;
                if (length is <64 or >MaximumFile) return null;
                output.Position=0;
                byte[] header=new byte[64];
                await output.ReadExactlyAsync(header,token).ConfigureAwait(false);
                if (Extension(header) is not { } extension) return null;
                ext=extension;
                output.Position=0;
                hash=Convert.ToHexString(await SHA256.HashDataAsync(output,token).ConfigureAwait(false));
            }
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                if (generation!=epoch || length>limit || entries.ContainsKey(key)) return null;
                var target=Path.Combine(folder,key+"."+hash+ext);
                RetryCleanup();
                if (retiring.ContainsKey(target) || retiring.Values.Sum()+length>limit) return null;
                File.Move(temporary,target,true);
                Trim(length);
                if (bytes+length>limit)
                {
                    Retire(target,length);
                    return null;
                }
                entries.Add(key,new(target,length,DateTime.UtcNow.Ticks,hash));
                bytes+=length;
                return MediaPlayerSource.LocalFile(target);
            }
        }
        catch(Exception e) when(Storage(e) || e is PublicMediaException { Failure:PublicMediaFailure.ResponseRejected or PublicMediaFailure.TooLarge })
        { return null; }
        finally { Delete(temporary); }
    }
}
