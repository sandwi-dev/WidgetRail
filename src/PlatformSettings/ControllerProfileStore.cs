using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.PlatformSettings;

/// <summary>Separate from the platform settings document so rollback leaves game layouts intact.</summary>
public sealed class ControllerProfileStore(PlatformSettingsPaths paths)
{
    private const int MaximumBytes = 384 * 1024;
    private readonly ProfileStateFile file = new(paths.RootDirectory, "controller-profiles");
    public string FilePath => file.FilePath;

    public async Task<ControllerProfiles> LoadAsync(CancellationToken token = default)
    {
        var data = await file.ReadAsync(MaximumBytes, ControllerProfiles.Invalid, token).ConfigureAwait(false);
        if (data is null) return ControllerProfiles.Empty;
        try
        {
            StrictJson.RejectDuplicateProperties(data);
            var document = JsonSerializer.Deserialize(data, ControllerProfileJsonContext.Default.ControllerProfiles)
                ?? throw ControllerProfiles.Invalid();
            document.Validate();
            return document;
        }
        catch (JsonException) { throw ControllerProfiles.Invalid(); }
    }

    public Task<ControllerProfiles> SaveAsync(Guid revision, ControllerProfile profile,
        Guid? replaceAutomatic = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return UpdateAsync(revision, profile.Id, profile, replaceAutomatic, token);
    }

    public Task<ControllerProfiles> DeleteAsync(Guid revision, Guid id, CancellationToken token = default) =>
        UpdateAsync(revision, id, null, null, token);

    private async Task<ControllerProfiles> UpdateAsync(Guid revision, Guid id, ControllerProfile? change,
        Guid? replaceAutomatic, CancellationToken token)
    {
        if (id == Guid.Empty) throw ControllerProfiles.Invalid();
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        var current = await LoadAsync(token).ConfigureAwait(false);
        if (current.Revision != revision)
            throw new PlatformSettingsException("controller_profile_changed", "Profiles changed. Reload before saving.");
        var updated = current.Items.ToBuilder();
        if (replaceAutomatic is { } previous)
        {
            var owner = current.AutomaticFor(change?.Application?.Key);
            if (change?.Automatic != true || owner is null || owner.Id != previous || owner.Id == id)
                throw new PlatformSettingsException("controller_activation_changed", "Review the existing profile again.");
            updated[updated.IndexOf(owner)] = owner with { Automatic = false };
        }
        var original = current.Items.FirstOrDefault(p => p.Id == id);
        if (change is null)
        {
            if (original is null) throw ControllerProfiles.Invalid();
            updated.Remove(original);
        }
        else if (original is null) updated.Add(change);
        else updated[updated.IndexOf(original)] = change;
        var next = new ControllerProfiles(1, Guid.NewGuid(), updated.ToImmutable());
        next.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, ControllerProfileJsonContext.Default.ControllerProfiles);
        if (bytes.Length > MaximumBytes) throw ControllerProfiles.Invalid();
        await file.ReplaceAsync(bytes, token).ConfigureAwait(false);
        return next;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ControllerProfiles))]
internal sealed partial class ControllerProfileJsonContext : JsonSerializerContext;
