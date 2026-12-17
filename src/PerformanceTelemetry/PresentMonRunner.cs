using System.Diagnostics;
using System.Security.Cryptography;

namespace WidgetRail.PerformanceTelemetry;

/// <summary>Owns one uniquely named ETW session while requested. No CSV files or input tracking.</summary>
public sealed class PresentMonRunner(string executable, Action<string>? diagnostic = null)
{
    public const string ExpectedSha256 = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";
    private readonly PresentFrameAccumulator _frames = new();
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private string _state = "idle";
    private long rows, acceptedRows;
    public CollectorReading Read() => new(Volatile.Read(ref _state), _frames.Snapshot(Now));

    public async Task RunAsync(Func<bool> wantsCollection, CancellationToken token)
    {
        var failedUntilRelease = false;
        while (!token.IsCancellationRequested)
        {
            if (!wantsCollection())
            {
                failedUntilRelease = false;
                _frames.Clear(); Volatile.Write(ref _state, "idle");
                await Task.Delay(200, token).ConfigureAwait(false);
                continue;
            }
            if (failedUntilRelease) { await Task.Delay(200, token).ConfigureAwait(false); continue; }
            // Keep the verified file open without write/delete sharing until
            // both the collector and its exact-session stop command have exited.
            await using var verified = await OpenVerifiedExecutableAsync(executable, token).ConfigureAwait(false);
            if (verified is null)
            {
                Volatile.Write(ref _state, "missing"); failedUntilRelease = true; continue;
            }
            var session = "WidgetRail-FPS-" + Guid.NewGuid().ToString("N");
            Interlocked.Exchange(ref rows, 0); Interlocked.Exchange(ref acceptedRows, 0);
            using var process = new Process { StartInfo = CollectionStartInfo(executable, session) };
            _frames.Clear();
            try
            {
                if (!process.Start()) throw new IOException("Collector did not start.");
                var errors = await MonitorSessionAsync(process, session, wantsCollection, token).ConfigureAwait(false);
                if (errors is not null)
                {
                    _frames.Clear();
                    Volatile.Write(ref _state, FailureState(process.ExitCode, errors));
                    failedUntilRelease = true;
                }
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                diagnostic?.Invoke($"session-failed type={error.GetType().Name} hresult={error.HResult:X8}");
                Volatile.Write(ref _state, "failed"); failedUntilRelease = true;
            }
        }
    }

    internal async Task<string?> MonitorSessionAsync(Process process, string session,
        Func<bool> wantsCollection, CancellationToken token)
    {
        diagnostic?.Invoke($"session-start session={session} child={process.Id} continuous=True display-tracking=True");
        Volatile.Write(ref _state, "collecting");
        Task stdout = Task.CompletedTask;
        Task<string> stderr = Task.FromResult("");
        var reportAt = Now + 10;
        var errors = "";
        var unexpectedStop = false;
        try
        {
            // A token cannot interrupt a synchronous pipe read. Keep draining
            // both streams while the session closes, even after cancellation.
            stdout = ReadFramesAsync(process.StandardOutput, CancellationToken.None);
            stderr = ReadErrorsAsync(process.StandardError, CancellationToken.None);
            while (!process.HasExited && wantsCollection() && !stdout.IsCompleted && !stderr.IsFaulted)
            {
                if (Now >= reportAt)
                {
                    reportAt = Now + 10;
                    diagnostic?.Invoke($"session-health rows={Interlocked.Read(ref rows)} accepted={Interlocked.Read(ref acceptedRows)} reader={stdout.Status} errors-reader={stderr.Status}");
                }
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            unexpectedStop = wantsCollection() && !token.IsCancellationRequested;
        }
        finally
        {
            // A crashed collector can leave its real-time ETW session
            // behind. Retire our exact session even after process exit.
            // Closing the owned writer releases a reader blocked on a silent
            // pipe. A timeout must end the helper, never start another reader
            // over the same accumulator while an old reader may still run.
            try { await StopSessionAsync(session, process).ConfigureAwait(false); }
            finally
            {
                try
                {
                    await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                    errors = await stderr.ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException)
                { diagnostic?.Invoke($"reader-end type={error.GetType().Name} hresult={error.HResult:X8}"); }
                catch (TimeoutException)
                {
                    diagnostic?.Invoke("reader-shutdown-timeout");
                    throw;
                }
            }
            diagnostic?.Invoke($"session-stop exit={process.ExitCode} demand={wantsCollection()} rows={Interlocked.Read(ref rows)} accepted={Interlocked.Read(ref acceptedRows)}");
        }
        return unexpectedStop ? errors : null;
    }

    internal Task ReadFramesAsync(TextReader reader, CancellationToken token) =>
        Task.Factory.StartNew(() => ReadFrames(reader, token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void ReadFrames(TextReader reader, CancellationToken token)
    {
        // Allow one extra character for the terminator of a maximum-size row.
        // Drain oversized rows to their terminator without parsing their tails.
        var buffer = new char[PresentFrameAccumulator.MaximumRowLength + 1];
        var pending = 0;
        var discarding = false;
        var afterCr = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = reader.Read(buffer, pending, buffer.Length - pending);
            if (read == 0)
            {
                if (pending > 0 || discarding) Submit(0, pending);
                return;
            }

            var end = pending + read;
            var start = 0;
            for (var i = pending; i < end; i++)
            {
                var c = buffer[i];
                if (c == '\r' || c == '\n')
                {
                    if (!(afterCr && c == '\n')) Submit(start, i - start);
                    discarding = false;
                    start = i + 1;
                }
                afterCr = c == '\r';
            }
            pending = end - start;
            if (pending == buffer.Length) discarding = true;
            if (discarding) pending = 0;
            else if (start > 0 && pending > 0) Array.Copy(buffer, start, buffer, 0, pending);
        }

        void Submit(int start, int length)
        {
            Interlocked.Increment(ref rows);
            if (!discarding && _frames.Observe(buffer.AsSpan(start, length), Now))
                Interlocked.Increment(ref acceptedRows);
        }
    }

    private async Task<string> ReadErrorsAsync(StreamReader reader, CancellationToken token)
    {
        // Fixed-size chunks bound error retention even if a provider omits newlines.
        var buffer = new char[512];
        var remaining = 8;
        var errors = new System.Text.StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (errors.Length < 4096) errors.Append(buffer, 0, Math.Min(count, 4096 - errors.Length));
            if (remaining-- > 0) diagnostic?.Invoke("presentmon-stderr " + new string(buffer, 0, count));
        }
        return errors.ToString();
    }

    internal static string FailureState(int exitCode, string errors) =>
        exitCode == 6 && errors.Contains("failed to start trace session: access denied.", StringComparison.OrdinalIgnoreCase)
            ? "permission-required" : "failed";

    internal static ProcessStartInfo CollectionStartInfo(string path, string session) => StartInfo(path,
        "--session_name", session, "--output_stdout", "--no_console_stats", "--v1_metrics", "--qpc_time",
        // PresentMon 2.6.0 produces no rows with no_track_display on the tested
        // system. Retain display tracing, but no GPU-duration or input tracing.
        "--no_track_input", "--no_track_gpu");

    private static async Task DrainAsync(StreamReader reader, CancellationToken token)
    {
        var buffer = new char[1024];
        while (await reader.ReadAsync(buffer, token).ConfigureAwait(false) != 0) { }
    }

    private async Task StopSessionAsync(string session, Process process)
    {
        // Never use the global/default PresentMon name or stop another collector.
        try
        {
            using var stop = Process.Start(StartInfo(executable, "--session_name", session, "--terminate_existing_session"));
            if (stop is not null)
            {
                var drain = Task.WhenAll(DrainAsync(stop.StandardOutput, default), DrainAsync(stop.StandardError, default));
                try { await stop.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (TimeoutException) { stop.Kill(); }
                await drain.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException) { }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
        }
    }

    public static async Task<bool> VerifyExecutableAsync(string path, CancellationToken token)
    {
        await using var file = await OpenVerifiedExecutableAsync(path, token).ConfigureAwait(false);
        return file is not null;
    }

    private static async Task<FileStream?> OpenVerifiedExecutableAsync(string path, CancellationToken token)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)) == ExpectedSha256)
            {
                var retained = file; file = null; return retained;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        finally { if (file is not null) await file.DisposeAsync().ConfigureAwait(false); }
    }

    private static ProcessStartInfo StartInfo(string path, params string[] arguments)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }
}
