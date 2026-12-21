using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.Samples.Shared;

namespace WidgetRail.Samples.MusicLibrary;

// Only the first page of a declared catalogue is eligible. Nothing from a
// search, personalized seed, stream request or install URI is serialized.
internal sealed record ShelfItem(string Id, string Title, string Artist, string Album,
    long Duration, string? Isrc, bool? Explicit, string? Cover);
internal sealed record ShelfCopy(long Saved, long Until, bool More, ShelfItem[] Items);

[JsonSourceGenerationOptions(RespectNullableAnnotations=true, RespectRequiredConstructorParameters=true)]
[JsonSerializable(typeof(ShelfCopy))]
internal sealed partial class ShelfJson : JsonSerializerContext;

internal sealed class ShelfCache(string directory)
{
    private readonly string folder = Path.Combine(directory,"shelves");
    private const int MaxFile = 256 * 1024;
    private const int MaxEntries = 1024;
    private const long MaxAge = 7 * 86400;
    private readonly object sync = new();
    private readonly Dictionary<string,(long Size,long Used)> files = new();
    private long limit,bytes;
    private int generation;
    internal long Bytes { get { lock(sync) return bytes; } }
    internal int Generation { get { lock(sync) return generation; } }
    internal Func<long> Clock { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // Endpoint and effective settings can change without a new installation.
    // Keep only a fingerprint, with a separate namespace for each installation.
    internal static string Scope(MusicAddon source) => source.Key + "-" + Library.Id(source.Id,source.BaseUrl,
        Library.Id(source.Options.Select(o=>Library.Id(o.Key,o.Value)).ToArray()));
    internal static string PageKey(MusicAddon active,MusicShelf row) =>
        Scope(active) + "-" + Library.Id(row.Id,row.Type) + ".page";
    internal static string CoverKey(MusicAddon active,string url) =>
        Scope(active) + "-" + Library.Id(url) + ".artref";
    private static bool ValidKey(string key) => key.Length is 103 or 105 && key[32]=='-' && key[65]=='-' &&
        (key.EndsWith(".page",StringComparison.Ordinal) || key.EndsWith(".artref",StringComparison.Ordinal)) &&
        Guid.TryParseExact(key.AsSpan(0,32),"N",out _) && Guid.TryParseExact(key.AsSpan(33,32),"N",out _) &&
        Guid.TryParseExact(key.AsSpan(66,32),"N",out _);
    private static bool Storage(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or InvalidDataException;

    internal void Open(int mib,MusicAddon[] sources)
    {
        if (!OperatingSystem.IsWindows()) return;
        lock(sync)
        {
            limit = mib * 1048576L;
            if (!Directory.Exists(folder)) return;
            try
            {
                var allowed = sources.Where(p=>p.Enabled && p.Shelves.Length>0).Select(p=>p.Key).ToHashSet();
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if (file.Extension==".tmp" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"N",out _))
                    { Delete(file.Name); continue; }
                    if (!ValidKey(file.Name)) continue;
                    if (limit==0 || file.Length is <=0 or >MaxFile || !allowed.Contains(file.Name[..32]))
                    { Delete(file.Name); continue; }
                    files[file.Name]=(file.Length,file.LastWriteTimeUtc.Ticks);
                    bytes+=file.Length;
                }
                Trim();
            }
            catch(Exception e) when(Storage(e)) { }
        }
    }

    internal void Configure(int mib,bool clear=false,string? remove=null)
    {
        lock(sync)
        {
            generation++;
            limit=mib*1048576L;
            if(clear || remove!=null)
                foreach (var key in files.Keys.Where(k=>clear || k[..32]==remove).ToArray()) Delete(key);
            Trim();
        }
    }

    private void Trim()
    {
        while (files.Count>MaxEntries || bytes>limit) Delete(files.MinBy(p=>p.Value.Used).Key);
    }

    private void Delete(string key)
    {
        if (files.Remove(key,out var entry)) bytes-=entry.Size;
        try { File.Delete(Path.Combine(folder,key)); }
        catch(Exception e) when(Storage(e)) { }
    }

    private byte[]? Read(string key,int epoch)
    {
        if (!OperatingSystem.IsWindows()) return null;
        (long Size,long Used) entry;
        lock(sync) if(epoch!=generation || !files.TryGetValue(key,out entry)) return null;
        try
        {
            byte[] data;
            using (var file=File.Open(Path.Combine(folder,key),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if (file.Length!=entry.Size || file.Length>MaxFile) throw new InvalidDataException();
                data=new byte[(int)file.Length];
                file.ReadExactly(data);
            }
            var plain=ProtectedData.Unprotect(data,Encoding.ASCII.GetBytes(key),DataProtectionScope.CurrentUser);
            lock(sync)
            {
                if(epoch!=generation || !files.TryGetValue(key,out var current) || current.Size!=entry.Size) return null;
                files[key]=(entry.Size,DateTime.UtcNow.Ticks);
            }
            return plain;
        }
        catch(Exception e) when(Storage(e))
        {
            lock(sync) if(epoch==generation && files.GetValueOrDefault(key)==entry) Delete(key);
            return null;
        }
    }

    private void Write(string key,byte[] data,int epoch,CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !ValidKey(key)) return;
        lock(sync) if (epoch!=generation || limit==0) return;
        var temporary = Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            var encrypted=ProtectedData.Protect(data,Encoding.ASCII.GetBytes(key),DataProtectionScope.CurrentUser);
            if (encrypted.Length>MaxFile) { Forget(key,epoch); return; }
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(temporary,encrypted);
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                if (epoch!=generation) return;
                File.Move(temporary,Path.Combine(folder,key),true);
                if(files.Remove(key,out var prior)) bytes-=prior.Size;
                files.Add(key,(encrypted.Length,DateTime.UtcNow.Ticks));
                bytes+=encrypted.Length;
                Trim();
            }
        }
        catch(Exception e) when(Storage(e)) { }
        finally
        {
            try { File.Delete(temporary); } catch(Exception e) when(Storage(e)) { }
        }
    }

    internal bool Has(string key) { lock(sync) return files.ContainsKey(key); }

    internal void Forget(string key,int epoch)
    {
        lock(sync) if(epoch==generation && files.ContainsKey(key)) Delete(key);
    }

    internal string? Cover(string key,int epoch)
    {
        var bytes=Read(key,epoch);
        if(bytes==null) return null;
        var digest=Encoding.ASCII.GetString(bytes);
        return SavedArtwork.Valid(digest) && key.StartsWith(digest[..32],StringComparison.OrdinalIgnoreCase) ? digest : null;
    }

    internal void RememberCover(string key,string digest,int epoch,CancellationToken token) =>
        Write(key, Encoding.ASCII.GetBytes(digest),epoch,token);

    internal ShelfCopy? Restore(string key,int epoch)
    {
        if(Read(key,epoch) is not { } data) return null;
        try
        {
            var copy=JsonSerializer.Deserialize(data,ShelfJson.Default.ShelfCopy);
            var now=Clock();
            if (copy==null || copy.Saved>now || now-copy.Saved>MaxAge || copy.Until<copy.Saved ||
                copy.Items.Length>100 || copy.Items.Any(i=>i==null || !Portable(i.Id) ||
                i.Cover!=null && (!ValidKey(i.Cover) || i.Cover[..65]!=key[..65]))) throw new InvalidDataException();
            return copy;
        }
        catch(Exception e) when(Storage(e)) { Forget(key,epoch); return null; }
    }

    private static bool Portable(string id) => id.Length is >0 and <=128 && id is not ("." or "..") &&
        id.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal void Save(string key, AddonTrack[] items, bool more, long until, int epoch, CancellationToken token)
    {
        lock(sync) if (epoch!=generation || limit<=0) return;
        var now=Clock();
        if(until<=now || items.Any(i=>i.Direct!=null || !Portable(i.Id))) { Forget(key,epoch); return; }
        var copy=new ShelfCopy(now,until,more,items.Select(i=>new ShelfItem(i.Id,i.Tags.Title,
            i.Tags.Artist,i.Tags.Album,i.Tags.DurationMs,i.Tags.Isrc,i.Explicit,i.ShelfCover)).ToArray());
        Write(key,JsonSerializer.SerializeToUtf8Bytes(copy,ShelfJson.Default.ShelfCopy),epoch,token);
    }
}
