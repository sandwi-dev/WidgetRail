[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
function Assert-Probe([bool]$Success, [string]$Reason) {
    if (!$Success) { throw "$($trial.Name) failed $Reason" }
}
$trials=@(Get-ChildItem -LiteralPath $Directory -Directory | Where-Object Name -match '^(optional|baseline)\d+$' | Sort-Object Name)
if (!$trials.Count -or ($trials.Count % 2) -or @($trials | Where-Object Name -like 'optional*').Count*2 -ne $trials.Count) {
    throw "Expected baseline and optional pairs"
}
foreach ($trial in $trials) {
    if ($trial.Name -like 'optional*' -and ($trial.Name.Replace('optional','baseline') -notin $trials.Name)) { throw "Baseline missing" }
    $results=Get-Content -LiteralPath "$($trial.FullName)/result.txt" -Raw
    Assert-Probe ($results -match 'cpu_ms=([0-9.]+) peak_private_kib=(\d+) failures=0 hr=0') 'playback'
    $cpu=$Matches[1]
    $memory=$Matches[2]
    $positions=@(Import-Csv -LiteralPath "$($trial.FullName)/positions.csv")
    $data=@(Import-Csv -LiteralPath "$($trial.FullName)/audio.csv")
    $enabled=$trial.Name.StartsWith('optional')
    Assert-Probe ($positions.Count -gt 60 -and [int]$positions[-1].ms0 -gt 6000 -and [int]$positions[-1].ms1 -gt 4400) 'playback completion'
    $paused=@($positions|Where-Object {[int]$_.ms -ge 2020 -and [int]$_.ms -lt 2330})
    Assert-Probe ($paused.Count -ge 4 -and ([int]$paused[-1].ms0-[int]$paused[0].ms0) -lt 50 -and
        ([int]$paused[-1].ms1-[int]$paused[0].ms1) -gt 100) 'independent pause'
    Assert-Probe (@($paused|Where-Object {[double]$_.level0 -ne 0}).Count -eq 0) 'visual reset on pause'
    $ahead=@()
    $latestMisses=0
    $syncMisses=0
    $samples=0
    $movingInSilence=0
    $latencies=@()
    foreach ($i in 0,1) {
        $channel=@($data|Where-Object track -eq $i)
        if (!$enabled) {
            Assert-Probe ($channel.Count -eq 0) 'unexpected baseline readings'
            continue
        }
        Assert-Probe ($channel.Count -ge 30 -and $results -match "slot=$i reads=\d+ errors=0") 'missing measurements'
        $tone=if ($i -eq 0) { 'low' } else { 'high' }
        $other=if ($i -eq 0) { 'high' } else { 'low' }
        $quiet=0
        $audible=0
        foreach ($sample in $channel) {
            Assert-Probe ([double]$sample.$other -lt 0.01) 'cross-channel leakage'
            if ([double]$sample.rms -gt 0.17) {
                Assert-Probe ([double]$sample.$tone -gt 0.24) 'expected tone'
                $audible++
            }
            if ([double]$sample.rms -lt 0.001) { $quiet++ }
        }
        Assert-Probe ($quiet -ge 7 -and $audible -ge 24) 'silence or tone missing'
        foreach ($boundary in 1000,1500,4500) {
            $at=$positions | Where-Object {
                $ms=[int]$_."ms$i"
                $_."state$i" -eq '3' -and $ms -ge $boundary -and $ms -lt $boundary+300 -and
                    (([double]$_."level$i" -gt 0.08) -eq ($boundary -ne 1000))
            } | Select-Object -First 1
            Assert-Probe ($null -ne $at) "missed signal transition $boundary"
            $latencies+=([int]$at."ms$i"-$boundary)
        }
        $last = -1
        foreach ($tick in $positions) {
            $n=[int]$tick."reads$i"
            if ($tick."state$i" -ne '3' -or $n -lt 1) { continue }
            $ms=[int]$tick."ms$i"
            if ($last -ge 0 -and ($i -eq 1 -or $ms -lt 4000 -or $last -ge 4000)) {
                Assert-Probe ($ms -ge $last -and $ms-$last -lt 180) 'playback clock discontinuity'
            }
            $last=$ms
            $newest=$channel[$n-1]
            $ahead+=([int]$newest.pts-$ms)
            # Ignore the first 150 ms of each change while smoothing settles.
            $phase=$ms%3000
            if ($ms -lt 150 -or ($phase -ge 1000 -and $phase -lt 1150) -or ($phase -ge 1500 -and $phase -lt 1650)) { continue }
            $expected=$phase -lt 1000 -or $phase -ge 1500
            # A decorative layer gated only on Playing still runs in every silent interval.
            if (!$expected) { $movingInSilence++ }
            if (([double]$newest.rms -gt 0.08) -ne $expected) { $latestMisses++ }
            if (([double]$tick."level$i" -gt 0.08) -ne $expected) { $syncMisses++ }
            $samples++
        }
    }
    $times=@($data|ForEach-Object {[double]$_.cost_us}|Sort-Object)
    $ahead=@($ahead|Sort-Object)
    if ($enabled) {
        Assert-Probe ($samples -gt 100 -and $syncMisses -lt 0.02*$samples -and $syncMisses -lt $latestMisses) 'timestamp alignment'
    }
    [pscustomobject]@{
        Run=$trial.Name; CpuMs=$cpu; PrivateKiB=$memory; Windows=$data.Count
        MedianUs=if ($enabled){$times[[int]($times.Count/2)]}
        P95Us=if ($enabled){$times[[math]::Floor($times.Count*0.95)]}
        MedianLeadMs=if ($enabled){$ahead[[int]($ahead.Count/2)]}
        Samples=$samples; LatestErrors=$latestMisses; ClockErrors=$syncMisses
        PlayingInSilence=$movingInSilence
        MaxResponseMs=if($enabled){($latencies | Measure-Object -Maximum).Maximum}
        CostMs=if($enabled){[Math]::Round(($times|Measure-Object -Sum).Sum/1000,2)}
    }
}
