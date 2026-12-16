using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.PlatformSettings;

/// <summary>Host lifecycle state, kept separate from the rollback-compatible settings document.</summary>
public sealed class WidgetStopStateStore(PlatformSettingsPaths paths)
{
    private readonly ProfileStateFile file = new(paths.RootDirectory, "stopped-widgets");
    private const int MaximumBytes = 48 * 1024;

    public async Task<IReadOnlyList<string>> LoadAsync(CancellationToken token = default)
    {
        var bytes = await file.ReadAsync(MaximumBytes, Invalid, token).ConfigureAwait(false);
        if (bytes is null) return Array.Empty<string>();
        try
        {
            StrictJson.RejectDuplicateProperties(bytes);
            var state = JsonSerializer.Deserialize(bytes, WidgetStopJsonContext.Default.WidgetStopDocument);
            if (state?.SchemaVersion != 1 || state.PackageIds is not { } ids || ids.Count > 256 ||
                ids.Any(id => !ThemeIdentity.IsValid(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw Invalid();
            return ids.ToArray();
        }
        catch (JsonException) { throw Invalid(); }
    }

    public async Task<IReadOnlyList<string>> SetStoppedAsync(string packageId, bool stopped, CancellationToken token = default)
    {
        if (!ThemeIdentity.IsValid(packageId)) throw new ArgumentException("Invalid widget package ID.", nameof(packageId));
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        var current = await LoadAsync(token).ConfigureAwait(false);
        var next = stopped ? current.Append(packageId).Distinct(StringComparer.Ordinal).ToArray() : current.Where(id => id != packageId).ToArray();
        if (next.SequenceEqual(current)) return current;
        if (next.Length > 256) throw Invalid();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new WidgetStopDocument(1, next), WidgetStopJsonContext.Default.WidgetStopDocument);
        if (bytes.Length > MaximumBytes) throw Invalid();
        await file.ReplaceAsync(bytes, token).ConfigureAwait(false);
        return next;
    }

    private static PlatformSettingsException Invalid() => new("invalid_widget_stop_state", "Saved widget stop state is invalid.");
}

internal sealed record WidgetStopDocument(int SchemaVersion, IReadOnlyList<string> PackageIds);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(WidgetStopDocument))]
internal sealed partial class WidgetStopJsonContext : JsonSerializerContext;
