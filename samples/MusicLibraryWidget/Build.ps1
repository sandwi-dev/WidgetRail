# Development-only unsigned package. Never installs, signs or starts the application.
[CmdletBinding()]
param([string]$OutputDirectory, [switch]$Managed)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$work = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) }
    else { Join-Path $repo ('artifacts/music-library/' + [guid]::NewGuid().ToString('N')) }
if (Test-Path -LiteralPath $work) { throw "Use a new output directory." }
$null = New-Item -ItemType Directory -Path "$work/stage/payload"
$app = Join-Path $PSScriptRoot 'MusicLibraryWidget.csproj'
[string[]]$options = if ($Managed) { @('--no-self-contained') }
    else { @('--self-contained','true','-p:WidgetRailNativeApplication=true') }
dotnet publish $app -c Release -r win-x64 @options --artifacts-path "$work/graph" -o "$work/worker" -warnaserror -nr:false -m:1 "-bl:$work/worker-{}.binlog"
if ($LASTEXITCODE) { throw 'Music Library build failed.' }
dotnet publish "$repo/tools/WrailCli/WrailCli.csproj" -c Release --no-self-contained --artifacts-path "$work/cli-graph" -o "$work/cli" -nr:false -m:1 "-bl:$work/cli-{}.binlog"
if ($LASTEXITCODE) { throw 'WidgetRail CLI build failed.' }
Copy-Item -LiteralPath "$PSScriptRoot/manifest.json", "$PSScriptRoot/styles", "$PSScriptRoot/assets" -Destination "$work/stage" -Recurse
Get-ChildItem -LiteralPath "$work/worker" -File | Where-Object Extension -NotIn @('.pdb', '.xml') |
    Copy-Item -Destination "$work/stage/payload"
& "$work/cli/wrail.exe" validate "$work/stage"
if ($LASTEXITCODE) { throw 'Music Library validation failed.' }
& "$work/cli/wrail.exe" pack "$work/stage" --output "$work/MusicLibrary.wrwidget"
if ($LASTEXITCODE) { throw 'Music Library packaging failed.' }
Write-Output "$work/MusicLibrary.wrwidget"
