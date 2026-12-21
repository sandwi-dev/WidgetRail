[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [Parameter(Mandatory)][ValidateSet('Peaks','Signals')][string]$Suite
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$dll = (Resolve-Path "$repo/artifacts/verification/audio-$Configuration/WinUiWindowPreviewNative.dll").Path
$project = "$repo/tests/NativeAudio$Suite.Tests/NativeAudio$Suite.Tests.csproj"
if ($Suite -eq 'Peaks') {
    dotnet run --project $project -c $Configuration -- $dll
} else {
    dotnet run --project $project -c $Configuration "-p:WindowPreviewNativePath=$dll" -- --ci
}
if ($LASTEXITCODE) { throw "Native audio $Suite failed." }
