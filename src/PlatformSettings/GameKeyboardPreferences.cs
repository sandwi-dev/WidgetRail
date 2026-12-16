using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.PlatformSettings;

/// <summary>Only verified app hashes and the explicitly selected mode. Never persist text or window titles.</summary>
public sealed class GameKeyboardPreferences(PlatformSettingsPaths paths)
{
    private const int Limit = 256;
    private readonly ProfileStateFile file = new(paths.RootDirectory, "game-keyboard-modes");
    private static PlatformSettingsException Invalid() =>
        new("game_keyboard_invalid", "Couldn’t read game keyboard preferences. Reset them in Settings → Controllers.");

    private static bool Valid(string? mode) => mode is "live" or "scan" or "draft";
    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken token)
    {
        var bytes = await file.ReadAsync(32 * 1024, Invalid, token).ConfigureAwait(false);
        if (bytes is null) return new(StringComparer.Ordinal);
        try
        {
            StrictJson.RejectDuplicateProperties(bytes);
            var items = JsonSerializer.Deserialize(bytes, KeyboardModesJson.Default.DictionaryStringString);
            if (items is null || items.Count > Limit || items.Any(p => !ControllerSettings.IsControllerKey(p.Key) || !Valid(p.Value)))
                throw Invalid();
            return items;
        }
        catch (JsonException) { throw Invalid(); }
    }

    public async Task<string?> GetAsync(string app, CancellationToken token = default)
    {
        if (!ControllerSettings.IsControllerKey(app)) throw new ArgumentException(nameof(app));
        return (await ReadAsync(token).ConfigureAwait(false)).GetValueOrDefault(app);
    }

    public async Task SetAsync(string app, string? mode, CancellationToken token = default)
    {
        if (!ControllerSettings.IsControllerKey(app) || mode is not null && !Valid(mode)) throw new ArgumentException();
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        var items = await ReadAsync(token).ConfigureAwait(false);
        if (items.GetValueOrDefault(app) == mode) return;
        if (mode is null) items.Remove(app);
        else
        {
            if (items.Count >= Limit && !items.ContainsKey(app))
                throw new PlatformSettingsException("game_keyboard_full", "Too many saved keyboard preferences.");
            items[app] = mode;
        }
        await file.ReplaceAsync(JsonSerializer.SerializeToUtf8Bytes(items,
            KeyboardModesJson.Default.DictionaryStringString), token).ConfigureAwait(false);
    }

    public async Task ResetAsync(CancellationToken token = default)
    {
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        await file.ReplaceAsync("{}"u8.ToArray(), token).ConfigureAwait(false);
    }
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class KeyboardModesJson : JsonSerializerContext;
