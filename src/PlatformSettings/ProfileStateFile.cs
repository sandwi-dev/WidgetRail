namespace WidgetRail.PlatformSettings;

// Small host-owned state files. The caller supplies a compile-time leaf name,
// validates the schema, and keeps the lock across read, reconcile and replace.
internal sealed class ProfileStateFile(string root, string name)
{
    private readonly string path = Path.Combine(root, name + ".json");
    internal string FilePath => path;

    internal async Task<byte[]?> ReadAsync(int maximumBytes, Func<PlatformSettingsException> invalid, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(path)) return null;
        FileSystemGuard.EnsureExistingPathHasNoReparsePoints(root);
        FileSystemGuard.RejectReparsePoint(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        if (stream.Length > maximumBytes) throw invalid();
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }

    internal async Task ReplaceAsync(byte[] bytes, CancellationToken token,
        Action<Action>? publish = null, bool overwrite = true)
    {
        var temporary = Path.Combine(root, $".{name}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            void Commit()
            {
                token.ThrowIfCancellationRequested();
                FileSystemGuard.RejectReparsePoint(path);
                File.Move(temporary, path, overwrite);
            }
            if (publish is null) Commit();
            else publish(Commit);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal async Task<FileStream> LockAsync(CancellationToken token)
    {
        FileSystemGuard.EnsureExistingPathHasNoReparsePoints(root);
        Directory.CreateDirectory(root);
        FileSystemGuard.EnsureExistingPathHasNoReparsePoints(root);
        var lockPath = Path.Combine(root, $".{name}.lock");
        var deadline = Environment.TickCount64 + 10_000;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                FileSystemGuard.RejectReparsePoint(lockPath);
                return new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
            }
            catch (IOException) when (Environment.TickCount64 < deadline) { await Task.Delay(40, token).ConfigureAwait(false); }
        }
    }
}
