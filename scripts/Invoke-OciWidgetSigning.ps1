# Sign only the SHA-256 requests from wrail sign-batch --requests. No widget
# payload, account credential or private key is passed through this script.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Requests,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^https://[a-z0-9-]+-crypto\.kms\.[a-z0-9-]+\.(?:oci\.)?oraclecloud\.com/?$')][string]$Endpoint,
    [Parameter(Mandatory)][ValidatePattern('^ocid1\.key\.[a-zA-Z0-9._-]+$')][string]$KeyId,
    [Parameter(Mandatory)][ValidatePattern('^ocid1\.keyversion\.[a-zA-Z0-9._-]+$')][string]$KeyVersionId,
    [ValidatePattern('^[a-zA-Z0-9_.-]+$')][string]$Profile = 'DEFAULT',
    [string]$OciCli
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$OciCli) { $OciCli = (Get-Command oci -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
if (![IO.Path]::IsPathFullyQualified($OciCli) -or !(Test-Path -LiteralPath $OciCli -PathType Leaf)) {
    throw 'Choose the absolute path of your trusted OCI CLI.'
}
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) { throw 'Choose a new output directory.' }
$work = Join-Path (Split-Path -Parent $destination) ('.wrail-oci-' + [guid]::NewGuid().ToString('N'))
$files = @(Get-ChildItem -LiteralPath $Requests -File -Filter '*.digest' | Select-Object -First 257)
if (!$files.Count -or $files.Count -gt 256) { throw 'Expected 1–256 signing requests.' }
$batch = foreach ($file in $files) {
    if ($file.BaseName -cnotmatch '^[a-z0-9_.-]{1,128}$' -or $file.Length -ne 44 -or
        ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid digest request.' }
    $digest = [IO.File]::ReadAllText($file.FullName)
    if ($digest -cnotmatch '^[A-Za-z0-9+/]{43}=$' -or [Convert]::FromBase64String($digest).Length -ne 32) {
        throw 'Expected a base64 SHA-256 digest.'
    }
    [pscustomobject]@{ Name = $file.BaseName; Digest = $digest }
}
$null = New-Item -ItemType Directory -Path $work
try {
    foreach ($request in $batch) {
        $signature = & $OciCli kms crypto signed-data sign --endpoint $Endpoint --profile $Profile --key-id $KeyId --key-version-id $KeyVersionId --message-type DIGEST --message $request.Digest --signing-algorithm ECDSA_SHA_256 --query data.signature --raw-output --no-retry
        if ($LASTEXITCODE -ne 0 -or $signature -isnot [string] -or $signature.Length -gt 108 -or
            [Convert]::FromBase64String($signature).Length -notin (64..80)) { throw "Signing failed for $($request.Name)." }
        [IO.File]::WriteAllText((Join-Path $work ($request.Name + '.sig')), $signature)
    }
    [IO.Directory]::Move($work, $destination)
    Write-Output "Received $($files.Count) signatures. Verify them with wrail sign-batch --responses before publishing."
}
finally {
    if (Test-Path -LiteralPath $work -PathType Container) {
        foreach ($request in $batch) {
            $partial = Join-Path $work ($request.Name + '.sig')
            if (Test-Path -LiteralPath $partial -PathType Leaf) { Remove-Item -LiteralPath $partial }
        }
        [IO.Directory]::Delete($work)
    }
}
