# Run against an unpackaged candidate. No keyboard input or real profile is used.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installation,
    [string]$FrontendDirectory = $Installation,
    [ValidateSet('Top','Bottom')][string]$Edge = 'Bottom',
    [switch]$Shortcut
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$installationPath = (Resolve-Path -LiteralPath $Installation).Path
$frontendPath = (Resolve-Path -LiteralPath $FrontendDirectory).Path
$exe = Join-Path $frontendPath 'OverlayFrontend.WinUI.exe'
if (!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath "$installationPath/runtime/Bridge/WidgetBridge.exe")) {
    throw 'Provide a built frontend and installation.'
}
if (!('DockStartupProbe' -as [type])) {
    Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class DockStartupProbe {
    delegate bool Callback(IntPtr h, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback visit, IntPtr unused);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int size);
    [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    public static bool ShortcutFree() {
        if (!RegisterHotKey(IntPtr.Zero, 0x4ab, 3, 0x77)) {
            int code = Marshal.GetLastWin32Error();
            if (code != 1409) throw new InvalidOperationException("Shortcut error " + code);
            return false;
        }
        if (!UnregisterHotKey(IntPtr.Zero, 0x4ab)) throw new InvalidOperationException("Shortcut release failed");
        return true;
    }
    public static int CountDock(int app, out bool shown) {
        bool visible = false;
        int dock = 0;
        EnumWindows((h, unused) => {
            GetWindowThreadProcessId(h, out int owner);
            if (app != owner) return true;
            var text = new StringBuilder(80);
            GetWindowText(h, text, text.Capacity);
            string title = text.ToString();
            if (title == "Desktop dock") dock++;
            if (title == "Desktop dock" || title == "WidgetRail — WinUI frontend") visible |= IsWindowVisible(h);
            return true;
        }, IntPtr.Zero);
        shown = visible;
        return dock;
    }
}
'@
}
$root = Join-Path (Split-Path $PSScriptRoot) ('artifacts/desktop-dock/startup-' + [guid]::NewGuid().ToString('N'))
foreach ($enabled in $false,$true) {
    $profile = Join-Path $root "enabled-$enabled"
    New-Item -ItemType Directory -Path $profile -Force | Out-Null
    @{ schemaVersion=3; appearance=@{ railAtTop=($Edge -eq 'Top'); themeId='widgetrail.builtin.mono-ink';
       themeVersion='1.0.0'; interfaceScale=1; textScale=1; backdropOpacity=0.64; motion='system'; animateWidgetSwitching=$true }
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$profile/platform-settings.json" -Encoding utf8
    $rail = "$profile/rail-layout.json"
    @{ style='Floating'; size=40; gap=14; magnification=40; centerSelection=$true; liveIcons=$true;
       staticIcons=@(); dividers=@(); folders=@(); desktopDock=$enabled; desktopPrimaryOnly=$true; desktopShortcut=$Shortcut.IsPresent } |
        ConvertTo-Json | Set-Content -LiteralPath $rail -Encoding utf8
    $hash = (Get-FileHash -LiteralPath $rail).Hash
    if ($Shortcut -and ![DockStartupProbe]::ShortcutFree()) { throw 'Ctrl+Alt+F8 already in use.' }
    $arguments = @('--hidden','--shell-no-controller', ('--settings-root="' + $profile + '"'), ('--installation-root="' + $installationPath + '"'))
    $process = Start-Process -FilePath $exe -WorkingDirectory $frontendPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $firstPeerMs = $null
        do {
            if ($process.HasExited) { throw 'Test frontend exited early.' }
            $shown = $false
            $peers = [DockStartupProbe]::CountDock($process.Id, [ref]$shown)
            if ($shown) { throw 'The test overlay or dock appeared. Keep the pointer away from the tested edge.' }
            if ($peers -gt 1 -or (!$enabled -and $peers)) { throw 'Unexpected desktop peer.' }
            if ($peers -and $null -eq $firstPeerMs) { $firstPeerMs = $clock.ElapsedMilliseconds }
            Start-Sleep -Milliseconds 100
        } while ($clock.Elapsed.TotalSeconds -lt 6 -or ($enabled -and !$peers -and $clock.Elapsed.TotalSeconds -lt 20))
        $ids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id) AND Name='WidgetBridge.exe'")
        $log = "$profile/overlay.log"
        $starts = if (Test-Path -LiteralPath $log) { @(Select-String -LiteralPath $log -SimpleMatch 'event=worker-started').Count } else { 0 }
        $result = [pscustomobject]@{enabled=$enabled;edge=$Edge;firstPeerMs=$firstPeerMs;peers=$peers;bridges=$ids.Count;workerStarts=$starts}
        $result | ConvertTo-Json | Set-Content -LiteralPath "$profile/result.json"
        if ($peers -ne [int]$enabled -or $ids.Count -ne [int]$enabled -or $starts -ne 0) { throw "Unexpected startup state. See $profile/result.json" }
        if ($Shortcut -and [DockStartupProbe]::ShortcutFree() -eq $enabled) { throw 'Unexpected shortcut registration.' }
        $result
    } finally {
        if (!$process.HasExited) {
            & "$PSScriptRoot/Close-WinUiTestShell.ps1" -AppPid $process.Id
            if (!$process.WaitForExit(15000)) { throw "Test host $($process.Id) is still running." }
        }
        $process.Dispose()
    }
    if ((Get-FileHash -LiteralPath $rail).Hash -ne $hash) { throw 'Rail preference changed.' }
    if ($Shortcut -and ![DockStartupProbe]::ShortcutFree()) { throw 'Shortcut was not released.' }
}
Write-Host "Reports saved to $root"
