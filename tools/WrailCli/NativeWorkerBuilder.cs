using System.Text.RegularExpressions;
using System.Xml.Linq;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;

namespace WidgetRail.WrailCli;

internal static class NativeWorkerBuilder
{
    // Release staging needs the exact unsigned tree for offline signing.
    internal static async Task<int> StageAsync(string[] args, TextWriter output,
        TextWriter error, CancellationToken token)
    {
        var parsed = new CommandArguments(args, "--output");
        if (parsed.Positionals.Count != 1 || parsed.Option("--output") is not { } path)
            throw new CliUsageException("Usage: wrail publish-native <widget.csproj> --output <new directory>");
        var source = DevWidgetSource.Discover(parsed.Positionals[0]);
        if (source.Kind != DevWidgetSourceKind.Project)
            throw new CliUsageException("Native publication requires a source project.");
        var destination = Path.GetFullPath(path);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new CliUsageException("Choose a new output directory.");
        var manifest = await DevGenerationBuilder.ValidateSourceAsync(
            Path.Combine(source.Root, "manifest.json"), source.Root, error, token);
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // link.exe still rejects long response-file paths. Keep intermediates
        // under TEMP and stage the final package beside its destination so
        // publication remains an atomic rename even on another drive.
        var workspace = Directory.CreateTempSubdirectory("wr-").FullName;
        var package = Path.Combine(parent.FullName, ".wrail-stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            await PublishAsync(source.ProjectPath!, manifest, package, workspace, "Release",
                TimeSpan.FromMinutes(10), output, error, token);
            await DevGenerationBuilder.CopyStylesAsync(source.Root, package, token);
            await DevGenerationBuilder.CopyIconAssetsAsync(source.Root, package, manifest, token);
            token.ThrowIfCancellationRequested();
            // A freshly linked executable can still be scanned on Windows.
            // Retry only the atomic rename, never replace an existing target.
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { Directory.Move(package, destination); break; }
                catch (Exception e) when (OperatingSystem.IsWindows() && attempt < 5 &&
                    e is IOException or UnauthorizedAccessException && (e.HResult & 0xffff) is 5 or 32 or 33 &&
                    !Directory.Exists(destination) && !File.Exists(destination))
                { await Task.Delay(100 << attempt, token); }
            }
            return 0;
        }
        finally
        {
            if (Directory.Exists(package) && !await DevSession.DeleteTreeWithRetriesAsync(package))
                await error.WriteLineAsync("warning: partial native package could not be removed.");
            if (!await DevSession.DeleteTreeWithRetriesAsync(workspace))
                await error.WriteLineAsync("warning: temporary native build output could not be removed.");
        }
    }

    internal static async Task PublishAsync(string project, WidgetManifest manifest, string package,
        string generation, string configuration, TimeSpan timeout, TextWriter output,
        TextWriter error, CancellationToken cancellationToken)
    {
        var type = manifest.Entrypoint.Type;
        if (manifest.Entrypoint.Runtime != WidgetEntrypointRuntimes.DotNetWorker ||
            manifest.Architectures is null || !manifest.Architectures.Contains("x64") ||
            type is null || !Regex.IsMatch(type, @"\A[A-Za-z_]\w*(\.[A-Za-z_]\w*)+\z",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            throw new CliUsageException("Native publication requires an x64 dotnet-worker with a namespace-qualified class.");

        // Compile the widget statically. No assembly search or source modification.
        // The assembly reference paths correspond to the CLI's exact SDK release unit.
        var root = Directory.CreateDirectory(Path.Combine(generation, "native")).FullName;
        const string name = "WidgetRailNativeWorker";
        var runner = Path.Combine(root, name + ".csproj");
        XElement Reference(Type owner) => new("Reference",
            new XAttribute("Include", owner.Assembly.GetName().Name!),
            new XElement("HintPath", owner.Assembly.Location));
        var xml = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework", "net10.0"),
                new XElement("OutputType", "Exe"),
                new XElement("PublishAot", true),
                new XElement("RuntimeFrameworkVersion", "10.0.16"),
                new XElement("TrimmerSingleWarn", false),
                new XElement("IlcTreatWarningsAsErrors", true),
                new XElement("WarningsAsErrors", "$(WarningsAsErrors);IL2026;IL3050")),
            new XElement("ItemGroup",
                new XElement("ProjectReference", new XAttribute("Include", project)),
                // Scaffolds intentionally keep their local NuGet SDK private.
                // Resolve the same complete four-assembly unit for the launcher.
                Reference(typeof(WidgetRail.WidgetSdk.Widget)), Reference(typeof(WidgetManifest)),
                Reference(typeof(WidgetApplicationBootstrap)), Reference(typeof(BrokerPipeClient))));
        xml.Save(runner);
        await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"),
            $"return await global::WidgetRail.WidgetRuntime.WidgetApplicationBootstrap.RunAsync(args, () => new global::{type}());",
            cancellationToken);
        var payload = Directory.CreateDirectory(Path.Combine(package, "payload")).FullName;
        var publish = Path.Combine(generation, "published");
        await DevGenerationBuilder.RunBuildAsync(runner, configuration, publish, timeout,
            output, error, false, Path.Combine(generation, "build"), cancellationToken,
            Path.GetDirectoryName(project)!);

        foreach (var file in DevSourceWatcher.EnumerateBounded(publish, "*", 1024))
        {
            var relative = Path.GetRelativePath(publish, file).Replace('\\', '/');
            if (relative.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                relative.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("styles/", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
            var destination = Path.Combine(payload, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        var compiled = manifest with
        {
            Architectures = ["x64"],
            Entrypoint = new(WidgetEntrypointRuntimes.NativeWorkerV1, Executable: $"payload/{name}.exe"),
        };
        NativeWorkerImage.Validate(compiled, Path.Combine(payload, name + ".exe"));
        await File.WriteAllBytesAsync(Path.Combine(package, "manifest.json"),
            ManifestJson.Serialize(compiled), cancellationToken);
    }
}
