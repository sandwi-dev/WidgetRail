using System.Reflection.PortableExecutable;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetCatalog;

// Compatibility check only. Trust comes from the ordinary package verifier,
// and even a valid PE must run inside its package AppContainer.
internal static class NativeWorkerImage
{
    internal static void Validate(WidgetManifest manifest, string path)
    {
        if (manifest.Entrypoint.Runtime != WidgetEntrypointRuntimes.NativeWorkerV1) return;
        using var stream = File.OpenRead(path);
        Validate(stream);
    }

    internal static void Validate(Stream stream)
    {
        try
        {
            using var image = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = image.PEHeaders;
            if (headers.CoffHeader.Machine == Machine.Amd64 && headers.IsExe &&
                !headers.IsDll && headers.CorHeader is null &&
                headers.PEHeader is { Magic: PEMagic.PE32Plus, AddressOfEntryPoint: > 0 })
                return;
        }
        catch (BadImageFormatException) { }
        throw new WidgetPackageException("invalid_native_worker", "Expected a native Windows x64 executable.");
    }
}
