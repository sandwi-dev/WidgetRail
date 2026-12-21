using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record Scan(string Root, IReadOnlyList<MusicFile> Files, int Skipped, bool Partial, int TagsRead = 0);

internal static class LocalMusic
{
    internal static bool Supported(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".flac" or ".mp3" or ".aac" or ".m4a" or ".wav" or ".wma" or ".opus" or ".ogg";

    internal static bool InvalidFile(Exception error) => error is
        IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    internal static bool Allowed(string path)
    {
        if (!MediaPlayerSource.IsLocalPath(path) || !Path.IsPathFullyQualified(path) ||
            new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                return false;
        return true;
    }

    private static string Revision(FileInfo info) =>
        FormattableString.Invariant($"{info.Length}.{info.LastWriteTimeUtc.Ticks}");

    internal static bool Unchanged(MusicFile file) => Unchanged(file, out _);

    internal static bool Unchanged(MusicFile file, out long length)
    {
        length = 0;
        try
        {
            if (file.Path == null || !Allowed(file.Path)) return false;
            var info = new FileInfo(file.Path);
            if (Revision(info) != file.Revision) return false;
            length = info.Length;
            return true;
        }
        catch (Exception e) when (InvalidFile(e)) { return false; }
    }

    internal static async Task<Scan> ScanAsync(string input, CancellationToken token, IReadOnlyList<Recording>? known = null)
    {
        string path = input.Trim().Trim('"');
        if (!MediaPlayerSource.IsLocalPath(path)) throw new ArgumentException("Expected an absolute local path.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Allowed(path)) throw new IOException("Select a local directory or audio file.");
        var root = Directory.Exists(path) ? path : null;
        List<MusicFile> files = [];
        int skipped = 0;
        bool partial = false;
        var byId = known?.SelectMany(s=>s.Files).Where(f=>f.Path!=null && f.Folder==root).ToDictionary(f=>f.Id);
        var header = new byte[AudioTags.MetadataBytes];
        int tagsRead = 0;
        async Task Read(FileInfo info)
        {
            token.ThrowIfCancellationRequested();
            string file = info.FullName;
            if (!Supported(file)) return;
            try
            {
                var revision = Revision(info);
                if (info.Length == 0) { skipped++; return; }
                var id = Library.Id("file", file.ToUpperInvariant(),revision);
                if (byId?.GetValueOrDefault(id) is { } saved && saved.Path == file && saved.Revision == revision)
                {
                    files.Add(saved with { Available = true, Withdrawn = false });
                    return;
                }
                if (!Allowed(file)) { skipped++; return; }
                await using var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete,
                    1,FileOptions.Asynchronous | FileOptions.SequentialScan);
                var bytes = header.AsMemory(0,(int)Math.Min(header.Length,stream.Length));
                await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
                var (tags, _) = AudioTags.Decode(bytes.Span,info.Name,false,stream.Length);
                tagsRead++;
                if (revision != Revision(new(file))) { skipped++; return; }
                if (tags.Album.Length == 0 && root != null)
                    tags = tags with { Album = WidgetPlayerTimeline.Label(info.Directory?.Name) };
                files.Add(new(id, revision, info.Name, tags, file, root));
            }
            catch (Exception error) when (InvalidFile(error)) { skipped++; }
        }

        if (root == null) await Read(new FileInfo(path));
        else
        {
            var pending = new Stack<string>();
            pending.Push(root);
            int visited = 0;
            while (pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!Allowed(folder)) { skipped++; continue; }
                    foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (++visited > 100000 || files.Count >= Library.Capacity) { partial = true; break; }
                        if ((entry.Attributes & (FileAttributes.Offline | FileAttributes.Hidden |
                            FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                        if (entry is DirectoryInfo) pending.Push(entry.FullName);
                        else if (entry is FileInfo info) await Read(info).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when (InvalidFile(error)) { skipped++; }
                if (partial) break;
            }
        }
        return new(path, files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray(), skipped, partial, tagsRead);
    }

    internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 32768, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static async Task<string[]> LyricsAsync(MusicFile file, CancellationToken token)
    {
        // A single chosen file does not grant discovery of sibling files.
        if (file.Folder == null || file.Path == null) return [];
        var sidecar = Path.ChangeExtension(file.Path, ".lrc");
        try
        {
            if (!File.Exists(sidecar) || !Allowed(sidecar) || new FileInfo(sidecar).Length > 128 * 1024) return [];
            await using var stream = Open(sidecar);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (lines.Count < 500 && await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                line = WidgetPlayerTimeline.Label(line);
                if (line.Length > 0) lines.Add(line);
            }
            return lines.ToArray();
        }
        catch (Exception e) when (InvalidFile(e)) { return []; }
    }
}
