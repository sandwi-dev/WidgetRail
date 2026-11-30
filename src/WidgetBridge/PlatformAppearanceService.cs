using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetStyling;

namespace WidgetRail.WidgetBridge;

public sealed record BridgePlatformAppearance
{
    public string ActiveDisplayId { get; init; } = string.Empty;
    public required long Revision { get; init; }
    public required string ThemeId { get; init; }
    public required string ThemeVersion { get; init; }
    public required double InterfaceScale { get; init; }
    public required double TextScale { get; init; }
    public IReadOnlyDictionary<string, DisplayScaleSettings> DisplayScales { get; init; } =
        new Dictionary<string, DisplayScaleSettings>();
    public required double BackdropOpacity { get; init; }
    public required MotionPreference Motion { get; init; }
    public required ContrastPreference Contrast { get; init; }
    public required bool BoldText { get; init; }
    public required TransparencyPreference Transparency { get; init; }
    public bool AnimateOverlayVisibility { get; init; } = true;
    public required bool AnimateWidgetSwitching { get; init; }
    public string FocusAnimation { get; init; } = "fade";
    public string SectionAnimation { get; init; } = "slide";
    public string PageAnimation { get; init; } = "slide";
    public bool AnimateWidgetModals { get; init; } = true;
    public string ModalAnimation { get; init; } = "zoom";
    public double WidgetAnimationSpeed { get; init; } = 1;
    public OverlayPosition OverlayPosition { get; init; } = OverlayPosition.Center;
    public required WidgetSurfaceAppearanceOverride WidgetSurfaceAppearance { get; init; }
    public required IReadOnlyDictionary<string, WidgetSurfaceAppearanceOverride>
        WidgetSurfaceAppearanceOverrides { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, BridgeComputedStyleValue>> ShellStyles { get; init; }
}

public sealed class PlatformAppearanceService : IAsyncDisposable
{
    private static readonly TimeSpan ReloadDebounce = TimeSpan.FromMilliseconds(200);
    private readonly Func<IReadOnlyList<string>, string?> _displayResolver;
    private readonly PlatformSettingsPaths _paths;
    private readonly ThemeManager _themes;
    private readonly ConcurrentDictionary<string, WidgetThemeCacheEntry> _widgetThemes =
        new(StringComparer.Ordinal);
    private readonly object _debounceLock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource? _debounce;
    private FileSystemWatcher? _settingsWatcher;
    private FileSystemWatcher? _themesWatcher;
    private bool _started;
    private bool _disposed;

    public PlatformAppearanceService(PlatformSettingsPaths paths, ThemeManager themes,
        Func<IReadOnlyList<string>, string?>? displayResolver = null)
    {
        _displayResolver = displayResolver ?? WidgetRail.WindowsDisplayProvider.DisplayScaleIdentity.Resolve;
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
    }

    public event EventHandler<ThemeSnapshot>? Changed;

    public ThemeSnapshot Current => _themes.Current;

    public IReadOnlyList<WrssDiagnostic> LastReloadDiagnostics =>
        _themes.LastReloadDiagnostics;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        await ReloadNowAsync(cancellationToken).ConfigureAwait(false);
        CreateWatchers();
        _started = true;
    }

    public async Task<ThemeReloadResult> ReloadNowAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = await _themes.ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (result.Published)
        {
            _widgetThemes.Clear();
            Changed?.Invoke(this, result.Current);
        }
        return result;
    }

    public WrssTheme ResolveWidgetTheme(string widgetId, WrssPackageResult widgetPackage)
        => ResolveWidgetThemeSnapshot(widgetId, widgetPackage).Theme;

    internal (long Revision, WrssTheme Theme, BridgeMotionPreferences Motion) ResolveWidgetThemeSnapshot(string widgetId, WrssPackageResult widgetPackage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(widgetId);
        ArgumentNullException.ThrowIfNull(widgetPackage);
        var current = Current;
        if (_widgetThemes.TryGetValue(widgetId, out var cached) && cached.Revision == current.Revision &&
            ReferenceEquals(cached.Package, widgetPackage))
            return (cached.Revision, cached.Theme, MotionPreferences(current.Appearance));

        var compiled = current.CompileForWidget(widgetPackage);
        if (!compiled.IsValid)
        {
            var diagnostic = compiled.Diagnostics.First(item =>
                item.Severity == WrssDiagnosticSeverity.Error);
            throw new BridgeProtocolException(
                $"Layered style for widget '{widgetId}' is invalid: {SafeDiagnostic(diagnostic.Code)}: " +
                SafeDiagnostic(diagnostic.Message));
        }
        var entry = new WidgetThemeCacheEntry(current.Revision, widgetPackage, compiled.Theme!);
        _widgetThemes[widgetId] = entry;
        return (entry.Revision, entry.Theme, MotionPreferences(current.Appearance));
    }

    private WidgetRail.PlatformDiagnostics.OverlayDisplayContext _display =
        WidgetRail.PlatformDiagnostics.OverlayDisplayContext.Unavailable;
    public WidgetRail.PlatformDiagnostics.OverlayDisplayContext Display => Volatile.Read(ref _display);
    internal void SetDisplay(BridgeDisplayContextRequest request)
    {
        request.Validate();
        var key = request.DevicePaths.Count == 0 ? null : _displayResolver(request.DevicePaths);
        var display = key is null ? WidgetRail.PlatformDiagnostics.OverlayDisplayContext.Unavailable :
            new WidgetRail.PlatformDiagnostics.OverlayDisplayContext(key, request.Name);
        Volatile.Write(ref _display, display);
    }

    public BridgePlatformAppearance CreatePayload()
    {
        var current = Current;
        var appearance = current.Appearance;
        return new BridgePlatformAppearance
        {
            ActiveDisplayId = Display.Id,
            Revision = current.Revision,
            ThemeId = current.ActiveTheme.Id,
            ThemeVersion = current.ActiveTheme.Version.ToString(),
            InterfaceScale = appearance.InterfaceScale,
            TextScale = appearance.TextScale,
            DisplayScales = appearance.DisplayScales,
            BackdropOpacity = appearance.BackdropOpacity,
            Motion = appearance.Motion,
            Contrast = appearance.Contrast,
            BoldText = appearance.BoldText,
            Transparency = appearance.Transparency,
            AnimateOverlayVisibility = appearance.AnimateOverlayVisibility,
            AnimateWidgetSwitching = appearance.AnimateWidgetSwitching,
            FocusAnimation = appearance.FocusAnimation.ToString().ToLowerInvariant(),
            SectionAnimation = appearance.SectionAnimation.ToString().ToLowerInvariant(),
            PageAnimation = appearance.PageAnimation.ToString().ToLowerInvariant(),
            AnimateWidgetModals = appearance.AnimateWidgetModals,
            ModalAnimation = appearance.ModalAnimation.ToString().ToLowerInvariant(),
            WidgetAnimationSpeed = appearance.WidgetAnimationSpeed,
            OverlayPosition = appearance.OverlayPosition,
            WidgetSurfaceAppearance = appearance.WidgetSurfaceAppearance,
            WidgetSurfaceAppearanceOverrides = appearance.WidgetSurfaceAppearanceOverrides,
            ShellStyles = ResolveShellStyles(current.Theme),
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        lock (_debounceLock)
        {
            _debounce?.Cancel();
            _debounce?.Dispose();
            _debounce = null;
        }
        _settingsWatcher?.Dispose();
        _themesWatcher?.Dispose();
        _themes.Dispose();
        _shutdown.Dispose();
        await Task.CompletedTask;
    }

    private void CreateWatchers()
    {
        Directory.CreateDirectory(_paths.RootDirectory);
        RejectReparsePoint(_paths.RootDirectory);
        Directory.CreateDirectory(_paths.ThemesDirectory);
        RejectReparsePoint(_paths.ThemesDirectory);

        _settingsWatcher = new FileSystemWatcher(
            _paths.RootDirectory, Path.GetFileName(_paths.SettingsFile))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite |
                           NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _themesWatcher = new FileSystemWatcher(_paths.ThemesDirectory)
        {
            Filter = "*",
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        Subscribe(_settingsWatcher);
        Subscribe(_themesWatcher);
        _settingsWatcher.EnableRaisingEvents = true;
        _themesWatcher.EnableRaisingEvents = true;
    }

    private void Subscribe(FileSystemWatcher watcher)
    {
        watcher.Changed += OnFileSystemChanged;
        watcher.Created += OnFileSystemChanged;
        watcher.Deleted += OnFileSystemChanged;
        watcher.Renamed += OnFileSystemChanged;
        watcher.Error += OnWatcherError;
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs args) => ScheduleReload();
    private void OnWatcherError(object sender, ErrorEventArgs args) => ScheduleReload();

    private void ScheduleReload()
    {
        if (_disposed) return;
        CancellationTokenSource next;
        lock (_debounceLock)
        {
            var previous = _debounce;
            next = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            _debounce = next;
            previous?.Cancel();
            previous?.Dispose();
        }
        _ = ReloadAfterDelayAsync(next);
    }

    private async Task ReloadAfterDelayAsync(CancellationTokenSource debounce)
    {
        try
        {
            await Task.Delay(ReloadDebounce, debounce.Token).ConfigureAwait(false);
            await ReloadNowAsync(debounce.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (debounce.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformSettingsException)
        {
            _ = exception;
            // ThemeManager retains its last valid immutable snapshot. The next
            // file event or explicit Settings reload can recover.
        }
        finally
        {
            lock (_debounceLock)
            {
                if (ReferenceEquals(_debounce, debounce)) _debounce = null;
            }
            debounce.Dispose();
        }
    }

    internal static IReadOnlyDictionary<string, IReadOnlyDictionary<string, BridgeComputedStyleValue>>
        ResolveShellStyles(WrssTheme theme)
    {
        var definitions = new (string Key, string Role, IReadOnlySet<WrssPseudoState> States)[]
        {
            ("canvas", "canvas", EmptyStates()),
            ("backdrop", "backdrop", EmptyStates()),
            ("panel", "panel", EmptyStates()),
            ("preview", "preview", EmptyStates()),
            ("preview-footer", "preview-footer", EmptyStates()),
            ("tray", "tray", EmptyStates()),
            ("tray-item", "tray-item", EmptyStates()),
            ("tray-item:selected", "tray-item", States(WrssPseudoState.Selected)),
            ("tray-item:focused", "tray-item", States(WrssPseudoState.Focused)),
            ("tray-item:selected:focused", "tray-item", States(WrssPseudoState.Selected, WrssPseudoState.Focused)),
            ("title", "title", EmptyStates()),
            ("body", "body", EmptyStates()),
            ("hint", "hint", EmptyStates()),
            ("controller-glyph", "controller-glyph", EmptyStates()),
            ("status", "status", EmptyStates()),
            ("tray-clock", "status", EmptyStates()),
            ("tray-date", "status", EmptyStates()),
            ("tray-status-icon", "status", EmptyStates()),
            ("dialog", "dialog", EmptyStates()),
            ("dialog-title", "dialog-title", EmptyStates()),
            ("dialog-description", "dialog-description", EmptyStates()),
            ("dialog-footer", "dialog-footer", EmptyStates()),
            ("dialog-choice", "dialog-choice", EmptyStates()),
            ("dialog-choice:selected", "dialog-choice", States(WrssPseudoState.Selected)),
            ("dialog-choice:focused", "dialog-choice", States(WrssPseudoState.Focused)),
            ("dialog-button", "dialog-button", EmptyStates()),
            ("dialog-button:focused", "dialog-button", States(WrssPseudoState.Focused)),
            ("data-red", "text", EmptyStates()),
            ("data-blue", "text", EmptyStates()),
            ("data-green", "text", EmptyStates()),
            ("data-gold", "text", EmptyStates()),
            ("data-purple", "text", EmptyStates()),
            ("data-orange", "text", EmptyStates()),
        };
        var result = new SortedDictionary<string, IReadOnlyDictionary<string, BridgeComputedStyleValue>>(StringComparer.Ordinal);
        var total = 0;
        foreach (var definition in definitions)
        {
            var resolved = theme.Resolve(new WrssElement(
                definition.Role,
                $"shell.{definition.Key.Replace(':', '.')}",
                definition.Key.StartsWith("data-", StringComparison.Ordinal) || definition.Key is "controller-glyph" or "tray-clock" or "tray-date" or "tray-status-icon"
                    ? new HashSet<string>(StringComparer.Ordinal) { "wrail-" + definition.Key }
                    : new HashSet<string>(StringComparer.Ordinal),
                definition.States));
            if (resolved.Properties.Count > BridgeRenderStyleLimits.MaximumPropertiesPerState)
                throw new BridgeProtocolException($"Shell style '{definition.Key}' has too many properties.");
            total += resolved.Properties.Count;
            if (total > BridgeRenderStyleLimits.MaximumTotalProperties)
                throw new BridgeProtocolException("Shell appearance has too many computed properties.");
            var values = new SortedDictionary<string, BridgeComputedStyleValue>(StringComparer.Ordinal);
            foreach (var (property, value) in resolved.Properties)
            {
                if (property.Length == 0 || property.Length > BridgeRenderStyleLimits.MaximumPropertyNameLength ||
                    value.Text.Length > BridgeRenderStyleLimits.MaximumValueTextLength ||
                    value.Unit is { Length: > 16 } ||
                    value.Number is { } number && !double.IsFinite(number))
                    throw new BridgeProtocolException($"Shell style '{definition.Key}' produced an invalid value.");
                values.Add(property, new BridgeComputedStyleValue
                {
                    Kind = value.Kind,
                    Text = value.Text,
                    Number = value.Number,
                    Unit = value.Unit,
                });
            }
            result.Add(definition.Key, new ReadOnlyDictionary<string, BridgeComputedStyleValue>(values));
        }
        return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, BridgeComputedStyleValue>>(result);
    }

    private static IReadOnlySet<WrssPseudoState> EmptyStates() =>
        new HashSet<WrssPseudoState>();

    private static IReadOnlySet<WrssPseudoState> States(params WrssPseudoState[] states) =>
        new HashSet<WrssPseudoState>(states);

    private static void RejectReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new PlatformSettingsException(
                "reparse_point", "Platform appearance directories cannot be reparse points.");
    }

    private static string SafeDiagnostic(string value)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ');
        return singleLine.Length <= 256 ? singleLine : singleLine[..256];
    }

    // A catalog replacement loads a new immutable style package, even when the
    // widget ID and global appearance revision stay the same. Keep one entry per
    // widget, while preventing an old generation's rules from styling a new one.
    private static BridgeMotionPreferences MotionPreferences(AppearanceSettings appearance) =>
        new(MotionName(appearance.SectionAnimation.ToString()), MotionName(appearance.PageAnimation.ToString()));

    private static string? MotionName(string value) => value switch
    {
        "Slide" => "wrail.slide", "VerticalSlide" => "wrail.vertical-slide",
        "Fade" => "wrail.fade", "Reveal" => "wrail.reveal", "CoverSlide" => "wrail.cover-slide",
        "Paging" => "wrail.paging", _ => null,
    };

    private sealed record WidgetThemeCacheEntry(long Revision, WrssPackageResult Package, WrssTheme Theme);
}

internal sealed record BridgeDisplayContextRequest(string Id, string Name, IReadOnlyList<string> DevicePaths)
{
    internal void Validate()
    {
        try { WidgetRail.PlatformDiagnostics.PlatformDiagnosticsPipeServer.ValidateDisplayContext(new(Id, Name)); }
        catch (WidgetRail.PlatformDiagnostics.PlatformDiagnosticsException)
        { throw new BridgeProtocolException("Invalid display context."); }
        if (DevicePaths is null || DevicePaths.Count > 16 || (DevicePaths.Count == 0 && Id.Length != 0) ||
            DevicePaths.Any(path => string.IsNullOrWhiteSpace(path) || path.Length > 256 || path.Any(char.IsControl)) ||
            DevicePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != DevicePaths.Count)
            throw new BridgeProtocolException("Invalid display paths.");
    }
}
