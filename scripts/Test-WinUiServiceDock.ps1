# The dock journeys use real pointer and wheel events. The waveform check
# plays a muted loopback WAV through the packaged YouTube Music player.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ValidationExecutable,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('WidgetRail-dock-' + [guid]::NewGuid().ToString('N'))),
    [ValidateSet('spotify','ytm','ytm-wave')][string[]]$Service = @('spotify','ytm'),
    [ValidateRange(1.0,1.25)][double]$TextScale = 1.0,
    [ValidateSet('top','bottom')][string[]]$Edge = @('top','bottom')
)
$ErrorActionPreference = 'Stop'
$frontend = (Get-Item -LiteralPath $ValidationExecutable).FullName
$fixture = (Get-Item -LiteralPath $FixtureDirectory).FullName
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw 'Use a fresh output directory.' }
if (-not [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes([IO.Path]::ChangeExtension($frontend, '.dll'))).Contains('EnableServiceDockValidation')) {
    throw 'Build the WinUI validation frontend with service dock checks.'
}
if (!(Test-Path -LiteralPath "$fixture/WidgetBridge.Tests.exe") -or (Get-ChildItem -LiteralPath $fixture -Filter '*.marker')) {
    throw 'Use the original WidgetBridge.Tests build output.'
}
foreach ($name in $Service) {
    $installation = Join-Path $root "$name/installation"
    $bridge = Join-Path $installation 'runtime/Bridge'
    $null = New-Item -ItemType Directory -Path $bridge
    foreach ($entry in Get-ChildItem -LiteralPath $fixture) {
        Copy-Item -LiteralPath $entry.FullName -Destination $bridge -Recurse
    }
    Copy-Item -LiteralPath "$bridge/WidgetBridge.Tests.exe" -Destination "$bridge/WidgetBridge.exe" -Force
    $wave = $name -eq 'ytm-wave'
    $marker = if ($wave) { 'ytm' } else { $name }
    [IO.File]::WriteAllText("$bridge/$marker-dock.marker", 'isolated')
    if ($wave) { [IO.File]::WriteAllText("$bridge/ytm-wave.marker", 'isolated') }
    [IO.File]::WriteAllText("$installation/widget-catalog.json", '{"catalogVersion":1,"bundledWidgets":[]}')
    $validation = if ($wave) { '--validate-ytm-wave' } else { '--validate-service-dock' }
    foreach ($position in $Edge) {
        $dir = Join-Path $root "$name/$position"
        $result = "$dir/result.json"
        $null = New-Item -ItemType Directory -Path "$dir/profile","$dir/catalog"
        $config = @{
            SettingsRoot="$dir/profile"; InstalledCatalogRoot="$dir/catalog"
            InstallationRoot=$installation; InitialWidgetId='indexed-owned'
        }
        $settings = @{
            schemaVersion=3
            appearance=@{
                railAtTop=($position -eq 'top'); themeId='widgetrail.builtin.velvet-dusk'; themeVersion='1.0.0'
                textScale=$TextScale; interfaceScale=1; backdropOpacity=.64; motion=$(if ($wave) { 'full' } else { 'reduced' })
            }
            controllers=@{exclusiveControl=$false}
        }
        [IO.File]::WriteAllText("$dir/shell.json", ($config | ConvertTo-Json))
        [IO.File]::WriteAllText("$dir/profile/platform-settings.json", ($settings | ConvertTo-Json -Depth 6))
        $arguments = @('--show','--shell-no-controller','--validation-platform-activation',
            ('--shell-config="' + $dir + '/shell.json"'), ($validation + '="' + $result + '"'))
        $app = Start-Process -FilePath $frontend -WindowStyle Hidden -WorkingDirectory (Split-Path $frontend) -ArgumentList $arguments -PassThru
        try {
            $end = [datetime]::UtcNow.AddSeconds(90)
            $report = $null
            do {
                Start-Sleep -Milliseconds 150
                if (Test-Path -LiteralPath $result) {
                    try { $report = [IO.File]::ReadAllText($result) | ConvertFrom-Json } catch { }
                }
            } until ($report -or $app.HasExited -or [datetime]::UtcNow -ge $end)
            if (!$report.passed) { throw "$name $position failed. $($report.error) See $result." }
            if ($wave) { "$name $position passed with $($report.points.Count) measurements. See $result." }
            else { "$name $position passed $($report.checks.Count) checks. See $result." }
        }
        finally {
            if (!$app.HasExited) {
                & (Join-Path $PSScriptRoot 'Close-WinUiTestShell.ps1') -AppPid $app.Id
                if (!$app.WaitForExit(12000)) { throw "The test shell did not close." }
            }
            $app.Dispose()
        }
    }
}
