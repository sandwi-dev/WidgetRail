using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Foundation.Collections;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// Matches wrail::audio::Levels in AudioSignals.h. Values describe one player,
// never the device mix. No PCM or unmanaged memory is returned to callers.
[InlineArray(16)]
internal struct FrequencyBands
{
    private float first;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AudioLevels
{
    internal float Rms;
    internal float Peak;
    internal FrequencyBands Bands;
}

internal sealed partial class NativeAudioSignals : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Module = "WinUiWindowPreviewNative.dll";
    private const string Effect = "WidgetRail.Audio.SignalEffect";

    // This x64 process uses an opaque 64-bit session token. The native
    // registry, not the audio effect, owns the token until ReleaseHandle.
    private NativeAudioSignals() : base(ownsHandle: true) { }

    [LibraryImport(Module, EntryPoint = "WrailCreateSignals")]
    private static partial nint Create();

    [LibraryImport(Module, EntryPoint = "WrailReleaseSignals")]
    private static partial void Release(nint session);

    [LibraryImport(Module, EntryPoint = "WrailSignalDemand")]
    private static partial void Demand(NativeAudioSignals session, int enabled);

    [LibraryImport(Module, EntryPoint = "WrailReadSignals")]
    private static partial int Read(NativeAudioSignals session, long ticks, out AudioLevels signal, uint size);

    internal static NativeAudioSignals? Attach(MediaPlayer player)
    {
        var session = new NativeAudioSignals();
        try
        {
            session.SetHandle(Create());
            if (!session.IsInvalid)
            {
                var settings = new PropertySet { ["Session"] = (ulong)session.handle, ["Loop"] = player.IsLoopingEnabled };
                player.AddAudioEffect(Effect, true, settings);
                return session;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Optional effects can be unavailable on a given Windows installation.
            System.Diagnostics.Debug.WriteLine($"Audio visualization unavailable ({ex.HResult:X8})");
        }
        session.Dispose();
        return null;
    }

    internal void SetActive(bool active) => Demand(this, active ? 1 : 0);

    internal bool TryRead(TimeSpan position, out AudioLevels levels) =>
        Read(this, position.Ticks, out levels, (uint)Unsafe.SizeOf<AudioLevels>()) != 0;

    protected override bool ReleaseHandle()
    {
        Release(handle);
        return true;
    }
}
