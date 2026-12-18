#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$RuntimeRoot,
    [ValidateRange(1,100)][int]$Rounds = 5,
    [string[]]$WidgetId
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Windows x64 is required.'
}
$repo = Split-Path $PSScriptRoot
$out = [IO.Path]::GetFullPath($OutputDirectory)
$runtime = (Resolve-Path -LiteralPath $RuntimeRoot).Path
if ((Test-Path -LiteralPath $out) -or !(Test-Path "$runtime/dotnet.exe") -or
    [IO.Path]::GetRelativePath($runtime, $out) -notmatch '^\.\.[\\/]|^[A-Za-z]:') {
    throw 'Use an extracted private runtime and a separate new output directory.'
}
$selected = @(Get-Content "$repo/eng/native-workers.json" -Raw | ConvertFrom-Json)
if ($WidgetId) {
    foreach ($id in $WidgetId) {
        if ($id -cnotin $selected) { throw "Unknown shipping native worker: $id" }
    }
    $selected = $WidgetId
}
$null = New-Item "$out/packages","$out/logs" -ItemType Directory
$cli = "$out/cli/wrail.exe"
function Invoke-WorkerTool([string]$Name, [string]$Tool, [string[]]$Arguments, [switch]$Unlock) {
    $log = "$out/logs/$Name.log"
    if ($Unlock) { $secret | & $Tool @Arguments *> $log } else { & $Tool @Arguments *> $log }
    if ($LASTEXITCODE) { throw "Failed $Name. See $log" }
}
function Median([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    ($sorted[[int][Math]::Floor(($sorted.Count-1)/2)] + $sorted[[int][Math]::Floor($sorted.Count/2)]) / 2
}
$save = @{}
foreach ($name in 'WRAIL_SIGNING_HOME','WidgetRailReleaseKey','WidgetRailSignedPackages','DOTNET_ROOT','DOTNET_ROOT_X64') {
    $save[$name] = [Environment]::GetEnvironmentVariable($name)
}
Push-Location $repo
try {
    # The test build alone pins this disposable fingerprint. No user catalogue
    # or real signing identity is used, and no production binary is replaced.
    $env:WRAIL_SIGNING_HOME = "$out/keys"
    $env:WidgetRailReleaseKey = $null
    $env:WidgetRailSignedPackages = $null
    $secret = [Guid]::NewGuid().ToString('N')
    Invoke-WorkerTool cli dotnet @('publish','tools/WrailCli','-c','Release','--no-self-contained',
        '--artifacts-path',"$out/build-cli",'-o',"$out/cli")
    Invoke-WorkerTool signer $cli @('key','generate','--name','benchmark') -Unlock
    $fp = ((Get-Content "$out/logs/signer.log" -Tail 1) -split ' ')[-1]
    if ($fp -cnotmatch '^[0-9a-f]{64}$') { throw 'Missing signing fingerprint.' }
    $roots = @(Get-ChildItem src/FirstPartyWidgets,samples -Directory)
    $sources = @{}
    foreach ($directory in $roots) {
        $manifest = Join-Path $directory.FullName 'manifest.json'
        if (!(Test-Path $manifest)) { continue }
        $m = Get-Content $manifest -Raw | ConvertFrom-Json
        if ($m.id -cnotin $selected) { continue }
        $sources[$m.id] = Join-Path $directory.FullName ([IO.Path]::GetFileNameWithoutExtension($m.entrypoint.assembly) + '.csproj')
    }
    foreach ($id in $selected) {
        if (!$sources[$id]) { throw "Missing source for $id" }
        $project = $sources[$id]
        Write-Output "Building $id"
        $folder = "$out/$id"
        $null = New-Item $folder -ItemType Directory
        Invoke-WorkerTool "$id-managed" $cli @('pack',$project,'--output',"$folder/managed.wrwidget",
            '--build-timeout-seconds','600')
        [IO.Compression.ZipFile]::ExtractToDirectory("$folder/managed.wrwidget", "$folder/managed")
        Invoke-WorkerTool "$id-native" $cli @('publish-native',$project,'--output',"$folder/native")
        foreach ($kind in 'managed','native') {
            Invoke-WorkerTool "$id-sign-$kind" $cli @('pack',"$folder/$kind",'--sign','benchmark',
                '--output',"$out/packages/$id-$kind.wrwidget") -Unlock
        }
    }
    $secret = $null
    Invoke-WorkerTool driver dotnet @('build','tests/FirstPartyWidgetConformance.Tests','-c','Release',
        '--artifacts-path',"$out/build-driver",'-o',"$out/runtime/Tests","-p:WidgetRailReleaseKey=$fp")
    Copy-Item -LiteralPath $runtime -Destination "$out/dotnet" -Recurse
    $env:DOTNET_ROOT = "$out/dotnet"
    $env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
    Invoke-WorkerTool trials "$out/runtime/Tests/FirstPartyWidgetConformance.Tests.exe" @(
        '--measure-packages',"$out/packages",$fp,$Rounds)
    $rows = @(Get-Content "$out/logs/trials.log" | Where-Object { $_.StartsWith('METRIC ') } |
        ForEach-Object { $_.Substring(7) | ConvertFrom-Json })
    if ($rows.Count -ne 2 * $Rounds * $selected.Count) { throw 'Incomplete worker measurements.' }
    $summary = foreach ($group in $rows | Group-Object id,runtime) {
        $runs = $group.Group
        if ($runs.Count -ne $Rounds) { throw "Incomplete group $($group.Name)" }
        [pscustomobject]@{
            id=$runs[0].id; runtime=$runs[0].runtime; launches=$runs.Count
            readyMs=Median $runs.ready; firstMs=Median $runs.firstMs; resumeMs=Median $runs.resumeMs
            privateMiB=(Median $runs.memory.privateWorkingSet)/1MB
            commitMiB=(Median $runs.memory.commit)/1MB
            backgroundMiB=(Median $runs.background.privateWorkingSet)/1MB
            archiveMiB=$runs[0].archive/1MB
        }
    }
    $summary | Export-Csv "$out/medians.csv"
    $summary | Format-Table id,runtime,firstMs,privateMiB,commitMiB
} finally {
    $secret = $null
    foreach ($item in $save.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($item.Key,$item.Value)
    }
    Pop-Location
}
