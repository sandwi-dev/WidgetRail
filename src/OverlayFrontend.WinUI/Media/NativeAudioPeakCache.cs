using System.Security.Cryptography;
using System.Text;
using WidgetRail.PlatformBroker;
using WidgetRail.Shared;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// Called only after resolution and file pinning, inside the single decoder
// lane. A cache hit never grants access to a recording.
internal sealed class NativeAudioPeakCache(string profile, int capacity = 1024)
{
    private const int Header = 32;
    private const int Size = Header + NativeAudioPeaks.Count;
    private int untilTrim;

    internal byte[]? Resolve(string package, string publisher, CapturePinnedFile file, TimeSpan duration,
        CancellationToken token, Func<CapturePinnedFile,TimeSpan,CancellationToken,byte[]?> decode)
    {
        token.ThrowIfCancellationRequested();
        var path = file.Stream.Name;
        if (string.IsNullOrEmpty(package) || string.IsNullOrEmpty(publisher))
            return decode(file,duration,token);
        if (AudioPeakFiles.Retired(profile,package,path)) return null;
        string target = AudioPeakFiles.Location(profile, package, path);
        // File identity covers replacement and writes. A managed offline path
        // additionally contains its account, rendition and verified content ID.
        var stamp = Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{NativeAudioPeaks.Version}\0{package}\0{publisher}\0{path}\0{duration.Ticks}\0{Convert.ToHexString(CapturePinnedFile.VersionBytes(file.Identity))}"));
        byte[] Digest(ReadOnlySpan<byte> samples)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(stamp);
            hash.AppendData(samples);
            return hash.GetHashAndReset();
        }
        try
        {
            using var cached = File.OpenRead(target);
            if (cached.Length == Size)
            {
                Span<byte> bytes = stackalloc byte[Size];
                cached.ReadExactly(bytes);
                if (bytes[..Header].SequenceEqual(Digest(bytes[Header..])))
                {
                    token.ThrowIfCancellationRequested();
                    return bytes[Header..].ToArray();
                }
            }
        }
        catch (Exception e) when (Storage(e)) { }

        token.ThrowIfCancellationRequested();
        var levels = decode(file,duration,token);
        token.ThrowIfCancellationRequested();
        if (levels == null || levels.Length != NativeAudioPeaks.Count ||
            AudioPeakFiles.Retired(profile,package,path)) return null;
        var folder = AudioPeakFiles.Folder(profile);
        var temp = Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
        try
        {
            Directory.CreateDirectory(folder);
            if (untilTrim <= 0) Trim(folder);
            using (var output = File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(Digest(levels));
                output.Write(levels);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,target,true);
            --untilTrim;
            // A clear can race publication while Windows has the recording
            // locked. The owning cache leaves a retirement marker in that case.
            if (AudioPeakFiles.Retired(profile,package,path))
            {
                AudioPeakFiles.Forget(profile,package,path);
                return null;
            }
        }
        catch (Exception e) when (Storage(e)) { }
        finally { TryRemove(temp); }
        return levels;
    }

    private void Trim(string folder)
    {
        // Amortize scans, leaving room for the next group of writes.
        var batch = Math.Clamp(capacity / 8,1,64);
        var entries = new List<FileInfo>();
        foreach (var item in new DirectoryInfo(folder).EnumerateFiles())
        {
            var name = Path.GetFileNameWithoutExtension(item.Name);
            if (item.Extension == ".peak" && name.Length==64 && name.All(char.IsAsciiHexDigit))
                entries.Add(item);
            else if (item.Extension==".part" && Guid.TryParseExact(name,"N",out _) &&
                item.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)) TryRemove(item.FullName);
        }
        foreach (var victim in entries.OrderBy(f=>f.LastWriteTimeUtc).Take(entries.Count-capacity+batch))
            TryRemove(victim.FullName);
        untilTrim = batch;
    }

    private static bool Storage(Exception e) => e is IOException or UnauthorizedAccessException;
    private static void TryRemove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (Storage(e)) { }
    }
}
