using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;
using CatalogService = WidgetRail.WidgetCatalog.WidgetCatalog;

namespace WidgetRail.WrailCli;

internal static class DevCommand
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var parsed = new CommandArguments(
            args, ["--host", "--installation-root", "--configuration", "--build-timeout-seconds", "--debounce-ms", "--log"], ["--inspect"]);
        if (parsed.Positionals.Count != 1)
            throw new CliUsageException(
                "Usage: wrail dev <widget-directory|widget.csproj|file.wrwidget> " +
                "[--host <OverlayFrontend.WinUI.exe>] [--installation-root <directory>] [--configuration <name>] " +
                "[--build-timeout-seconds <10-600>] [--debounce-ms <50-2000>] [--log <new-file>] [--inspect]");

        var configuration = parsed.Option("--configuration") ?? "Debug";
        if (configuration.Length is < 1 or > 64 ||
            configuration.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_'))
            throw new CliUsageException("--configuration must be a simple 1-64 character name.");
        var timeout = ParseBoundedInt(parsed.Option("--build-timeout-seconds"), 120, 10, 600,
            "--build-timeout-seconds");
        var debounce = ParseBoundedInt(parsed.Option("--debounce-ms"), 250, 50, 2_000,
            "--debounce-ms");
        var source = DevWidgetSource.Discover(parsed.Positionals[0]);
        var host = DevHostLocator.Resolve(parsed.Option("--host"), parsed.Option("--installation-root"));

        using var log = parsed.Option("--log") is { } logPath
            ? new DevDiagnosticLog(logPath, error) : null;
        if (log is not null)
        {
            output = log.Wrap(output, "info");
            error = log.Wrap(error, "error");
        }

        await output.WriteLineAsync($"Development widget: {source.DisplayPath}");
        await output.WriteLineAsync($"Overlay host: {host}");
        await output.WriteLineAsync("Development mode uses the widget's declared execution model and an isolated temporary catalog.");
        await output.WriteLineAsync("Press Ctrl+C to stop; the temporary catalog and worker processes will be removed.");

        await using var session = new DevSession(
            source, host, configuration, TimeSpan.FromSeconds(timeout),
            TimeSpan.FromMilliseconds(debounce), output, error, inspect: parsed.HasFlag("--inspect"));
        await session.RunAsync(cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static int ParseBoundedInt(string? value, int fallback, int minimum, int maximum, string name)
    {
        if (value is null) return fallback;
        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            throw new CliUsageException($"{name} must be between {minimum} and {maximum}.");
        return parsed;
    }
}

internal enum DevWidgetSourceKind { Project, PackageDirectory, PackageArchive }

internal sealed record DevWidgetSource(
    DevWidgetSourceKind Kind,
    string DisplayPath,
    string Root,
    string? ProjectPath,
    string? ArchivePath)
{
    public static DevWidgetSource Discover(string requested)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requested);
        var path = Path.GetFullPath(requested);
        if (File.Exists(path) &&
            Path.GetExtension(path).Equals(".wrwidget", StringComparison.OrdinalIgnoreCase))
        {
            RejectReparse(path);
            return new(DevWidgetSourceKind.PackageArchive, path,
                Path.GetDirectoryName(path)!, null, path);
        }

        string root;
        string? selectedProject = null;
        if (File.Exists(path) && Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            RejectReparse(path);
            selectedProject = path;
            root = Path.GetDirectoryName(path)!;
        }
        else if (Directory.Exists(path))
        {
            RejectReparse(path);
            root = Path.TrimEndingDirectorySeparator(path);
        }
        else
        {
            throw new CliUsageException($"Development source does not exist: {path}");
        }

        var manifest = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifest))
            throw new CliUsageException($"Widget source is missing root-level manifest.json: {root}");
        RejectReparse(manifest);
        if (selectedProject is null)
        {
            var projects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.TopDirectoryOnly)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (projects.Length > 1)
                throw new CliUsageException(
                    "Widget directory contains multiple projects; pass the intended .csproj explicitly.");
            selectedProject = projects.SingleOrDefault();
        }
        return selectedProject is null
            ? new(DevWidgetSourceKind.PackageDirectory, root, root, null, null)
            : new(DevWidgetSourceKind.Project, selectedProject, root, selectedProject, null);
    }

    private static void RejectReparse(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new CliUsageException($"Development source cannot be a reparse point: {path}");
    }
}

internal sealed class DevSession : IAsyncDisposable
{
    private readonly DevWidgetSource _source;
    private readonly DevHostTarget _host;
    private readonly IDevHostActivation _activation;
    private readonly string _configuration;
    private readonly TimeSpan _buildTimeout;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _readyTimeout;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly string _sessionRoot;
    private readonly Channel<byte> _changes = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });
    private DevSourceWatcher? _watcher;
    private DevHostProcess? _hostProcess;
    private string? _activeGeneration;
    private DevWidgetIdentity? _activeIdentity;
    private int _generation;
    private readonly bool _inspect;

    public DevSession(
        DevWidgetSource source,
        DevHostTarget host,
        string configuration,
        TimeSpan buildTimeout,
        TimeSpan debounce,
        TextWriter output,
        TextWriter error,
        TimeSpan? readyTimeout = null,
        bool inspect = false,
        IDevHostActivation? activation = null)
    {
        _activation = activation ?? new WindowsDevHostActivation();
        _source = source;
        _inspect = inspect;
        _host = host;
        _configuration = configuration;
        _buildTimeout = buildTimeout;
        _debounce = debounce;
        _readyTimeout = readyTimeout ?? TimeSpan.FromSeconds(10);
        if (_readyTimeout < TimeSpan.FromMilliseconds(100) || _readyTimeout > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(readyTimeout));
        _output = output;
        _error = error;
        _sessionRoot = Path.Combine(Path.GetTempPath(), "WidgetRail", "wrail-dev",
            Guid.NewGuid().ToString("N"));
    }

    internal string SessionRoot => _sessionRoot;
    internal int? ActiveHostProcessId => _hostProcess is { HasExited: false } process ? process.Id : null;
    internal IReadOnlyList<int> ActiveHostProcessIds => _hostProcess?.GetOwnedProcessIds() ?? [];

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_sessionRoot);
        _watcher = DevSourceWatcher.Create(_source, SignalChange);
        SignalChange();
        while (await WaitForSourceChangeAsync(cancellationToken).ConfigureAwait(false))
        {
            while (_changes.Reader.TryRead(out _)) { }
            await Task.Delay(_debounce, cancellationToken).ConfigureAwait(false);
            while (_changes.Reader.TryRead(out _)) { }
            try { _watcher?.Refresh(); }
            catch (Exception exception) when (exception is CliOperationException or IOException or UnauthorizedAccessException)
            {
                await _error.WriteLineAsync($"dev source change rejected: {SafeMessage(exception)}");
                continue;
            }
            await TryPublishAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> WaitForSourceChangeAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var change = _changes.Reader.WaitToReadAsync(wait.Token).AsTask();
            var host = _hostProcess;
            if (host is null) return await change.ConfigureAwait(false);
            var exited = host.Process.WaitForExitAsync(wait.Token);
            try
            {
                await Task.WhenAny(change, exited).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (change.IsCompleted) return await change.ConfigureAwait(false);
                await exited.ConfigureAwait(false);
                await _error.WriteLineAsync(
                    $"Development host exited (code {host.Process.ExitCode}) for {_activeIdentity?.Id}. " +
                    "No development widget is running. Edit a source file to rebuild, or restart wrail dev.");
                var stopped = await StopHostAsync(host).ConfigureAwait(false);
                if (!stopped.Reclaimed) throw new CliOperationException(stopped.Diagnostic ?? "Development host descendants could not be reclaimed.");
                host.Dispose();
                _hostProcess = null;
            }
            finally
            {
                wait.Cancel();
                try { await Task.WhenAll(change, exited).ConfigureAwait(false); }
                catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _watcher?.Dispose();
        _changes.Writer.TryComplete();
        var stop = await StopHostAsync(_hostProcess).ConfigureAwait(false);
        _hostProcess?.Dispose();
        _hostProcess = null;
        var deleted = await DeleteTreeWithRetriesAsync(_sessionRoot).ConfigureAwait(false);
        if (!stop.Reclaimed || !deleted)
        {
            var details = string.Join("; ", new[]
            {
                stop.Reclaimed ? null : stop.Diagnostic,
                deleted ? null : $"temporary session directory remains at {_sessionRoot}",
            }.Where(item => item is not null));
            await _error.WriteLineAsync($"dev cleanup incomplete: {details}");
            throw new CliOperationException($"Development cleanup did not reclaim all resources: {details}");
        }
    }

    private void SignalChange() => _changes.Writer.TryWrite(0);

    private async Task TryPublishAsync(CancellationToken cancellationToken)
    {
        var generation = Path.Combine(_sessionRoot, $"generation-{++_generation:D6}");
        Directory.CreateDirectory(generation);
        var elapsed = Stopwatch.StartNew();
        var phase = "build and validate";
        await _output.WriteLineAsync($"[{DateTime.Now:HH:mm:ss}] Generation {_generation}: {phase} — {_source.DisplayPath}");
        try
        {
            var prepared = await DevGenerationBuilder.PrepareAsync(
                _source, generation, _configuration, _buildTimeout, _output, _error,
                cancellationToken).ConfigureAwait(false);
            phase = "stage package";
            var catalogRoot = Path.Combine(generation, "catalog");
            var catalog = new CatalogService(catalogRoot);
            var installed = await catalog.InstallAsync(prepared.PackagePath, cancellationToken)
                .ConfigureAwait(false);
            await catalog.SetEnabledAsync(installed.Id, true, cancellationToken).ConfigureAwait(false);

            var previousHost = _hostProcess;
            var previousGeneration = _activeGeneration;
            var previousIdentity = _activeIdentity;
            var nextIdentity = DevWidgetIdentity.FromManifest(prepared.Manifest);

            // A probe host has no hotkey/controller registrations. It must
            // authenticate exact bridge/catalog reconciliation before the
            // last-good interactive host is touched.
            phase = "check widget readiness";
            await _output.WriteLineAsync($"Generation {_generation}: {phase} — {prepared.Manifest.Id}");
            var probe = await StartReadyHostAsync(
                catalogRoot, nextIdentity, generation, probeOnly: true, cancellationToken)
                .ConfigureAwait(false);
            var probeStop = await StopHostAsync(probe).ConfigureAwait(false);
            probe.Dispose();
            if (!probeStop.Reclaimed)
                throw new CliOperationException(
                    $"Development readiness probe could not be reclaimed: {probeStop.Diagnostic}");

            phase = "replace development host";
            var previousStop = await StopHostAsync(previousHost).ConfigureAwait(false);
            if (!previousStop.Reclaimed)
                throw new CliOperationException(
                    $"Last-good overlay could not be stopped safely: {previousStop.Diagnostic}");
            previousHost?.Dispose();
            _hostProcess = null;
            DevHostProcess nextHost;
            try
            {
                nextHost = await StartReadyHostAsync(
                    catalogRoot, nextIdentity, generation, probeOnly: false, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                if (previousGeneration is not null && previousIdentity is not null)
                {
                    try
                    {
                        _hostProcess = await StartReadyHostAsync(
                            Path.Combine(previousGeneration, "catalog"), previousIdentity,
                            previousGeneration, probeOnly: false, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception restoreException) when (restoreException is CliOperationException or
                                                               System.ComponentModel.Win32Exception)
                    {
                        await _error.WriteLineAsync(
                            $"Last-good overlay restart also failed: {SafeMessage(restoreException)}");
                    }
                }
                throw;
            }
            _hostProcess = nextHost;
            _activeGeneration = generation;
            _activeIdentity = nextIdentity;
            await _output.WriteLineAsync(
                $"Ready: {prepared.Manifest.Id} {prepared.Manifest.Version} " +
                $"(generation {_generation}, PID {nextHost.Id}, {elapsed.Elapsed.TotalSeconds:F1}s). Watching for changes.");
            if (previousGeneration is not null)
            {
                if (!await DeleteTreeWithRetriesAsync(previousGeneration).ConfigureAwait(false))
                    await _error.WriteLineAsync(
                        $"dev cleanup warning: prior generation remains at {previousGeneration}");
            }
            _watcher?.Refresh();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is CliOperationException or WidgetPackageException or
                                           IOException or UnauthorizedAccessException or JsonException or
                                           System.ComponentModel.Win32Exception)
        {
            await _error.WriteLineAsync($"dev build rejected: generation {_generation}, phase '{phase}': {SafeMessage(exception)}");
            await _error.WriteLineAsync(_hostProcess is { HasExited: false }
                ? "Retained the last-good running widget. Waiting for another declared source change."
                : "No last-good widget is running. Waiting for another declared source change.");
            if (!string.Equals(generation, _activeGeneration, StringComparison.OrdinalIgnoreCase) &&
                !await DeleteTreeWithRetriesAsync(generation).ConfigureAwait(false))
                await _error.WriteLineAsync($"dev cleanup warning: rejected generation remains at {generation}");
        }
    }

    internal static IReadOnlyList<string> HostArguments(DevHostTarget host, string catalogRoot,
        string settingsRoot, DevReadyHandshake handshake, bool probeOnly, bool inspect)
    {
        var values = new List<string>
        {
            probeOnly ? "--hidden" : "--show",
            "--installation-root=" + host.InstallationRoot,
            "--settings-root=" + settingsRoot,
            "--development-catalog-root=" + catalogRoot,
            "--development-ready-path=" + handshake.Path,
            "--development-ready-nonce=" + handshake.Nonce,
            "--development-widget-id=" + handshake.Identity.Id,
            "--development-widget-instance=" + handshake.Identity.InstanceId,
            "--development-job-name=Local\\WidgetRail.Dev." + handshake.Nonce,
        };
        if (probeOnly) values.Add("--development-probe-only");
        else if (inspect) values.Add("--development-inspector");
        return values;
    }

    private async Task<DevHostProcess> StartReadyHostAsync(
        string catalogRoot,
        DevWidgetIdentity identity,
        string handshakeRoot,
        bool probeOnly,
        CancellationToken cancellationToken)
    {
        var handshake = DevReadyHandshake.Create(handshakeRoot, catalogRoot, identity, _inspect && !probeOnly);
        var profile = probeOnly ? Path.Combine(handshakeRoot, "probe-profile") : Path.Combine(_sessionRoot, "profile");
        Directory.CreateDirectory(profile);
        var process = await DevHostProcess.StartAsync(_host,
            HostArguments(_host, catalogRoot, profile, handshake, probeOnly, _inspect),
            handshake.Nonce, _readyTimeout, _activation, cancellationToken).ConfigureAwait(false);
        try
        {
            await handshake.WaitAsync(process.Process, _readyTimeout, cancellationToken)
                .ConfigureAwait(false);
            return process;
        }
        catch
        {
            var stop = await StopHostAsync(process).ConfigureAwait(false);
            process.Dispose();
            if (!stop.Reclaimed)
                await _error.WriteLineAsync(
                    $"dev cleanup warning: failed readiness host remains: {stop.Diagnostic}");
            throw;
        }
    }

    internal static Task<DevProcessStopResult> StopHostAsync(DevHostProcess? process)
    {
        return process is null
            ? Task.FromResult(new DevProcessStopResult(true, null))
            : process.StopAsync(TimeSpan.FromSeconds(5));
    }

    internal static async Task<bool> DeleteTreeWithRetriesAsync(string path)
    {
        // Windows can retain a process working-directory handle briefly after
        // Kill(entireProcessTree) and WaitForExitAsync have completed. Keep
        // cleanup bounded, but allow the handle-close notification enough time
        // to reach the filesystem before declaring a leaked dev directory.
        const int maximumAttempts = 10;
        for (var attempt = 0; attempt < maximumAttempts && Directory.Exists(path); attempt++)
        {
            try { Directory.Delete(path, recursive: true); }
            catch (IOException) when (attempt + 1 < maximumAttempts)
            {
                await Task.Delay(100 * (attempt + 1)).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt + 1 < maximumAttempts)
            {
                await Task.Delay(100 * (attempt + 1)).ConfigureAwait(false);
            }
        }
        return !Directory.Exists(path);
    }

    internal static string SafeMessage(Exception exception)
    {
        var message = exception is WidgetPackageException package
            ? $"{package.Code}: {package.Message}"
            : exception.Message;
        var clean = new string(message.Select(ch => ch is '\r' or '\n' or '\t' ? ' ' :
            char.IsControl(ch) ? '?' : ch).ToArray());
        return clean.Length <= 1_000 ? clean : clean[..1_000] + "…";
    }
}

internal sealed record DevProcessStopResult(bool Reclaimed, string? Diagnostic);

internal sealed class DevHostProcess : IDisposable
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobInfoClassBasicAccounting = 1;
    private const int JobInfoClassExtendedLimits = 9;
    private readonly SafeFileHandle _job;
    private bool _disposed;

    private DevHostProcess(Process process, SafeFileHandle job)
    {
        Process = process;
        _job = job;
    }

    internal Process Process { get; }
    internal int Id => Process.Id;
    internal bool HasExited
    {
        get
        {
            try { return Process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    internal static async Task<DevHostProcess> StartAsync(DevHostTarget target, IReadOnlyList<string> arguments,
        string nonce, TimeSpan timeout, IDevHostActivation activation, CancellationToken cancellationToken)
    {
        if (nonce.Length != 64 || !nonce.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid launch nonce.", nameof(nonce));
        var job = CreateJobObjectW(IntPtr.Zero, "Local\\WidgetRail.Dev." + nonce);
        var creationError = Marshal.GetLastWin32Error();
        if (job.IsInvalid || creationError == 183 /* ERROR_ALREADY_EXISTS */)
        {
            job.Dispose();
            throw new CliOperationException("Could not create a unique development process owner.");
        }
        var limits = new JobObjectExtendedLimitInformation
        { BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose } };
        Process? process = null;
        var transferred = false;
        Task<Process>? pending = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            if (!SetInformationJobObject(job, JobInfoClassExtendedLimits, ref limits, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not configure development process-tree ownership.");
            // The directly launched frontend
            // joins this named job before XAML or any owned child process is started.
            pending = Task.Run(() => activation.Activate(target, arguments));
            process = await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
            _ = process.SafeHandle; // Hold the kernel object throughout identity and membership verification.
            activation.VerifyIdentity(target, process);
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (process.HasExited) throw new CliOperationException("WinUI frontend exited before process ownership was established.");
                if (!IsProcessInJob(process.SafeHandle, job, out var owned))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not verify development process ownership.");
                if (owned) { transferred = true; return new(process, job); }
                await Task.Delay(10, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new CliOperationException("WinUI launch did not establish owned process identity within the startup deadline."); }
        finally
        {
            // Only successful transfer keeps these handles. Never kill an unrelated
            // PID returned by activation: the job owns the only termination authority.
            if (!transferred)
            {
                _ = TerminateJobObject(job, 1);
                job.Dispose();
                process?.Dispose();
                if (pending is not null && process is null)
                    _ = pending.ContinueWith(completed => { if (completed.Status == TaskStatus.RanToCompletion) completed.Result.Dispose();
                        else _ = completed.Exception; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    internal async Task<DevProcessStopResult> StopAsync(TimeSpan timeout)
    {
        if (_disposed) return new(false, $"Job Object for PID {Id} was already disposed before verification");
        // Let WinUI retire its AppLifecycle, input and worker owners before the
        // containing job is reclaimed. Hidden probe windows are not discoverable
        // through Process.CloseMainWindow, so enumerate this exact owned process.
        var closeRequested = false;
        if (!HasExited)
        {
            EnumWindows((window, parameter) =>
            {
                _ = GetWindowThreadProcessId(window, out var owner);
                if (owner == (uint)Id) closeRequested |= PostMessageW(window, 0x0010 /* WM_CLOSE */, 0, 0);
                return true;
            }, 0);
        }
        var terminateError = 0;
        var forced = false;
        // Check for an already-empty job before ever terminating it, including
        // when the user closed the frontend before the CLI observed its exit.
        var deadline = closeRequested ? DateTime.UtcNow + timeout : DateTime.UtcNow;
        while (true)
        {
            if (!QueryInformationJobObject(
                    _job, JobInfoClassBasicAccounting, out JobObjectBasicAccountingInformation accounting,
                    (uint)Marshal.SizeOf<JobObjectBasicAccountingInformation>(), IntPtr.Zero))
                return new(false,
                    $"Job Object for PID {Id} could not report descendant reclamation " +
                    $"(Win32 error {Marshal.GetLastWin32Error()})");
            if (accounting.ActiveProcesses == 0) return new(true, null);
            if (DateTime.UtcNow >= deadline)
            {
                if (!forced)
                {
                    forced = true;
                    if (!TerminateJobObject(_job, 1)) terminateError = Marshal.GetLastWin32Error();
                    deadline = DateTime.UtcNow + timeout;
                    continue;
                }
                var termination = terminateError == 0 ? "termination was requested" :
                    $"termination failed with Win32 error {terminateError}";
                return new(false,
                    $"Job Object for PID {Id} retained {accounting.ActiveProcesses} active process(es); {termination}");
            }
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    internal IReadOnlyList<int> GetOwnedProcessIds()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // JobObjectBasicProcessIdList includes descendants even if their parent
        // exits first; ordinary parent-PID enumeration cannot provide that proof.
        for (var capacity = 16; capacity <= 4096; capacity *= 2)
        {
            var length = checked(8 + capacity * IntPtr.Size);
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!QueryJobProcessIds(_job, 3, buffer, (uint)length, IntPtr.Zero))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == 234) continue; // ERROR_MORE_DATA: process tree grew during enumeration.
                    throw new Win32Exception(error, "Could not enumerate the owned development process tree.");
                }
                var count = Marshal.ReadInt32(buffer, 4);
                if (count < 0 || count > capacity) throw new CliOperationException("Development process-tree enumeration exceeded its bound.");
                return Enumerable.Range(0, count).Select(index => checked((int)Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size))).ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new CliOperationException("Development process tree exceeds the diagnostic limit.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _job.Dispose();
        Process.Dispose();
    }

    internal static string QuoteWindowsArgument(string value)
    {
        if (value.Length != 0 && value.All(ch => ch is not ' ' and not '\t' and not '\n' and not '\v' and not '"'))
            return value;
        var builder = new StringBuilder(value.Length + 2).Append('"');
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }
            if (character == '"')
            {
                builder.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
                continue;
            }
            builder.Append('\\', slashes).Append(character);
            slashes = 0;
        }
        return builder.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        private long PerProcessUserTimeLimit;
        private long PerJobUserTimeLimit;
        internal uint LimitFlags;
        private UIntPtr MinimumWorkingSetSize;
        private UIntPtr MaximumWorkingSetSize;
        private uint ActiveProcessLimit;
        private UIntPtr Affinity;
        private uint PriorityClass;
        private uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        private ulong ReadOperationCount;
        private ulong WriteOperationCount;
        private ulong OtherOperationCount;
        private ulong ReadTransferCount;
        private ulong WriteTransferCount;
        private ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        internal JobObjectBasicLimitInformation BasicLimitInformation;
        private IoCounters IoInfo;
        private UIntPtr ProcessMemoryLimit;
        private UIntPtr JobMemoryLimit;
        private UIntPtr PeakProcessMemoryUsed;
        private UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicAccountingInformation
    {
        private long TotalUserTime;
        private long TotalKernelTime;
        private long ThisPeriodTotalUserTime;
        private long ThisPeriodTotalKernelTime;
        private uint TotalPageFaultCount;
        private uint TotalProcesses;
        internal uint ActiveProcesses;
        private uint TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr securityAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeFileHandle job, int informationClass,
        ref JobObjectExtendedLimitInformation information, uint informationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(
        SafeFileHandle job, int informationClass,
        out JobObjectBasicAccountingInformation information, uint informationLength,
        IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job,
        [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryJobProcessIds(SafeFileHandle job, int informationClass, IntPtr information,
        uint informationLength, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wparam, nint lparam);


}

internal sealed record DevWidgetIdentity(string Id, string InstanceId)
{
    public static DevWidgetIdentity FromManifest(WidgetManifest manifest)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{manifest.Id}@{manifest.Version}"));
        return new(manifest.Id,
            $"installed.{Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant()}");
    }
}

internal sealed record DevReadyHandshake(
    string Path,
    string Nonce,
    string ExpectedPayload,
    DevWidgetIdentity Identity)
{
    public static DevReadyHandshake Create(
        string root,
        string catalogRoot,
        DevWidgetIdentity identity,
        bool inspect = false)
    {
        var directory = System.IO.Path.Combine(root, "ready");
        Directory.CreateDirectory(directory);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var path = System.IO.Path.Combine(directory, $"{nonce}.ready");
        var normalizedCatalog = System.IO.Path.GetFullPath(catalogRoot);
        var payload = $"wrail-dev-ready-v1\n{nonce}\n{normalizedCatalog}\n{identity.Id}\n{identity.InstanceId}\n";
        if (inspect) payload += "inspector-v1\n";
        return new(path, nonce, payload, identity);
    }

    public async Task WaitAsync(
        Process process,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new CliOperationException(
                    $"WinUI frontend exited before authenticated readiness with code {process.ExitCode}.");
            if (File.Exists(Path))
            {
                string payload;
                try
                {
                    var info = new FileInfo(Path);
                    if (info.Length > 4_096)
                        throw new CliOperationException("WinUI frontend readiness payload exceeded its bound.");
                    payload = await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                const string inspectorAcknowledgement = "inspector-v1\n";
                if (ExpectedPayload.EndsWith(inspectorAcknowledgement, StringComparison.Ordinal) &&
                    payload == ExpectedPayload[..^inspectorAcknowledgement.Length])
                    throw new CliOperationException("WinUI frontend does not acknowledge developer inspector support. Update the host or select a matching build with --host.");
                if (!string.Equals(payload, ExpectedPayload, StringComparison.Ordinal))
                    throw new CliOperationException(
                        "WinUI frontend readiness payload did not authenticate the exact development catalog generation.");
                File.Delete(Path);
                return;
            }
            if (DateTime.UtcNow >= deadline)
                throw new CliOperationException(
                    $"WinUI frontend did not authenticate bridge/catalog readiness within {timeout.TotalSeconds:0} seconds.");
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }
}

internal sealed record PreparedDevGeneration(string PackagePath, WidgetManifest Manifest);

internal static class DevGenerationBuilder
{
    public static async Task<PreparedDevGeneration> PrepareAsync(
        DevWidgetSource source,
        string generationRoot,
        string configuration,
        TimeSpan buildTimeout,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
        => await PrepareAsync(
            source, generationRoot, configuration, buildTimeout, output, error,
            includeDebugSymbols: true, cancellationToken).ConfigureAwait(false);

    internal static async Task<PreparedDevGeneration> PreparePackageAsync(
        DevWidgetSource source,
        string generationRoot,
        string configuration,
        TimeSpan buildTimeout,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken, string? signingKey = null, bool native = false)
        => await PrepareAsync(
            source, generationRoot, configuration, buildTimeout, output, error,
            includeDebugSymbols: false, cancellationToken, signingKey, native).ConfigureAwait(false);

    private static async Task<PreparedDevGeneration> PrepareAsync(
        DevWidgetSource source,
        string generationRoot,
        string configuration,
        TimeSpan buildTimeout,
        TextWriter output,
        TextWriter error,
        bool includeDebugSymbols,
        CancellationToken cancellationToken, string? signingKey = null, bool native = false)
    {
        if (source.Kind == DevWidgetSourceKind.PackageArchive)
        {
            var inspection = await new CatalogService(Path.Combine(generationRoot, "validation"))
                .CreateInstaller().ValidateAsync(source.ArchivePath!, cancellationToken).ConfigureAwait(false);
            return new(source.ArchivePath!, inspection.Manifest);
        }

        var manifestPath = Path.Combine(source.Root, "manifest.json");
        var manifest = await ValidateSourceAsync(manifestPath, source.Root, error, cancellationToken)
            .ConfigureAwait(false);
        if (source.Kind == DevWidgetSourceKind.PackageDirectory)
        {
            var package = Path.Combine(generationRoot, "widget.wrwidget");
            var packed = await WidgetPackagePacker.PackAsync(source.Root, package, signingKey).ConfigureAwait(false);
            return new(packed.PackagePath, packed.Inspection.Manifest);
        }

        if (!string.Equals(manifest.Entrypoint.Runtime,
                WidgetEntrypointRuntimes.DotNetWorker, StringComparison.Ordinal))
            throw new CliOperationException(
                "wrail dev supports sandboxed dotnet-worker projects; full-trust applications are installed and launched only through the production catalog.");

        var packageRoot = Path.Combine(generationRoot, "package");
        if (native)
        {
            await NativeWorkerBuilder.PublishAsync(source.ProjectPath!, manifest, packageRoot,
                generationRoot, configuration, buildTimeout, output, error, cancellationToken);
        }
        else
        {
            var entrypoint = Path.GetFullPath(
                manifest.Entrypoint.Assembly!.Replace('/', Path.DirectorySeparatorChar), packageRoot);
            if (!IsWithin(packageRoot, entrypoint))
                throw new CliOperationException("Manifest entrypoint escapes the package root.");
            var outputDirectory = Path.GetDirectoryName(entrypoint)!;
            Directory.CreateDirectory(outputDirectory);
            await RunBuildAsync(
                source.ProjectPath!, configuration, outputDirectory, buildTimeout,
                output, error, includeDebugSymbols, Path.Combine(generationRoot, "build"),
                cancellationToken).ConfigureAwait(false);
            if (!File.Exists(entrypoint))
                throw new CliOperationException(
                    $"Build succeeded but did not produce the declared entrypoint '{manifest.Entrypoint.Assembly}'. " +
                    "Set AssemblyName to match the manifest or correct entrypoint.assembly.");
            await File.WriteAllBytesAsync(Path.Combine(packageRoot, "manifest.json"),
                await File.ReadAllBytesAsync(manifestPath, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        await CopyStylesAsync(source.Root, packageRoot, cancellationToken).ConfigureAwait(false);
        await CopyIconAssetsAsync(
            source.Root, packageRoot, manifest, cancellationToken).ConfigureAwait(false);
        var packagePath = Path.Combine(generationRoot, "widget.wrwidget");
        var packedProject = await WidgetPackagePacker.PackAsync(packageRoot, packagePath, signingKey).ConfigureAwait(false);
        return new(packedProject.PackagePath, packedProject.Inspection.Manifest);
    }

    internal static async Task<WidgetManifest> ValidateSourceAsync(
        string manifestPath,
        string root,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        WidgetManifest manifest;
        try { manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(manifestPath, cancellationToken)); }
        catch (JsonException exception)
        {
            throw new CliOperationException(
                $"manifest.json({(exception.LineNumber ?? 0) + 1},{(exception.BytePositionInLine ?? 0) + 1}): " +
                $"invalid_json: {exception.Message}", exception);
        }
        var manifestIssues = WidgetManifestValidator.Validate(manifest);
        if (manifestIssues.Count != 0)
            throw new CliOperationException(
                $"manifest.json: {manifestIssues[0].Code}: {manifestIssues[0].Path}: {manifestIssues[0].Message}");
        var style = Path.Combine(root, "styles", "default.wrss");
        if (File.Exists(style))
        {
            var diagnostics = WrssValidator.Validate(style,
                await File.ReadAllTextAsync(style, cancellationToken).ConfigureAwait(false));
            foreach (var warning in diagnostics.Where(item => item.Severity == WrssDiagnosticSeverity.Warning))
                await error.WriteLineAsync(warning.ToString());
            var firstError = diagnostics.FirstOrDefault(item => item.Severity == WrssDiagnosticSeverity.Error);
            if (firstError is not null) throw new CliOperationException(firstError.ToString());
        }
        return manifest;
    }

    internal static async Task RunBuildAsync(
        string project,
        string configuration,
        string outputDirectory,
        TimeSpan timeout,
        TextWriter output,
        TextWriter error,
        bool includeDebugSymbols,
        string artifactsDirectory,
        CancellationToken cancellationToken,
        string? nativeProjectDirectory = null)
    {
        var start = CreateBuildStartInfo(
            project, configuration, outputDirectory, includeDebugSymbols,
            artifactsDirectory);
        if (nativeProjectDirectory is not null)
        {
            start.WorkingDirectory = nativeProjectDirectory;
            start.ArgumentList[0] = "publish";
            start.ArgumentList.Add("--runtime");
            start.ArgumentList.Add("win-x64");
        }
        using var process = Process.Start(start)
            ?? throw new CliOperationException("dotnet build could not be started.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var stdout = PumpBuildOutputAsync(process.StandardOutput, output, deadline.Token);
        var stderr = PumpBuildOutputAsync(process.StandardError, error, deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await ObserveStoppedProcessAsync(process, stdout, stderr).ConfigureAwait(false);
            throw new CliOperationException($"dotnet build exceeded the {timeout.TotalSeconds:0}-second timeout.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await ObserveStoppedProcessAsync(process, stdout, stderr).ConfigureAwait(false);
            throw;
        }
        if (process.ExitCode != 0)
            throw new CliOperationException($"dotnet build failed with exit code {process.ExitCode}.");
        // ILC can exit successfully with a method body replaced by a missing
        // member exception when the launcher and widget used different SDKs.
        if (nativeProjectDirectory != null && (stdout.Result || stderr.Result))
            throw new CliOperationException("Native compilation reported a method that will always throw. Rebuild wrail and the widget against the same SDK before packaging.");
    }

    internal static ProcessStartInfo CreateBuildStartInfo(
        string project,
        string configuration,
        string outputDirectory,
        bool includeDebugSymbols = true,
        string? artifactsDirectory = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(project)!,
        };
        foreach (var argument in new[]
                 {
                     "build", project, "--configuration", configuration, "--nologo", "--output", outputDirectory,
                     // A dev generation is an isolated, bounded build. Persistent
                     // MSBuild/Roslyn servers can outlive it while retaining handles
                     // to the watched source tree, racing source cleanup and leaking
                     // dotnet/VBCSCompiler processes across rebuilds.
                     "--disable-build-servers",
                     "--property:UseSharedCompilation=false",
                     "--property:BuildInParallel=false",
                     "--property:MSBuildNodeReuse=false",
                 }) start.ArgumentList.Add(argument);
        artifactsDirectory = Path.GetFullPath(artifactsDirectory ?? Path.Combine(
            Directory.GetParent(outputDirectory)?.FullName ?? outputDirectory,
            ".wrail-build"));
        // Global obj-path overrides make every ProjectReference share restore
        // assets and compiler state. The SDK artifacts layout isolates each
        // project's intermediates while keeping them inside this generation.
        start.ArgumentList.Add("--artifacts-path");
        start.ArgumentList.Add(artifactsDirectory);
        if (!includeDebugSymbols)
        {
            start.ArgumentList.Add("--property:DebugSymbols=false");
            start.ArgumentList.Add("--property:DebugType=None");
        }
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        return start;
    }

    internal static async Task<bool> PumpBuildOutputAsync(
        StreamReader reader,
        TextWriter destination,
        CancellationToken cancellationToken)
    {
        var lines = 0;
        var brokenMethod = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Contains("ILC: Method ", StringComparison.Ordinal) &&
                line.Contains("will always throw because:", StringComparison.Ordinal)) brokenMethod = true;
            if (lines++ >= 512) continue;
            var clean = DevSession.SafeMessage(new Exception(line));
            await destination.WriteLineAsync(clean).ConfigureAwait(false);
        }
        if (lines > 512)
            await destination.WriteLineAsync($"… {lines - 512} additional build lines suppressed.")
                .ConfigureAwait(false);
        return brokenMethod;
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static async Task ObserveStoppedProcessAsync(Process process, params Task[] pumps)
    {
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException) { }
        try { await Task.WhenAll(pumps).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    internal static async Task CopyStylesAsync(
        string sourceRoot,
        string packageRoot,
        CancellationToken cancellationToken)
    {
        var styles = Path.Combine(sourceRoot, "styles");
        if (!Directory.Exists(styles)) return;
        var files = DevSourceWatcher.EnumerateBounded(styles, "*.wrss", 256).ToArray();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(styles, file);
            var destination = Path.Combine(packageRoot, "styles", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task CopyIconAssetsAsync(
        string sourceRoot,
        string packageRoot,
        WidgetManifest manifest,
        CancellationToken cancellationToken)
    {
        long total = 0;
        foreach (var pair in (manifest.IconAssets ??
                     new Dictionary<string, WidgetPackageIconAsset>(StringComparer.Ordinal))
                 .OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = ResolveExactSourcePath(sourceRoot, pair.Value.Path) ??
                throw new CliOperationException(
                    $"manifest.json: missing_icon_asset: Icon asset '{pair.Key}' is missing or has different casing: {pair.Value.Path}");
            var bytes = await ReadBoundedIconAssetAsync(
                source, pair.Key, cancellationToken).ConfigureAwait(false);
            total = checked(total + bytes.Length);
            if (total > ProtocolConstants.MaximumPackageIconAggregateBytes)
                throw new CliOperationException(
                    $"manifest.json: icon_assets_too_large: Declared icon assets exceed {ProtocolConstants.MaximumPackageIconAggregateBytes} bytes.");
            try { _ = SvgIconNormalizer.Normalize(bytes); }
            catch (WidgetPackageException exception)
            {
                throw new CliOperationException(
                    $"manifest.json: {exception.Code}: Icon asset '{pair.Key}' is invalid: {exception.Message}", exception);
            }
            var destination = Path.GetFullPath(Path.Combine(
                packageRoot, pair.Value.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsWithin(packageRoot, destination))
                throw new CliOperationException("Manifest icon asset path escapes the package root.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllBytesAsync(destination, bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> ReadBoundedIconAssetAsync(
        string source,
        string assetId,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            4_096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is < 1 or > ProtocolConstants.MaximumPackageIconBytes)
            throw new CliOperationException(
                $"manifest.json: icon_asset_too_large: Icon asset '{assetId}' exceeds {ProtocolConstants.MaximumPackageIconBytes} bytes.");
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
        var read = 0;
        while (read < bytes.Length)
        {
            var count = await stream.ReadAsync(
                bytes.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (count == 0)
                throw new CliOperationException(
                    $"manifest.json: icon_asset_changed: Icon asset '{assetId}' changed while it was read.");
            read += count;
        }
        var extra = new byte[1];
        if (await stream.ReadAsync(extra, cancellationToken).ConfigureAwait(false) != 0)
            throw new CliOperationException(
                $"manifest.json: icon_asset_changed: Icon asset '{assetId}' changed while it was read.");
        return bytes;
    }

    private static string? ResolveExactSourcePath(string root, string relativePath)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (var segment in relativePath.Split('/'))
        {
            if (!Directory.Exists(current) ||
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return null;
            var match = Directory.EnumerateFileSystemEntries(current)
                .Take(1_025)
                .SingleOrDefault(entry =>
                    string.Equals(Path.GetFileName(entry), segment, StringComparison.Ordinal));
            if (match is null) return null;
            current = match;
        }
        return File.Exists(current) &&
            (File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0
            ? current
            : null;
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !Path.IsPathRooted(relative) &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

internal sealed class DevSourceWatcher : IDisposable
{
    private readonly DevWidgetSource _source;
    private readonly Action _changed;
    private readonly List<FileSystemWatcher> _watchers = [];
    private HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    private DevSourceWatcher(DevWidgetSource source, Action changed)
    {
        _source = source;
        _changed = changed;
        Refresh();
    }

    public IReadOnlyCollection<string> Files => _files;
    internal IReadOnlyCollection<string> WatchedDirectories =>
        _watchers.Select(watcher => watcher.Path).ToArray();

    public static DevSourceWatcher Create(DevWidgetSource source, Action changed) => new(source, changed);

    public void Refresh()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var next = Capture(_source);
        foreach (var watcher in _watchers) StopWatcher(watcher);
        _watchers.Clear();
        _files = next;
        var directories = CaptureWatchDirectories(_source, _files);
        foreach (var directory in directories)
        {
            var names = _files.Where(file => string.Equals(
                    Path.GetDirectoryName(file), directory, StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var allPackageFiles = _source.Kind == DevWidgetSourceKind.PackageDirectory;
            var acceptsProjectInput = _source.Kind == DevWidgetSourceKind.Project &&
                IsWithinDirectory(_source.Root, directory) &&
                !IsExcludedProjectDirectory(_source.Root, directory);
            var acceptsNewStyle = IsWithinDirectory(Path.Combine(_source.Root, "styles"), directory);
            var childDirectories = Directory.EnumerateDirectories(directory)
                .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var watcher = new FileSystemWatcher(directory, "*")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                               NotifyFilters.Size | NotifyFilters.CreationTime,
                InternalBufferSize = 4 * 1024,
            };
            bool Accepts(string? name) => name is not null &&
                (allPackageFiles || names.Contains(name) || childDirectories.Contains(name) ||
                  acceptsProjectInput ||
                  (acceptsNewStyle && Path.GetExtension(name).Equals(".wrss", StringComparison.OrdinalIgnoreCase)));
            FileSystemEventHandler change = (_, args) =>
            {
                if (Accepts(args.Name) || (acceptsProjectInput && Directory.Exists(args.FullPath))) _changed();
            };
            RenamedEventHandler rename = (_, args) =>
            {
                if (Accepts(args.Name) || Accepts(args.OldName) ||
                    (acceptsProjectInput && Directory.Exists(args.FullPath))) _changed();
            };
            watcher.Changed += change;
            watcher.Created += change;
            watcher.Deleted += change;
            watcher.Renamed += rename;
            watcher.Error += (_, _) => _changed();
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var watcher in _watchers) StopWatcher(watcher);
        _watchers.Clear();
    }

    private static void StopWatcher(FileSystemWatcher watcher)
    {
        // Disable first so FileSystemWatcher's Windows directory handle and
        // outstanding ReadDirectoryChangesW request are closed synchronously.
        // Dispose alone can race a recursive source-tree cleanup while the
        // final native change notification is still being retired.
        watcher.EnableRaisingEvents = false;
        watcher.Dispose();
    }

    internal static HashSet<string> Capture(DevWidgetSource source)
    {
        if (source.Kind == DevWidgetSourceKind.PackageArchive)
            return new HashSet<string>([source.ArchivePath!], StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(source.Root, "manifest.json"),
        };
        if (source.Kind == DevWidgetSourceKind.PackageDirectory)
        {
            foreach (var directory in EnumerateDirectoriesBounded(source.Root, 512))
            {
                foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.OrdinalIgnoreCase))
                {
                    RejectReparse(file);
                    if (files.Count >= new WidgetCatalogOptions().MaximumArchiveEntries)
                        throw new CliOperationException(
                            "Package source exceeds the development package file-count limit.");
                    files.Add(Path.GetFullPath(file));
                }
            }
            return files;
        }
        if (source.ProjectPath is not null)
        {
            // MSBuild projects can consume arbitrary Content/None/Resource,
            // imported local props/targets, generated native inputs, and files
            // selected by custom targets. Conservatively watch the bounded
            // project tree rather than guessing extensions from the SDK.
            foreach (var file in EnumerateBounded(
                         source.Root, "*", 4_096, "bin", "obj", ".git", ".vs"))
                files.Add(file);
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets" })
            {
                for (var directory = new DirectoryInfo(source.Root); directory is not null; directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, name);
                    if (File.Exists(candidate)) { files.Add(candidate); break; }
                }
            }
        }
        foreach (var file in EnumerateBounded(Path.Combine(source.Root, "styles"), "*.wrss", 256))
            files.Add(file);
        return files;
    }

    private static IReadOnlyList<string> CaptureWatchDirectories(
        DevWidgetSource source,
        IReadOnlyCollection<string> files)
    {
        if (source.Kind == DevWidgetSourceKind.PackageArchive)
            return [Path.GetDirectoryName(source.ArchivePath!)!];
        if (source.Kind == DevWidgetSourceKind.PackageDirectory)
            return EnumerateDirectoriesBounded(source.Root, 512).ToArray();

        var directories = EnumerateDirectoriesBounded(
                source.Root, 512, "bin", "obj", ".git", ".vs")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in files.Select(Path.GetDirectoryName).Where(item => item is not null))
            directories.Add(directory!);
        return directories.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsWithinDirectory(string root, string candidate)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return fullCandidate.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
               fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsExcludedProjectDirectory(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                             segment.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                             segment.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                             segment.Equals(".vs", StringComparison.OrdinalIgnoreCase));
    }

    internal static IEnumerable<string> EnumerateBounded(
        string root,
        string pattern,
        int maximum,
        params string[] excludedDirectories)
    {
        if (!Directory.Exists(root)) yield break;
        var excluded = excludedDirectories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        var count = 0;
        while (pending.Count != 0)
        {
            var directory = pending.Pop();
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new CliOperationException($"Source tree contains a reparse-point directory: {directory}");
            foreach (var child in Directory.EnumerateDirectories(directory).OrderDescending())
            {
                if (!excluded.Contains(Path.GetFileName(child))) pending.Push(child);
            }
            foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new CliOperationException($"Source tree contains a reparse-point file: {file}");
                if (++count > maximum)
                    throw new CliOperationException($"Declared source set exceeds the {maximum}-file development limit.");
                yield return Path.GetFullPath(file);
            }
        }
    }

    internal static IEnumerable<string> EnumerateDirectoriesBounded(
        string root,
        int maximum,
        params string[] excludedDirectories)
    {
        if (!Directory.Exists(root)) yield break;
        var excluded = excludedDirectories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        var count = 0;
        while (pending.Count != 0)
        {
            var directory = pending.Pop();
            RejectReparse(directory);
            if (++count > maximum)
                throw new CliOperationException(
                    $"Development source exceeds the {maximum}-directory watch limit.");
            yield return directory;
            foreach (var child in Directory.EnumerateDirectories(directory).OrderDescending())
            {
                if (!excluded.Contains(Path.GetFileName(child))) pending.Push(child);
            }
        }
    }

    private static void RejectReparse(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new CliOperationException($"Source tree contains a reparse point: {path}");
    }
}
