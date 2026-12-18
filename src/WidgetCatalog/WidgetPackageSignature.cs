using System.IO.Compression;
using System.Security.Cryptography;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetCatalog;

// V1 fixes the key, curve and signature encodings. The signed tree includes
// the exact manifest (including ID, version, execution mode and format).
// Verification proves possession of this key, never permission to use an ID.
internal static class WidgetPackageSignature
{
    internal const string EntryName = ".wrail-signature";
    internal const int PublicKeySize = 91;
    internal const int EnvelopeSize = PublicKeySize + 64;
    // DER SubjectPublicKeyInfo for id-ecPublicKey / prime256v1, uncompressed.
    private static readonly byte[] Header = Convert.FromHexString(
        "3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    // The disconnected signing step returns only a signed package. Never
    // replace local payloads with files supplied by the signing service.
    // The caller must verify this envelope against its own staged build.
    internal static async Task<(byte[] Envelope, WidgetManifest Manifest)> ReadReleaseEnvelopeAsync(string path, WidgetManifest manifest)
    {
        using var stream = File.OpenRead(path);
        var inspection = await new WidgetCatalog(Path.GetTempPath()).CreateInstaller().ValidateAsync(stream)
            .ConfigureAwait(false);
        if (WidgetPackagePolicy.ReleaseFingerprint is not { } key || inspection.SignerFingerprint != key ||
            inspection.Id != manifest.Id || inspection.Manifest.Version != manifest.Version)
            throw new WidgetPackageException("release_signer_mismatch",
                "The signed release widget has a different signer, ID or version.");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var input = archive.GetEntry(EntryName)!.Open();
        return (BoundedFileReader.ReadExact(input, EnvelopeSize, EnvelopeSize), manifest with
        {
            SignatureFormat = inspection.Manifest.SignatureFormat,
            SigningDelegation = inspection.Manifest.SigningDelegation,
        });
    }

    internal static bool IsFingerprint(string? value) => value is { Length: 64 } &&
        value.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    internal static string Fingerprint(ECDsa key) => Fingerprint(PublicKey(key));

    private static string Fingerprint(ReadOnlySpan<byte> spki) =>
        Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();

    internal static bool HasCanonicalHeader(ReadOnlySpan<byte> key) => key.StartsWith(Header);

    internal static byte[] PublicKey(ECDsa key)
    {
        var spki = key.ExportSubjectPublicKeyInfo();
        if (spki.Length != PublicKeySize || !spki.AsSpan().StartsWith(Header))
            throw new WidgetPackageException("invalid_signing_key", "Use an ECDSA P-256 signing key.");
        return spki;
    }

    private static byte[] Statement(ReadOnlySpan<byte> spki, ReadOnlySpan<byte> digest)
    {
        if (digest.Length != 32) throw Invalid();
        return [.."WidgetRail.WidgetPackage.v1\0"u8, ..spki, ..digest];
    }

    internal static byte[] Sign(ECDsa key, IEnumerable<(string Path, byte[] Bytes)> files)
    {
        var spki = PublicKey(key);
        var signature = key.SignHash(SigningDigest(spki, files), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return [..spki, ..signature];
    }

    internal static byte[] SigningDigest(byte[] spki, IEnumerable<(string Path, byte[] Bytes)> files)
    {
        using var hash = InstalledPackageIntegrity.StartDigest();
        foreach (var (path, bytes) in files.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            InstalledPackageIntegrity.AppendFileHeader(hash, path, bytes.Length);
            hash.AppendData(bytes);
        }
        return SHA256.HashData(Statement(spki, hash.GetHashAndReset()));
    }

    internal static string Verify(ReadOnlySpan<byte> envelope, string digest)
    {
        if (envelope.Length != EnvelopeSize || !envelope.StartsWith(Header)) throw Invalid();
        var spki = envelope[..PublicKeySize];
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out var read);
            if (read != spki.Length || !key.VerifyData(Statement(spki, Convert.FromHexString(digest)),
                envelope[PublicKeySize..], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw Invalid();
            return Fingerprint(spki);
        }
        catch (CryptographicException) { throw Invalid(); }
        catch (ArgumentException) { throw Invalid(); }
    }

    private static WidgetPackageException Invalid() => new(
        "invalid_signature", "The widget signature is invalid. Get a fresh copy from the original source.");
}
