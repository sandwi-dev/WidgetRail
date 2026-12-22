[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BridgeInstallation,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$SettingsSoak,
    [switch]$ReceiverInput,
    # Requires WinApp CLI, a US keyboard layout and Caps Lock off.
    [switch]$CompareKeyboardInput,
    [switch]$PreferencePages
)
$ErrorActionPreference = 'Stop'
if ($CompareKeyboardInput) {
    if ($PreferencePages) { throw 'Keyboard comparison requires the mapping runner.' }
    $ReceiverInput = $true
    $null = Get-Command winapp -ErrorAction Stop
}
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

$tests = if ($CompareKeyboardInput) { 'app-mapping' } elseif ($PreferencePages) { 'controller-tools' } else { 'app-mapping','controller-tools' }
foreach ($test in $tests) {
    $dir = (New-Item -ItemType Directory -Path "$output/$test").FullName
    $result = "$dir/result.json"
    $null = New-Item -ItemType Directory -Path "$dir/profile","$dir/catalog"
    @{ InitialWidgetId = 'settings'; InstallationRoot = $installation; SettingsRoot = "$dir/profile"
       InstalledCatalogRoot = "$dir/catalog"; LayoutDiagnosticsPath = "$dir/layout.json" } |
        ConvertTo-Json | Set-Content -LiteralPath "$dir/config.json"
    $arguments = @('--show','--shell-no-controller', ('--shell-config="' + $dir + '/config.json"'),
        ('--validate-' + $test + '="' + $result + '"'))
    if ($test -eq 'app-mapping') {
        $arguments += '--test-game-handoff'
        if ($ReceiverInput) {
            $arguments += '--test-receiver-input'
            if ($CompareKeyboardInput) { $arguments += '--compare-keyboard-input' }
            Copy-Item -LiteralPath "$bin/WRailControllerProbeA.exe" -Destination "$dir/WRailControllerProbeA.exe"
            foreach ($file in Get-ChildItem -LiteralPath $bin -File -Filter 'ControllerForegroundProbe.*') {
                Copy-Item -LiteralPath $file.FullName -Destination $dir
            }
        }
    }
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
            foreach ($stage in 'ready','other','back','shared','return') {
                Wait-ControllerTestFile "$result.$stage" 18
                if (Test-Path -LiteralPath $result) { break }
                $shell.Refresh()
                $letter = if ($stage -in 'other','shared') { 'B' } else { 'A' }
                $channel = if ($stage -eq 'return') { '"'+$result+'"' } else { 'observe' }
                # These interactive text fields must be visible to qualify as a
                # foreground return destination. Only the final A instance may
                # receive the fixed sample after its identity has been verified.
                $location = if ($ReceiverInput -and $letter -eq 'A') { $dir } else { $bin }
                $launch = @($shell.Id.ToString(),$shell.MainWindowHandle.ToString(),$channel)
                if ($ReceiverInput -and $stage -eq 'return') {
                    $launch += $(if ($CompareKeyboardInput) { '--compare' } else { '--receiver' })
                }
                $probe = Start-Process -FilePath "$location/WRailControllerProbe$letter.exe" -WorkingDirectory $location -WindowStyle Normal -PassThru -ArgumentList $launch
                $probes.Add($probe)
                if ($CompareKeyboardInput) {
                    # Starting a process does not guarantee it will become the foreground window.
                    # Focus only this stage's receiver, before the keyboard handoff starts.
                    if (!$probe.WaitForInputIdle(5000) -or $probe.HasExited) {
                        throw "Foreground probe $stage did not start for shell $($shell.MainWindowHandle)."
                    }
                    & winapp ui focus KeyboardReceiver --app $probe.Id --json |
                        Set-Content -LiteralPath "$dir/focus-$stage.json"
                    if ($LASTEXITCODE) { throw "Probe $stage did not take focus." }
                }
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
