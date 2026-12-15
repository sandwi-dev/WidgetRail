[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FrontendExecutable,
    [Parameter(Mandatory)][string]$InstallationRoot,
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$RunName,
    [ValidateSet('control','IconNoGridOptimization','DeferContextFlyoutInit','OptimizeApplyStyles','DefaultStyleOptimizations', IgnoreCase=$false)]
    [string]$Change='control'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$frontend=(Resolve-Path -LiteralPath $FrontendExecutable).Path
$installation=(Resolve-Path -LiteralPath $InstallationRoot).Path
if(!(Test-Path -LiteralPath "$installation/widget-catalog.json") -or
   !(Test-Path -LiteralPath "$installation/runtime/Bridge/WidgetBridge.exe")){
    throw 'InstallationRoot must contain widget-catalog.json and runtime/Bridge/WidgetBridge.exe.'
}
$workspaceRoot=(Resolve-Path -LiteralPath $Workspace).Path
$fixture=Join-Path $workspaceRoot 'fixture'
$catalog=Join-Path $workspaceRoot 'catalog'
$output=Join-Path $workspaceRoot $RunName
if(!(Test-Path -LiteralPath "$fixture/fixture-owned") -or !(Test-Path -LiteralPath "$catalog/catalog-state.json")){
    throw 'Prepare an isolated workspace with Test-PlaynitePerformance.ps1 first.'
}
$settings=Get-Content -LiteralPath "$fixture/performance.json" -Raw | ConvertFrom-Json
if($settings.GameCount -lt 100){throw 'Use a fixture with at least 100 games.'}
New-Item -ItemType Directory -Path $output | Out-Null
@{ SettingsRoot="$output/profile"; InstalledCatalogRoot=$catalog; InstallationRoot=$installation
   InitialWidgetId='settings' } | ConvertTo-Json | Set-Content -LiteralPath "$output/config.json"
@{ Fixture=$settings; Frontend=$frontend; Installation=$installation; Change=$Change
   FrontendSha256=(Get-FileHash -LiteralPath (Join-Path (Split-Path $frontend) 'OverlayFrontend.WinUI.dll')).Hash
   CatalogSha256=(Get-FileHash -LiteralPath "$catalog/catalog-state.json").Hash
} | ConvertTo-Json | Set-Content -LiteralPath "$output/provenance.json"
$arguments=@("--shell-config=`"$output/config.json`"","--measure-xaml=`"$output/result.json`"",
    "--validation-xaml-change=$Change",'--shell-no-controller','--validation-platform-activation')
$oldFixture=$env:WRAIL_PLAYNITE_PROCESS_FIXTURE_ROOT
$app=$null
try {
    $env:WRAIL_PLAYNITE_PROCESS_FIXTURE_ROOT=$fixture
    $app=Start-Process -FilePath $frontend -WorkingDirectory (Split-Path $frontend) -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        if($app.HasExited){throw "Validation process exited early ($($app.ExitCode))."}
        if($timer.Elapsed.TotalSeconds -gt 90){throw 'XAML measurement timed out.'}
        Start-Sleep -Milliseconds 100
    } until(Test-Path -LiteralPath "$output/result.json")
    $result=Get-Content -LiteralPath "$output/result.json" -Raw | ConvertFrom-Json
    if(!$result.passed){throw "$($result.phase) failed. $($result.error)"}
    foreach($flag in $result.flags.PSObject.Properties){
        if($flag.Value -ne ($Change -ceq $flag.Name)){throw "Unexpected state of $($flag.Name)."}
    }
} finally {
    $env:WRAIL_PLAYNITE_PROCESS_FIXTURE_ROOT=$oldFixture
    if($app){
        if(!$app.HasExited){& (Join-Path $PSScriptRoot 'Close-WinUiTestShell.ps1') -AppPid $app.Id}
        if(!$app.WaitForExit(12000) -or $app.ExitCode -ne 0){throw 'Validation process failed to shut down cleanly.'}
    }
}
Write-Output "Completed XAML measurement in $output"
