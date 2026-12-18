#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$RuntimeRoot,
    [switch]$WarmHost,
    [ValidateSet('net10','net10-repeat','net10-r2r',
        'net10-conserve1','net10-conserve3','net10-conserve5','net10-tier-off')]
    [string[]]$Variants = @('net10','net10-repeat'),
    [ValidateRange(1,100)][int]$Rounds = 10,
    [ValidateRange(10,100000)][int]$Actions = 100,
    [ValidateRange(0,3600000)][int]$IdleMilliseconds = 1000,
    [ValidateRange(0,8)][int]$TransientMiB = 0,
    [int]$Seed = 149
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Worker performance tests require Windows x64 PowerShell.'
}
$repo = Split-Path $PSScriptRoot
$dir = [IO.Path]::GetFullPath($OutputDirectory)
if (!$Variants.Count -or @($Variants | Sort-Object -Unique).Count -ne $Variants.Count) {
    throw 'Supply distinct variants.'
}
if (Test-Path -LiteralPath $dir) { throw 'Choose a new output directory.' }
$null = New-Item -ItemType Directory -Path $dir
$driver = Join-Path $dir 'runtime/Tests'
if ($RuntimeRoot) {
    # Use a disposable copy in the same relative location as the release.
    # AppContainer permissions must never be changed on the supplied directory.
    $source = (Resolve-Path -LiteralPath $RuntimeRoot).Path
    if (!(Test-Path -LiteralPath "$source/dotnet.exe") -or
        [IO.Path]::GetRelativePath($source, $dir) -notmatch '^\.\.[\\/]|^[A-Za-z]:') {
        throw 'Use an extracted Windows runtime and a separate output directory.'
    }
    Copy-Item -LiteralPath $source -Destination "$dir/dotnet" -Recurse
}
function Invoke-WorkerBuild([string]$Name, [string[]]$BuildArguments) {
    $log = Join-Path $dir "$Name-build.log"
    & dotnet @BuildArguments --artifacts-path "$dir/build" *> $log
    if ($LASTEXITCODE) { throw "Build failed. See $log" }
}
function Get-WorkerMedian([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    return ($sorted[[int][Math]::Floor(($sorted.Count-1)/2)] + $sorted[[int][Math]::Floor($sorted.Count/2)]) / 2
}

# Build all variants before measuring. Every process gets its own private copy
# of the runtime configuration. The AppContainer strips arbitrary environment flags.
Push-Location $repo
try {
    $commit = git rev-parse HEAD
    $dirty = [bool](git status --porcelain)
    $sdk = dotnet --version
    $patchHash = (git diff HEAD --binary | Out-String)
    $diffHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($patchHash)))
    Invoke-WorkerBuild 'driver' @('build','tests/WidgetRuntime.Tests','-c','Release','-o',$driver)
    $builds = @{}
    $manifest = foreach ($variant in $Variants) {
        $target = $variant.Split('-')[0]
        $r2r = $variant.EndsWith('-r2r')
        $key = "$target-$r2r"
        $path = Join-Path $dir $variant
        # Keep the source tree pristine even when the first variant for
        # this runtime has a GC or JIT override.
        if (!$builds.ContainsKey($key)) {
            $published = Join-Path $dir "build-$key"
            $build = @('publish','src/WidgetWorkerHost','-c','Release','-r','win-x64',
                '--self-contained','false','-o',$published,"-p:PublishReadyToRun=$r2r")
            Invoke-WorkerBuild $variant $build
            Copy-Item -LiteralPath "$driver/WidgetRuntime.Tests.dll" -Destination $published
            $builds[$key] = $published
        }
        Copy-Item -LiteralPath $builds[$key] -Destination $path -Recurse
        $config = Join-Path $path 'WidgetWorkerHost.runtimeconfig.json'
        $settings = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json -AsHashtable
        if ($settings.runtimeOptions.tfm -ne "$target.0") { throw "Unexpected target for $variant" }
        $props = $settings.runtimeOptions.configProperties
        if ($variant -match '-conserve(1|3|5)$') {
            $props['System.GC.ConserveMemory'] = [int]$Matches[1]
        } elseif ($variant -eq 'net10-tier-off') {
            $props['System.Runtime.TieredCompilation'] = $false
        }
        $settings | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $config
        $files = @(Get-ChildItem -LiteralPath $path -File -Recurse | Where-Object Extension -ne '.pdb')
        [ordered]@{variant=$variant; bytes=($files|Measure-Object Length -Sum).Sum
            config=$settings.runtimeOptions
            sha256=@($files | Sort-Object FullName | ForEach-Object {
                [ordered]@{file=[IO.Path]::GetRelativePath($path,$_.FullName); hash=(Get-FileHash -LiteralPath $_.FullName).Hash}
            })}
    }
} finally { Pop-Location }

$os = Get-CimInstance Win32_OperatingSystem
[ordered]@{schemaVersion=1; commit=$commit; dirty=$dirty; diffSha256=$diffHash; sdk=$sdk; build=$os.BuildNumber
    physicalKiB=$os.TotalVisibleMemorySize; freeKiB=$os.FreePhysicalMemory
    seed=$Seed; warmHost=[bool]$WarmHost; rounds=$Rounds; actions=$Actions; idleMs=$IdleMilliseconds; transientMiB=$TransientMiB; variants=@($manifest)
    measurement='AppContainer worker and simulated audio broker. Latency ends at host materialization, before WinUI.'} |
    ConvertTo-Json -Depth 16 | Set-Content -LiteralPath "$dir/manifest.json"
$random = [Random]::new($Seed)
$rows = [Collections.Generic.List[object]]::new()
foreach ($round in 1..$Rounds) {
    $order = [string[]]$Variants.Clone()
    for ($i=$order.Length-1; $i -gt 0; $i--) {
        $j = $random.Next($i+1)
        $order[$i],$order[$j] = $order[$j],$order[$i]
    }
    foreach ($variant in $order) {
        $result = Join-Path $dir "$round-$variant.json"
        $launch = [Diagnostics.ProcessStartInfo]::new("$driver/WidgetRuntime.Tests.exe")
        $launch.UseShellExecute = $false
        $launch.CreateNoWindow = $true
        $launch.RedirectStandardError = $true
        $launch.RedirectStandardOutput = $true
        foreach ($arg in '--measure-worker', "$dir/$variant", $Actions, $IdleMilliseconds, $result, $TransientMiB) {
            $launch.ArgumentList.Add([string]$arg)
        }
        if ($WarmHost) { $launch.ArgumentList.Add('--warm-host') }
        if ($RuntimeRoot) {
            $launch.Environment['DOTNET_ROOT'] = "$dir/dotnet"
            $launch.Environment['DOTNET_ROOT_X64'] = "$dir/dotnet"
            $launch.Environment['WRAIL_EXPECT_PRIVATE_RUNTIME'] = "$dir/dotnet"
        }
        $process = [Diagnostics.Process]::Start($launch)
        try {
            $errors = $process.StandardError.ReadToEndAsync()
            $stdout = $process.StandardOutput.ReadToEndAsync()
            if (!$process.WaitForExit(60000 + $IdleMilliseconds + 2000 * $Actions)) {
                $process.Kill($true)
                throw "Trial timed out for $variant"
            }
            ($stdout.GetAwaiter().GetResult() + $errors.GetAwaiter().GetResult()) | Set-Content "$result.log"
            $code = $process.ExitCode
        } finally { $process.Dispose() }
        if ($code -or !(Test-Path -LiteralPath $result)) { throw "Trial failed. See $result.log" }
        $m = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
        if ("net$($m.runtimeVersion.Split('.')[0])" -ne $variant.Split('-')[0]) {
            throw "Unexpected runtime $($m.runtimeVersion) for $variant."
        }
        $cold = if ($WarmHost) { Get-Content -LiteralPath "$result.cold.json" -Raw | ConvertFrom-Json } else { $m }
        if ($m.runtimeVersion -ne $cold.runtimeVersion) { throw 'Runtime changed within the trial.' }
        $row = [pscustomobject]@{round=$round; variant=$variant; transientMiB=$TransientMiB; runtime=$m.runtimeVersion
            coldFirstMs=$cold.firstMs; coldReadyMs=$cold.readyMs
            firstMs=$m.firstMs; readyMs=$m.readyMs; snapshotMs=$m.firstMs-$m.readyMs
            p50Ms=$m.p50; p95Ms=$m.p95; p99Ms=$m.p99; worstMs=$m.worst
            cpuMs=$m.cpuMs; initialMiB=$m.initial.privateWorkingSet/1MB; activeMiB=$m.active.privateWorkingSet/1MB
            backgroundMiB=$m.background.privateWorkingSet/1MB; commitMiB=$m.background.commit/1MB
            allocatedMiB=$m.gc.allocatedBytes/1MB; gcPauseMs=$m.gc.pauseMs; gen2=$m.gc.collections[2]; heapAtLastGcMiB=$m.gc.heapAtLastGcBytes/1MB
            resumeMs=$m.resumeMs; stopMs=$m.stopMs}
        $rows.Add($row)
        $row | Export-Csv -LiteralPath "$dir/runs.csv" -Append
    }
}
$medians = foreach ($variant in $Variants) {
    $trials = @($rows | Where-Object variant -eq $variant)
    $summary = [ordered]@{variant=$variant; runtime=$trials[0].runtime; launches=$trials.Count}
    foreach ($name in $trials[0].PSObject.Properties.Name | Where-Object {$_ -notin 'round','variant','runtime'}) {
        $summary[$name] = [Math]::Round((Get-WorkerMedian $trials.$name), 3)
    }
    [pscustomobject]$summary
}
$medians | Export-Csv -LiteralPath "$dir/medians.csv"
$medians | Format-Table variant, runtime, coldFirstMs, firstMs, p95Ms, activeMiB, backgroundMiB, commitMiB, resumeMs
