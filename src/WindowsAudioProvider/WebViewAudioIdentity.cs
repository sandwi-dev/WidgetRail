namespace WidgetRail.WindowsAudioProvider;

/// <summary>Presentation only. Lifetime is one Core Audio session registration on one endpoint.</summary>
internal readonly struct WebViewAudioIdentity(uint bridgeId, ulong observed, Func<uint, LiveAudioProcess?> read)
{
    public WebViewAudioIdentity()
        : this((uint)Environment.ProcessId, (ulong)DateTime.UtcNow.ToFileTimeUtc(), LiveAudioProcess.Read) { }

    internal static bool IsGenericName(string? name) =>
        string.Equals(name, "msedgewebview2", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);

    internal string? Resolve(string? fallback, int processResult, uint pid, AudioSessionState state,
        Func<bool> stillCurrent) => Resolve(fallback, processResult, pid, state, stillCurrent, out _);

    internal string? Resolve(string? fallback, int processResult, uint pid, AudioSessionState state,
        Func<bool> stillCurrent, out bool verified)
    {
        verified = false;
        // AUDCLNT_S_NO_SINGLE_PROCESS also returns a PID, but only identifies the creator.
        // Inactive still has a stream. Revalidate it like active audio, even on the first read.
        if (!IsGenericName(fallback) || processResult != 0 || pid is 0 or > int.MaxValue ||
            state is not (AudioSessionState.Active or AudioSessionState.Inactive) ||
            read(pid) is not { } leaf || leaf.Created >= observed ||
            !IsHosted(leaf) || !stillCurrent() || read(pid) != leaf) return fallback;
        verified = true;
        return "WidgetRail WebView";
    }

    private bool IsHosted(LiveAudioProcess leaf)
    {
        // OwnedBridgeProcess launches WidgetBridge directly in both packaged and dev layouts.
        // Match this bridge's actual parent, never another instance found by executable name.
        if (!Path.GetFileName(leaf.Image).Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase) ||
            read(bridgeId) is not { } bridge ||
            !Path.GetFileName(bridge.Image).Equals("WidgetBridge.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        var child = leaf;
        for (var depth = 0; depth < 4; depth++)
        {
            if (child.ParentId == 0 || read(child.ParentId) is not { } parent ||
                parent.Created == 0 || parent.Created >= child.Created) return false;
            if (parent.Id == bridge.ParentId)
                return parent.Created < bridge.Created &&
                    Path.GetFileName(parent.Image).Equals("OverlayFrontend.WinUI.exe", StringComparison.OrdinalIgnoreCase);
            if (!parent.Image.Equals(leaf.Image, StringComparison.OrdinalIgnoreCase)) return false;
            child = parent;
        }
        return false;
    }
}
