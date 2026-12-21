using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformSettings;

/// <summary>Layouts, app assignments and the selected mode commit in one revision.</summary>
public sealed class ControllerProfileStore(PlatformSettingsPaths paths)
{
    private const int MaximumBytes = 768 * 1024;
    private readonly ProfileStateFile file = new(paths.RootDirectory, "controller-profiles");
    public string FilePath => file.FilePath;

    public async Task<ControllerProfiles> LoadAsync(CancellationToken token = default) =>
        (await ReadAsync(token).ConfigureAwait(false)).Profiles;

    private async Task<(ControllerProfiles Profiles, byte[]? Legacy)> ReadAsync(CancellationToken token)
    {
        var data = await file.ReadAsync(MaximumBytes, ControllerProfiles.Invalid, token).ConfigureAwait(false);
        if (data is null) return (ControllerProfiles.Empty, null);
        try
        {
            StrictJson.RejectDuplicateProperties(data);
            using var json = JsonDocument.Parse(data);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("schemaVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema))
                throw ControllerProfiles.Invalid();
            var profiles = schema switch
            {
                1 => Migrate(json.RootElement.Deserialize(ControllerProfileJsonContext.Default.LegacyControllerProfiles)
                    ?? throw ControllerProfiles.Invalid()),
                2 => json.RootElement.Deserialize(ControllerProfileJsonContext.Default.ControllerProfiles)
                    ?? throw ControllerProfiles.Invalid(),
                _ => throw ControllerProfiles.Invalid(),
            };
            profiles.Validate();
            if (schema == 2 && profiles.Revision == Guid.Empty) throw ControllerProfiles.Invalid();
            return (profiles, schema == 1 ? data : null);
        }
        catch (JsonException) { throw ControllerProfiles.Invalid(); }
    }

    private static ControllerProfiles Migrate(LegacyControllerProfiles old)
    {
        if (old.Items.IsDefault || old.Items.Length > ControllerProfiles.Limit ||
            old.Items.Any(p => p is null || p.Application is { Valid: false })) throw ControllerProfiles.Invalid();
        var items = old.Items.Select(p => new ControllerProfile(p.Id, p.Name, p.Layout)).ToImmutableArray();
        var legacyDesktop = items.FirstOrDefault(p => string.Equals(p.Name, "Desktop", StringComparison.OrdinalIgnoreCase));
        var links = old.Items.Where(p => p.Automatic && p.Application is not null)
            .GroupBy(p => p.Application!.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var conflicts = links.Count(group => group.Count() > 1);
        var assignments = links.Where(group => group.Count() == 1).Select(group =>
        {
            var p = group.Single();
            // A v1 automatic profile had exactly one app. Its ID makes a stable
            // handle across read-only opens before the first v2 commit.
            return new ControllerAssignment(p.Id, p.Application!, p.Id);
        }).ToImmutableArray();
        var notes = new List<string>();
        if (conflicts > 0) notes.Add($"Conflicting automatic links left {conflicts} app(s) unassigned. Open each app and use Assign profile.");
        if (legacyDesktop is not null) notes.Add("Your existing Desktop profile is listed as Desktop (custom).");
        if (old.Items.Any(p => !p.Automatic && p.Application is not null))
            notes.Add("Manual links remain inactive. Use Assign profile in the app you want to link.");
        return new(2, old.Revision, items, ControllerProfiles.CreateDesktop(items), ControllerMappingMode.Auto, assignments,
            legacyDesktop?.Id) { MigrationNotice = notes.Count == 0 ? null : string.Join(" ", notes) };
    }

    public Task<ControllerProfiles> SetModeAsync(Guid revision, ControllerMappingMode mode, CancellationToken token = default) =>
        UpdateAsync(revision, current => current with { Mode = mode }, token);

    public Task<ControllerProfiles> SaveAsync(Guid revision, ControllerProfile profile,
        ControllerApplication? assignTo = null, Guid? replace = null, CancellationToken token = default,
        Action<Action>? publish = null) =>
        UpdateAsync(revision, current =>
        {
            ArgumentNullException.ThrowIfNull(profile);
            if (profile.Id == Guid.Empty || assignTo is null && replace.HasValue) throw ControllerProfiles.Invalid();
            if (profile.Id == current.Desktop.Id)
            {
                if (profile.Name != "Desktop" || assignTo is not null) throw ControllerProfiles.Invalid();
                return current with { Desktop = profile };
            }
            var original = current.Find(profile.Id);
            if (original is null && current.Items.Length >= ControllerProfiles.Limit)
                throw new PlatformSettingsException("controller_profile_limit", "Delete a profile before adding another.");
            var next = current with
            {
                Items = original is null ? current.Items.Add(profile) : current.Items.Replace(original, profile),
                LegacyDesktopId = current.LegacyDesktopId == profile.Id &&
                    !string.Equals(profile.Name, "Desktop", StringComparison.OrdinalIgnoreCase) ? null : current.LegacyDesktopId,
            };
            if (assignTo is null) return next;
            if (current.AssignmentFor(assignTo.Key)?.ProfileId != replace)
                throw new PlatformSettingsException("controller_activation_conflict", "Review the app's current assignment.");
            return SetAssignment(next, assignTo, profile.Id);
        }, token, publish);

    public Task<ControllerProfiles> AssignAsync(Guid revision, ControllerApplication application, Guid profileId,
        CancellationToken token = default, Action<Action>? publish = null) =>
        UpdateAsync(revision, current => SetAssignment(current, application, profileId), token, publish);

    private static ControllerProfiles SetAssignment(ControllerProfiles current, ControllerApplication application, Guid profileId)
    {
        if (application is not { Valid: true } || profileId != Guid.Empty && current.Find(profileId) is null)
            throw ControllerProfiles.Invalid();
        var old = current.AssignmentFor(application.Key);
        if (profileId == Guid.Empty)
        {
            if (old is null) throw ControllerProfiles.Invalid();
            return current with { Assignments = current.Assignments.Remove(old) };
        }
        if (old?.ProfileId == profileId) return current;
        if (old is null && current.Assignments.Length >= ControllerProfiles.AssignmentLimit)
            throw new PlatformSettingsException("controller_mapping_limit", "Remove an app mapping before adding another.");
        var row = new ControllerAssignment(old?.Id ?? Guid.NewGuid(), application, profileId);
        return current with { Assignments = old is null ? current.Assignments.Add(row) : current.Assignments.Replace(old, row) };
    }

    public Task<ControllerProfiles> DeleteAsync(Guid revision, Guid id, CancellationToken token = default) =>
        UpdateAsync(revision, current =>
        {
            if (current.Find(id) is not { } item || id == current.Desktop.Id) throw ControllerProfiles.Invalid();
            return current with
            {
                Items = current.Items.Remove(item),
                Assignments = current.Assignments.RemoveAll(a => a.ProfileId == id),
                LegacyDesktopId = current.LegacyDesktopId == id ? null : current.LegacyDesktopId,
            };
        }, token);

    private async Task<ControllerProfiles> UpdateAsync(Guid revision, Func<ControllerProfiles, ControllerProfiles> update,
        CancellationToken token, Action<Action>? publish = null)
    {
        await using var held = await file.LockAsync(token).ConfigureAwait(false);
        var (current, legacy) = await ReadAsync(token).ConfigureAwait(false);
        if (current.Revision != revision)
            throw new PlatformSettingsException("controller_profile_changed", "Profiles changed. Reload before saving.");
        var updated = update(current);
        if (updated == current) return current;
        var next = updated with { Revision = Guid.NewGuid() };
        next.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, ControllerProfileJsonContext.Default.ControllerProfiles);
        if (bytes.Length > MaximumBytes) throw ControllerProfiles.Invalid();
        if (legacy is not null)
        {
            // Back up the exact validated document before its first mutation.
            // A cancelled migration may have already finished the same backup.
            var backup = new ProfileStateFile(paths.RootDirectory, $"controller-profiles.v1.{revision:N}");
            var prior = await backup.ReadAsync(MaximumBytes, ControllerProfiles.Invalid, token).ConfigureAwait(false);
            if (prior is null) await backup.ReplaceAsync(legacy, token, overwrite: false).ConfigureAwait(false);
            else if (!prior.AsSpan().SequenceEqual(legacy)) throw ControllerProfiles.Invalid();
        }
        await file.ReplaceAsync(bytes, token, publish).ConfigureAwait(false);
        return next;
    }
}

internal sealed record LegacyControllerProfiles(int SchemaVersion, [property: JsonRequired] Guid Revision,
    ImmutableArray<LegacyControllerProfile> Items);
internal sealed record LegacyControllerProfile(Guid Id, string Name, ControllerLayout Layout,
    ControllerApplication? Application = null, bool Automatic = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ControllerProfiles))]
[JsonSerializable(typeof(LegacyControllerProfiles))]
internal sealed partial class ControllerProfileJsonContext : JsonSerializerContext;
