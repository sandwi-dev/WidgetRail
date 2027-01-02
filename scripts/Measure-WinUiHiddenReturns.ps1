<#
.SYNOPSIS
Run one unactivated WinUI comparison against a disposable installation.
.DESCRIPTION
Use a frontend built with EnableWidgetValidation=true. Each run needs a fresh
output directory. The default cycles the three bundled widgets. Settled adds
samples at 30, 130 and 300 seconds after dismissal. PlayniteFixture instead
uses a private copy of a Test-PlaynitePerformance -Prepare -PrepareOnly workspace.
With PlayniteFixture, Settled reopens the library after 130 seconds hidden.
The results measure logical readiness, not foreground input or visible painting.
#>
[CmdletBinding(DefaultParameterSetName='Returns')]
param(
    [Parameter(Mandatory)][string]$FrontendExecutable,
    [Parameter(Mandatory)][string]$InstallationRoot,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Settled,
    [Parameter(Mandatory,ParameterSetName='Library')][string]$PlayniteFixture
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$exe = (Resolve-Path -LiteralPath $FrontendExecutable).Path
$installation = (Resolve-Path -LiteralPath $InstallationRoot).Path
$work = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $work) { throw 'Select a fresh evidence directory.' }
foreach ($file in 'widget-catalog.json','runtime/Bridge/WidgetBridge.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $installation $file) -PathType Leaf)) {
        throw "Missing staged file $file"
    }
}
$null = New-Item -ItemType Directory -Path $work
$arguments = @('--hidden','--measure-hidden-presentation','--startup-case=returns',
    ('--installation-root="' + $installation + '"'), ('--settings-root="' + $work + '\return-profile"'))
if ($Settled) { $arguments += '--measure-settled' }
if ($PlayniteFixture) {
    $library = (Resolve-Path -LiteralPath $PlayniteFixture).Path
    foreach ($file in 'fixture/fixture-owned','fixture/performance.json','catalog/catalog-state.json') {
        if (!(Test-Path -LiteralPath (Join-Path $library $file) -PathType Leaf)) {
            throw "Missing performance fixture file $file"
        }
    }
    $copy = New-Item -ItemType Directory -Path (Join-Path $work 'library')
    foreach ($folder in 'fixture','catalog') {
        Copy-Item -LiteralPath (Join-Path $library $folder) -Destination $copy.FullName -Recurse
    }
    $arguments += '--fixture-library="' + $copy.FullName + '"'
}
$process = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $work -WindowStyle Hidden -PassThru
try {
    $process.Id | Set-Content -LiteralPath (Join-Path $work 'owner.txt')
    $seconds = if ($Settled) { 330 } else { 60 }
    & (Join-Path $PSScriptRoot 'Measure-WinUiProcessResources.ps1') -AppPid $process.Id -OutputPath (Join-Path $work 'tree.json') `
        -SampleSeconds $seconds -IntervalMilliseconds $(if ($Settled) { 2000 } else { 1000 }) -Scenario $PSCmdlet.ParameterSetName
    if (!$process.WaitForExit(60000)) { throw "Isolated measurement still running with PID $($process.Id)." }
    if ($process.ExitCode -ne 0) { throw "Isolated frontend exited with $($process.ExitCode)." }
    $rows = Get-Content -LiteralPath (Join-Path $work 'presentation-cost.json') -Raw | ConvertFrom-Json
    $last = @($rows)[-1]
    if ($last.PSObject.Properties['error']) { throw $last.error }
    if ($PlayniteFixture) {
        if ($last.phase -ne 'library-dismiss' -or @($rows | Where-Object phase -eq 'restored').Count -ne 1) {
            throw 'Missing library return evidence.'
        }
        if ($Settled -and @($rows | Where-Object phase -eq 'library-resume').Count -ne 1) {
            throw 'Missing library resume evidence.'
        }
    } else {
        $times = @($rows | Where-Object phase -eq 'return' | ForEach-Object { $_.readyMs } | Sort-Object)
        $expected = if ($Settled) { 'idle-300' } else { 'dismiss' }
        if ($times.Count -ne 20 -or $last.phase -ne $expected) { throw 'Incomplete return evidence.' }
        "Reopen median $([Math]::Round(($times[9] + $times[10]) / 2, 1)) ms, p95 $([Math]::Round($times[18], 1)) ms"
    }
    "Evidence recorded in $work"
} finally { $process.Dispose() }
