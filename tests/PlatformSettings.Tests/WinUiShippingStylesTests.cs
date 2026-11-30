using WidgetRail.PlatformSettings;
using WidgetRail.WidgetStyling;

internal static class WinUiShippingStylesTests
{
    public static Task Run()
    {
        var catalog = new ThemeCatalog(new PlatformSettingsPaths(
            Path.Combine(Path.GetTempPath(), "wrail-winui-shipping-styles-test")));
        Check(catalog.BuiltInDefault.Package, "built-in default", catalog.BuiltInDefault.Package, isTheme: true);
        foreach (var theme in catalog.BuiltInThemes)
            Check(theme.Package, theme.Descriptor.Id, catalog.BuiltInDefault.Package, isTheme: true);

        // The project copies the shipping widget styles as theme fixtures.
        // Check all of them so new sample/reference packages cannot bypass this gate.
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "ThemeFixtures"), "*.wrss"))
        {
            var parsed = WrssParser.Parse(File.ReadAllText(path), path);
            Check(new WrssPackageResult([parsed.Document], parsed.Diagnostics), Path.GetFileName(path), catalog.BuiltInDefault.Package);
        }
        return Task.CompletedTask;
    }

    private static void Check(WrssPackageResult package, string name, WrssPackageResult baseline, bool isTheme = false)
    {
        var empty = new WrssPackageResult([], []);
        var compiled = isTheme ? ThemeLayerCompiler.Compile(baseline, empty, ReferenceEquals(package, baseline) ? empty : package)
            : ThemeLayerCompiler.Compile(baseline, package, empty);
        if (!compiled.IsValid)
            throw new InvalidOperationException($"{name}: {string.Join("; ", compiled.Diagnostics)}");
        var diagnostics = package.Documents.SelectMany(WinUiStyleDiagnostics.Analyze).ToArray();
        if (diagnostics.Length != 0)
            throw new InvalidOperationException($"{name}: {string.Join("; ", diagnostics.Select(value => value.ToString()))}");
    }
}
