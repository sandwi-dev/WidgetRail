using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record SourceOption(string Key, string Label, string Value, string[] Values, string[] Labels,
    string Type, string? Cellular = null, decimal? Min = null, decimal? Max = null, decimal? Step = null, int Limit = 120);
internal sealed record MusicShelf(string Id, string Name, string Type, int Home = 0);
internal sealed record MusicAddon(string Key, string Id, string Name, string BaseUrl, SourceOption[] Options,
    string[] Resources, MusicShelf[] Shelves, bool Enabled = true)
{
    internal bool Native => Key is "local" or "torbox" or "archive";
    internal bool Supports(string resource) => Resources.Contains(resource);
    internal bool Plays => Enabled && Supports("stream");
    internal static MusicAddon[] Defaults(bool archive) =>
    [
        new("local", "", "Local files", "", [], [], []),
        new("torbox", "", "TorBox downloads", "", [], [], []),
        new("archive", "", "Internet Archive", "", [], [], [], archive)
    ];
    public override string ToString() => Name;
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(MusicAddon[]))]
[JsonSerializable(typeof(string))]
internal sealed partial class SourceJson : JsonSerializerContext;

// Install links can contain an account token. Keep the whole small ordered
// registry under the Windows user, outside the exportable music catalogue.
internal sealed class MusicSourceStore(string directory)
{
    private readonly string path = Path.Combine(directory, "sources.dat");
    private static readonly byte[] Purpose = "WidgetRail.MusicLibrary.Sources.v1"u8.ToArray();
    private const int MaxBytes = 256 * 1024;

    internal MusicAddon[] Load()
    {
        if (!File.Exists(path)) return [];
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser);
        try
        {
            var entries = JsonSerializer.Deserialize(bytes, SourceJson.Default.MusicAddonArray) ?? throw new InvalidDataException();
            if (entries.Length is < 3 or > 11 || entries.Count(a => a is { Native: true }) != 3 ||
                entries.Any(a => a == null || !a.Native && !Guid.TryParseExact(a.Key, "N", out _)) ||
                entries.DistinctBy(a => a.Key).Count() != entries.Length) throw new InvalidDataException();
            return entries;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void Save(MusicAddon[] entries)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entries, SourceJson.Default.MusicAddonArray);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
            if (encrypted.Length > MaxBytes) throw new InvalidDataException();
            File.WriteAllBytes(temporary, encrypted);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            try { File.Delete(temporary); } catch (IOException) { }
        }
    }
}
