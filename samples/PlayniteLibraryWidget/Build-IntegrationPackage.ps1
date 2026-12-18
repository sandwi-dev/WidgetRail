[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory,[string]$ReuseBundleDirectory,[switch]$RebuildIntegration)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$output=[IO.Path]::GetFullPath($OutputDirectory)
$published=Join-Path $output 'published'
$buildGraph=Join-Path $output 'build-graph'
$payload=Join-Path $output 'payload'
New-Item -ItemType Directory -Path $output,$payload -Force|Out-Null
# A previous widget supplies only the two integration files. Bind the bytes to
# a reviewed release in source control, never to a user's installation or to
# whatever happens to be the newest download. This is a build-time decision.
function Get-PinnedIntegrationBundle($Pin) {
    $asset = "widgetrail.samples.playnite-library-$($Pin.widgetVersion).wrwidget"
    $uri = "https://github.com/sandwi-dev/WidgetRail/releases/download/$($Pin.tag)/$asset"
    $cache = Join-Path $repository 'artifacts/playnite-integration-cache'
    $null = New-Item -ItemType Directory -Path $cache -Force
    $package = Join-Path $cache "$($Pin.sha256).wrwidget"
    if (!(Test-Path -LiteralPath $package -PathType Leaf)) {
        $temp = Join-Path $cache ([guid]::NewGuid().ToString('N') + '.download')
        try {
            Write-Host "Fetching the pinned Playnite integration from $($Pin.tag)."
            Invoke-WebRequest -Uri $uri -OutFile $temp -TimeoutSec 90 -ErrorAction Stop
            if ((Get-FileHash -LiteralPath $temp).Hash -ine $Pin.sha256) {
                throw 'Pinned Playnite release download checksum mismatch.'
            }
            # Concurrent builds may have populated the cache in the meantime.
            try { [IO.File]::Move($temp, $package) }
            catch [IO.IOException] { if (![IO.File]::Exists($package)) { throw } }
        } finally {
            if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
        }
    }
    $stream = [IO.File]::OpenRead($package)
    try {
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ine $Pin.sha256) {
            throw "Pinned Playnite release checksum mismatch. Remove the invalid cache file and retry: $package"
        }
        $stream.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            foreach ($name in 'integration-package.json','WidgetRail.Playnite.pext') {
                $entry = $zip.GetEntry("payload/integration/$name")
                if (!$entry -or $entry.Length -lt 1 -or $entry.Length -gt 24MB) { throw "Invalid pinned file: $name" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $output $name), $true)
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
}

$sourceFiles=Get-ChildItem -LiteralPath (Join-Path $repository 'integrations/Playnite') -File -Recurse|Where-Object {$_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Extension -in @('.cs','.csproj','.yaml','') }|Sort-Object FullName
$sourceFiles = @($sourceFiles) + (Get-Item -LiteralPath (Join-Path $repository 'src/Shared/CaptureProcessKey.cs'))
$sourceText=($sourceFiles|ForEach-Object {[IO.Path]::GetRelativePath($repository,$_.FullName).Replace('\','/')+'='+(Get-FileHash -LiteralPath $_.FullName).Hash}) -join "`n"
$sourceDigest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($sourceText)))
if ($RebuildIntegration -and $ReuseBundleDirectory) { throw 'Choose either a fresh integration build or an explicit bundle.' }
$automatic = $false
if (!$RebuildIntegration -and !$ReuseBundleDirectory) {
    $pin = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'integration-release.json') -Raw | ConvertFrom-Json
    if ($pin.sha256 -cnotmatch '^[a-f0-9]{64}$' -or $pin.widgetVersion -notmatch '^\d+(\.\d+){2,3}$' -or
        $pin.tag -cnotmatch '^v[0-9a-z.-]+$') { throw 'Invalid Playnite integration release pin.' }
    # The legacy integration digest omits repository-wide build inputs.
    $automatic = $sourceDigest -eq $pin.sourceDigest
    foreach ($inputFile in $pin.buildInputs.PSObject.Properties) {
        $path = Join-Path $repository $inputFile.Name
        $actual = if (Test-Path -LiteralPath $path -PathType Leaf) { (Get-FileHash -LiteralPath $path).Hash } else { $null }
        if ($actual -ne $inputFile.Value) { $automatic = $false }
    }
    if ($automatic) {
        Get-PinnedIntegrationBundle $pin
        $ReuseBundleDirectory = $output
    }
}
if($ReuseBundleDirectory){
    # The automatic and explicit paths share the exact same content checks.
    $reuse=(Resolve-Path -LiteralPath $ReuseBundleDirectory).Path
    $archive=Join-Path $reuse 'WidgetRail.Playnite.pext'
    $metadataPath=Join-Path $reuse 'integration-package.json'
    $metadata=Get-Content -LiteralPath $metadataPath -Raw|ConvertFrom-Json
    $sourceManifest=Get-Content (Join-Path $repository 'integrations/Playnite/WidgetRail.Playnite/extension.yaml') -Raw
    if($sourceManifest -notmatch '(?m)^Version:\s*([^\r\n]+)'){throw 'Missing source integration version'}
    if($metadata.sourceDigest -ne $sourceDigest -or $metadata.version -cne $Matches[1].Trim() -or
        $metadata.pluginId -cne '950de770-1c2f-4a48-ac2a-b62d866f7503' -or $metadata.extensionId -cne 'WidgetRail_Playnite_950de770'){
        throw 'The reusable integration bundle does not match the current integration sources and identity.'
    }
    if((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $metadata.sha256){throw 'Reusable integration archive checksum mismatch.'}
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try{
        $expected=@('WidgetRail.Playnite.dll','WidgetRail.Playnite.Core.dll','WidgetRail.Playnite.Contracts.dll','extension.yaml','LICENSE','WidgetRail.Build.json')
        if($zip.Entries.Count -ne $expected.Count -or @($metadata.files.PSObject.Properties).Count -ne $expected.Count){throw 'Unexpected reusable integration inventory.'}
        foreach($name in $expected){
            $entries=@($zip.Entries|Where-Object FullName -CEQ $name)
            if($entries.Count -ne 1 -or $entries[0].Length -gt 32MB){throw 'Invalid reusable integration entry.'}
            $stream=$entries[0].Open()
            try{$actual=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
            if($actual -ne $metadata.files.$name){throw "Reusable integration entry checksum mismatch: $name"}
        }
        if($metadata.dllSha256 -ne $metadata.files.'WidgetRail.Playnite.dll'){throw 'Reusable integration primary checksum mismatch.'}
    }finally{$zip.Dispose()}
    if (!$automatic) { Copy-Item -LiteralPath $archive,$metadataPath -Destination $output }
    $origin = if ($automatic) { "$($pin.tag)/$($pin.widgetVersion)" } else { $reuse }
    @{source=$origin;sourceDigest=$sourceDigest;archiveSha256=$metadata.sha256;version=$metadata.version}|
        ConvertTo-Json|Set-Content -LiteralPath (Join-Path $output 'reuse-provenance.json')
    Write-Host "Reused unchanged WidgetRail for Playnite $($metadata.version) from $origin."
    return
}
$receipt = Join-Path $output 'reuse-provenance.json'
if (Test-Path -LiteralPath $receipt) { Remove-Item -LiteralPath $receipt }
$project=Join-Path $repository 'integrations/Playnite/WidgetRail.Playnite/WidgetRail.Playnite.csproj'
& dotnet build $project -c Release -o $published --artifacts-path $buildGraph -p:ContinuousIntegrationBuild=true `
    "-p:PathMap=$output=/_/integration-output%2C$repository=/_/widgetrail" "-bl:$output/build-{}.binlog"
if($LASTEXITCODE){throw 'Local Playnite integration build failed'}
$files=@('WidgetRail.Playnite.dll','WidgetRail.Playnite.Core.dll','WidgetRail.Playnite.Contracts.dll','extension.yaml','LICENSE')
foreach($name in $files){Copy-Item -LiteralPath (Join-Path $published $name) -Destination (Join-Path $payload $name) -Force}
$manifest=Get-Content (Join-Path $payload 'extension.yaml') -Raw
if($manifest -notmatch '(?m)^Version:\s*([^\r\n]+)'){throw 'Missing integration version'}
$version=$Matches[1].Trim()
$extensionId='WidgetRail_Playnite_950de770'
$pluginId='950de770-1c2f-4a48-ac2a-b62d866f7503'
if($manifest -notmatch ('(?m)^Id:\s*'+[regex]::Escape($extensionId)+'\s*$')){throw 'Unexpected integration identity'}
$binaryHashes=[ordered]@{}
foreach($name in $files|Where-Object {$_ -like '*.dll'}){$binaryHashes[$name]=(Get-FileHash -LiteralPath (Join-Path $payload $name)).Hash}
$build=[ordered]@{pluginId=$pluginId;extensionId=$extensionId;version=$version;sourceCommit=(& git -C $repository rev-parse HEAD);sourceDigest=$sourceDigest;files=$binaryHashes}
[IO.File]::WriteAllText((Join-Path $payload 'WidgetRail.Build.json'),($build|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
$files+='WidgetRail.Build.json'
$archivePath=Join-Path $output 'WidgetRail.Playnite.pext'
Add-Type -AssemblyName System.IO.Compression
$stream=[IO.File]::Open($archivePath,[IO.FileMode]::Create)
try{
 $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
 try{foreach($name in $files){$entry=$zip.CreateEntry($name,[IO.Compression.CompressionLevel]::Optimal);$entry.LastWriteTime=[DateTimeOffset]::new(2026,1,1,0,0,0,[TimeSpan]::Zero);$destination=$entry.Open();try{$bytes=[IO.File]::ReadAllBytes((Join-Path $payload $name));$destination.Write($bytes,0,$bytes.Length)}finally{$destination.Dispose()}}}finally{$zip.Dispose()}
}finally{$stream.Dispose()}
$hashes=[ordered]@{}
foreach($name in $files){$hashes[$name]=(Get-FileHash -LiteralPath (Join-Path $payload $name)).Hash}
$metadata=[ordered]@{pluginId=$pluginId;extensionId=$extensionId;version=$version;sha256=(Get-FileHash -LiteralPath $archivePath).Hash;dllSha256=$hashes['WidgetRail.Playnite.dll'];files=$hashes;sourceDigest=$sourceDigest}
[IO.File]::WriteAllText((Join-Path $output 'integration-package.json'),($metadata|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
Write-Host "Prepared WidgetRail for Playnite $version (local API only)."
