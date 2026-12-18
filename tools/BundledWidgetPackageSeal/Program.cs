using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;

if (args.Length is not (2 or 3))
{
    Console.Error.WriteLine("Usage: BundledWidgetPackageSeal <catalog-root> <package-root> [signed.wrwidget]");
    return 2;
}
try
{
    var manifestPath = Path.Combine(args[1], "manifest.json");
    var original = File.ReadAllBytes(manifestPath);
    var manifest = ManifestJson.Deserialize(original);
    var releaseKey = WidgetPackagePolicy.ReleaseFingerprint;
    bool requiresSignature = releaseKey != null &&
        manifest.Id is not ("widgetrail.firstparty.settings" or "widgetrail.firstparty.marketplace");
    if ((args.Length == 3) != requiresSignature || manifest.SignatureFormat != null)
        throw new InvalidDataException("Supply a signed archive for each optional release widget only.");
    byte[]? envelope = null;
    if (requiresSignature)
    {
        // Import only the signature and manifest signing fields. Bind them
        // to the actual local build before committing the package seal.
        (envelope, manifest) = await WidgetPackageSignature.ReadReleaseEnvelopeAsync(args[2], manifest);
        File.WriteAllBytes(manifestPath, ManifestJson.Serialize(manifest));
    }
    try
    {
        var digest = InstalledPackageIntegrity.Seal(args[0], args[1], new WidgetCatalogOptions(), envelope);
        Console.WriteLine($"Sealed bundled widget package {digest}");
    }
    catch
    {
        if (requiresSignature) File.WriteAllBytes(manifestPath, original);
        throw;
    }
    return 0;
}
catch (Exception exception) when (exception is not OutOfMemoryException)
{
    Console.Error.WriteLine($"Bundled widget package sealing failed: {exception.Message}");
    return 1;
}
