# Disposable local fixtures only. Neither OCI credentials nor a network are used.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$work = Join-Path $repo ('artifacts/rotation-test/' + [guid]::NewGuid().ToString('N'))
$priorHome = $env:WRAIL_SIGNING_HOME
$priorKey = $env:WidgetRailReleaseKey
$env:WidgetRailReleaseKey = $null
$env:WRAIL_SIGNING_HOME = "$work/keys"
$pass = [guid]::NewGuid().ToString('N')
$cli = "$work/cli/wrail.exe"
$cat = "$work/profile/widgets"
$ids = @('dev.example.audio','dev.example.voice')
$names = @('root','first','next','backup','restored')
$cloud = $null

function Invoke-KeyTest([string[]]$Arguments, [string]$Reject, [switch]$Unlock) {
    $result = if ($Unlock) { $pass | & $cli @Arguments 2>&1 } else { & $cli @Arguments 2>&1 }
    if ($Reject) {
        if (!$LASTEXITCODE -or "$result" -notlike "*$Reject*") { throw "Expected $Reject. Received $result" }
        return
    }
    if ($LASTEXITCODE) { throw "Unexpected result for $($Arguments[0]). $result" }
    return $result
}
function Set-WidgetStage([string]$Version) {
    foreach ($id in $ids) {
        $dir = Join-Path "$work/stage" $id
        $null = New-Item -Type Directory -Path "$dir/payload" -Force
        $manifest = @{
            manifestVersion=1; id=$id; publisher='dev.example'; name='Key test'; version=$Version
            hostApi=@{minimum='1.0';maximumMajor=1}
            entrypoint=@{runtime='dotnet-worker';assembly='payload/Widget.dll';type='Test.Widget'}
        }
        $manifest | ConvertTo-Json -Depth 5 | Set-Content "$dir/manifest.json"
        Set-Content "$dir/payload/Widget.dll" "fixture $id $Version"
    }
}
function Invoke-ReleaseBatch([string]$Release,[string]$Grants,[string]$Destination,[string]$Reject) {
    Invoke-KeyTest @('sign-batch',"$work/stage",'--sign',$Release,'--delegations',"$work/$Grants",'--output',"$work/$Destination") -Unlock -Reject $Reject
    if ($Reject -and (Test-Path -LiteralPath "$work/$Destination")) { throw 'Partial batch was published.' }
}
function Update-SignedWidget([string]$Id,[string]$Folder,[string]$Reject) {
    $file = "$work/$Folder/$Id.wrwidget"
    Invoke-KeyTest @('update',$Id,'--file',$file,'--catalog',$cat,'--apply','--sha256',(Get-FileHash $file).Hash) -Reject $Reject
}

try {
    $null = New-Item -Type Directory -Path "$work/keys","$work/profile"
    & dotnet publish "$repo/tools/WrailCli" -c Debug --artifacts-path "$work/graph" -o "$work/cli" -v:q *> "$work/build.log"
    if ($LASTEXITCODE) { throw "See $work/build.log" }
    $keys = @{}
    foreach ($name in 'root','first','next') {
        $summary = Invoke-KeyTest @('key','generate','--name',$name) -Unlock
        $keys[$name] = ($summary[-1] -split ' ')[-1]
        Invoke-KeyTest @('key','export','--name',$name,'--output',"$work/$name.pem") -Unlock
    }
    Invoke-KeyTest @('key','restore','--file',"$work/keys/key-root.wrkey",'--name','backup','--fingerprint',$keys.first) -Unlock -Reject 'fingerprint mismatch'
    Invoke-KeyTest @('key','restore','--file',"$work/keys/key-root.wrkey",'--name','restored','--fingerprint',$keys.root) -Unlock
    Invoke-KeyTest @('key','authorize','--root','root','--ids',($ids -join ','),'--public',"$work/first.pem",'--output',"$work/g1") -Unlock
    Set-WidgetStage '1.0.0'
    Invoke-ReleaseBatch 'first' 'g1' 'r1'
    $before = (Get-FileHash "$work/r1/$($ids[0]).wrwidget").Hash
    Invoke-KeyTest @('sign-batch',"$work/stage",'--sign','first','--delegations',"$work/g1",'--output',"$work/r1") -Unlock -Reject 'new output directory'
    if ((Get-FileHash "$work/r1/$($ids[0]).wrwidget").Hash -ne $before) { throw 'Existing batch replaced' }
    Invoke-ReleaseBatch 'next' 'g1' 'bad' 'authorized release key'
    foreach ($id in $ids) {
        Invoke-KeyTest @('install',"$work/r1/$id.wrwidget",'--catalog',$cat,'--trust-key',$keys.root)
    }
    $audio = $ids[0]
    $voice = $ids[1]
    Invoke-KeyTest @('key','extract','--file',"$work/r1/$audio.wrwidget",'--output',"$work/public")
    if ((Get-FileHash "$work/public/$audio.wrgrant").Hash -ne (Get-FileHash "$work/g1/$audio.wrgrant").Hash) { throw 'Grant mismatch' }
    Invoke-KeyTest @('key','rotate','--root','root','--public',"$work/next.pem",'--previous',"$work/g1",'--output',"$work/g2") -Unlock
    Set-WidgetStage '2.0.0'
    Invoke-ReleaseBatch 'next' 'g2' 'r2'
    $mixed = New-Item -ItemType Directory -Path "$work/mixed"
    Copy-Item -LiteralPath "$work/g1/$audio.wrgrant","$work/g2/$voice.wrgrant" -Destination $mixed.FullName
    Invoke-ReleaseBatch 'first' 'mixed' 'mixed-output' 'authorized release key'
    $review = Invoke-KeyTest @('update',$audio,'--file',"$work/r2/$audio.wrwidget",'--catalog',$cat)
    if ("$review" -notlike '*authorized a new release key*') { throw 'Rotation missing from review' }
    Update-SignedWidget $audio 'r2'
    Invoke-KeyTest @('version','rollback',$audio,'--catalog',$cat)
    Set-WidgetStage '4.0.0'
    Invoke-ReleaseBatch 'first' 'g1' 'stale'
    Update-SignedWidget $audio 'stale' 'retired_signer'
    Invoke-KeyTest @('version','select',$audio,'2.0.0','--catalog',$cat)
    # Simulate loss of both the routine signing key and original offline key.
    Remove-Item -LiteralPath "$work/keys/key-next.wrkey","$work/keys/key-root.wrkey"
    $cloud = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    [IO.File]::WriteAllText("$work/cloud.pem",$cloud.ExportSubjectPublicKeyInfoPem())
    Invoke-KeyTest @('key','recover','--root','restored','--public',"$work/cloud.pem",'--previous',"$work/g2",'--output',"$work/g3") -Unlock
    Set-WidgetStage '3.0.0'
    Invoke-KeyTest @('sign-batch',"$work/stage",'--delegations',"$work/g3",'--requests','--output',"$work/requests")
    # A mock signer accepts only the documented OCI digest arguments. Its
    # ECDSA private key stays in this test process and is never exported.
    $mock = "$work/mock-oci.ps1"
    @'
if ($args[0..3] -join ' ' -ne 'kms crypto signed-data sign' -or
    $args[$args.IndexOf('--message-type')+1] -ne 'DIGEST' -or
    $args[$args.IndexOf('--key-version-id')+1] -ne 'ocid1.keyversion.oc1.fixture' -or
    $args[$args.IndexOf('--signing-algorithm')+1] -ne 'ECDSA_SHA_256') { throw 'Invalid request' }
$d = [Convert]::FromBase64String($args[$args.IndexOf('--message')+1])
if ($d.Length -ne 32) { throw 'Digest required' }
[Convert]::ToBase64String($cloud.SignHash($d,[Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence))
exit 0
'@ | Set-Content -LiteralPath $mock
    & "$PSScriptRoot/Invoke-OciWidgetSigning.ps1" -Requests "$work/requests" -OutputDirectory "$work/responses" -OciCli $mock -Endpoint 'https://example-crypto.kms.test-region-1.oci.oraclecloud.com' -KeyId 'ocid1.key.oc1.fixture' -KeyVersionId 'ocid1.keyversion.oc1.fixture'
    $d = [Convert]::FromBase64String([IO.File]::ReadAllText("$work/requests/$audio.digest"))
    [IO.File]::WriteAllText("$work/responses/$audio.sig",[Convert]::ToBase64String($cloud.SignHash($d)))
    $final = @('sign-batch',"$work/stage",'--delegations',"$work/g3",'--responses',"$work/responses",'--output',"$work/r3")
    Set-Content "$work/stage/$voice/payload/Widget.dll" 'modified after signing'
    Invoke-KeyTest $final -Reject 'does not match'
    if (Test-Path -LiteralPath "$work/r3") { throw 'Published a partial response batch' }
    Set-WidgetStage '3.0.0'
    Invoke-KeyTest $final
    foreach ($id in $ids) {
        $review = Invoke-KeyTest @('update',$id,'--file',"$work/r3/$id.wrwidget",'--catalog',$cat)
        if ("$review" -notlike '*cannot roll back*') { throw 'Missing recovery warning' }
        Update-SignedWidget $id 'r3'
        Invoke-KeyTest @('version','rollback',$id,'--catalog',$cat) -Reject 'retired_signer'
        Update-SignedWidget $id 'stale' 'retired_signer'
        Invoke-KeyTest @('verify',"$work/r3/$id.wrwidget",'--fingerprint',$keys.root)
    }
    if (Get-ChildItem -LiteralPath $work -Directory -Filter '.wrail-sign-*') { throw 'Signing staging leaked' }
    'Rotation, recovery and batch checks passed.'
}
finally {
    if ($cloud) { $cloud.Dispose() }
    foreach ($name in $names) {
        $path="$work/keys/key-$name.wrkey"
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    $pass=$null
    $env:WRAIL_SIGNING_HOME=$priorHome
    $env:WidgetRailReleaseKey=$priorKey
}
