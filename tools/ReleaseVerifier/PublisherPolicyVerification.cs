using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using WidgetRail.WidgetProtocol;

// Check the binaries copied into each role without loading a second
// WidgetProtocol assembly or relying on the build's environment variables.
internal static class PublisherPolicyVerification
{
    internal static void Verify(string expected, IEnumerable<string> directories)
    {
        if (WidgetPackagePolicy.ReleaseFingerprint != expected)
            throw new InvalidOperationException("Publisher policy mismatch in the release verifier.");
        foreach (var directory in directories)
        {
            var path = Path.Combine(directory, "WidgetProtocol.dll");
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            var metadata = image.GetMetadataReader();
            var assembly = metadata.GetAssemblyDefinition();
            if (!metadata.StringComparer.Equals(assembly.Name, "WidgetProtocol") ||
                Fingerprints(metadata, assembly).SingleOrDefault() != expected)
                throw new InvalidOperationException($"Publisher policy mismatch in {path}.");
        }
    }

    private static IEnumerable<string?> Fingerprints(MetadataReader metadata, AssemblyDefinition assembly)
    {
        foreach (var handle in assembly.GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (!metadata.StringComparer.Equals(type.Namespace, "System.Reflection") ||
                !metadata.StringComparer.Equals(type.Name, "AssemblyMetadataAttribute")) continue;
            var value = metadata.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() == 1 && value.ReadSerializedString() == "WidgetRailReleaseKey")
                yield return value.ReadSerializedString();
        }
    }
}
