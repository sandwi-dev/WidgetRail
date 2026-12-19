using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformSettings;

// Rail organization is independent of the shell's complete widget order. Inactive
// members keep their places. A folder can never contain another folder.
public sealed record RailFolder(string Name, string[] Members);

// A label or mutable icon never identifies a desktop shortcut.
public sealed record DesktopPanelChoice(string WidgetId, string PackageId, string Publisher, string LayoutId, bool DuringActivity)
{
    // Missing entries inherit the manifest. An explicit Off must survive a
    // publisher changing the default, even if the old default was also Off.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; init; }

    public bool Matches(DesktopPanelChoice key) => WidgetId == key.WidgetId && PackageId == key.PackageId &&
        Publisher == key.Publisher && LayoutId == key.LayoutId;

    public DockPanelVisibility Mode() => Disabled ? DockPanelVisibility.Off :
        DuringActivity ? DockPanelVisibility.DuringActivity : DockPanelVisibility.Always;
}

public sealed record RailPreferences
{
    public string Style { get; init; } = "Floating";
    public int Size { get; init; } = 40;
    public int Gap { get; init; } = 14;
    public int Magnification { get; init; } = 40;
    public bool CenterSelection { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DesktopDock { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DesktopShortcut { get; init; }
    [JsonInclude, JsonPropertyName("standardDesktop"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement RetiredHeight { get => default; set { } }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DesktopPrimaryOnly { get; init; }
    // The key is a stable local application hash. Never store paths or window titles.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? DesktopExclusions { get; init; }

    public RailPreferences WithDesktopExclusion(string key, string? displayName)
    {
        var excluded = new Dictionary<string, string>(DesktopExclusions ?? [], StringComparer.Ordinal);
        if (displayName == null) excluded.Remove(key);
        else excluded[key] = displayName;
        var result = this with { DesktopExclusions = excluded.Count == 0 ? null : excluded };
        result.Validate();
        return result;
    }
    [JsonInclude, JsonPropertyName("singleRow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement RetiredStacking { get => default; set { } }
    // Old preview profiles may contain these keys. Consume only these
    // names so strict validation doesn't discard the rest of a user's rail.
    // Never retain the custom order or emit it on a future save.
    [JsonInclude, JsonPropertyName("desktopOrder"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement RetiredOrder { get => default; set { } }
    [JsonInclude, JsonPropertyName("desktopSections"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement RetiredSections { get => default; set { } }
    [JsonInclude, JsonPropertyName("followOverlay"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement RetiredFollow { get => default; set { } }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,string>? DesktopModes { get; init; }
    public string DesktopMode(string id) => DesktopModes?.GetValueOrDefault(id) ?? "Automatic";

    public RailPreferences WithDesktopMode(string id, string mode)
    {
        var next = new Dictionary<string, string>(DesktopModes ?? [], StringComparer.Ordinal);
        if (mode == "Automatic") next.Remove(id);
        else next[id] = mode;
        var updated = this with { DesktopModes = next.Count == 0 ? null : next };
        updated.Validate();
        return updated;
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DesktopPanelChoice[]? DesktopPanels { get; init; }

    public DesktopPanelChoice? PanelOverride(DesktopPanelChoice key) =>
        DesktopPanels?.FirstOrDefault(entry => entry.Matches(key));

    public RailPreferences WithPanelOverride(DesktopPanelChoice key, DockPanelVisibility? mode)
    {
        var kept = (DesktopPanels ?? []).Where(entry => !entry.Matches(key)).ToList();
        if (mode is { } value)
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(mode));
            kept.Add(key with { Disabled = value == DockPanelVisibility.Off, DuringActivity = value == DockPanelVisibility.DuringActivity });
        }
        var result = this with { DesktopPanels = kept.Count == 0 ? null : kept.ToArray() };
        result.Validate();
        return result;
    }
    public bool LiveIcons { get; init; } = true;
    public string[] StaticIcons { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? IconWidths { get; init; }
    public string IconWidth(string id) => IconWidths?.GetValueOrDefault(id) ?? "Automatic";

    public RailPreferences WithIconWidth(string id, string width)
    {
        var widths = new Dictionary<string, string>(IconWidths ?? [], StringComparer.Ordinal);
        if (width == "Automatic") widths.Remove(id);
        else widths[id] = width;
        var next = this with { IconWidths = widths.Count > 0 ? widths : null };
        next.Validate();
        return next;
    }
    public string[] Dividers { get; init; } = [];
    public RailFolder[] Folders { get; init; } = [];

    public RailFolder? FolderFor(string id) => Folders.FirstOrDefault(f => f.Members.Contains(id, StringComparer.Ordinal));

    public RailPreferences Assign(string id, string? name)
    {
        var result = Folders.Select(f => f with
        {
            Members = f.Name == name ? f.Members.Append(id).Distinct(StringComparer.Ordinal).ToArray()
                : f.Members.Where(x => x != id).ToArray()
        }).Where(f => f.Members.Length != 0).ToList();
        if (name is not null && !result.Any(f => f.Name == name))
            result.Add(new(name, [id]));
        var next = this with { Folders = result.ToArray() };
        next.Validate();
        return next;
    }

    internal void Validate()
    {
        static bool Items(string[]? ids) => ids is { Length: <= 256 } &&
            ids.All(s => s is { Length: > 0 and <= 128 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) &&
            ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
        if (Style is not ("Floating" or "Solid" or "Minimal") || Size is < 28 or > 48 ||
            Gap is < 6 or > 24 || Magnification is < 0 or > 50 || !Items(StaticIcons) || !Items(Dividers) ||
            DesktopExclusions != null && (DesktopExclusions.Count > 64 || DesktopExclusions.Any(pair =>
                pair.Key.Length != 64 || !pair.Key.All(char.IsAsciiHexDigitUpper) ||
                string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length > 160 || pair.Value.Any(char.IsControl))) ||
            DesktopPanels != null && (DesktopPanels.Length > 32 || DesktopPanels.Any(panel => panel == null || panel.Disabled && panel.DuringActivity ||
                !Items([panel.WidgetId]) || !Items([panel.PackageId]) || !Items([panel.Publisher]) || !Items([panel.LayoutId])) ||
                DesktopPanels.DistinctBy(panel => (panel.WidgetId,panel.PackageId,panel.Publisher,panel.LayoutId)).Count() != DesktopPanels.Length) ||
            DesktopModes != null && (!Items(DesktopModes.Keys.ToArray()) ||
                DesktopModes.Values.Any(mode => mode is not ("App icon" or "Compact" or "Automatic" or "Wide" or "Interactive"))) ||
            IconWidths != null && (!Items(IconWidths.Keys.ToArray()) || IconWidths.Values.Any(v => v is not ("Wide" or "Compact"))) ||
            Folders is not { Length: <= 32 } || Folders.Any(f => f is null || f.Name is not { Length: > 0 and <= 32 } ||
                f.Name.Trim() != f.Name || f.Name.Any(char.IsControl) || f.Members is not { Length: > 0 } || !Items(f.Members)) ||
            Folders.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Folders.Length ||
            !Items(Folders.SelectMany(f => f.Members).ToArray()))
            throw Invalid();
    }

    internal static PlatformSettingsException Invalid() => new("invalid_rail", "Choose a unique group name and a supported rail layout.");
}

public sealed class RailPreferencesStore(PlatformSettingsPaths paths)
{
    private readonly ProfileStateFile file = new(paths.RootDirectory, "rail-layout");
    private const int Limit = 128 * 1024;
    public async Task<RailPreferences> LoadAsync(CancellationToken token = default)
    {
        var bytes = await file.ReadAsync(Limit, RailPreferences.Invalid, token).ConfigureAwait(false);
        if (bytes is null) return new();
        try
        {
            StrictJson.RejectDuplicateProperties(bytes);
            var value = JsonSerializer.Deserialize(bytes, RailJson.Default.RailPreferences) ?? throw RailPreferences.Invalid();
            value.Validate();
            return value;
        }
        catch (JsonException) { throw RailPreferences.Invalid(); }
    }

    public async Task SaveAsync(RailPreferences value, CancellationToken token = default)
    {
        value.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, RailJson.Default.RailPreferences);
        if (bytes.Length > Limit) throw RailPreferences.Invalid();
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        await file.ReplaceAsync(bytes, token).ConfigureAwait(false);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(RailPreferences))]
internal partial class RailJson : JsonSerializerContext;
