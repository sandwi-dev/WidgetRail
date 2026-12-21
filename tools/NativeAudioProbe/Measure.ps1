[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [ValidateRange(1,10)][int]$Pairs=3,
    [ValidateSet("wav","mp3","flac","m4a")][string]$Format="wav"
)
$ErrorActionPreference = "Stop"
$source = $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $source "../../artifacts/audio-meter/$([guid]::NewGuid().ToString('N'))" }
$work = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $work) { throw "Choose a new output directory." }
$null = New-Item -ItemType Directory -Path $work
if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) { throw "Use an x64 Visual Studio developer shell." }
Push-Location -LiteralPath $work
try {
    $flags = @('/nologo','/EHsc','/std:c++20','/O2','/MD','/W4','/WX')
    & cl.exe @flags /LD "$source/Meter.cpp" /link windowsapp.lib runtimeobject.lib /out:Meter.dll
    if ($LASTEXITCODE) { throw "Effect build failed" }
    & cl.exe @flags "$source/AudioProbe.cpp" /link Meter.lib windowsapp.lib runtimeobject.lib /MANIFEST:EMBED "/MANIFESTINPUT:$source/AudioProbe.manifest" /out:AudioProbe.exe
    if ($LASTEXITCODE) { throw "Player build failed" }
    foreach ($pass in 1..$Pairs) {
        $order = if ($pass%2) { 'baseline','optional' } else { 'optional','baseline' }
        foreach ($mode in $order) {
            $dir=Join-Path $work "$mode$pass"
            $null=New-Item -ItemType Directory -Path $dir
            $process=Start-Process -FilePath "$work/AudioProbe.exe" -WorkingDirectory $dir -ArgumentList $mode,$Format -WindowStyle Hidden -PassThru -RedirectStandardOutput "$dir/result.txt" -RedirectStandardError "$dir/errors.txt"
            if (!$process.WaitForExit(15000)) { throw "Playback probe did not exit. Check PID $($process.Id)." }
            if ($process.ExitCode) { Get-Content "$dir/result.txt"; throw "Player failed in $dir" }
        }
    }
    "Results in $work"
    & "$source/Verify.ps1" -Directory $work
} finally { Pop-Location }
