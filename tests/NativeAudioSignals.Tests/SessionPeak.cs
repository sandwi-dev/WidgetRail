using System.Runtime.InteropServices;
using WidgetRail.WindowsAudioProvider;

// A test-only read of the peak level of this process's render session.
// No endpoint samples, changes to volume, or inspection of other session data.
internal sealed class SessionPeak : IDisposable
{
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float value);
    }

    private readonly IMMDeviceEnumerator devices = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorComObject();
    private IMMDevice? endpoint;
    private IAudioSessionManager2? manager;
    private IAudioSessionControl? session;

    internal void Open()
    {
        CoreAudioInterop.ThrowIfFailed(devices.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out endpoint));
        var iid = typeof(IAudioSessionManager2).GUID;
        CoreAudioInterop.ThrowIfFailed(endpoint!.Activate(ref iid, 23, IntPtr.Zero, out var active));
        manager = (IAudioSessionManager2)active!;
    }

    // Windows MediaPlayer can use a cross-process session. Its creator
    // must be this test process even when it shares work with Windows.
    private const int NoSingleProcess = 0x0889000D;
    private bool FindPlayer()
    {
        CoreAudioInterop.ThrowIfFailed(manager!.GetSessionEnumerator(out var list));
        try
        {
            CoreAudioInterop.ThrowIfFailed(list!.GetCount(out int count));
            for (int i=0; i<count; i++)
            {
                if (list.GetSession(i,out var entry)<0) continue;
                if (entry is IAudioSessionControl2 c && c.GetProcessId(out var pid) is 0 or NoSingleProcess &&
                    pid==Environment.ProcessId && entry is IAudioMeterInformation &&
                    c.GetState(out var state)==0 && state==AudioSessionState.Active)
                {
                    session=entry;
                    return true;
                }
                CoreAudioInterop.Release(entry);
            }
            return false;
        }
        finally { CoreAudioInterop.Release(list); }
    }

    internal float? Measure()
    {
        if (session==null && !FindPlayer()) return null;
        CoreAudioInterop.ThrowIfFailed(((IAudioMeterInformation)session!).GetPeakValue(out float peak));
        return peak;
    }

    public void Dispose()
    {
        CoreAudioInterop.Release(session);
        CoreAudioInterop.Release(manager);
        CoreAudioInterop.Release(endpoint);
        CoreAudioInterop.Release(devices);
    }
}
