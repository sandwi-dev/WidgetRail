[CmdletBinding()]
param([ValidateSet('Release','Debug')][string]$Configuration='Release')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$output=Join-Path $root ('artifacts/replay-integration/'+[guid]::NewGuid().ToString('N'))
$native=Join-Path $output 'native'
& (Join-Path $root 'tools/DiscordWebViewPrototype/Build-Native.ps1') -Validation -OutputDirectory $native
if($LASTEXITCODE){throw 'Replay capture worker build failed.'}
$project=Join-Path $root 'tests/CaptureReplay.Integration.Tests/CaptureReplay.Integration.Tests.csproj'
# The host resolves the worker from AppContext.BaseDirectory. Give this run a
# private output directory so an earlier worker cannot mask a staging error.
$runner=Join-Path $output 'runner'
& dotnet build $project -c $Configuration -o $runner "-bl:$output/integration-{}.binlog"
if($LASTEXITCODE){throw 'Replay integration test build failed.'}
foreach($file in 'ReplayCaptureWorker.exe','WebRtcCapturePrototype.dll'){
    Copy-Item -LiteralPath (Join-Path $native $file) -Destination $runner
}
& (Join-Path $runner 'CaptureReplay.Integration.Tests.exe') $native (Join-Path $native 'WindowCaptureFixture.exe') (Join-Path $output 'evidence')
exit $LASTEXITCODE
