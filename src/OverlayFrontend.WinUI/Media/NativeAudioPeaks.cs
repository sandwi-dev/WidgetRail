using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32.SafeHandles;
using WidgetRail.PlatformBroker;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// The caller supplies a local playback lease. Never accept a URL, a widget
// path or an additional file locator from a drawing or a binding.
internal static partial class NativeAudioPeaks
{
    internal const int Count = 173;
    internal const int Version = 2; // Energy-weighted levels replace absolute maxima.
#if ENABLE_WIDGET_VALIDATION
    internal static int? LastReadResult { get; private set; }
#endif
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(20);

    [LibraryImport("WinUiWindowPreviewNative.dll", EntryPoint = "WrailReadAudioPeaks",
        StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Read(string path, long durationTicks, SafeWaitHandle cancelled,
        [Out, MarshalUsing(CountElementName = nameof(count))] byte[] output, int count);

    internal static bool SupportedPath(string path) =>
        Path.IsPathFullyQualified(path) && path.Length >= 3 && path[1] == ':' &&
        !path.AsSpan(2).Contains(':') && new DriveInfo(path[..3]).DriveType == DriveType.Fixed;

    // Called from the background analysis queue, never from the UI dispatcher.
    internal static byte[]? Analyze(CapturePinnedFile file, TimeSpan duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (duration <= TimeSpan.Zero || duration > MaxDuration ||
            file.Identity.Length is <= 0 or > 512L * 1024 * 1024) return null;
        var path = file.Stream.Name;
        if (!SupportedPath(path)) return null;
        var peaks = new byte[Count];
        var result = Read(path, duration.Ticks, token.WaitHandle.SafeWaitHandle, peaks, peaks.Length);
        token.ThrowIfCancellationRequested();
#if ENABLE_WIDGET_VALIDATION
        LastReadResult = result;
#endif
        return result == 0 && file.Identity == CapturePinnedFile.ReadIdentity(file.Stream) ? peaks : null;
    }
}
