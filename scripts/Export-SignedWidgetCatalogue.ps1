# Assemble local catalogue assets from the verified release, without network access.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ProductionRoot,
    [Parameter(Mandatory)][string]$SignedPackages,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'ReleasePackaging.psm1') -Force -DisableNameChecking
$repository=Split-Path $PSScriptRoot
$production=Assert-ReleasePath $ProductionRoot
$inputs=Assert-ReleasePath $SignedPackages
$final=Assert-ReleasePath $OutputDirectory
if(Test-Path -LiteralPath $final){throw 'Choose a new catalogue output directory.'}
Test-ReleaseInventory $production
$release=Get-Content -LiteralPath "$production/release.json" -Raw|ConvertFrom-Json
$publisher=([xml](Get-Content -LiteralPath "$repository/eng/WidgetRailRelease.props" -Raw)).Project.PropertyGroup.WidgetRailOfficialPublisherFingerprint
if($release.edition -cne 'production' -or $publisher -cnotmatch '^[a-f0-9]{64}$' -or $release.widgetPublisherFingerprint -cne $publisher){
    throw 'Expected a Production build with the official widget publisher.'
}
$listings=@(Get-Content -LiteralPath "$repository/src/WidgetBridge/Marketplace/catalog.json" -Raw|ConvertFrom-Json)
$seeds=@((Get-Content -LiteralPath "$production/initial-widgets.json" -Raw|ConvertFrom-Json).widgets)
if(!$listings.Count -or @($listings.id|Sort-Object -Unique).Count -ne $listings.Count -or
    @($seeds|Where-Object id -CNotIn $listings.id).Count){throw 'Check catalogue and initial widget identities.'}
$staging=Join-Path (Split-Path $final) ('.catalogue-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $staging
$hashes=foreach($item in $listings|Sort-Object id){
    if($item.id -cnotmatch '^widgetrail\.[a-z0-9.-]+$'){throw 'Unexpected official widget ID.'}
    $id=$item.id
    $seed=@($seeds|Where-Object id -CEQ $id)
    # Ship the exact initial archive for seeded widgets, including privileged
    # Controller Mapper. A second build of the same version can have a different digest.
    $src=if($seed.Count){
        $path=Assert-ReleasePath "$production/initial-widgets/$id.wrwidget" -Within $production
        if($seed.Count -ne 1 -or (Get-FileHash -LiteralPath $path).Hash -ine $seed[0].sha256){throw "Seed changed for $id"}
        $path
    }else{Assert-ReleasePath "$inputs/$id.wrwidget" -Within $inputs}
    $file=Join-Path $staging "$id.wrwidget"
    [IO.File]::Copy($src,$file,$false)
    & "$production/dotnet/dotnet.exe" "$production/tools/wrail/wrail.dll" verify $file --fingerprint $publisher |Out-Host
    if($LASTEXITCODE){throw "Release verification failed for $id"}
    $zip=[IO.Compression.ZipFile]::OpenRead($file)
    try{
        $reader=[IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
        try{$manifest=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
        if($manifest.id -cne $id -or $manifest.publisher -cne $item.publisher -or !$manifest.signingDelegation){
            throw "Unexpected identity or missing publisher authorization for $id"
        }
        $name="$id-$($manifest.version).wrwidget"
    }finally{$zip.Dispose()}
    $dest=Join-Path $staging $name
    [IO.File]::Move($file,$dest)
    $line=(Get-FileHash -LiteralPath $dest).Hash.ToLowerInvariant()+'  '+$name
    [IO.File]::WriteAllLines("$dest.sha256",[string[]]@($line))
    $line
}
[IO.File]::WriteAllLines("$staging/SHA256SUMS.txt",[string[]]$hashes)
[IO.Directory]::Move($staging,$final)
Write-Output "Verified $($listings.Count) local catalogue packages in $final"
