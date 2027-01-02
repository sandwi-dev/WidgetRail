<#
.SYNOPSIS
Compare matched -Settled trials from Measure-WinUiHiddenReturns.ps1.
.DESCRIPTION
Each column reports the median and range across runs. Reopen p50 and p95
use nearest ranks within each run. Tree memory is sampled, never a high-water
counter. The final sample precedes the idle-300 mark by about one interval.
Supply separate directories for every run and use the same fixture and scale.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Baseline,
    [Parameter(Mandatory)][string[]]$Candidate
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Baseline.Count -ne $Candidate.Count) { throw 'Supply the same number of runs for each build.' }
$seen = @{}
function Read-ReturnTrial([string]$Directory) {
    $rows = Get-Content -LiteralPath (Join-Path $Directory 'presentation-cost.json') -Raw | ConvertFrom-Json
    $tree = Get-Content -LiteralPath (Join-Path $Directory 'tree.json') -Raw | ConvertFrom-Json
    $id = "$($tree.rootPid)/$($tree.rootStartedUtc)"
    if ($seen.ContainsKey($id)) { throw "Repeated trial in $Directory" }
    $seen[$id] = $true
    $returns = @($rows | Where-Object phase -eq 'return')
    $samples = $tree.samples
    $last = $samples[-1]
    if ($rows[-1].phase -ne 'idle-300' -or $returns.Count -ne 20 -or
        $last.elapsedSeconds -lt 300 -or $last.processes.name -notcontains 'WidgetBridge' -or
        $tree.rootPid -ne [int](Get-Content -LiteralPath (Join-Path $Directory 'owner.txt'))) {
        throw "Incomplete or mismatched settled evidence in $Directory"
    }
    foreach ($sample in $samples) {
        if ($sample.missingPrivateWorkingSet -or $sample.processCount -ne @($sample.processes.pid | Sort-Object -Unique).Count) {
            throw "Missing counters or duplicate process in $Directory"
        }
    }
    $times = @($returns.readyMs | Sort-Object)
    $dismiss = $rows | Where-Object phase -eq 'dismiss'
    $first = $rows | Where-Object phase -eq 'settings'
    [pscustomobject][ordered]@{
        Scale = $first.scale
        FirstSettingsMs = $first.readyMs
        ReopenP50Ms = $times[9]
        ReopenP95Ms = $times[18]
        FrontendAllocatedMiB = $dismiss.allocated / 1MB
        Publications = $dismiss.publications
        Gen0 = $dismiss.collections[0]
        Gen1 = $dismiss.collections[1]
        Gen2 = $dismiss.collections[2]
        PeakTreePrivateMiB = ($samples | Measure-Object privateWorkingSetBytes -Maximum).Maximum / 1MB
        PeakTreeCommitMiB = ($samples | Measure-Object privateBytes -Maximum).Maximum / 1MB
        IdleTreePrivateMiB = $last.privateWorkingSetBytes / 1MB
        IdleTreeCommitMiB = $last.privateBytes / 1MB
        IdleTreeWorkingSetMiB = $last.workingSetBytes / 1MB
        IdleTreeHandles = $last.handles
        IdleFrontendPrivateMiB = $rows[-1].frontend.privateWorkingSet / 1MB
        IdleBridgePrivateMiB = $rows[-1].bridge.privateWorkingSet / 1MB
    }
}
function Format-TrialRange([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    $median = ($sorted[$middle] + $sorted[$sorted.Count - 1 - $middle]) / 2
    '{0:0.##} ({1:0.##} - {2:0.##})' -f $median,$sorted[0],$sorted[-1]
}
$before = @($Baseline | ForEach-Object { Read-ReturnTrial $_ })
$after = @($Candidate | ForEach-Object { Read-ReturnTrial $_ })
if (@(($before + $after) | Select-Object -ExpandProperty Scale -Unique).Count -ne 1) {
    throw 'The runs used different display scales.'
}
foreach ($name in $before[0].PSObject.Properties.Name) {
    [pscustomobject]@{
        Metric = $name
        Baseline = Format-TrialRange ($before | Select-Object -ExpandProperty $name)
        Candidate = Format-TrialRange ($after | Select-Object -ExpandProperty $name)
    }
}
