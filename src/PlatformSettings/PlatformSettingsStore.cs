using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace WidgetRail.PlatformSettings;

public sealed class PlatformSettingsStore
{
    public const int MaximumSettingsBytes = 64 * 1024;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(40);
    private static readonly PlatformSettingsJsonContext JsonContext = new(CreateJsonOptions());

    // Missing fields in an existing profile predate the global shortcut.
    // Only a fresh profile or an explicit reset should claim Shift+F1.
    private static readonly PlatformSettingsDocument LegacyDefaults =
        PlatformSettingsDocument.Default with { Controllers = new() };

    private readonly PlatformSettingsPaths _paths;
    private readonly string _lockFile;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PlatformSettingsStore(PlatformSettingsPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _lockFile = Path.Combine(_paths.RootDirectory, ".platform-settings.lock");
    }

    public PlatformSettingsPaths Paths => _paths;

    public async Task<PlatformSettingsDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.SettingsFile)) return PlatformSettingsDocument.Default;
        FileSystemGuard.EnsureExistingPathHasNoReparsePoints(_paths.RootDirectory);
        FileSystemGuard.RejectReparsePoint(_paths.SettingsFile);
        var bytes = await ReadBoundedAsync(_paths.SettingsFile, MaximumSettingsBytes, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            StrictJson.RejectDuplicateProperties(bytes);
            var currentBytes = RetireObsoleteSettings(bytes);
            var document = JsonSerializer.Deserialize(currentBytes, JsonContext.PlatformSettingsDocument)
                ?? throw new JsonException("Settings document was null.");
            Validate(document);
            return document;
        }
        catch (JsonException exception)
        {
            throw new PlatformSettingsException(
                "invalid_settings",
                $"Platform settings JSON is invalid: {SafeMessage(exception.Message)}",
                exception);
        }
    }

    public async Task<PlatformSettingsDocument> UpdateAsync(
        Func<PlatformSettingsDocument, PlatformSettingsDocument> mutation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_paths.RootDirectory);
            FileSystemGuard.EnsureExistingPathHasNoReparsePoints(_paths.RootDirectory);
            await using var crossProcess = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var updated = mutation(current) ?? throw new PlatformSettingsException(
                "invalid_settings", "Settings mutation returned null.");
            Validate(updated);
            await SaveAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Atomically replaces the complete document without first reading the old
    /// one. This is the recovery path for a user-confirmed reset when the
    /// existing file is malformed.
    /// </summary>
    public async Task<PlatformSettingsDocument> ReplaceAsync(
        PlatformSettingsDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Validate(document);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_paths.RootDirectory);
            FileSystemGuard.EnsureExistingPathHasNoReparsePoints(_paths.RootDirectory);
            await using var crossProcess = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            await SaveAtomicAsync(document, cancellationToken).ConfigureAwait(false);
            return document;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                FileSystemGuard.RejectReparsePoint(_lockFile);
                return new FileStream(
                    _lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    1, FileOptions.Asynchronous | FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(LockRetry, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new PlatformSettingsException(
                    "settings_busy",
                    "Platform settings are busy in another process. Retry after the other operation finishes.",
                    exception);
            }
        }
    }

    private async Task SaveAtomicAsync(
        PlatformSettingsDocument document,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonContext.PlatformSettingsDocument);
        if (bytes.Length > MaximumSettingsBytes)
            throw new PlatformSettingsException(
                "settings_too_large", $"Platform settings exceed {MaximumSettingsBytes} bytes.");
        var temporary = Path.Combine(
            _paths.RootDirectory,
            $".platform-settings.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _paths.SettingsFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void Validate(PlatformSettingsDocument document)
    {
        var errors = PlatformSettingsValidator.Validate(document);
        if (errors.Count != 0)
            throw new PlatformSettingsException(
                errors[0].Code, $"{errors[0].Path}: {errors[0].Message}");
    }

    private static async Task<byte[]> ReadBoundedAsync(
        string path,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var output = new MemoryStream(Math.Min(maximumBytes, 16 * 1024));
        var buffer = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total = checked(total + read);
            if (total > maximumBytes)
                throw new PlatformSettingsException(
                    "settings_too_large", $"Platform settings exceed {maximumBytes} bytes.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    /// <summary>
    /// Supported old schemas carried now-retired launcher-presentation and
    /// installed-game source preferences. Retire only known properties and the
    /// obsolete focus Slide preset in memory; the next successful normal mutation
    /// persists the current schema and preferences.
    /// </summary>
    private static byte[] RetireObsoleteSettings(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("schemaVersion", out var schemaVersion) ||
            schemaVersion.ValueKind != JsonValueKind.Number ||
            !schemaVersion.TryGetInt32(out var version) ||
            version is not 1 and not 2 and not PlatformSettingsDocument.CurrentSchemaVersion)
            return bytes;

        var root = JsonNode.Parse(bytes)?.AsObject()
            ?? throw new JsonException("Settings document was null.");
        if (version is 1 or 2)
        {
            if (version == 1) root.Remove("launcherExperience");
            root.Remove("appLibrary");
            root["schemaVersion"] = PlatformSettingsDocument.CurrentSchemaVersion;
        }
        if (root["appearance"] is JsonObject appearance &&
            appearance["focusAnimation"] is JsonValue focus &&
            focus.TryGetValue<string>(out var focusId) &&
            string.Equals(focusId, "slide", StringComparison.OrdinalIgnoreCase))
        {
            // Retire only the focus preset. Section Slide remains supported.
            // Loading is read-only; the next normal write persists the migration.
            appearance["focusAnimation"] = "Fade";
        }
        // Both legacy switcher values now use radial + rail. Read-only loading
        // drops only this obsolete preference; the next normal save retires it.
        if (root["appearance"] is JsonObject switcherAppearance) switcherAppearance.Remove("widgetSwitcher");
        // Source-generated init-only contracts assign type defaults for omitted
        // members. Preserve the documented legacy omission defaults, while
        // leaving explicit nulls and required/unknown members to strict validation.
        FillMissing(root, LegacyDefaults, JsonContext.PlatformSettingsDocument);
        if(root["replayCapture"] is JsonObject replay)
        {
            var defaults=new CaptureReplayPreferences();
            FillMissing(replay,defaults,JsonContext.CaptureReplayPreferences);
            if(replay["settings"] is JsonObject recordingSettings)
                FillMissing(recordingSettings,defaults.Settings,JsonContext.CaptureReplaySettings);
            // An explicit recording object is never filled from Auto defaults.
            // Its omitted Selection must retain the legacy explicit meaning.
        }
        if (root["appearance"] is JsonObject legacyAppearance)
            FillMissing(legacyAppearance, new AppearanceSettings
            {
                ThemeId = "", ThemeVersion = "", InterfaceScale = 0, TextScale = 0,
                BackdropOpacity = 0, Motion = default,
            }, JsonContext.AppearanceSettings);
        if (root["controllers"] is JsonObject controllers)
        {
            FillMissing(controllers, LegacyDefaults.Controllers, JsonContext.ControllerSettings);
            if (controllers["overlayShortcut"] is JsonObject shortcut)
                FillMissing(shortcut, new OverlayShortcutSettings(), JsonContext.OverlayShortcutSettings);
            if (controllers["replaySaveShortcut"] is JsonObject replayShortcut)
                FillMissing(replayShortcut, OverlayShortcutSettings.ReplayDefault, JsonContext.OverlayShortcutSettings);
        }
        if (root["builtInWidgets"] is JsonObject builtIns)
            FillMissing(builtIns, new BuiltInWidgetSettings(), JsonContext.BuiltInWidgetSettings);
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    private static void FillMissing<T>(JsonObject target, T defaults,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> contract)
    {
        JsonObject? template = null;
        foreach (var property in contract.Properties)
            if (!property.IsRequired && !target.ContainsKey(property.Name))
            {
                template ??= JsonSerializer.SerializeToNode(defaults, contract)!.AsObject();
                // A field omitted by WhenWritingDefault must stay absent. An
                // explicit JSON null would break non-nullable value types.
                if (template.TryGetPropertyValue(property.Name, out var value))
                    target.Add(property.Name, value?.DeepClone());
            }
    }

    private static string SafeMessage(string value)
    {
        var oneLine = value.Replace('\r', ' ').Replace('\n', ' ');
        return oneLine.Length <= 512 ? oneLine : oneLine[..512];
    }
}
