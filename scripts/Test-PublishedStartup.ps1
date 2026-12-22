[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FrontendDirectory,
    [Parameter(Mandatory)][string]$InstallationRoot,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$frontend=[IO.Path]::GetFullPath($FrontendDirectory)
$installation=[IO.Path]::GetFullPath($InstallationRoot)
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $output){throw 'Choose a fresh smoke-test directory; existing profiles are never reset.'}
$exe=Join-Path $frontend 'OverlayFrontend.WinUI.exe'
if(!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath (Join-Path $installation 'widget-catalog.json'))){throw 'A complete published payload is required.'}
& (Join-Path $PSScriptRoot 'Assert-WinUiCaptureNativeExports.ps1') -DllPath (Join-Path $frontend 'WinUiWindowPreviewNative.dll')
New-Item -ItemType Directory -Path "$output/profile" -Force | Out-Null
$catalogFolder='widgets'
$bundlePath=Join-Path $installation 'initial-widgets.json'
$checkBundle=Test-Path -LiteralPath $bundlePath -PathType Leaf
$checks=@('Actual published executable','Browser owner initialized','Initial Settings widget ready','No handled startup failure')
if(Test-Path -LiteralPath "$installation/release.json"){
    $manifest=Get-Content -LiteralPath "$installation/release.json" -Raw|ConvertFrom-Json
    if($manifest.PSObject.Properties.Name -contains 'widgetPublisherFingerprint' -and $manifest.widgetPublisherFingerprint){$catalogFolder='signed-widgets'}
}
@{InstallationRoot=$installation;SettingsRoot="$output/profile";InstalledCatalogRoot="$output/profile/$catalogFolder";
    InitialWidgetId='settings';SwitchDiagnosticsPath="$output/startup.log"} | ConvertTo-Json | Set-Content "$output/shell.json"
$errorLog=Join-Path $env:LOCALAPPDATA 'WidgetRail/WinUI/diagnostics/frontend-errors.log'
$initialErrors=if(Test-Path -LiteralPath $errorLog){(Get-Item -LiteralPath $errorLog).Length}else{0}
$app=$null
try {
    # Exercise ordinary startup in the actual trimmed publication. No validation
    # compilation, controller capture, account data, or synthetic key presses.
    $app=Start-Process -FilePath $exe -WorkingDirectory $frontend -WindowStyle Hidden -PassThru `
        -ArgumentList @('--shell-no-controller',"--shell-config=`"$output/shell.json`"")
    $deadline=[DateTime]::UtcNow.AddSeconds(40)
    $ready=$false
    while([DateTime]::UtcNow -lt $deadline){
        $app.Refresh()
        if($app.HasExited){throw "Published frontend exited during startup ($($app.ExitCode))."}
        if(Test-Path -LiteralPath "$output/startup.log"){
            $trace=Get-Content -LiteralPath "$output/startup.log" -Raw
            if($trace -and $trace.Contains('startup phase=bridge-notifications-queued') -and $trace.Contains('startup phase=initial-widget-ready')){$ready=$true;break}
        }
        Start-Sleep -Milliseconds 200
    }
    if(!$ready){throw 'Published frontend did not reach the initial widget after browser-owner initialization.'}
    # Settings can be interactive while the bridge is still seeding packages.
    # A clean launch must admit the entire bundle before the probe exits.
    if($checkBundle){
        $initial=Get-Content -LiteralPath $bundlePath -Raw | ConvertFrom-Json
        $expected=@($initial.widgets | ForEach-Object { $_.id } | Sort-Object)
        $terminal=$null
        $catalogReady=$false
        $deadline=[DateTime]::UtcNow.AddSeconds(60)
        while([DateTime]::UtcNow -lt $deadline){
            if($app.HasExited){throw "Published frontend exited before catalogue validation ($($app.ExitCode))."}
            if(!$terminal -and (Test-Path -LiteralPath "$output/profile/overlay.log")){
                $terminal=Select-String -LiteralPath "$output/profile/overlay.log" -Pattern 'stage=installed-catalog-terminal result=(validated|rejected) packages=(\d+) ' | Select-Object -First 1
            }
            if($terminal){
                $catalogReady=Select-String -LiteralPath "$output/startup.log" -Pattern 'startup phase=(initial-)?catalog-complete ' -Quiet
                if($catalogReady -or $terminal.Matches[0].Groups[1].Value -eq 'rejected'){break}
            }
            Start-Sleep -Milliseconds 200
        }
        if(!$terminal){throw 'The bridge did not finish validating the starter catalogue.'}
        $observation=$terminal.Matches[0]
        if($observation.Groups[1].Value -ne 'validated' -or [int]$observation.Groups[2].Value -ne $expected.Count){
            throw "Expected $($expected.Count) starter packages. $($terminal.Line)"
        }
        if(!$catalogReady){throw 'The frontend never finished loading the validated catalogue.'}
        $statePath="$output/profile/$catalogFolder/catalog-state.json"
        $enabled=@()
        $receipts=@()
        if(Test-Path -LiteralPath $statePath){
            $state=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
            $enabled=@($state.widgets | Where-Object { $_.enabled } | ForEach-Object { $_.id } | Sort-Object)
            $receipts=@($state.seededPackageIds | Sort-Object)
        }
        if(($enabled -join ',') -cne ($expected -join ',') -or
            ($receipts -join ',') -cne ($expected -join ',')){
            throw 'The initially enabled widget IDs or seed receipts differ from the bundle.'
        }
        $checks+="Validated and enabled $($expected.Count) starter packages"
    }
    if(Test-Path -LiteralPath $errorLog){
        $stream=[IO.File]::Open($errorLog,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
        try {
            if($stream.Length -ge $initialErrors){$null=$stream.Seek($initialErrors,[IO.SeekOrigin]::Begin)}
            $reader=[IO.StreamReader]::new($stream)
            $newErrors=$reader.ReadToEnd()
            if($newErrors -match "pid=$($app.Id) source=(shell-handled|process-startup|dispatcher-unhandled|app-unhandled)"){
                throw 'Published frontend reported a startup failure; inspect frontend-errors.log.'
            }
        } finally {$stream.Dispose()}
    }
    @{passed=$true;processId=$app.Id;frontend=$frontend;checks=$checks} |
        ConvertTo-Json | Set-Content "$output/result.json"
    Write-Output ('PASS Published startup. ' + ($checks -join ' / '))
} catch {
    @{passed=$false;error=$_.Exception.Message} | ConvertTo-Json | Set-Content "$output/result.json"
    throw
} finally {
    if($app -and !$app.HasExited){
        & (Join-Path $PSScriptRoot 'Close-WinUiTestShell.ps1') -AppPid $app.Id
        Wait-Process -Id $app.Id -Timeout 15 -ErrorAction SilentlyContinue
        if(Get-Process -Id $app.Id -ErrorAction SilentlyContinue){throw 'Published startup probe did not close cleanly.'}
    }
}
