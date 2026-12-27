using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using WidgetRail.WrailCli;
using WidgetRail.WidgetSdk;

internal static class WidgetSdkReleaseUnitScenarios
{
    public static Task Run()
    {
        var contract = WidgetSdkReleaseContract.Current;
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "eng", "WidgetSdkRelease.props")))
            repository = repository.Parent;
        if (repository is null) throw new InvalidOperationException("Canonical SDK release properties were not found.");
        var properties = XDocument.Load(Path.Combine(repository.FullName, "eng", "WidgetSdkRelease.props"));
        var canonicalVersion = properties.Descendants("WidgetSdkReleaseVersion").Single().Value;
        Equal(canonicalVersion, contract.Version);
        Equal("WidgetRail.WidgetSdk", contract.PackageId);
        Equal(ControllerWidgetScaffolder.SupportedTemplateVersion, contract.TemplateVersion);

        var first = LocalWidgetSdkPackage.Create();
        var second = LocalWidgetSdkPackage.Create();
        Equal(contract.PackageId, first.PackageId);
        True(first.Version.StartsWith(contract.Version + ".local.", StringComparison.Ordinal),
            "Local package version did not retain the canonical pre-release base.");
        Equal(contract.Version.Length + ".local.".Length + 16, first.Version.Length);
        Equal($"{contract.PackageId}.{first.Version}.nupkg", first.FileName);
        True(first.Content.AsSpan().SequenceEqual(second.Content),
            "Repeated local SDK packaging was not byte deterministic.");

        using var archive = new ZipArchive(
            new MemoryStream(first.Content, writable: false), ZipArchiveMode.Read);
        VerifyDependencyClosure(archive);
        var nuspecEntry = archive.GetEntry(contract.PackageId + ".nuspec")
            ?? throw new InvalidOperationException("Local SDK package omitted its nuspec.");
        using var reader = new StreamReader(nuspecEntry.Open(), Encoding.UTF8);
        var nuspec = reader.ReadToEnd();
        Contains($"<id>{contract.PackageId}</id>", nuspec);
        Contains($"<version>{first.Version}</version>", nuspec);
        Contains("<license type=\"expression\">MIT</license>", nuspec);
        Contains("<files include=\"any/any/WidgetRail/EmbeddedMediaAdapterRuntime.js\"", nuspec);
        Contains("buildAction=\"None\"", nuspec);
        Contains("copyToOutput=\"false\"", nuspec);
        Contains("flatten=\"false\"", nuspec);
        True(!nuspec.Contains(Environment.CurrentDirectory, StringComparison.OrdinalIgnoreCase),
            "Local SDK package metadata leaked the checkout path.");

        var adapterRuntime = ReadEntry(archive, LocalWidgetSdkPackage.AdapterRuntimePackagePath);
        True(adapterRuntime.Length > 0,
            "Local SDK package emitted an empty embedded-media adapter runtime.");
        Contains("WidgetRailEmbeddedMediaAdapter", Encoding.UTF8.GetString(adapterRuntime));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in new[]
                 {
                     "lib/net10.0/WidgetSdk.dll",
                     "lib/net10.0/WidgetProtocol.dll",
                     "lib/net10.0/WidgetApplicationRuntime.dll",
                     "lib/net10.0/WidgetBrokerTransport.dll",
                 })
            hash.AppendData(ReadEntry(archive, path));
        hash.AppendData(ReadEntry(archive, LocalWidgetSdkPackage.AnalyzerPath));
        True(!archive.Entries.Any(entry => (entry.FullName.StartsWith("lib/") || entry.FullName.StartsWith("ref/")) &&
            entry.Name.Contains("Analyzers")), "Analyzer cannot be a compile or runtime reference.");
        hash.AppendData(adapterRuntime);
        hash.AppendData(ReadEntry(archive, LocalWidgetSdkPackage.WebSessionRuntimePackagePath));
        hash.AppendData(Encoding.UTF8.GetBytes(
            LocalWidgetSdkPackage.AdapterRuntimeContentFilesContract));
        hash.AppendData(Encoding.UTF8.GetBytes(LocalWidgetSdkPackage.WebSessionRuntimeContentFilesContract));
        hash.AppendData(Encoding.UTF8.GetBytes(LocalWidgetSdkPackage.LicenseExpression));
        hash.AppendData(Encoding.UTF8.GetBytes(LocalWidgetSdkPackage.CompileAssets));
        foreach (var name in new[] { "WidgetSdk", "WidgetProtocol", "WidgetApplicationRuntime" })
            Equal(true, ReadEntry(archive, $"lib/net10.0/{name}.dll").SequenceEqual(
                ReadEntry(archive, $"ref/net10.0/{name}.dll")));
        Equal(true, archive.GetEntry("ref/net10.0/WidgetBrokerTransport.dll") == null);
        var expectedSuffix = Convert.ToHexString(hash.GetHashAndReset())[..16]
            .ToLowerInvariant();
        Equal(contract.LocalPackageVersion(expectedSuffix), first.Version);

        foreach (var assembly in new[] { typeof(Widget).Assembly, typeof(CliApplication).Assembly })
        {
            var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .ToDictionary(item => item.Key, item => item.Value ?? string.Empty, StringComparer.Ordinal);
            Equal(contract.Version, metadata["WidgetSdkReleaseVersion"]);
            Equal(contract.PackageId, metadata["WidgetSdkPackageId"]);
            Equal(contract.TemplateVersion.ToString(), metadata["ControllerWidgetTemplateVersion"]);
        }
        return Task.CompletedTask;
    }

    private static void VerifyDependencyClosure(ZipArchive archive)
    {
        var assemblies = archive.Entries.Where(entry =>
            entry.FullName.StartsWith("lib/net10.0/", StringComparison.Ordinal) &&
            entry.FullName.EndsWith(".dll", StringComparison.Ordinal)).ToArray();
        var supplied = assemblies.Select(entry => Path.GetFileNameWithoutExtension(entry.Name))
            .ToHashSet(StringComparer.Ordinal);
        var framework = Directory.EnumerateFiles(
                Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll")
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            using var stream = new MemoryStream(ReadEntry(archive, assembly.FullName));
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                True(supplied.Contains(name) || framework.Contains(name),
                    $"Exported {assembly.Name} requires missing non-framework dependency {name}.");
            }
        }
        True(!supplied.Contains("PlatformBroker") && !supplied.Contains("WidgetRuntime"),
            "The author SDK must not include host implementation assemblies.");
        var transport = typeof(WidgetRail.PlatformBroker.BrokerPipeClient).Assembly;
        True(transport.GetReferencedAssemblies().All(reference => framework.Contains(reference.Name!)),
            "The client transport must depend only on the .NET runtime.");
        foreach (var type in transport.GetExportedTypes())
            True(Type.GetType(type.FullName + ", PlatformBroker", throwOnError: true) == type,
                $"PlatformBroker no longer forwards the existing transport type {type.FullName}.");
    }

    private static byte[] ReadEntry(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path)
            ?? throw new InvalidOperationException($"Local SDK package omitted '{path}'.");
        using var stream = entry.Open();
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static void Contains(string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected '{expected}' in package metadata.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
