using System.Formats.Asn1;
using System.Security.Cryptography;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WrailCli;

internal static partial class SigningCommands
{
    internal static async Task<int> BatchAsync(string[] args, TextWriter output, CancellationToken token)
    {
        var options = new CommandArguments(args, ["--sign", "--delegations", "--output", "--responses"], ["--requests"]);
        var keyName = options.Option("--sign");
        var responses = options.Option("--responses");
        bool requests = options.HasFlag("--requests");
        if (options.Positionals is not [var source] ||
            (keyName != null ? 1 : 0) + (requests ? 1 : 0) + (responses != null ? 1 : 0) != 1)
            throw new CliUsageException("Choose one staging directory and exactly one of --sign, --requests or --responses.");
        var grants = Required(options, "--delegations");
        var destination = Path.GetFullPath(Required(options, "--output"));
        var input = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (destination.StartsWith(input + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            Directory.EnumerateFiles(input).Any())
            throw new CliUsageException("Use a directory of staged widget folders only. Put results outside that directory.");
        var directories = Directory.EnumerateDirectories(input).Take(257).Order(StringComparer.Ordinal).ToArray();
        if (directories.Length is 0 or > 256) throw new CliUsageException("Batch signing expects 1–256 staged widget directories.");
        using var key = keyName == null ? null : Open(keyName);
        await PublishFolderAsync(destination, async staging =>
        {
            var signer = new BatchSigner(staging, grants, key, responses);
            foreach (var directory in directories)
            {
                token.ThrowIfCancellationRequested();
                var result = await WidgetPackagePacker.PackCoreAsync(directory, null, null, signer).ConfigureAwait(false);
                if (result != null)
                    await output.WriteLineAsync($"Verified {result.Inspection.Id} {result.Inspection.Version} generation {result.Inspection.SigningGeneration}");
            }
            token.ThrowIfCancellationRequested();
        });
        await output.WriteLineAsync($"Published {directories.Length} {(requests ? "digest requests" : "verified packages")} to {destination}");
        return 0;
    }
}

// One signer instance is scoped to a single serialized batch. Files are
// captured by the ordinary packer, which validates the final archive again.
internal sealed class BatchSigner(string destination, string grants, ECDsa? key, string? responses)
{
    private readonly HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
    private string? root;
    private string? release;
    internal string Output => destination;

    internal WidgetManifest Authorize(WidgetManifest manifest)
    {
        if (!ids.Add(manifest.Id)) throw new CliUsageException($"Duplicate widget in batch: {manifest.Id}");
        var grant = SigningCommands.ReadBounded(Path.Combine(grants, manifest.Id + ".wrgrant"), SigningDelegation.Size);
        var identity = SigningDelegation.Verify(manifest.Id, grant);
        root ??= identity.Root;
        release ??= identity.Leaf;
        if (root != identity.Root || release != identity.Leaf ||
            key != null && WidgetPackageSignature.Fingerprint(key) != identity.Leaf)
            throw new CliOperationException("This batch requires one authorized release key under one root.");
        if (WidgetPackagePolicy.ReleaseFingerprint is { } required &&
            (manifest.Id == "widgetrail" || manifest.Id.StartsWith("widgetrail.", StringComparison.Ordinal)) &&
            required != identity.Root)
            throw new CliOperationException("The offline root differs from the official public fingerprint.");
        return manifest with { SignatureFormat = WidgetManifest.SignatureV2, SigningDelegation = Convert.ToBase64String(grant) };
    }

    internal byte[]? Sign(WidgetManifest manifest, IEnumerable<(string Path, byte[] Bytes)> files)
    {
        if (key != null) return WidgetPackageSignature.Sign(key, files);
        var spki = SigningDelegation.PublicKey(Convert.FromBase64String(manifest.SigningDelegation!));
        var digest = WidgetPackageSignature.SigningDigest(spki, files);
        if (responses == null)
        {
            File.WriteAllText(Path.Combine(destination, manifest.Id + ".digest"), Convert.ToBase64String(digest));
            return null;
        }
        var text = SigningCommands.ReadBounded(Path.Combine(responses, manifest.Id + ".sig"), 256);
        Span<byte> raw = stackalloc byte[80];
        if (!Convert.TryFromBase64Chars(System.Text.Encoding.ASCII.GetString(text), raw, out int size))
            throw new CliOperationException("Expected a base64 ECDSA signature.");
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(spki, out _);
        byte[] sig;
        if (size == 64 && verifier.VerifyHash(digest, raw[..size], DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            sig = raw[..size].ToArray();
        else if (verifier.VerifyHash(digest, raw[..size], DSASignatureFormat.Rfc3279DerSequence))
        {
            var input = new AsnReader(raw[..size].ToArray(), AsnEncodingRules.DER);
            var sequence = input.ReadSequence();
            sig = new byte[64];
            foreach (int end in new[] { 32, 64 })
            {
                var part = sequence.ReadInteger().ToByteArray(isUnsigned: true, isBigEndian: true);
                part.CopyTo(sig, end - part.Length);
            }
            sequence.ThrowIfNotEmpty();
            input.ThrowIfNotEmpty();
        }
        else throw new CliOperationException($"Signature does not match the staged bytes and authorized key for {manifest.Id}.");
        return [..spki, ..sig];
    }
}
