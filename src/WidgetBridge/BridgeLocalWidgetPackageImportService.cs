using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

internal sealed class BridgeLocalWidgetPackageImportService : IAsyncDisposable
{
    private const int MaximumOperationIdLength = 64;
    private const int MaximumPackagePathLength = 32_767;
    private readonly object _gate = new();
    private readonly WidgetCatalog.WidgetCatalog _catalog;
    private readonly Func<BridgeLocalWidgetPackageOrigin, IDisposable> _admit;
    private readonly Func<CancellationToken, Task> _reload;
    private readonly Func<CancellationToken, Task> _beforePublish;
    private readonly Func<BridgeLocalWidgetPackageInstallCompleted, Task> _completed;
    private readonly Func<string, Stream> _openPackage;
    private readonly string _stateRoot;
    private readonly ConsentStore _consent;
    private readonly BridgeClientRegistry? _registry;
    private ActiveInstall? _active;
    private (string Runtime, PlatformWidgetPackageNotification Value, DateTimeOffset Expires)? _notification;
    private bool _disposed;

    internal BridgeLocalWidgetPackageImportService(
        BridgeClientRegistry registry,
        WidgetCatalog.WidgetCatalog catalog,
        BridgeCatalogMonitor monitor,
        Func<BridgeLocalWidgetPackageInstallCompleted, Task> completed,
        Func<string, Stream>? openPackage = null, string? stateRoot = null, ConsentStore? consent = null)
        : this(
            catalog,
            origin => registry.AdmitLocalWidgetPackageImport(origin),
            cancellationToken => monitor.ReloadNowAsync(cancellationToken),
            completed,
            openPackage,
            beforePublish: null, stateRoot: stateRoot, registry: registry, consent: consent)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(monitor);
    }

    internal BridgeLocalWidgetPackageImportService(
        WidgetCatalog.WidgetCatalog catalog,
        Func<BridgeLocalWidgetPackageOrigin, IDisposable> admit,
        Func<CancellationToken, Task> reload,
        Func<BridgeLocalWidgetPackageInstallCompleted, Task> completed,
        Func<string, Stream>? openPackage,
        Func<CancellationToken, Task>? beforePublish, string? stateRoot = null, BridgeClientRegistry? registry = null, ConsentStore? consent = null)
    {
        _stateRoot = stateRoot ?? Path.Combine(catalog.Root, "widget-state");
        _registry = registry;
        _consent = consent ?? new ConsentStore(Path.Combine(Path.GetDirectoryName(_stateRoot)!, "consent"));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        _reload = reload ?? throw new ArgumentNullException(nameof(reload));
        _completed = completed ?? throw new ArgumentNullException(nameof(completed));
        _openPackage = openPackage ?? OpenPackageWithoutFollowingReparsePoints;
        _beforePublish = beforePublish ?? (_ => Task.CompletedTask);
    }

    internal PlatformWidgetPackageNotification TakeNotification(string runtimeGeneration)
    {
        lock (_gate)
        {
            if (_notification is not { } pending) return PlatformWidgetPackageNotification.Empty;
            if (pending.Expires <= DateTimeOffset.UtcNow) { _notification = null; return PlatformWidgetPackageNotification.Empty; }
            if (pending.Runtime != runtimeGeneration) return PlatformWidgetPackageNotification.Empty;
            _notification = null;
            return pending.Value;
        }
    }

    internal bool Active { get { lock (_gate) return _active is not null; } }

    internal void Start(
        BridgeLocalWidgetPackageInstallRequest request,
        CancellationToken sessionCancellation)
    {
        ValidateRequest(request);
        using (_admit(request.Origin)) { }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is not null)
                throw new BridgeProtocolException(
                    "A local widget package install is already active.");
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                sessionCancellation);
            var active = new ActiveInstall(request, cancellation);
            _active = active;
            active.Task = Task.Run(() => RunAsync(active));
        }
    }

    internal bool Cancel(string operationId)
    {
        if (!ValidOperationId(operationId)) return false;
        lock (_gate)
        {
            if (_active is null || !string.Equals(
                    _active.Request.OperationId, operationId, StringComparison.Ordinal))
                return false;
            _active.Cancellation.Cancel();
            return true;
        }
    }

    internal bool Approve(string operationId, bool approved)
    {
        if (!ValidOperationId(operationId)) return false;
        lock (_gate)
        {
            if (_active is not { } active || active.Approval is not { } decision ||
                active.Request.OperationId != operationId || active.Cancellation.IsCancellationRequested) return false;
            return decision.TrySetResult(approved);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? task;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _active?.Cancellation.Cancel();
            task = _active?.Task;
        }
        if (task is not null)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private async Task RunAsync(ActiveInstall active)
    {
        BridgeLocalWidgetPackageInstallCompleted result;
        try
        {
            await using var package = _openPackage(active.Request.PackagePath);
            var inspection = await _catalog.CreateInstaller().ValidateAsync(package, active.Cancellation.Token).ConfigureAwait(false);
            var trustApproval = WidgetPackageTrustApproval.None;
            var updating = !string.IsNullOrEmpty(active.Request.Origin.UpdateTargetHash);
            var previousSelection = updating || inspection.SignerFingerprint != null
                ? (await _catalog.DiscoverAsync(active.Cancellation.Token).ConfigureAwait(false)).Widgets
                    .SingleOrDefault(item => item.Id == inspection.Id)?.ActiveVersion
                : null;
            WidgetRail.WidgetCatalog.WidgetCatalog.CheckReviewedSigner(previousSelection, inspection);
            var reviewedSource = previousSelection?.ContentDigest;
            var needsSigner = await _catalog.NeedsSignerApprovalAsync(inspection, active.Cancellation.Token).ConfigureAwait(false);
            var firstSigner = !updating && needsSigner ? inspection.SignerFingerprint : null;
            var fullTrust = WidgetManifestTrust.Resolve(inspection.Manifest) == WidgetExecutionTrust.FullTrustCurrentUser;
            if (fullTrust || updating || firstSigner != null)
            {
                using (_admit(active.Request.Origin)) { }
                var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate) active.Approval = decision;
                await _completed(new(active.Request.OperationId, "approval-required", inspection.Id,
                    inspection.Version.ToString(),
                    (WidgetRail.WidgetCatalog.WidgetCatalog.SigningChangeNotice(previousSelection, inspection) is { } notice ? notice + "\n\n" : "") +
                    (firstSigner == null ? "" :
                        $"First install. Compare this publisher key with the author's published fingerprint before trusting future updates.\n{firstSigner}\n\n") +
                    (fullTrust ? "This widget can access your files, network, and other apps with your Windows account’s permissions. It is not sandboxed, and its publisher is not verified. Only continue if you trust where you downloaded it." : "This widget runs in WidgetRail’s sandbox.") +
                    (updating ? "\n\nYour widget settings will be kept. Existing permission decisions are kept for matching permissions; new permissions need approval." : "\n\nNew widgets will be enabled. Permissions are requested when needed."))).ConfigureAwait(false);
                bool approved;
                try { approved = await decision.Task.WaitAsync(TimeSpan.FromMinutes(2), active.Cancellation.Token).ConfigureAwait(false); }
                catch (TimeoutException) { throw new WidgetPackageException("approval_expired", "Widget review expired. Choose the package again."); }
                finally { lock (_gate) active.Approval = null; }
                if (!approved) { active.Cancellation.Cancel(); active.Cancellation.Token.ThrowIfCancellationRequested(); }
                if (fullTrust) trustApproval = WidgetPackageTrustApproval.FullTrustCurrentUser;
            }
            async Task AdmitUpdate(WidgetPackageInspection inspection, CancellationToken token)
            {
                await _beforePublish(token).ConfigureAwait(false);
                using var admission = _admit(active.Request.Origin);
            }
            await using var settings = new BridgeWidgetSettingsTransfer(_stateRoot, _consent, _registry, _reload);
            async Task KeepReviewedSettings(InstalledWidgetVersion previous, InstalledWidgetVersion replacement, CancellationToken token)
            {
                if (reviewedSource is null || previous.ContentDigest != reviewedSource)
                    throw new WidgetPackageException("update_review_changed", "The installed widget changed. Review the update again.");
                await settings.PrepareAsync(previous, replacement, token).ConfigureAwait(false);
            }
            var installed = updating
                ? await _catalog.UpdateFromFileAsync(package, active.Request.Origin.UpdateTargetHash!, trustApproval, AdmitUpdate, active.Cancellation.Token, KeepReviewedSettings, settings.CompleteAsync).ConfigureAwait(false)
                : await _catalog.InstallReviewedAsync(package, AdmitUpdate, active.Cancellation.Token, trustApproval, firstSigner).ConfigureAwait(false);
            // Publication is the operation's linearization point. Once the
            // catalog commit returns, a late overlay/session cancellation may
            // not relabel the durable install as cancelled.
            var message = updating ? "Widget updated. Your widget settings and enabled state were kept. Permissions are requested when needed."
                : "Widget installed. New widgets are enabled; permissions will be requested when needed. Existing widget preferences are preserved.";
            try { await settings.ReloadAsync().ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { message = "The widget was installed, but the widget list could not refresh. Open Widgets in Settings and refresh."; }
            result = new(
                active.Request.OperationId,
                "installed",
                installed.Id,
                installed.Version.ToString(),
                message);
        }
        catch (OperationCanceledException) when (active.Cancellation.IsCancellationRequested)
        {
            result = new(
                active.Request.OperationId, "cancelled", "", "",
                "Local widget package install was cancelled.");
        }
        catch (WidgetPackageException exception)
        {
            result = Failure(active.Request.OperationId, exception.Code);
        }
        catch (BridgeProtocolException)
        {
            result = Failure(active.Request.OperationId, "stale_origin");
        }
        catch (Exception exception) when (exception is IOException or
                                                  UnauthorizedAccessException or
                                                  Win32Exception or
                                                  InvalidDataException)
        {
            result = Failure(active.Request.OperationId, "source_unavailable");
        }
        catch (Exception)
        {
            result = Failure(active.Request.OperationId, "install_failed");
        }

        if (result.Status != "cancelled")
        {
            lock (_gate) _notification = (active.Request.Origin.RuntimeGeneration,
                new(result.Message, result.Status == "failed"), DateTimeOffset.UtcNow.AddSeconds(15));
        }
        try { await _completed(result).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or
                                                  OperationCanceledException or
                                                  ObjectDisposedException or
                                                  InvalidOperationException or
                                                  BridgeProtocolException)
        {
            // The native pipe is the only consumer. Session teardown can close
            // it while the background operation is publishing its terminal
            // result; losing that event must not fail bridge disposal.
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, active)) _active = null;
            }
            active.Cancellation.Dispose();
        }
    }

    private static BridgeLocalWidgetPackageInstallCompleted Failure(
        string operationId,
        string code)
    {
        var safeCode = code is { Length: > 0 and <= 64 } &&
            code.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
                ? code
                : "install_failed";
        return new(
            operationId, "failed", "", "",
            safeCode switch
            {
                "invalid_delegation" => "The publisher authorization is invalid. Get a fresh package from the original publisher.",
                "retired_signer" => "This release key has been retired. Get the latest update from the original publisher.",
                "signer_update_required" => "Use Update from file on the installed widget to review the replacement key.",
                "widget_signer_changed" => "This package uses a different signing key. Keep your current version and ask the original publisher for a matching file.",
                "widget_owner_changed" => "The installed widget is unsigned. Install the signed version separately with fresh settings.",
                "unsigned_widget" => "This widget is unsigned. Ask the original publisher for a signed package.",
                "invalid_signature" => "The widget signature is missing or invalid. Get a fresh copy from the original publisher.",
                "official_signer_required" => "This package requires a trusted WidgetRail release key. Check for a WidgetRail update.",
                "invalid_archive" => "This file is not a valid widget package. Download the .wrwidget file again and retry.",
                "source_unavailable" => "The selected file is no longer available or cannot be read. Choose it again.",
                "approval_expired" => "Widget review expired. Choose the package again. Nothing was installed.",
                "update_wrong_widget" => "Choose an update file for the selected widget. Nothing was changed.",
                "retained_version_mismatch" => "The saved version differs from this update. Its files were not changed.",
                "update_not_newer" => "Choose a version newer than the currently selected version.",
                "update_review_changed" => "The installed widget changed. Review the update again. Nothing was installed.",
                "update_publisher_changed" or "update_trust_changed" => "This update changes the publisher or execution permissions. It was not installed.",
                "update_incompatible" => "This update needs a different WidgetRail version. Your current widget is unchanged.",
                "permission_store_full" => "The permission store is full. The previous version remains selected. Review widget permissions in Settings.",
                "settings_transfer_failed" or "settings_transfer_busy" => "Widget settings could not be kept. The current version is still selected. Try again, or check local-data diagnostics.",
                "update_selection_failed" => "The new version was saved, but could not be selected. The previous version remains selected. Check storage access, then retry the update.",
                "browser_profile_invalid" => "WidgetRail could not read this widget’s browser profile record. Restore the record from a backup before retrying.",
                "install_activation_failed" => "The widget was saved, but could not be enabled. Open Widgets in Settings to finish installation.",
                "package_incompatible" => "This widget needs a different WidgetRail version. Nothing was installed.",
                _ => $"Local widget package install failed ({safeCode}).",
            });
    }

    private static void ValidateRequest(BridgeLocalWidgetPackageInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Origin);
        if (request.Origin.UpdateTargetHash is { Length: > 0 } target &&
            (target.Length != 64 || !target.All(char.IsAsciiHexDigit)))
            throw new BridgeProtocolException("Widget update target is invalid.");
        if (!ValidOperationId(request.OperationId))
            throw new BridgeProtocolException("Local widget package operation ID is invalid.");
        if (string.IsNullOrWhiteSpace(request.PackagePath) ||
            request.PackagePath.Length > MaximumPackagePathLength ||
            request.PackagePath.IndexOf('\0') >= 0 ||
            !Path.IsPathFullyQualified(request.PackagePath) ||
            !Path.GetExtension(request.PackagePath).Equals(
                ".wrwidget", StringComparison.OrdinalIgnoreCase))
            throw new BridgeProtocolException("Local widget package selection is invalid.");
    }

    private static bool ValidOperationId(string? value) =>
        value is { Length: > 0 and <= MaximumOperationIdLength } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    private static Stream OpenPackageWithoutFollowingReparsePoints(string path)
    {
        var handle = CreateFileW(
            path,
            0x80000000,
            0,
            IntPtr.Zero,
            3,
            0x00200000 | 0x08000000,
            IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!GetFileInformationByHandleEx(
                    handle, 9, out var info, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            const uint directory = 0x10;
            const uint reparsePoint = 0x400;
            if ((info.FileAttributes & (directory | reparsePoint)) != 0)
                throw new IOException("The selected package is not a regular file.");
            return new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        internal uint FileAttributes;
        internal uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int informationClass,
        out FileAttributeTagInfo information,
        uint bufferSize);

    private sealed class ActiveInstall(
        BridgeLocalWidgetPackageInstallRequest request,
        CancellationTokenSource cancellation)
    {
        internal BridgeLocalWidgetPackageInstallRequest Request { get; } = request;
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal Task? Task { get; set; }
        internal TaskCompletionSource<bool>? Approval { get; set; }
    }
}
