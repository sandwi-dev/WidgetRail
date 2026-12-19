using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Media.Control;
using Button = Windows.Media.SystemMediaTransportControlsButton;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

internal static partial class Program
{
    private static readonly string AppId = "WidgetRail.SmtcProbe.P" + Guid.NewGuid().ToString("N");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);
    private static Manager manager = null!;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string id);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["--synthetic"])
        {
            Console.Error.WriteLine("Use --synthetic to briefly publish test sessions to Windows.");
            return 2;
        }
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(AppId));
        using var context = new ApplicationContext();
        int result = 1;
        Application.Idle += Start;
        Application.Run(context);
        return result;

        async void Start(object? sender, EventArgs args)
        {
            Application.Idle -= Start;
            try { await RunAsync(); result = 0; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Probe failed {ex.GetType().Name} {ex.HResult:X}");
                if (ex is CheckFailure) Console.Error.WriteLine(ex.Message);
            }
            finally { context.ExitThread(); }
        }
    }

    private sealed class CheckFailure(string reason) : Exception(reason);
    private sealed class DuplicateTarget : Exception;
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new CheckFailure(reason);
    }

    private static async Task RunAsync()
    {
        manager = await Manager.RequestAsync().AsTask().WaitAsync(Limit);
        Check(Own("before").Length == 0, "Unexpected preexisting synthetic session");
        Simulation();
        try
        {
            using var first = new SyntheticPlayer(true, true, artwork: true);
            await VerifyAsync(first, 1);
            Own("single");
            CompareWrappers(manager);
            await Task.Run(async () => CompareWrappers(await Manager.RequestAsync())).WaitAsync(Limit);
            await SendAsync(first, Button.Pause);
            await SendAsync(first, Button.Play);
            await SendAsync(first, Button.Next);
            await SendAsync(first, Button.Previous);
            using (var second = new SyntheticPlayer(true, false))
            {
                await VerifyAsync(second, 2);
                Own("two");
                await SendAsync(first, Button.Pause, second);
                await SendAsync(second, Button.Play, first);
                await SendAsync(second, Button.Pause, first);
                await SendAsync(first, Button.Play, second);
                Check(first.Callbacks == 6 && second.Callbacks == 2, "Unexpected callback totals");
            }
            await VerifyAsync(first, 1);
            Own("single remaining");
            using (var mirror = new SyntheticPlayer(true, true, duplicateKey: first.Current.Key))
            {
                Check(mirror.Current == first.Current, "Expected identical duplicate fixture");
                await WaitCountAsync(2, "two windows same occurrence");
                var duplicates = Own();
                Check(duplicates.Length == 2, "Duplicate fixture disappeared");
                foreach (var session in duplicates)
                {
                    var media = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(Limit);
                    Check(media.AlbumTitle == first.Current.Key && media.Title == first.Current.Title &&
                        media.Artist == first.Current.Artist, "Duplicate probe metadata mismatch");
                }
                try
                {
                    await VerifyAsync(first, 2);
                    throw new CheckFailure("Ambiguous target admitted");
                }
                catch (DuplicateTarget) { }
                Console.WriteLine("duplicate occurrence visible twice, commands withheld");
            }
        }
        finally { await WaitCountAsync(0, "retired"); }
        await MeasurementsAsync();
    }

    // Reproduce the provider's list/current comparisons without opening anyone else's metadata.
    private static void CompareWrappers(Manager reader)
    {
        Session Single() => reader.GetSessions().Single(s => s.SourceAppUserModelId == AppId);
        var one = Single();
        var two = Single();
        var current = reader.GetCurrentSession();
        Console.WriteLine($"wrappers {Thread.CurrentThread.GetApartmentState()}: listSame={ReferenceEquals(one, two)} " +
            $"listEqual={one.Equals(two)} currentOwn={current?.SourceAppUserModelId == AppId} currentEqual={one.Equals(current)}");
        if (current?.SourceAppUserModelId == AppId)
            Console.WriteLine($"IUnknown: listSame={SameComObject(one, two)} currentSame={SameComObject(one, current)}");
    }

    private static bool SameComObject(Session a, Session b)
    {
        // Query the actual WinRT object references in this apartment, never a CCW for the projection.
        Guid unknown = new("00000000-0000-0000-C000-000000000046");
        nint left = 0, right = 0;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)a).NativeObject.ThisPtr, in unknown, out left));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)b).NativeObject.ThisPtr, in unknown, out right));
            Check(left != 0 && right != 0, "No IUnknown identity");
            return left == right;
        }
        finally
        {
            if (left != 0) Marshal.Release(left);
            if (right != 0) Marshal.Release(right);
            GC.KeepAlive(a);
            GC.KeepAlive(b);
        }
    }

    private static void Simulation()
    {
        var first = new SyntheticPlayer(false, true);
        using var second = new SyntheticPlayer(false, false);
        var stale = first.Current.Key;
        try
        {
            Check(!first.Dispatch(stale, Button.Previous), "Unsupported previous");
            Check(first.Dispatch(stale, Button.Pause), "Synthetic pause");
            Check(!first.Dispatch(stale, Button.Pause), "Redundant pause");
            first.Advance(false);
            Check(!first.Dispatch(stale, Button.Play), "Delayed synthetic action reached replacement");
            Check(second.Dispatch(second.Current.Key, Button.Play), "Synthetic handoff");
            stale = first.Current.Key;
        }
        finally { first.Dispose(); }
        Check(!first.Dispatch(stale, Button.Play), "Retired synthetic action");
        Console.WriteLine("simulation: unsupported, repeated, handoff, stale and retired requests passed");
    }

    // Only inspect app identity for other sessions. Never read any of their metadata or controls.
    private static Session[] Own(string? stage = null)
    {
        var all = manager.GetSessions();
        var own = all.Where(session => session.SourceAppUserModelId == AppId).ToArray();
        if (stage != null)
            Console.WriteLine($"{stage}: total={all.Count} own={own.Length} ownCurrent={manager.GetCurrentSession()?.SourceAppUserModelId == AppId}");
        return own;
    }

    private static async Task WaitCountAsync(int expected, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (Own().Length != expected && timer.Elapsed < Limit) await Task.Delay(50);
        await Task.Delay(100);
        Check(Own(stage).Length == expected, "Unexpected count on " + stage);
    }

    private static async Task<Session> VerifyAsync(SyntheticPlayer player, int expected)
    {
        var timer = Stopwatch.StartNew();
        var model = player.Current;
        Check(model.IsValid(), "Invalid synthetic model");
        string evidence = "count";
        while (timer.Elapsed < Limit)
        {
            var own = Own();
            if (own.Length == expected)
            {
                Session? verified = null;
                bool nonceFound = false;
                evidence = "nonce";
                foreach (var item in own)
                {
                    var media = await item.TryGetMediaPropertiesAsync().AsTask().WaitAsync(Limit);
                    if (media?.AlbumTitle != model.Key) continue;
                    if (nonceFound) throw new DuplicateTarget();
                    nonceFound = true;
                    evidence = "metadata or thumbnail";
                    if (media.Title != model.Title || media.Artist != model.Artist ||
                        (media.Thumbnail != null) != player.HasArtwork) continue;
                    if (media.Thumbnail != null)
                    {
                        using var image = await media.Thumbnail.OpenReadAsync().AsTask().WaitAsync(Limit);
                        Check(image.Size > 0, "Empty synthetic image");
                    }
                    var playback = item.GetPlaybackInfo();
                    var controls = playback.Controls;
                    var status = model.Playing ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing :
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
                    evidence = "playback status or capabilities";
                    if (playback.PlaybackStatus != status || controls.IsPlayEnabled != !model.Playing ||
                        controls.IsPauseEnabled != model.Playing || controls.IsPreviousEnabled != model.CanPrevious ||
                        controls.IsNextEnabled != model.CanNext) continue;
                    evidence = "duration";
                    if (item.GetTimelineProperties().EndTime.TotalMilliseconds != model.DurationMilliseconds) continue;
                    verified = item;
                }
                if (verified != null && player.Current == model && Own().Length == expected) return verified;
            }
            await Task.Delay(50);
        }
        Own("timeout");
        throw new CheckFailure("Synthetic session verification failed at " + evidence);
    }

    private static async Task SendAsync(SyntheticPlayer player, Button button, SyntheticPlayer? peer = null)
    {
        int expected = peer == null ? 1 : 2;
        var session = await VerifyAsync(player, expected);
        var callbacks = player.Callbacks;
        var actions = player.Actions;
        var peerCallbacks = peer?.Callbacks;
        Check(session.SourceAppUserModelId == AppId, "Source mismatch");
        var op = button switch
        {
            Button.Play => session.TryPlayAsync(),
            Button.Pause => session.TryPauseAsync(),
            Button.Next => session.TrySkipNextAsync(),
            Button.Previous => session.TrySkipPreviousAsync(),
            _ => throw new CheckFailure("Unsupported button")
        };
        Check(await op.AsTask().WaitAsync(Limit), "Windows rejected " + button);
        var timer = Stopwatch.StartNew();
        while (player.Actions == actions && timer.Elapsed < Limit) await Task.Delay(20);
        await Task.Delay(150);
        Check(player.Callbacks == callbacks + 1 && player.Actions == actions + 1 &&
            player.LastButton == button && peer?.Callbacks == peerCallbacks,
            "Unexpected callback or action count for " + button);
        var verified = await VerifyAsync(player, expected);
        var current = manager.GetCurrentSession();
        bool targetCurrent = current?.SourceAppUserModelId == AppId &&
            (await current.TryGetMediaPropertiesAsync().AsTask().WaitAsync(Limit))?.AlbumTitle == player.Current.Key;
        var sameCom = current?.SourceAppUserModelId == AppId && SameComObject(verified, current);
        Own($"targeted {button} 1 callback 1 action currentNonce={targetCurrent} wrapperEqual={verified.Equals(current)} comEqual={sameCom}");
    }
}
