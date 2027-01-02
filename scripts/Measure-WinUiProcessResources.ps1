[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$OutputPath,
    [ValidateRange(2,3600)][int]$SampleSeconds = 30,
    [ValidateRange(500,10000)][int]$IntervalMilliseconds = 1000,
    [string]$ExpectedProcessName = 'OverlayFrontend.WinUI',
    [string]$Scenario = 'unspecified'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not ('WorkerMemory' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot '../tests/WidgetRuntime.Tests/WorkerMemory.cs')
}
$outputFile = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $outputFile) { throw 'Choose a new output path; resource evidence is never overwritten.' }
$null = New-Item -ItemType Directory -Force ([IO.Path]::GetDirectoryName($outputFile))
$root = Get-Process -Id $AppPid -ErrorAction Stop
if ($root.ProcessName -ne $ExpectedProcessName) { throw 'The supplied process is not the expected application.' }
$rootStarted = $root.StartTime.ToUniversalTime()
$executable = $root.Path
$executableHash = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
$known = @{}
$previousCpu = @{}
$samples = [Collections.Generic.List[object]]::new()
$clock = [Diagnostics.Stopwatch]::StartNew()
$previousElapsed = 0.0
$ending = 'duration-complete'
function Identity($Entry) { return "$($Entry.ProcessId):$($Entry.CreationDate.ToUniversalTime().Ticks)" }
function SameStart([DateTime]$First, [DateTime]$Second) {
    # CIM creation timestamps lose sub-microsecond precision.
    return [Math]::Abs(($First.ToUniversalTime()-$Second.ToUniversalTime()).Ticks) -lt 10
}
function Get-WidgetRailProcessInventory {
    if ($PSVersionTable.PSVersion.Major -lt 7) {
        Get-CimInstance -Query 'SELECT ProcessId,ParentProcessId,CreationDate FROM Win32_Process' -OperationTimeoutSec 3
        return
    }
    # A blocked WMI provider can outlast the entire sampling window. PowerShell
    # 7 exposes parentage directly, and rejects parents whose PID was recycled.
    foreach ($item in Get-Process) {
        $parent = $null
        try {
            $created = $item.StartTime
            if ($null -eq $created -or $created.ToUniversalTime() -lt $rootStarted) { continue }
            $parent = $item.Parent
            [pscustomobject]@{ ProcessId=$item.Id; ParentProcessId=$(if ($parent) { $parent.Id }); CreationDate=$created }
        } catch [InvalidOperationException] { }
        catch [System.ComponentModel.Win32Exception] { }
        finally {
            if ($null -ne $parent) { $parent.Dispose() }
            $item.Dispose()
        }
    }
}
while ($clock.Elapsed.TotalSeconds -lt $SampleSeconds) {
    $sampleStart = $clock.Elapsed.TotalSeconds
    # Read only identity/parentage; never collect command lines, titles or tokens.
    $inventory = @(Get-WidgetRailProcessInventory)
    $rootEntry = $inventory | Where-Object { $_.ProcessId -eq $AppPid -and (SameStart $_.CreationDate $rootStarted) } | Select-Object -First 1
    if ($null -eq $rootEntry) { $ending = 'root-exited-or-replaced'; break }
    $current = @{}
    $byPid = @{}
    foreach ($entry in $inventory) {
        $key = Identity $entry
        if ($known.ContainsKey($key)) {
            $current[$key] = $entry
            $byPid[[int]$entry.ProcessId] = $entry
        }
    }
    $current[(Identity $rootEntry)] = $rootEntry
    $byPid[$AppPid] = $rootEntry
    do {
        $added = $false
        foreach ($entry in $inventory) {
            if ($byPid.ContainsKey([int]$entry.ProcessId)) { continue }
            $parent = $byPid[[int]$entry.ParentProcessId]
            if ($parent -and $parent.CreationDate -le $entry.CreationDate) {
                $current[(Identity $entry)] = $entry
                $byPid[[int]$entry.ProcessId] = $entry
                $added = $true
            }
        }
    } while ($added)
    $rows = [Collections.Generic.List[object]]::new()
    $cpuDelta = 0.0
    foreach ($key in @($current.Keys)) {
        $entry = $current[$key]
        $known[$key] = $entry
        $process = $null
        try {
            $process = Get-Process -Id $entry.ProcessId -ErrorAction Stop
            if (-not (SameStart $process.StartTime $entry.CreationDate)) { continue }
            $cpu = $process.TotalProcessorTime.TotalSeconds
            if ($previousCpu.ContainsKey($key)) { $cpuDelta += [Math]::Max(0.0, $cpu - $previousCpu[$key]) }
            elseif ($samples.Count -gt 0) { $cpuDelta += $cpu }
            $previousCpu[$key] = $cpu
            try { $memory = [WorkerMemory]::SampleTreeMember($process) }
            catch [System.ComponentModel.Win32Exception] {
                $memory = @{ privateWorkingSet=$null; commit=$process.PrivateMemorySize64;
                    workingSet=$process.WorkingSet64; handles=$process.HandleCount }
            }
            $rows.Add([pscustomobject][ordered]@{ identity=$key; pid=$process.Id; name=$process.ProcessName;
                privateWorkingSetBytes=$memory.privateWorkingSet;
                privateBytes=$memory.commit; workingSetBytes=$memory.workingSet;
                handles=$memory.handles; cpuSeconds=$cpu })
        } catch [Microsoft.PowerShell.Commands.ProcessCommandException] { }
        catch [InvalidOperationException] { } # A sampled child can exit between identity and counters.
        finally { if ($null -ne $process) { $process.Dispose(); $process = $null } }
    }
    $elapsed = $clock.Elapsed.TotalSeconds
    $interval = $elapsed - $previousElapsed
    $missing = @($rows | Where-Object { $null -eq $_.privateWorkingSetBytes }).Count
    $samples.Add([ordered]@{ elapsedSeconds=$elapsed; observationMilliseconds=($elapsed-$sampleStart)*1000;
        privateWorkingSetBytes=$(if (!$missing) { ($rows | Measure-Object privateWorkingSetBytes -Sum).Sum });
        missingPrivateWorkingSet=$missing; handles=($rows | Measure-Object handles -Sum).Sum;
        processCount=$rows.Count; privateBytes=($rows | Measure-Object privateBytes -Sum).Sum;
        workingSetBytes=($rows | Measure-Object workingSetBytes -Sum).Sum;
        cpuPercentOfOneCore=$(if ($samples.Count -eq 0) { $null } else { 100*$cpuDelta/$interval }); processes=$rows.ToArray() })
    $previousElapsed = $elapsed
    $wait = [Math]::Min($SampleSeconds-$elapsed, [Math]::Max(0.0, $IntervalMilliseconds/1000-($elapsed-$sampleStart)))
    if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]($wait*1000)) }
}
$ordered = @($samples | ForEach-Object { [double]$_.privateBytes } | Sort-Object)
$report = [ordered]@{ schemaVersion=1; generatedUtc=[DateTime]::UtcNow.ToString('O'); rootPid=$AppPid;
    rootStartedUtc=$rootStarted.ToString('O'); executable=$executable; executableSha256=$executableHash;
    scenario=$Scenario; ending=$ending; sampleCount=$samples.Count;
    durationSeconds=$clock.Elapsed.TotalSeconds;
    peakSampledPrivateBytes=$(if ($ordered.Count) { $ordered[-1] } else { $null });
    medianSampledPrivateBytes=$(if ($ordered.Count) { $ordered[[int][Math]::Floor(($ordered.Count-1)/2)] } else { $null });
    limits='Sampled process-tree CPU, private commit, private and total working set, and handles. Short-lived children and between-sample peaks may be missed. GPU memory and frame presentation are not measured. First CPU interval is omitted.';
    samples=$samples.ToArray() }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outputFile
$root.Dispose()
if ($samples.Count -lt 2) { throw "Insufficient live samples: $($samples.Count); evidence retained at $outputFile" }
"Recorded $($samples.Count) samples to $outputFile"
