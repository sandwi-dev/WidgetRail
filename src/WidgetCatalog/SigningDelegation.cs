using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetCatalog;

// Root is the stable package authority. The release key can be replaced
// without ever using a compromised key to authorize its successor.
internal sealed record SigningIdentity(string Root, string Leaf, int Generation, int Floor)
{
    internal bool Valid => WidgetPackageSignature.IsFingerprint(Root) &&
        WidgetPackageSignature.IsFingerprint(Leaf) && Generation >= 0 && Floor >= 0 &&
        Floor <= Generation && (Generation == 0) == (Root == Leaf);
}

internal static class SigningDelegation
{
    private const int PublicSize = WidgetPackageSignature.PublicKeySize;
    private const int GenerationOffset = 2 * PublicSize;
    private const int PayloadSize = GenerationOffset + 8;
    internal const int Size = PayloadSize + 64;

    private static WidgetPackageException Invalid() => new("invalid_delegation",
        "The release key authorization is invalid for this widget. Get a fresh copy from the original publisher.");

    private static byte[] Statement(string id, ReadOnlySpan<byte> body)
    {
        if (!WidgetManifestValidator.IsValidPackageIdentity(id)) throw Invalid();
        return [.."WidgetRail.ReleaseKey.v1\0"u8, ..Encoding.UTF8.GetBytes(id), 0, ..body];
    }

    internal static byte[] Issue(string id, ECDsa root, ReadOnlySpan<byte> releasePublic,
        SigningIdentity? previous, bool recover)
    {
        var rootPublic = WidgetPackageSignature.PublicKey(root);
        using var release = Import(releasePublic);
        if (rootPublic.AsSpan().SequenceEqual(releasePublic) ||
            previous != null && (previous.Root != WidgetPackageSignature.Fingerprint(root) ||
                previous.Leaf == WidgetPackageSignature.Fingerprint(release) ||
                !previous.Valid || previous.Generation == int.MaxValue)) throw Invalid();
        int generation = (previous?.Generation ?? 0) + 1;
        int floor = recover ? generation : previous?.Floor ?? 0;
        var body = new byte[PayloadSize];
        rootPublic.CopyTo(body, 0);
        releasePublic.CopyTo(body.AsSpan(PublicSize));
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(GenerationOffset), generation);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(GenerationOffset + 4), floor);
        return [..body, ..root.SignData(Statement(id, body), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)];
    }

    private static ECDsa Import(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != PublicSize || !WidgetPackageSignature.HasCanonicalHeader(publicKey))
            throw Invalid();
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(publicKey, out int read);
            if (read != PublicSize) throw Invalid();
            return key;
        }
        catch (Exception ex)
        {
            key.Dispose();
            if (ex is CryptographicException or ArgumentException) throw Invalid();
            throw;
        }
    }

    internal static SigningIdentity Verify(string id, ReadOnlySpan<byte> certificate)
    {
        if (certificate.Length != Size) throw Invalid();
        using var root = Import(certificate[..PublicSize]);
        using var leaf = Import(certificate.Slice(PublicSize, PublicSize));
        var identity = new SigningIdentity(WidgetPackageSignature.Fingerprint(root),
            WidgetPackageSignature.Fingerprint(leaf),
            BinaryPrimitives.ReadInt32BigEndian(certificate[GenerationOffset..]),
            BinaryPrimitives.ReadInt32BigEndian(certificate[(GenerationOffset + 4)..]));
        if (!identity.Valid || identity.Generation == 0 ||
            !root.VerifyData(Statement(id, certificate[..PayloadSize]), certificate[PayloadSize..],
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw Invalid();
        return identity;
    }

    internal static SigningIdentity Resolve(WidgetManifest manifest, string leaf)
    {
        if (manifest.SignatureFormat == WidgetManifest.SignatureV1 && manifest.SigningDelegation == null)
            return new(leaf, leaf, 0, 0);
        if (manifest.SignatureFormat != WidgetManifest.SignatureV2 || manifest.SigningDelegation is not { Length: 340 } encoded)
            throw Invalid();
        Span<byte> cert = stackalloc byte[Size];
        if (!Convert.TryFromBase64String(encoded, cert, out int size) || size != Size ||
            Convert.ToBase64String(cert) != encoded) throw Invalid();
        var identity = Verify(manifest.Id, cert);
        return identity.Leaf == leaf ? identity : throw Invalid();
    }

    internal static byte[] PublicKey(ReadOnlySpan<byte> verifiedCertificate) =>
        verifiedCertificate.Slice(PublicSize, PublicSize).ToArray();
}
