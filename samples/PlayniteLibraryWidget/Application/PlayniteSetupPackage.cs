using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using WidgetRail.Playnite;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed class PlayniteSetupPackage(string directory)
{
    internal const string Version = IntegrationIdentity.Version;
    internal static readonly string[] Files = [IntegrationIdentity.ModuleName, "WidgetRail.Playnite.Core.dll", "WidgetRail.Playnite.Contracts.dll", "extension.yaml", "LICENSE", "WidgetRail.Build.json"];
    internal string PackagePath => Path.Combine(directory, "WidgetRail.Playnite.pext");
    internal void CheckMetadata() => _ = Metadata();
    internal string PayloadDigest
    {
        get { var metadata = Metadata(); return Aggregate(Files.Select(name => (name, metadata["files"]![name]!.GetValue<string>()))); }
    }
    private JsonObject Metadata()
    {
        if (!File.Exists(Path.Combine(directory, "integration-package.json")) || !File.Exists(PackagePath))
            throw new PlayniteSetupException("The Playnite widget is missing its bundled integration files. Update or reinstall the Playnite widget; your Playnite installation and library are unchanged.");
        var metadata = PlayniteSetupFiles.ReadObject(Path.Combine(directory, "integration-package.json"), 16 * 1024);
        static bool Hash(JsonNode? node) => node?.GetValue<string>() is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit);
        if (metadata["version"]?.GetValue<string>() != Version || metadata["pluginId"]?.GetValue<string>() != IntegrationIdentity.PluginId ||
            metadata["extensionId"]?.GetValue<string>() != IntegrationIdentity.ExtensionId || !Hash(metadata["sha256"]) || !Hash(metadata["dllSha256"]) ||
            metadata["files"] is not JsonObject files || files.Count != Files.Length || Files.Any(name => !Hash(files[name])))
            throw new PlayniteSetupException("The bundled WidgetRail integration could not be verified. Reinstall the Playnite widget.");
        return metadata;
    }
    internal void Validate()
    {
        var metadata = Metadata();
        if (!string.Equals(PlayniteSetupFiles.Digest(PackagePath), metadata["sha256"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase))
            throw new PlayniteSetupException("The bundled integration failed its integrity check. Reinstall the Playnite widget.");
    }
    private static (string Name, string Digest)[] InstalledFiles(string target) =>
        Files.Select(name => (name, File.Exists(Path.Combine(target, name))
            ? PlayniteSetupFiles.Digest(Path.Combine(target, name)) : "missing")).ToArray();

    internal static string? InstalledDigest(string target) =>
        Directory.Exists(target) ? Aggregate(InstalledFiles(target)) : null;

    private static string Aggregate(IEnumerable<(string Name, string Digest)> files) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", files.OrderBy(item => item.Name, StringComparer.Ordinal)
            .Select(item => item.Name + "=" + item.Digest.ToUpperInvariant())))));
    internal enum BuildState { Intact, Incomplete, Unrecognized }

    // Compare binaries to their own installation record, never to another build of
    // the same version. Keep the exact tree digest for stale plans and rollback.
    internal static BuildState InspectBuild(string target, string version, out string digest)
    {
        var files = InstalledFiles(target);
        digest = Aggregate(files);
        var path = Path.Combine(target, "WidgetRail.Build.json");
        if (!File.Exists(path)) return BuildState.Unrecognized;
        try
        {
            var record = PlayniteSetupFiles.ReadObject(path, 16384);
            if (record["pluginId"]?.GetValue<string>() != IntegrationIdentity.PluginId ||
                record["extensionId"]?.GetValue<string>() != IntegrationIdentity.ExtensionId ||
                record["version"]?.GetValue<string>() != version || record["files"] is not JsonObject hashes)
                return BuildState.Unrecognized;
            var matched = 0;
            foreach (var (name, actual) in files)
            {
                if (!name.EndsWith(".dll", StringComparison.Ordinal)) continue;
                var expected = hashes[name]?.GetValue<string>();
                if (expected is not { Length: 64 } || !expected.All(char.IsAsciiHexDigit))
                    return BuildState.Unrecognized;
                if (actual == "missing") continue;
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    return BuildState.Unrecognized;
                matched++;
            }
            // A record alone cannot establish ownership of an empty or custom installation.
            if (matched == 0) return BuildState.Unrecognized;
            return files.Any(file => file.Digest == "missing") ? BuildState.Incomplete : BuildState.Intact;
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidOperationException
            or ArgumentException or PlayniteSetupException) { return BuildState.Unrecognized; }
    }

    internal void Extract(string target)
    {
        Validate(); var metadata = Metadata();
        PlayniteSetupFiles.NoLinks(target); Directory.CreateDirectory(target);
        var expected = new HashSet<string>(Files, StringComparer.Ordinal);
        using var zip = ZipFile.OpenRead(PackagePath);
        if (zip.Entries.Count != expected.Count) throw new PlayniteSetupException("The bundled integration has unexpected files.");
        foreach (var entry in zip.Entries)
        {
            if (!expected.Remove(entry.FullName) || entry.Length is < 1 or > 4 * 1024 * 1024)
                throw new PlayniteSetupException("The bundled integration contains an invalid file.");
            using (var source = entry.Open())
            using (var destination = new FileStream(Path.Combine(target, entry.FullName), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[8192]; long count = 0; int read;
                while ((read = source.Read(buffer)) != 0)
                { count += read; if (count > entry.Length) throw new PlayniteSetupException("The bundled integration is damaged."); destination.Write(buffer, 0, read); }
                if (count != entry.Length) throw new PlayniteSetupException("The bundled integration is incomplete.");
            }
            if (!string.Equals(PlayniteSetupFiles.Digest(Path.Combine(target, entry.FullName)), metadata["files"]![entry.FullName]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase))
                throw new PlayniteSetupException("An integration file failed its integrity check.");
        }
        var manifest = PlayniteSetupFiles.ReadManifest(Path.Combine(target, "extension.yaml"));
        if (manifest.GetValueOrDefault("Id") != IntegrationIdentity.ExtensionId || manifest.GetValueOrDefault("Version") != Version ||
            manifest.GetValueOrDefault("Module") != IntegrationIdentity.ModuleName)
            throw new PlayniteSetupException("The bundled integration manifest is incompatible.");
    }
}
