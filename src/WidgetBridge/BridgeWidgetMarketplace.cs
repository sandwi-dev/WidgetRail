using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WidgetRail.PackageDistribution;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using CatalogService = WidgetRail.WidgetCatalog.WidgetCatalog;

namespace WidgetRail.WidgetBridge;

// Internal composition inputs only. Production uses the bundled catalogue and
// ordinary HTTP/time defaults; callers cannot replace review or install admission.
internal sealed record BridgeMarketplaceSources(IReadOnlyList<CuratedWidget> Definitions, HttpMessageHandler Http, TimeProvider Clock);

internal sealed record CuratedWidget(string Id, string Publisher, string Name, string Description, IReadOnlyList<string> Screenshots,
    IReadOnlyList<string>? SetupRequirements = null, IReadOnlyList<CatalogueDetail>? Details = null);

/// <summary>
/// Shared trusted-UI jobs. Downloads and mutations never execute in the short
/// diagnostics request. Review tokens name exact write-locked package streams.
/// </summary>
internal sealed partial class BridgeWidgetMarketplace : IAsyncDisposable
{
    internal const string Repository = "sandwi-dev/WidgetRail";
    private readonly object _gate = new();
    private readonly CatalogService _catalog;
    private readonly string _stateRoot;
    private readonly ConsentStore _consent;
    private readonly BridgeClientRegistry? _registry;
    private readonly Func<CancellationToken, Task> _reload;
    private readonly IReadOnlyList<CuratedWidget> _definitions;
    private readonly HttpMessageHandler? _http;
    private readonly TimeProvider _clock;
    private readonly MarketplaceReleaseCache _releaseCache;
    private readonly MarketplaceThemeFeed _themeFeed;
    private readonly Lazy<ThemeCatalog> _themeCatalog;
    private readonly PlatformSettingsPaths _themePaths;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, ReleaseAsset> _assets = new(StringComparer.Ordinal);
    private MarketplaceSnapshot _snapshot;
    private OwnedJob? _job;
    private PendingPackage? _pending;
    private (PlatformWidgetPackageNotification Value, DateTimeOffset Expires)? _notification;
    private bool _disposed;

    internal BridgeWidgetMarketplace(CatalogService catalog, Func<CancellationToken, Task> reload,
        IReadOnlyList<CuratedWidget>? definitions = null, HttpMessageHandler? http = null, TimeProvider? clock = null, string? stateRoot = null, BridgeClientRegistry? registry = null, ConsentStore? consent = null)
    {
        _stateRoot = stateRoot ?? Path.Combine(catalog.Root, "widget-state");
        _registry = registry;
        _consent = consent ?? new ConsentStore(Path.Combine(Path.GetDirectoryName(_stateRoot)!, "consent"));
        _catalog = catalog; _reload = reload; _http = http; _clock = clock ?? TimeProvider.System;
        if (definitions is null)
        {
            using var stream = typeof(BridgeWidgetMarketplace).Assembly.GetManifestResourceStream("WidgetRail.Marketplace.catalog.json")!;
            definitions = JsonSerializer.Deserialize<CuratedWidget[]>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        _releaseCache = new(_http, _clock);
        _themePaths = new(Path.GetDirectoryName(_stateRoot)!);
        _themeCatalog = new(() => new ThemeCatalog(_themePaths));
        _themeFeed = new(Path.Combine(_themePaths.RootDirectory, "theme-catalogue"), _http, _clock);
        _definitions = definitions.Select(d => d with
        {
            Screenshots = Array.AsReadOnly(d.Screenshots.ToArray()),
            SetupRequirements = d.SetupRequirements is { } requirements ? Array.AsReadOnly(requirements.ToArray()) : null,
            Details = d.Details is { } details ? Array.AsReadOnly(details.ToArray()) : null
        }).ToArray();
        _snapshot = new(0, _definitions.Select(d => new MarketplaceItem(d.Id, d.Name, d.Description, d.Screenshots,
            SetupRequirements: d.SetupRequirements) { Details = d.Details }).ToArray());
        MarketplaceContract.ValidateSnapshot(_snapshot);
        // Inventory grew to include optional first-party widgets. Preserve
        // room for the independently bounded batch review in broker replies.
        if (JsonSerializer.SerializeToUtf8Bytes(_snapshot).Length > 64 * 1024)
            throw new InvalidDataException("Catalogue listing metadata exceeds its transport budget.");
    }

    internal ValueTask<MarketplaceSnapshot> HandleAsync(MarketplaceCommand command, CancellationToken token)
    {
        MarketplaceContract.ValidateCommand(command); token.ThrowIfCancellationRequested();
        if (command.Action == "themes") return BrowseThemesAsync(command, token);
        if (command.Action == "theme-status") return ThemeStatusAsync(_themeFeed.Resolve(command.Theme!), token);
        MarketplaceSnapshot result;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is { } expired && expired.Expires <= _clock.GetUtcNow())
            {
                ReleaseLater([expired]); _pending = null;
                SetOperation(_snapshot.Operation! with { State = "failed", Review = null, Message = "The package review expired. Download it again to review current bytes." });
            }
            ExpireBatchReview();
            if (command.Action is "theme-install" or "theme-install-apply" or "theme-apply")
            {
                if (_snapshot.Operation?.State is "running" or "review") throw new PlatformDiagnosticsException("marketplace_busy");
                var theme = _themeFeed.Resolve(command.Theme!);
                Start(command.Action, theme.Id, theme: theme);
            }
            else if (command.Action is "refresh" or "inventory" or "download" or "download-updates")
            {
                if (_snapshot.Operation?.State != "running" && _pending is null && _pendingBatch is null)
                {
                    if (command.Action == "download" && !_assets.ContainsKey(command.PackageId!))
                        throw new PlatformDiagnosticsException("marketplace_refresh_required");
                    if (command.Action == "download-updates") ValidateUpdateSelection(command.PackageIds!);
                    Start(command.Action, command.PackageId, ids: command.PackageIds, forceRefresh: command.ForceRefresh);
                }
            }
            else if (command.Action == "cancel" && _snapshot.Operation is { } active && active.Id == command.OperationId)
            {
                if (active.State == "running")
                {
                    // Cancellation can complete the async job inline. Publish
                    // the request first so it cannot overwrite a terminal result.
                    SetOperation(active with { Message = "Cancelling…" });
                    _job?.Cancellation.Cancel();
                }
                else if (active.State == "review")
                {
                    if (_pending is { } pending) { ReleaseLater([pending]); _pending = null; }
                    if (_pendingBatch is { } batch) { ReleaseLater(batch.Packages); _pendingBatch = null; CompleteUnfinishedBatch("cancelled", "Download discarded."); }
                    SetOperation(active with { State = "cancelled", Review = null, Message = "Download discarded." });
                }
            }
            else if (command.Action == "install")
            {
                if (_snapshot.Operation is not { State: "review" } review || review.Id != command.OperationId ||
                    _pending is not { } pending || pending.Review.Token != command.ReviewToken || !pending.Review.Compatible ||
                    pending.Review.PublisherKeyToApprove != command.ApprovedPublisherKey ||
                    pending.Review.FullTrust && !command.ApproveFullTrust)
                    throw new PlatformDiagnosticsException("marketplace_review_required");
                _pending = null;
                Start("install", pending.Definition.Id, pending);
            }
            else if (command.Action == "install-updates")
            {
                if (_snapshot.Operation is not { Kind: "download-updates", State: "review" } review || review.Id != command.OperationId ||
                    _pendingBatch is not { } batch || _snapshot.UpdateBatch?.ReviewToken != command.ReviewToken ||
                    batch.Packages.Any(package => package.Review.FullTrust) && !command.ApproveFullTrust)
                    throw new PlatformDiagnosticsException("marketplace_review_required");
                _pendingBatch = null;
                Start("install-updates", null, batch: batch);
            }
            result = _snapshot;
        }
        // Retiring review authority is immediate. File cleanup belongs to the
        // job lifetime, never the short status/command acknowledgement.
        return ValueTask.FromResult(result);
    }

    private async ValueTask<MarketplaceSnapshot> BrowseThemesAsync(MarketplaceCommand command, CancellationToken token)
    {
        var page = await _themeFeed.BrowseAsync(command.ThemeQuery!, command.ForceRefresh, token).ConfigureAwait(false);
        return MarketplaceSnapshot.Unavailable with { Themes = page };
    }

    internal async Task<Dictionary<string, BridgeNodeRenderStyles>> PreviewThemeAsync(string key, CancellationToken token)
    {
        var theme = _themeFeed.ResolvePreview(key);
        var bytes = await _themeFeed.GetPackageAsync(theme, token).ConfigureAwait(false);
        var styles = await MarketplaceThemePreview.ReadAsync(bytes, theme.Id, theme.Version, theme.Sha256,
            _themeCatalog.Value, token, theme.Publisher, theme.Name).ConfigureAwait(false);
        return new(styles, StringComparer.Ordinal);
    }

    private async ValueTask<MarketplaceSnapshot> ThemeStatusAsync(CatalogueTheme theme, CancellationToken token)
    {
        var catalog = await Task.Run(() => _themeCatalog.Value.Discover(), token).ConfigureAwait(false);
        var installed = catalog.Themes.Any(entry => entry.CatalogId == theme.Id && entry.CatalogVersion == theme.Version && entry.IsValid);
        var settings = await new PlatformSettingsStore(_themePaths).LoadAsync(token).ConfigureAwait(false);
        var applied = installed && settings.Appearance.ThemeId == theme.Id && settings.Appearance.ThemeVersion == theme.Version;
        return MarketplaceSnapshot.Unavailable with { ThemeStatus = new(installed, applied,
            catalog.Themes.Count(entry => !entry.Descriptor.IsBuiltIn) >= ThemeCatalog.MaximumThemes) };
    }

    private void Start(string kind, string? id, PendingPackage? package = null, IReadOnlyList<string>? ids = null, PendingBatch? batch = null, bool forceRefresh = false, CatalogueTheme? theme = null)
    {
        ids = ids?.ToArray();
        var previous = _job?.Task ?? Task.CompletedTask;
        var cleanup = _cleanup;
        var job = new OwnedJob(Guid.NewGuid().ToString("N"), kind, id, CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token));
        _job = job;
        PrepareBatch(kind, ids);
        SetOperation(new(job.Id, kind, "running", id, Message: kind switch
        {
            "refresh" => "Checking available widgets…",
            "inventory" => "Refreshing installed versions…",
            "download" or "download-updates" => "Downloading for review…",
            "theme-install" => "Installing theme…",
            "theme-install-apply" => "Installing and applying theme…",
            "theme-apply" => "Applying theme…",
            _ => "Installing reviewed packages…",
        }));
        // A new job cannot clean cache files still owned by the preceding job's
        // disposal or by an expired/cancelled review.
        job.Task = Task.Run(() => RunAsync(job, package, ids, batch, previous, cleanup, forceRefresh, theme));
    }

    private async Task RunAsync(OwnedJob job, PendingPackage? package, IReadOnlyList<string>? ids, PendingBatch? batch, Task previous, Task cleanup, bool forceRefresh, CatalogueTheme? theme)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await cleanup.ConfigureAwait(false);
            job.Cancellation.Token.ThrowIfCancellationRequested();
            if (theme is not null) await InstallThemeAsync(job, theme).ConfigureAwait(false);
            else if (job.Kind == "refresh") await RefreshAsync(job, forceRefresh).ConfigureAwait(false);
            else if (job.Kind == "inventory")
            {
                UpdateInstalled((await _catalog.InspectInventoryAsync(job.Cancellation.Token).ConfigureAwait(false)).Widgets);
                Finish(job, "completed", "Installed versions refreshed.");
            }
            else if (job.Kind == "download") await DownloadAsync(job).ConfigureAwait(false);
            else if (job.Kind == "download-updates") await DownloadBatchAsync(job, ids!).ConfigureAwait(false);
            else if (job.Kind == "install-updates") await InstallBatchAsync(job, batch!).ConfigureAwait(false);
            else
            {
                var message = await InstallPackageAsync(job, package!).ConfigureAwait(false);
                lock (_gate) _notification = (new(message), _clock.GetUtcNow().AddSeconds(30));
                Finish(job, "completed", message);
            }
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            FinishFailedJob(job, "cancelled", theme is null
                ? "Operation cancelled. Any version already saved remains available in Widgets."
                : "Theme operation cancelled. A saved version is available in Appearance.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { FinishFailedJob(job, "failed", Friendly(error)); }
        finally
        {
            if (package is not null) await package.Download.DisposeAsync().ConfigureAwait(false);
            if (batch is not null) foreach (var item in batch.Packages) await item.Download.DisposeAsync().ConfigureAwait(false);
            job.Cancellation.Dispose();
        }
    }

    private async Task InstallThemeAsync(OwnedJob job, CatalogueTheme theme)
    {
        var token = job.Cancellation.Token;
        var bytes = await _themeFeed.GetPackageAsync(theme, token).ConfigureAwait(false);
        var inspection = await MarketplaceThemePreview.InspectAsync(bytes, theme.Id, theme.Version, theme.Sha256, token).ConfigureAwait(false);
        if (inspection.Manifest.Publisher != theme.Publisher || inspection.Manifest.Name != theme.Name)
            throw new InvalidDataException("The catalogue listing differs from the package.");
        var directory = Path.Combine(_themePaths.ThemesDirectory, theme.Id, theme.Version);
        if (job.Kind != "theme-apply")
        {
            try { await ThemePackage.InstallAsync(inspection, _themePaths.RootDirectory, token).ConfigureAwait(false); }
            catch (ThemePackageException error) when (error.Code == "version_exists")
            {
                await ThemePackage.VerifyInstalledAsync(directory, inspection, token).ConfigureAwait(false);
            }
        }
        if (job.Kind is "theme-apply" or "theme-install-apply")
        {
            var policy = new ThemeCatalogMutationPolicy(new PlatformSettingsStore(_themePaths), _themeCatalog.Value);
            await policy.SelectVerifiedAsync(theme.Id, theme.Version,
                ct => ThemePackage.VerifyInstalledAsync(directory, inspection, ct), token).ConfigureAwait(false);
        }
        Finish(job, "completed", job.Kind == "theme-install" ? $"{theme.Name} installed." : $"{theme.Name} applied.");
    }

    private async Task RefreshAsync(OwnedJob job, bool forceRefresh)
    {
        var installed = await _catalog.InspectInventoryAsync(job.Cancellation.Token).ConfigureAwait(false);
        UpdateInstalled(installed.Widgets);
        var metadata = await _releaseCache.GetAsync(forceRefresh, job.Cancellation.Token).ConfigureAwait(false);
        if (metadata.Failed)
        {
            Finish(job, "failed", metadata.Message);
            return; // Do not replace usable availability with an incomplete traversal.
        }
        var releases = metadata.Releases;
        var selected = new Dictionary<string, ReleaseAsset>(StringComparer.Ordinal);
        foreach (var definition in _definitions)
        {
            var prefix = definition.Id + "-";
            var candidates = releases.SelectMany(release => release.Assets
                .Where(asset => asset.Name.StartsWith(prefix, StringComparison.Ordinal) && asset.Name.EndsWith(".wrwidget", StringComparison.Ordinal))
                .Select(asset => new { release, asset, version = asset.Name[prefix.Length..^9] }))
                .Where(item => Version.TryParse(item.version, out _))
                .Select(item => new ReleaseAsset(item.release, item.asset, Version.Parse(item.version)))
                .OrderByDescending(item => item.Version).ToArray();
            if (candidates.Length != 0) selected.Add(definition.Id, candidates[0]);
        }
        lock (_gate)
        {
            if (!Current(job)) return;
            job.Cancellation.Token.ThrowIfCancellationRequested();
            // A bounded scan cannot prove an older release was removed. Retain only known curated
            // packages, never arbitrary releases; a complete scan remains authoritative for removals.
            var retained = new HashSet<string>(StringComparer.Ordinal);
            if (metadata.Truncated)
                foreach (var definition in _definitions)
                    if (_assets.TryGetValue(definition.Id, out var previous) &&
                        (!selected.TryGetValue(definition.Id, out var current) || previous.Version > current.Version))
                    {
                        selected[definition.Id] = previous with { Release = previous.Release with { Assets = [previous.Asset], Notes = "" } };
                        retained.Add(definition.Id);
                    }
            _assets.Clear(); foreach (var pair in selected) _assets.Add(pair.Key, pair.Value);
            _snapshot = _snapshot with { Revision = _snapshot.Revision + 1, CheckedAtUtc = metadata.CheckedAtUtc,
                Items = _snapshot.Items.Select(item => selected.TryGetValue(item.Id, out var asset)
                    ? item with { AvailableVersion = asset.Version.ToString(), DownloadBytes = asset.Asset.Size, IsPrerelease = asset.Release.Prerelease,
                        RetainedAvailability = retained.Contains(item.Id),
                        AvailableVersionSaved = installed.Widgets.FirstOrDefault(w => w.Id == item.Id)?.Versions.Contains(asset.Version) == true }
                    : item with { AvailableVersion = null, DownloadBytes = null, IsPrerelease = false, AvailableVersionSaved = false, RetainedAvailability = false }).ToArray() };
            Finish(job, "completed", metadata.Message + (retained.Count == 0 ? "" :
                $" {retained.Count} widgets retain previously checked release information outside this window."));
        }
    }

    private async Task DownloadAsync(OwnedJob job)
    {
        using var releases = new GitHubReleaseClient(_http);
        var package = await DownloadPackageAsync(job, job.PackageId!, cleanCache: true, releases).ConfigureAwait(false);
        lock (_gate)
        {
            if (Current(job) && !job.Cancellation.IsCancellationRequested)
            {
                _pending = package;
                SetOperation(_snapshot.Operation! with { State = "review", Review = package.Review,
                    Message = "Download verified. Review the package before installing; nothing has been installed." });
                return;
            }
        }
        await package.Download.DisposeAsync().ConfigureAwait(false);
        job.Cancellation.Token.ThrowIfCancellationRequested();
    }

    private async Task<PendingPackage> DownloadPackageAsync(OwnedJob job, string packageId, bool cleanCache, GitHubReleaseClient releases)
    {
        ReleaseAsset asset;
        lock (_gate) asset = _assets[packageId];
        var definition = _definitions.Single(d => d.Id == packageId);
        var source = new GitHubPackageSource(Repository, asset.Release.Tag, asset.Asset.Name);
        var hash = await releases.ResolveDigestAsync(source, asset.Release, job.Cancellation.Token).ConfigureAwait(false);
        var downloadRoot = Path.Combine(_catalog.Root, ".marketplace-downloads");
        if (cleanCache) CleanDownloadCache(downloadRoot);
        RemotePackageDownloader.DownloadedPackage? downloaded = null;
        try
        {
            using (var downloader = new RemotePackageDownloader(_http, new() { TemporaryDirectoryRoot = downloadRoot, MaximumBytes = WidgetPackageLimits.MaximumDownloadBytes }))
                downloaded = await downloader.DownloadAsync(RemotePackageSource.Resolve(source.ToString())!, hash, job.Cancellation.Token,
                    progress: (received, total) =>
                    {
                        lock (_gate) if (Current(job))
                            SetOperation(_snapshot.Operation! with { DownloadedBytes = received, TotalBytes = total });
                    }).ConfigureAwait(false);
            var inspection = await _catalog.CreateInstaller().ValidateAsync(downloaded.PackageStream, job.Cancellation.Token).ConfigureAwait(false);
            if (inspection.Id != definition.Id || inspection.Manifest.Publisher != definition.Publisher || inspection.Version != asset.Version)
                throw new WidgetPackageException("marketplace_identity_changed", "The package does not match its catalogue listing.");
            var installed = (await _catalog.DiscoverAsync(job.Cancellation.Token).ConfigureAwait(false)).Widgets.SingleOrDefault(w => w.Id == definition.Id);
            WidgetRail.WidgetCatalog.WidgetCatalog.CheckReviewedSigner(installed?.ActiveVersion, inspection);
            var needsKey = await _catalog.NeedsSignerApprovalAsync(inspection, job.Cancellation.Token).ConfigureAwait(false);
            if (needsKey && installed != null)
                throw new WidgetPackageException("marketplace_review_changed", "The installed publisher changed.");
            var compatibility = WidgetHostCompatibility.Evaluate(inspection.Manifest);
            var required = inspection.Manifest.Permissions.ToArray();
            var optional = inspection.Manifest.OptionalPermissions.ToArray();
            var compatible = compatibility.IsSupported && required.All(c => PlatformCapabilities.TryGet(c, out _));
            var explanation = compatible ? "Compatible with this WidgetRail host and architecture." : compatibility.IsSupported
                ? "This widget requires host capabilities that are not available in this build." : compatibility.Message;
            if (installed is not null && (installed.ActiveVersion.Manifest.Publisher != definition.Publisher ||
                WidgetManifestTrust.Resolve(installed.ActiveVersion.Manifest) != WidgetManifestTrust.Resolve(inspection.Manifest)))
            { compatible = false; explanation = "The installed widget has a different publisher or execution model. Manage it in Widgets first."; }
            if (installed is not null && (inspection.Version <= installed.ActiveVersion.Version))
            { compatible = false; explanation = "This version is already selected, or the selected version is newer."; }
            if (compatible && WidgetRail.WidgetCatalog.WidgetCatalog.SigningChangeNotice(installed?.ActiveVersion, inspection) is { } notice)
                explanation = notice;
            var previous = installed?.ActiveVersion.Manifest;
            var known = (previous?.Permissions ?? []).Concat(previous?.OptionalPermissions ?? []).ToHashSet(StringComparer.Ordinal);
            var review = new MarketplaceReview(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), definition.Id, definition.Name,
                inspection.Version.ToString(), installed?.ActiveVersion.Version.ToString(),
                WidgetManifestTrust.Resolve(inspection.Manifest) == WidgetExecutionTrust.FullTrustCurrentUser,
                compatible, explanation, required, optional, required.Concat(optional).Where(p => !known.Contains(p)).ToArray(),
                Convert.ToHexString(downloaded.Sha256))
            {
                PublisherKeyToApprove = needsKey ? inspection.SignerFingerprint : null,
            };
            job.Cancellation.Token.ThrowIfCancellationRequested();
            var pending = new PendingPackage(definition, downloaded, review, source, installed?.ActiveVersion.ContentDigest, _clock.GetUtcNow().AddMinutes(10));
            downloaded = null;
            return pending;
        }
        finally { if (downloaded is not null) await downloaded.DisposeAsync().ConfigureAwait(false); }
    }

    private async Task<string> InstallPackageAsync(OwnedJob job, PendingPackage package)
    {
        var approval = package.Review.FullTrust ? WidgetPackageTrustApproval.FullTrustCurrentUser : WidgetPackageTrustApproval.None;
        async Task AdmitReviewedBaseline(WidgetPackageInspection incoming, CancellationToken token)
        {
            if (incoming.Id != package.Review.PackageId || incoming.Version.ToString() != package.Review.Version ||
                incoming.Manifest.Publisher != package.Definition.Publisher)
                throw new WidgetPackageException("marketplace_review_changed", "The reviewed package changed.");
            // Invoked under the catalog mutation lock. Permission deltas and
            // version review cannot be reused after another actor changes the
            // selected installation, even if the incoming version is newer.
            var current = (await _catalog.DiscoverAsync(token).ConfigureAwait(false)).Widgets.SingleOrDefault(w => w.Id == package.Definition.Id);
            if (current?.ActiveVersion.Version.ToString() != package.Review.InstalledVersion ||
                current?.ActiveVersion.ContentDigest != package.InstalledDigest)
                throw new WidgetPackageException("marketplace_review_changed", "The reviewed installation changed.");
        }
        await using var settings = new BridgeWidgetSettingsTransfer(_stateRoot, _consent, _registry, _reload);
        InstalledWidgetVersion installed;
        if (package.Review.InstalledVersion is not null)
        {
            var idHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package.Definition.Id)));
            installed = await _catalog.UpdateFromFileAsync(package.Download.PackageStream, idHash, approval,
                AdmitReviewedBaseline, job.Cancellation.Token, settings.PrepareAsync, settings.CompleteAsync).ConfigureAwait(false);
        }
        // Only the exact fingerprint retained with this review can enroll a key.
        // InstallReviewedAsync rechecks the verified signature and pin under the catalogue lock.
        else installed = await _catalog.InstallReviewedAsync(package.Download.PackageStream, AdmitReviewedBaseline,
            job.Cancellation.Token, approval, package.Review.PublisherKeyToApprove).ConfigureAwait(false);
        lock (_gate) _snapshot = _snapshot with { Revision = _snapshot.Revision + 1,
            Items = _snapshot.Items.Select(item => item.Id == installed.Id
                ? item with { InstalledVersion = installed.Version.ToString() } : item).ToArray() };
        // A durable publication is never relabelled cancelled by a late request.
        var message = package.Review.InstalledVersion is null
            ? "Widget installed and enabled. Permissions will be requested when needed."
            : "Widget updated. Your widget settings and enabled state were kept. Permissions are requested when needed.";
        using var sourceWarning = new StringWriter();
        await PackageSources.SaveAsync(_catalog.Root, "widget", new(installed.Id, installed.Version.ToString(), installed.Manifest.Publisher,
            package.Source.ToString(), package.Review.Sha256, installed.ContentDigest), sourceWarning, CancellationToken.None).ConfigureAwait(false);
        if (sourceWarning.GetStringBuilder().Length != 0)
            message += " Its CLI update-source metadata could not be saved; catalogue updates remain available.";
        try
        {
            await settings.ReloadAsync().ConfigureAwait(false);
            UpdateInstalled((await _catalog.InspectInventoryAsync(CancellationToken.None).ConfigureAwait(false)).Widgets);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { message = "The package was installed, but the widget list could not refresh. Open Widgets in Settings and refresh."; }
        return message;
    }

    private void UpdateInstalled(IReadOnlyList<WidgetInventoryEntry> widgets)
    {
        lock (_gate) _snapshot = _snapshot with { Revision = _snapshot.Revision + 1,
            Items = _snapshot.Items.Select(item => item with
            { InstalledVersion = widgets.FirstOrDefault(w => w.Id == item.Id)?.SelectedVersion.ToString(),
                AvailableVersionSaved = Version.TryParse(item.AvailableVersion, out var available) &&
                    widgets.FirstOrDefault(w => w.Id == item.Id)?.Versions.Contains(available) == true }).ToArray() };
    }
    internal PlatformWidgetPackageNotification TakeNotification()
    {
        lock (_gate)
        {
            var notification = _notification; _notification = null;
            return notification is { } value && value.Expires > _clock.GetUtcNow() ? value.Value : PlatformWidgetPackageNotification.Empty;
        }
    }
    private bool Current(OwnedJob job) => !_disposed && ReferenceEquals(_job, job);
    private void SetOperation(MarketplaceOperation operation) => _snapshot = _snapshot with { Revision = _snapshot.Revision + 1, Operation = operation };
    private void Finish(OwnedJob job, string state, string message)
    { lock (_gate) if (Current(job)) SetOperation(_snapshot.Operation! with { State = state, Review = null, Message = message }); }

    private static string Friendly(Exception error) => error switch
    {
        ThemePackageException { Code: "too_many_themes" } => "All 128 theme slots are in use. Remove a version in Appearance to install another.",
        ThemePackageException { Code: "version_conflict" } => "The installed version differs from this listing. Review it in Appearance.",
        ThemePackageException or InvalidDataException => "The theme did not match its verified package.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } =>
            "This package is unavailable from the catalogue. Try again later.",
        HttpRequestException or TaskCanceledException => "The catalogue download could not finish. Try again when connected.",
        DistributionOperationException e when e.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) => "GitHub's request limit was reached. Try again later.",
        DistributionOperationException e when e.Message.Contains("SHA-256", StringComparison.Ordinal) => "The download failed its SHA-256 check. Refresh the catalogue before retrying.",
        DistributionOperationException e when e.Message.Contains("download limit", StringComparison.Ordinal) => "This package exceeds the catalogue download limit. Obtain a smaller compatible package from its author.",
        DistributionUsageException => "This release has no usable checksum or package source. It cannot be installed from the catalogue.",
        DistributionOperationException => "The download or release check failed. Check your connection and try again.",
        WidgetPackageException { Code: "permission_store_full" } => "The permission store is full. The previous version remains selected. Review widget permissions in Settings.",
        WidgetPackageException { Code: "update_selection_failed" } => "The new version was saved, but could not be selected. The previous version remains selected. Check storage access, then retry the update.",
        WidgetPackageException { Code: "browser_profile_invalid" } => "WidgetRail could not read this widget’s browser profile record. Restore the record from a backup before retrying.",
        WidgetPackageException { Code: "install_activation_failed" } => "The widget was saved, but could not be enabled. Open Widgets in Settings to finish installation.",
        WidgetPackageException { Code: "package_incompatible" } => "This widget is not compatible with this WidgetRail version.",
        WidgetPackageException { Code: "retained_version_mismatch" } => "The saved version differs from the reviewed update. Its files were not changed.",
        WidgetPackageException { Code: "update_not_newer" } => "The installed version changed. Refresh the catalogue and review again.",
        WidgetPackageException { Code: "invalid_delegation" } => "The publisher authorization is invalid. Get a fresh package from the original publisher.",
        WidgetPackageException { Code: "retired_signer" } => "This release key has been retired. Get the latest update from the original publisher.",
        WidgetPackageException { Code: "signer_update_required" } => "Use Update from file on the installed widget to review the replacement key.",
        WidgetPackageException { Code: "widget_signer_changed" } => "The update uses a different signing key. Keep the current version and contact the original publisher.",
        WidgetPackageException { Code: "widget_owner_changed" } => "This unsigned installation cannot be upgraded to a signed widget in place.",
        WidgetPackageException { Code: "unsigned_widget" } => "This version is unsigned. Check the original listing for a signed version.",
        WidgetPackageException { Code: "widget_signer_approval_required" } => "Download the widget again and review its publisher key in Catalogue.",
        WidgetPackageException { Code: "invalid_signature" } => "The signature is invalid. Download the package again from its original source.",
        WidgetPackageException { Code: "official_signer_required" } => "A trusted WidgetRail release key is required. Check for a WidgetRail update.",
        WidgetPackageException { Code: "marketplace_review_changed" } => "The selected widget version changed after review. Refresh and download again to review its current permissions.",
        WidgetPackageException => "The package could not be installed or validated. Review its compatibility and your installed versions.",
        _ => "The operation could not complete. Check available disk space and try again.",
    };

    private static void CleanDownloadCache(string root)
    {
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Unsafe cache.");
        foreach (var directory in Directory.EnumerateDirectories(root).Take(65))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            var file = Path.Combine(directory, "package.wrwidget");
            try
            {
                if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) File.Delete(file);
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (Directory.EnumerateDirectories(root).Take(4).Count() >= 4) throw new IOException("Download cache is in use.");
    }

    public async ValueTask DisposeAsync()
    {
        OwnedJob? job; Task cleanup;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; job = _job;
            if (_pending is { } pending) { ReleaseLater([pending]); _pending = null; }
            if (_pendingBatch is { } batch) { ReleaseLater(batch.Packages); _pendingBatch = null; }
            cleanup = _cleanup;
        }
        _lifetime.Cancel();
        if (job is not null) await job.Task.ConfigureAwait(false);
        await cleanup.ConfigureAwait(false);
        _releaseCache.Dispose();
        await _themeFeed.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
    private sealed record ReleaseAsset(GitHubRelease Release, GitHubAsset Asset, Version Version);
    private sealed record PendingPackage(CuratedWidget Definition, RemotePackageDownloader.DownloadedPackage Download, MarketplaceReview Review, GitHubPackageSource Source, string? InstalledDigest, DateTimeOffset Expires);
    private sealed class OwnedJob(string id, string kind, string? packageId, CancellationTokenSource cancellation)
    {
        internal string Id { get; } = id;
        internal string Kind { get; } = kind;
        internal string? PackageId { get; } = packageId;
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal Task Task { get; set; } = Task.CompletedTask;
    }
}
