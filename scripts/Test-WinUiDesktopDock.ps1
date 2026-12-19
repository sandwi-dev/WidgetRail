# Requires a Debug x64 WinUI validation build and the Debug WidgetSwitchFixture.
# Automated runs use Ctrl+Alt+F8 and send navigation only to the test windows.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BridgeInstallation,
    [ValidateSet('Top', 'Bottom')][string]$Edge = 'Top',
    [switch]$Actions,
    [switch]$Context,
    [switch]$Cover,
    [switch]$Wave,
    [switch]$PreparedIcons,
    [ValidateSet('Default','LargeText','HighContrast','ReducedMotion','Solid')][string]$DisplayTest = 'Default',
    [switch]$Transfer,
    [switch]$Secondary,
    [switch]$Reserved,
    [switch]$Preferences,
    [switch]$Panels,
    [switch]$WithoutShortcut,
    [switch]$Group,
    [switch]$ClickThrough,
    [switch]$Displays,
    [switch]$Layout,
    [switch]$Pointer,
    [switch]$Interactive
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dir = Join-Path $root ('artifacts/desktop-dock/' + [guid]::NewGuid().ToString('N'))
if ($DisplayTest -ne 'Default' -and !$PreparedIcons) { throw 'Use -PreparedIcons for isolated display tests.' }
if ($Wave) { $Cover = $true }
if ($Context -or $Cover) { $Actions = $true }
if ($ClickThrough) { $Group = $true }
if ($Group) { $Panels = $true }
if ($Preferences -or $Secondary -or $Reserved) { $Transfer = $true }
if ($Transfer -or $Panels -or $Displays -or $Layout -or $PreparedIcons) {
    if ($Transfer -and $Panels -or $Actions -or $Interactive) { throw "Choose one dock test mode." }
    $config = Join-Path $dir 'shell.json'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    @{InstallationRoot=(Resolve-Path $BridgeInstallation).Path; SettingsRoot="$dir/settings"; InstalledCatalogRoot="$dir/catalog"
      InitialWidgetId='settings'; SwitchDiagnosticsPath="$dir/switches.log"} | ConvertTo-Json | Set-Content -LiteralPath $config
} elseif ($Actions) {
    $bridge = Join-Path $dir 'installation/runtime/Bridge'
    New-Item -ItemType Directory -Path $bridge -Force | Out-Null
    $fixture = Join-Path $root 'tests/WidgetBridge.Tests/bin/Debug/net10.0-windows10.0.19041.0/win-x64'
    foreach ($entry in Get-ChildItem -LiteralPath $fixture) {
        Copy-Item -LiteralPath $entry.FullName -Destination $bridge -Recurse -Force
    }
    Copy-Item -LiteralPath "$bridge/WidgetBridge.Tests.exe" -Destination "$bridge/WidgetBridge.exe" -Force
    Set-Content "$bridge/replay-ui-fixture.marker" 'isolated'
    if ($Context) { Set-Content "$bridge/context-panel.marker" 'isolated' }
    Set-Content "$dir/installation/widget-catalog.json" '{"version":1,"widgets":[]}'
    $config = Join-Path $dir 'shell.json'
    @{InstallationRoot="$dir/installation"; SettingsRoot="$dir/settings"; InstalledCatalogRoot="$dir/catalog"
      InitialWidgetId='replay-approval'} | ConvertTo-Json | Set-Content -LiteralPath $config
} else {
    $config = & "$PSScriptRoot/New-WinUiSwitchFixture.ps1" -BridgeInstallation $BridgeInstallation -OutputDirectory $dir
    $catalogPath = Join-Path $dir 'installation/widget-catalog.json'
    $catalog = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
    $icons = @{ 'audio-mixer'='volume'; 'now-playing'='music'; 'games-apps'='play' }
    foreach ($widget in $catalog.widgets) {
        if ($icons.ContainsKey($widget.id)) { $widget.icon = $icons[$widget.id] }
    }
    $catalog | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $catalogPath -Encoding utf8
}
$settings = Join-Path $dir 'settings'
New-Item -ItemType Directory -Path $settings -Force | Out-Null
@{schemaVersion=3; appearance=@{
    themeId='widgetrail.builtin.mono-ink'; themeVersion='1.0.0'; interfaceScale=1
    textScale=$(if ($DisplayTest -eq 'LargeText'){1.5}else{1})
    contrast=$(if ($DisplayTest -eq 'HighContrast'){'High'}else{'System'})
    backdropOpacity=0.64; motion=$(if ($DisplayTest -eq 'ReducedMotion') {'reduced'} else {'system'}); animateWidgetSwitching=$true; railAtTop=($Edge -eq 'Top')
}} |
    ConvertTo-Json -Depth 3 | Set-Content "$settings/platform-settings.json" -Encoding utf8

$result = Join-Path $dir 'result.json'
$flags = '--shell-no-controller --validation-platform-activation --shell-config="' + $config + '" --validate-desktop-dock="' + $result + '"'
if ($PreparedIcons) { $flags += " --desktop-dock-display-test=$DisplayTest" }
if ($Layout) { $flags += ' --desktop-dock-layout' }
if ($Displays) { $flags += ' --desktop-dock-displays' }
if ($Reserved) { $flags += ' --desktop-dock-reserved' }
if ($Secondary) { $flags += ' --desktop-dock-secondary' }
if ($WithoutShortcut) {
    if (!$Panels -and !$Transfer -and !$Displays) { throw 'Choose Panels, Transfer or Displays to test without a global keyboard shortcut.' }
    $flags += ' --desktop-dock-no-shortcut'
}
if ($ClickThrough) { $flags += ' --desktop-dock-click-through' }
if ($Group) { $flags += ' --desktop-dock-group' }
if ($Panels) { $flags += ' --desktop-dock-panels' }
if ($Transfer) { $flags += ' --desktop-dock-bundled --desktop-dock-transfer' }
if ($Preferences) { $flags += ' --desktop-dock-preferences' }
if ($Cover -or $PreparedIcons) {
    $flags += if ($Cover) { ' --hidden --desktop-dock-cover' } else { ' --hidden --desktop-dock-prepared-icons' }
    @{ style=$(if ($DisplayTest -eq 'Solid') {'Solid'} else {'Floating'}); size=40; gap=14; magnification=40; centerSelection=$true; liveIcons=$true
       staticIcons=@(); dividers=@(); folders=@(); desktopDock=$true; desktopPrimaryOnly=$true
       desktopModes=@{'replay-approval'='Wide'} } | ConvertTo-Json -Depth 5 | Set-Content "$settings/rail-layout.json"
}
if ($Wave) { $flags += ' --desktop-dock-wave' }
if ($Context) { $flags += ' --desktop-dock-context' }
if ($Actions) { $flags += ' --desktop-dock-actions' }
if ($Pointer) { $flags += ' --desktop-dock-pointer' }
if ($Interactive) {
    $flags += ' --desktop-dock-interactive'
    Write-Host "Try any exposed part of the $Edge edge or Ctrl+Alt+F8. The preview ends in three minutes."
}
$project = Join-Path $root 'src/OverlayFrontend.WinUI/OverlayFrontend.WinUI.csproj'
$launch = & winapp run $project --no-build --arch x64 -p Platform=x64 --detach --json --args $flags
$appId = ($launch | ConvertFrom-Json).ProcessId
if (!$appId) { throw "Launch failed. $launch" }
$process = Get-Process -Id $appId
$timeout = if ($Interactive) { 240 } else { 115 }
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!$process.HasExited -and !(Test-Path -LiteralPath $result) -and $clock.Elapsed.TotalSeconds -lt $timeout) {
        Start-Sleep -Milliseconds 200
    }
    if (!(Test-Path -LiteralPath $result)) { throw "No validation result. See $dir" }
    $report = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
    Write-Host "Report saved to $result"
    if (!$report.passed) { throw $report.error }
    $report
} finally {
    if (!$process.HasExited) {
        & "$PSScriptRoot/Close-WinUiTestShell.ps1" -AppPid $appId
        if (!$process.WaitForExit(12000)) { throw "Test shell $appId did not close." }
    }
}
