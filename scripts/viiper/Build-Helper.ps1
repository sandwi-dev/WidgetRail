# Local validation only. Does not install drivers, create devices or change the upstream checkout.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Source, [string]$Go = 'go')
$ErrorActionPreference = 'Stop'
$Go = (Get-Command $Go).Source
$revision = '84adecba3a7e109a02a76a8c4ba63192adb9080a'
$destination = Join-Path $PSScriptRoot '../../artifacts/viiper-validation'
$work = Join-Path $destination ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
git -C $Source archive --format=zip "--output=$work/upstream.zip" $revision
if ($LASTEXITCODE) { throw 'VIIPER v0.10.0 source required.' }
[IO.Compression.ZipFile]::ExtractToDirectory("$work/upstream.zip", $work)
$cmd = New-Item -ItemType Directory "$work/cmd/wrail"
Copy-Item "$PSScriptRoot/*.go" -Destination $cmd
Copy-Item "$PSScriptRoot/single-connection.go.in" "$work/internal/server/usb/wrail.go"
# Separate fixture command shares only the memory transport and report mapping.
# It does not compile the USBip driver entry point.
$peer = New-Item -ItemType Directory "$work/cmd/wrailtest"
Copy-Item -LiteralPath "$cmd/controller.go","$cmd/exchange.go" -Destination $peer
Copy-Item -LiteralPath "$PSScriptRoot/testpeer.go.in" -Destination "$peer/main.go"
Push-Location $work
try {
    & $Go test -mod=readonly ./cmd/wrail
    if ($LASTEXITCODE) { throw 'VIIPER helper tests failed.' }
    & $Go build -trimpath -mod=readonly -o "$destination/WidgetRail.Viiper.exe" ./cmd/wrail
    if ($LASTEXITCODE) { throw 'VIIPER helper build failed.' }
    & $Go build -trimpath -mod=readonly -o "$destination/WidgetRail.ViiperFixture.exe" ./cmd/wrailtest
    if ($LASTEXITCODE) { throw 'VIIPER transport fixture build failed.' }
    Get-FileHash "$destination/WidgetRail.Viiper.exe"
} finally { Pop-Location }
