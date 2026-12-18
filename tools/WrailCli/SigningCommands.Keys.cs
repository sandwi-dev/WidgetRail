using System.Security.Cryptography;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WrailCli;

internal static partial class SigningCommands
{
    internal static byte[] ReadBounded(string path, int maximum)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length < 1 || file.Length > maximum)
            throw new CliUsageException($"Invalid signing file size for {Path.GetFileName(path)}.");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static string Required(CommandArguments options, string name) =>
        options.Option(name) is { Length: > 0 } value ? value : throw new CliUsageException($"Supply {name}.");

    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(true);
    }

    private static async Task PublishFolderAsync(string destination, Func<string, Task> populate)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (File.Exists(path) || Directory.Exists(path))
            throw new CliUsageException("Choose a new output directory. Existing results will not be overwritten.");
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new CliUsageException("Use a local output directory without redirected ancestors.");
        var staging = Path.Combine(parent.FullName, ".wrail-sign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            await populate(staging).ConfigureAwait(false);
            Directory.Move(staging, path);
        }
        catch
        {
            await DevSession.DeleteTreeWithRetriesAsync(staging).ConfigureAwait(false);
            throw;
        }
    }

    private static byte[] ReadPublicKey(string path)
    {
        var text = System.Text.Encoding.ASCII.GetString(ReadBounded(path, 2048));
        if (!text.Trim().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            text.Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new CliUsageException("Use a public P-256 SubjectPublicKeyInfo PEM file only.");
        try
        {
            using var release = ECDsa.Create();
            release.ImportFromPem(text);
            return WidgetPackageSignature.PublicKey(release);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        { throw new CliUsageException("Invalid release public key."); }
    }

    internal static async Task<int> KeyAsync(string[] args, TextWriter output, CancellationToken token)
    {
        if (args.Length == 0) throw new CliUsageException("Choose a key operation. See wrail help.");
        string command = args[0];
        if (command == "generate") return await GenerateAsync(args, output);
        string[] names = command switch
        {
            "export" => ["--name", "--output"],
            "restore" => ["--name", "--file", "--fingerprint"],
            "authorize" => ["--root", "--public", "--ids", "--output"],
            "rotate" or "recover" => ["--root", "--public", "--previous", "--output"],
            "extract" => ["--file", "--output"],
            _ => throw new CliUsageException("Unknown key operation. See wrail help."),
        };
        var options = new CommandArguments(args[1..], names);
        if (options.Positionals.Count != 0) throw new CliUsageException("Unexpected key argument.");
        foreach (var required in names) Required(options, required);
        token.ThrowIfCancellationRequested();
        if (command == "restore")
        {
            var target = KeyFile(Required(options, "--name"));
            var encrypted = ReadBounded(Required(options, "--file"), 4096);
            using var key = Unlock(encrypted);
            if (!string.Equals(WidgetPackageSignature.Fingerprint(key), Required(options, "--fingerprint"), StringComparison.OrdinalIgnoreCase))
                throw new CliOperationException("Backup fingerprint mismatch. No key was restored.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            WriteNew(target, encrypted);
            await output.WriteLineAsync("Verified and restored encrypted key under the chosen name.");
            return 0;
        }
        var destination = Required(options, "--output");
        if (command == "export")
        {
            using var key = Open(Required(options, "--name"));
            WriteNew(destination, System.Text.Encoding.ASCII.GetBytes(key.ExportSubjectPublicKeyInfoPem()));
            await output.WriteLineAsync($"Public key fingerprint: {WidgetPackageSignature.Fingerprint(key)}");
            return 0;
        }
        if (command == "extract")
        {
            var inspection = await new WidgetRail.WidgetCatalog.WidgetCatalog(Path.GetTempPath()).CreateInstaller()
                .ValidateAsync(Required(options, "--file"), token);
            if (inspection.Manifest.SigningDelegation is not { } encoded)
                throw new CliOperationException("This package does not carry a release delegation.");
            await PublishFolderAsync(destination, directory =>
            {
                WriteNew(Path.Combine(directory, inspection.Id + ".wrgrant"), Convert.FromBase64String(encoded));
                return Task.CompletedTask;
            });
            await output.WriteLineAsync($"Extracted public authorization for {inspection.Id} generation {inspection.SigningGeneration}.");
            return 0;
        }

        var previous = options.Option("--previous");
        var ids = previous == null ? Required(options, "--ids").Split(',') :
            Directory.EnumerateFiles(previous, "*.wrgrant").Take(257)
                .Select(path => Path.GetFileNameWithoutExtension(path)).Order(StringComparer.Ordinal).ToArray();
        if (ids.Length is 0 or > 256 || ids.Any(id => !WidgetManifestValidator.IsValidPackageIdentity(id)) ||
            ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length)
            throw new CliUsageException("Use 1–256 distinct package IDs or a directory of current authorizations.");
        var publicKey = ReadPublicKey(Required(options, "--public"));
        await output.WriteLineAsync($"Release key: {Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant()}");
        await output.WriteLineAsync($"{command} for {string.Join(", ", ids)}");
        if (command == "recover")
            await output.WriteLineAsync("Installing the recovered release will block rollback to all earlier signing generations.");
        using var root = Open(Required(options, "--root"));
        await PublishFolderAsync(destination, directory =>
        {
            foreach (var id in ids)
            {
                token.ThrowIfCancellationRequested();
                var file = id + ".wrgrant";
                var prior = previous == null ? null : SigningDelegation.Verify(id,
                    ReadBounded(Path.Combine(previous, file), SigningDelegation.Size));
                var cert = SigningDelegation.Issue(id, root, publicKey, prior, command == "recover");
                var verified = SigningDelegation.Verify(id, cert);
                WriteNew(Path.Combine(directory, file), cert);
                output.WriteLine($"{id} generation {verified.Generation}, rollback floor {verified.Floor}");
            }
            return Task.CompletedTask;
        });
        await output.WriteLineAsync($"Owner fingerprint: {WidgetPackageSignature.Fingerprint(root)}");
        return 0;
    }
}
