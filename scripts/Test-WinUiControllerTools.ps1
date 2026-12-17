[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BridgeInstallation,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$SettingsSoak,
    [switch]$PreferencePages
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh evidence directory.' }
$installation = (Resolve-Path -LiteralPath $BridgeInstallation).Path
foreach ($id in 'Settings','ControllerMapper') {
    if (!(Test-Path -LiteralPath (Join-Path $installation "runtime/$id/manifest.json"))) {
        throw "Stage an isolated WinUI installation with $id."
    }
}
$exe = Join-Path $root 'src/OverlayFrontend.WinUI/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/OverlayFrontend.WinUI.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Build the x64 Debug validation frontend.' }
$bin = (New-Item -ItemType Directory -Path "$output/apps" -Force).FullName
& dotnet publish (Join-Path $root 'tests/ControllerForegroundProbe') -c Debug -r win-x64 --self-contained false -o $bin *> "$output/build.log"
if ($LASTEXITCODE) { throw 'Controller probe build failed.' }
foreach ($letter in 'A','B') {
    Copy-Item -LiteralPath "$bin/ControllerForegroundProbe.exe" -Destination "$bin/WRailControllerProbe$letter.exe"
}

function Wait-ControllerTestFile([string]$File,[int]$Seconds) {
    $until = [datetime]::UtcNow.AddSeconds($Seconds)
    while (!(Test-Path -LiteralPath $File) -and !(Test-Path -LiteralPath $result)) {
        if ($shell.HasExited -or [datetime]::UtcNow -ge $until) { throw "Fixture stopped or timed out waiting for $File." }
        Start-Sleep -Milliseconds 90
    }
}

$tests = if ($PreferencePages) { 'controller-tools' } else { 'app-mapping','controller-tools' }
foreach ($test in $tests) {
    $dir = (New-Item -ItemType Directory -Path "$output/$test").FullName
    $result = "$dir/result.json"
    $null = New-Item -ItemType Directory -Path "$dir/profile","$dir/catalog"
    @{ InitialWidgetId = 'settings'; InstallationRoot = $installation; SettingsRoot = "$dir/profile"
       InstalledCatalogRoot = "$dir/catalog"; LayoutDiagnosticsPath = "$dir/layout.json" } |
        ConvertTo-Json | Set-Content -LiteralPath "$dir/config.json"
    $arguments = @('--show','--shell-no-controller', ('--shell-config="' + $dir + '/config.json"'),
        ('--validate-' + $test + '="' + $result + '"'))
    if ($test -eq 'app-mapping') { $arguments += '--test-game-handoff' }
    else {
        $arguments += '--validation-platform-activation'
        if ($PreferencePages) {
            # The validation shell launches and closes its own delayed window.
            Copy-Item -LiteralPath $bin -Destination "$dir/apps" -Recurse
            $arguments += '--study-preferences','--close-feedback-probe'
        }
        elseif ($SettingsSoak) { $arguments += '--settings-navigation-soak' }
    }
    $probes = [Collections.Generic.List[Diagnostics.Process]]::new()
    $shell = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if ($test -eq 'app-mapping') {
            foreach ($stage in 'ready','other','return') {
                Wait-ControllerTestFile "$result.$stage" 18
                if (Test-Path -LiteralPath $result) { break }
                $shell.Refresh()
                $letter = if ($stage -eq 'other') { 'B' } else { 'A' }
                $channel = if ($stage -eq 'return') { '"'+$result+'"' } else { 'observe' }
                # These interactive text fields must be visible to qualify as a
                # foreground return destination. Input delivery is observed only.
                $probes.Add((Start-Process -FilePath "$bin/WRailControllerProbe$letter.exe" -WorkingDirectory $bin -WindowStyle Normal -PassThru -ArgumentList @(
                    $shell.Id.ToString(),$shell.MainWindowHandle.ToString(),$channel)))
            }
        }
        Wait-ControllerTestFile $result 200
        $run = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
        if (!$run.passed) { throw $run.error }
        $run.checks
    }
    finally {
        foreach ($probe in $probes) {
            if (!$probe.HasExited) {
                $probe.Refresh()
                $null = $probe.CloseMainWindow()
                if (!$probe.WaitForExit(3000)) { Stop-Process -InputObject $probe }
            }
            $probe.Dispose()
        }
        if (!$shell.HasExited) { & (Join-Path $PSScriptRoot 'Close-WinUiTestShell.ps1') -AppPid $shell.Id }
        $shell.Dispose()
    }
}
