# Use only throwaway keys and isolated catalogues. No release credentials required.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$work = Join-Path $repo ('artifacts/signing-test/' + [Guid]::NewGuid().ToString('N'))
$catalog = "$work/profile/signed-widgets"
$oldHome = $env:WRAIL_SIGNING_HOME
$oldFingerprint = $env:WidgetRailReleaseKey
$oldPackages = $env:WidgetRailSignedPackages
$env:WRAIL_SIGNING_HOME = "$work/keys"
$env:WidgetRailReleaseKey = $null
$secret = [Guid]::NewGuid().ToString('N')

function Invoke-SigningProbe([string]$Tool, [string[]]$Arguments, [string]$ExpectedError, [switch]$Unlock) {
    $result = if ($Unlock) { $secret | & $Tool @Arguments 2>&1 } else { & $Tool @Arguments 2>&1 }
    if ($ExpectedError) {
        if (!$LASTEXITCODE -or "$result" -notlike "*$ExpectedError*") { throw "Expected $ExpectedError. Received $result" }
        return
    }
    if ($LASTEXITCODE) { throw "Signing test failed for $($Arguments[0]). $result" }
    return $result
}

function Publish-SigningProbe([string]$Project, [string]$Folder) {
    $mode = if ($env:WidgetRailReleaseKey) { 'signed' } else { 'dev' }
    & dotnet publish (Join-Path $repo $Project) -c Release -o "$work/$Folder" -v:q `
        --artifacts-path "$work/graph-$mode" "-p:WidgetRailReleaseKey=$env:WidgetRailReleaseKey" `
        -m:1 -nr:false *> "$work/$Folder.log"
    if ($LASTEXITCODE) { throw "See $work/$Folder.log" }
}

try {
    New-Item -ItemType Directory -Path "$work/keys","$work/stage/payload","$work/profile/widgets" | Out-Null
    $legacy = "$work/profile/widgets/catalog-state.json"
    [IO.File]::WriteAllText($legacy, 'unrelated preview profile sentinel')
    $original = (Get-FileHash $legacy).Hash
    Publish-SigningProbe 'tools/WrailCli' 'dev'
    $dev = "$work/dev/wrail.exe"
    $keys = @{}
    foreach ($name in 'author', 'other', 'replacement') {
        $generated = Invoke-SigningProbe $dev @('key','generate','--name',$name) -Unlock
        $keys[$name] = ($generated[-1] -split ' ')[-1]
        if ($keys[$name] -cnotmatch '^[0-9a-f]{64}$') { throw 'Missing fingerprint' }
    }
    Invoke-SigningProbe $dev @('key','generate','--name','author') -ExpectedError 'already exists' -Unlock
    $id = 'widgetrail.samples.sign-test'
    $oldProfile = "$work/profile/browser-profile-lifecycle"
    $null = New-Item -Type Directory -Path $oldProfile
    $owner = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($id)))
    $prior = "$oldProfile/$owner.json"
    [IO.File]::WriteAllText($prior,'unsigned browser ownership sentinel')
    $priorHash = (Get-FileHash $prior).Hash
    $manifest = @{
        manifestVersion = 1
        id = $id
        publisher = 'widgetrail.samples'
        name = 'Signing test'
        version = '1.0.0'
        hostApi = @{ minimum='1.0'; maximumMajor=1 }
        entrypoint = @{ runtime='dotnet-worker'; assembly='payload/Widget.dll'; type='Test.Widget' }
    }
    Set-Content "$work/stage/payload/Widget.dll" 'fixture payload'
    function New-SigningFixture([string]$Name, [string]$KeyName) {
        $manifest | ConvertTo-Json -Depth 6 | Set-Content "$work/stage/manifest.json"
        $options = @('pack', "$work/stage", '--output', "$work/$Name.wrwidget")
        if ($KeyName) { $options += '--sign', $KeyName }
        $null = Invoke-SigningProbe $dev $options -Unlock:([bool]$KeyName)
    }
    New-SigningFixture unsigned
    New-SigningFixture impostor other
    # Only the public offline root fingerprint is trusted by the release build.
    # The very same leaf key is rejected below when used without a grant.
    Invoke-SigningProbe $dev @('key','export','--name','other','--output',"$work/leaf.pem") -Unlock
    Invoke-SigningProbe $dev @('key','authorize','--root','author','--public',"$work/leaf.pem",'--ids',$id,'--output',"$work/grants") -Unlock
    Invoke-SigningProbe $dev @('key','export','--name','replacement','--output',"$work/next.pem") -Unlock
    Invoke-SigningProbe $dev @('key','rotate','--root','author','--public',"$work/next.pem",'--previous',"$work/grants",'--output',"$work/grants2") -Unlock
    foreach ($version in 'official','update') {
        $leaf = if ($version -eq 'official') { 'other' } else { 'replacement' }
        $grants = if ($version -eq 'official') { "$work/grants" } else { "$work/grants2" }
        $manifest | ConvertTo-Json -Depth 6 | Set-Content "$work/stage/manifest.json"
        $null = New-Item -Type Directory -Path "$work/input-$version"
        Copy-Item -LiteralPath "$work/stage" -Destination "$work/input-$version/widget" -Recurse
        Invoke-SigningProbe $dev @('sign-batch',"$work/input-$version",'--sign',$leaf,'--delegations',$grants,'--output',"$work/$version") -Unlock
        Copy-Item -LiteralPath "$work/$version/$id.wrwidget" -Destination "$work/$version.wrwidget"
        $manifest.version = '2.0.0'
    }
    $manifest.id = 'dev.example.community'
    $manifest.publisher = 'dev.example'
    New-SigningFixture community other
    $env:WidgetRailReleaseKey = $keys.author
    Publish-SigningProbe 'tools/WrailCli' 'signed'
    Publish-SigningProbe 'tools/BundledWidgetPackageSeal' 'seal'
    Publish-SigningProbe 'tools/ReleaseVerifier' 'verify'
    $verifier = "$work/verify/ReleaseVerifier.exe"
    Invoke-SigningProbe $verifier @('--publisher-policy',$keys.author,"$work/signed","$work/seal")
    Invoke-SigningProbe $verifier @('--publisher-policy',$keys.author,"$work/dev") -ExpectedError 'Publisher policy mismatch'
    Invoke-SigningProbe $verifier @('--publisher-policy',$keys.other,"$work/signed") -ExpectedError 'Publisher policy mismatch'
    $cli = "$work/signed/wrail.exe"
    $seal = "$work/seal/BundledWidgetPackageSeal.exe"
    Invoke-SigningProbe $cli @('verify',"$work/official.wrwidget",'--fingerprint',$keys.other) -ExpectedError 'differs'
    Invoke-SigningProbe $cli @('install',"$work/unsigned.wrwidget",'--catalog',$catalog) -ExpectedError 'unsigned_widget'
    Invoke-SigningProbe $cli @('install',"$work/impostor.wrwidget",'--catalog',$catalog,'--trust-key',$keys.other) -ExpectedError 'official_signer_required'
    Invoke-SigningProbe $cli @('install',"$work/community.wrwidget",'--catalog',$catalog) -ExpectedError 'widget_signer_approval_required'
    Invoke-SigningProbe $cli @('install',"$work/community.wrwidget",'--catalog',$catalog,'--trust-key',$keys.other)

    $root = "$work/build"
    $pkg = "$root/fixture"
    [IO.Compression.ZipFile]::ExtractToDirectory("$work/unsigned.wrwidget",$pkg)
    $env:WidgetRailSignedPackages = $work
    Copy-Item -LiteralPath "$work/official.wrwidget" -Destination "$work/$id.wrwidget"
    Invoke-SigningProbe $cli @('pack',$pkg,'--output',"$work/community-release.wrwidget")
    Invoke-SigningProbe $cli @('verify',"$work/community-release.wrwidget",'--fingerprint',$keys.author)
    Set-Content "$pkg/payload/Widget.dll" 'changed after signing'
    Invoke-SigningProbe $cli @('pack',$pkg,'--output',"$work/tampered.wrwidget") -ExpectedError 'invalid_signature'
    Copy-Item -LiteralPath "$work/stage/payload/Widget.dll" -Destination "$pkg/payload/Widget.dll" -Force
    Invoke-SigningProbe $seal @($root,$pkg,"$work/update.wrwidget") -ExpectedError 'different signer'
    Invoke-SigningProbe $seal @($root,$pkg,"$work/official.wrwidget")
    $module = Import-Module "$PSScriptRoot/ReleasePackaging.psm1" -Force -DisableNameChecking -PassThru
    & $module { param($Root,$Pkg) Export-InitialWidgetPackage $Pkg "$Root/initial.wrwidget" $Root } $root $pkg
    Invoke-SigningProbe $cli @('verify',"$root/initial.wrwidget",'--fingerprint',$keys.author)
    Invoke-SigningProbe $cli @('install',"$root/initial.wrwidget",'--catalog',$catalog)
    $digest = (Get-Content "$pkg/.wrail-integrity.json" -Raw | ConvertFrom-Json).contentDigest
    $after = (Get-Content "$catalog/packages/$id/1.0.0/.wrail-integrity.json" -Raw | ConvertFrom-Json).contentDigest
    if (!$digest -or $digest -ne $after) { throw 'Signed initial package changed content' }
    Invoke-SigningProbe $cli @('update',$id,'--file',"$work/update.wrwidget",'--apply','--sha256',(Get-FileHash "$work/update.wrwidget").Hash,'--catalog',$catalog)
    Invoke-SigningProbe $cli @('version','rollback',$id,'--catalog',$catalog)
    Invoke-SigningProbe $cli @('uninstall',$id,'--catalog',$catalog)
    if ((Get-FileHash $prior).Hash -ne $priorHash) { throw 'Unsigned browser data was changed' }
    if ((Get-FileHash $legacy).Hash -ne $original) { throw 'Legacy profile was modified' }
    'Widget signing checks passed.'
}
finally {
    foreach ($name in 'author','other','replacement') {
        $key = "$work/keys/key-$name.wrkey"
        if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key }
    }
    $secret = $null
    $env:WRAIL_SIGNING_HOME = $oldHome
    $env:WidgetRailReleaseKey = $oldFingerprint
    $env:WidgetRailSignedPackages = $oldPackages
}
