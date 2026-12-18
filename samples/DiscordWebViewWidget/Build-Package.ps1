param([string]$OutputDirectory,[string]$Configuration='Release',[switch]$ExperimentalEncodedSource,[switch]$Managed)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if(!$OutputDirectory){$OutputDirectory=Join-Path $repo ('artifacts/discord-webview-widget/'+[guid]::NewGuid().ToString('N'))}
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $output){throw 'Choose a fresh output directory.'}
$package=Join-Path $output 'package'
New-Item -ItemType Directory -Force "$output/logs","$package/styles","$package/payload/web" | Out-Null
$native = $Configuration -eq 'Release' -and !$Managed
[string[]]$runtimeArguments = if ($native) { @('--self-contained','true','-p:WidgetRailNativeApplication=true') } else { @('--no-self-contained') }
$publish = Join-Path $output 'published'
& dotnet publish "$PSScriptRoot/DiscordWebViewWidget.csproj" -c $Configuration -r win-x64 @runtimeArguments -m:1 -nr:false -p:UseSharedCompilation=false -p:CopyOutputSymbolsToPublishDirectory=false -o $publish "-bl:$output/logs/publish-{}.binlog"
if($LASTEXITCODE){throw 'Discord widget publication failed.'}
Get-ChildItem -LiteralPath $publish -File | Where-Object { $_.Extension -notin @('.pdb', '.xml') } |
    Copy-Item -Destination "$package/payload"
# Compose the widget-owned provider with the hosted discovery and session entry point.
Push-Location "$repo/tools/DiscordWebViewPrototype"
try {
    & npm ci --ignore-scripts --no-audit --no-fund
    if($LASTEXITCODE){throw 'Pinned backend build-tool restore failed.'}
} finally { Pop-Location }
$backendArgs = @("$package/payload/web/backend.js")
if ($ExperimentalEncodedSource) { $backendArgs += '--experimental-encoded-source' }
& node "$repo/tools/DiscordWebViewPrototype/Build-Backend.mjs" @backendArgs
if($LASTEXITCODE){throw 'Sealed backend composition failed.'}
Copy-Item -LiteralPath "$PSScriptRoot/manifest.json" -Destination $package
Copy-Item -LiteralPath "$PSScriptRoot/styles/default.wrss" -Destination "$package/styles"
Copy-Item -LiteralPath "$PSScriptRoot/assets" -Destination "$package/assets" -Recurse
Write-Output "Package directory ready for wrail validate/pack: $package"
