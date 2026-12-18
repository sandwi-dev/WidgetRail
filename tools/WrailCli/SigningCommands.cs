using System.Security.Cryptography;
using WidgetRail.WidgetCatalog;

namespace WidgetRail.WrailCli;

internal static partial class SigningCommands
{
    private static string KeyFile(string name)
    {
        if (name.Length is < 1 or > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new CliUsageException("Use a signing key name with 1–64 letters, digits, dashes or underscores.");
        var root = Environment.GetEnvironmentVariable("WRAIL_SIGNING_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetRail", "author-keys");
        if (!Path.IsPathFullyQualified(root)) throw new CliUsageException("The signing directory must be an absolute path.");
        return Path.GetFullPath(Path.Combine(root, "key-" + name + ".wrkey"));
    }

    // Accept a single line from a secret pipe or read without echo. Passwords
    // never appear in the process arguments or the published package.
    private static int ReadPassword(Span<char> buffer, string prompt)
    {
        int count = 0;
        bool pipe = Console.IsInputRedirected;
        if (!pipe) Console.Error.Write(prompt);
        while (true)
        {
            if (pipe)
            {
                int value = Console.In.Read();
                if (value is -1 or '\n' or '\r') break;
                if (count == buffer.Length) throw new CliUsageException("Signing passphrase is too long.");
                buffer[count++] = (char)value;
            }
            else
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) { Console.Error.WriteLine(); break; }
                if (key.Key == ConsoleKey.Escape) throw new CliUsageException("Signing cancelled.");
                if (key.Key == ConsoleKey.Backspace) { if (count > 0) buffer[--count] = default; continue; }
                if (char.IsControl(key.KeyChar)) continue;
                if (count == buffer.Length) throw new CliUsageException("Signing passphrase is too long.");
                buffer[count++] = key.KeyChar;
            }
        }
        if (count < 12) throw new CliUsageException("Use a signing passphrase of at least 12 characters.");
        return count;
    }

    public static Task<int> GenerateAsync(string[] args, TextWriter output)
    {
        var parsed = new CommandArguments(args, "--name");
        if (parsed.Positionals is not ["generate"] || parsed.Option("--name") is not { } name)
            throw new CliUsageException("Usage: wrail key generate --name <name>");
        var path = KeyFile(name);
        if (File.Exists(path)) throw new CliUsageException("That key already exists. Choose a different name.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Span<char> password = stackalloc char[512];
        Span<char> confirm = stackalloc char[512];
        try
        {
            var secret = password[..ReadPassword(password, "New signing passphrase: ")];
            if (!Console.IsInputRedirected && !secret.SequenceEqual(confirm[..ReadPassword(confirm, "Confirm passphrase: ")]))
                throw new CliUsageException("Passphrases differ.");
            var encrypted = key.ExportEncryptedPkcs8PrivateKey(secret,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(encrypted);
            file.Flush(true);
        }
        finally { password.Clear(); confirm.Clear(); }
        output.WriteLine($"Encrypted signing key saved to {path}. Keep an offline backup.");
        output.WriteLine($"SHA-256 public key fingerprint: {WidgetPackageSignature.Fingerprint(key)}");
        return Task.FromResult(0);
    }

    internal static ECDsa Open(string name)
    {
        return Unlock(ReadBounded(KeyFile(name), 4096));
    }

    private static ECDsa Unlock(byte[] encrypted)
    {
        Span<char> password = stackalloc char[512];
        var key = ECDsa.Create();
        try
        {
            key.ImportEncryptedPkcs8PrivateKey(password[..ReadPassword(password, "Signing passphrase: ")], encrypted, out int read);
            if (read != encrypted.Length) throw new CryptographicException();
            return key;
        }
        catch (Exception error)
        {
            key.Dispose();
            if (error is CryptographicException or ArgumentException)
                throw new CliOperationException("Cannot unlock the signing key. Check the key file and passphrase.");
            throw;
        }
        finally { password.Clear(); }
    }

    internal static async Task<int> VerifyAsync(string[] args, TextWriter output, CancellationToken token)
    {
        var parsed = new CommandArguments(args, "--fingerprint");
        if (parsed.Positionals is not [var file])
            throw new CliUsageException("Usage: wrail verify <package.wrwidget> [--fingerprint <sha256>]");
        var inspector = new WidgetRail.WidgetCatalog.WidgetCatalog(Path.GetTempPath()).CreateInstaller();
        var inspection = await inspector.ValidateAsync(file, token).ConfigureAwait(false);
        if (inspection.SignerFingerprint is not { } signer)
            throw new CliOperationException("This widget is unsigned.");
        var expected = parsed.Option("--fingerprint");
        if (expected != null && !string.Equals(expected, signer, StringComparison.OrdinalIgnoreCase))
            throw new CliOperationException("Signing key differs from the expected fingerprint.");
        if (inspection.Signing is { Generation: > 0 } signing)
            await output.WriteLineAsync($"Release key {signing.Leaf}, generation {signing.Generation}, earliest permitted generation {signing.Floor}.");
        await output.WriteLineAsync($"Valid signature for {inspection.Id} {inspection.Version}. SHA-256 public key fingerprint: {signer}");
        if (expected == null) await output.WriteLineAsync("Compare this fingerprint with the publisher through an independent source.");
        return 0;
    }
}
