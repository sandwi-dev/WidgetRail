# Run from a checkout after building the widget. Never writes to a Playnite profile.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$test = Join-Path $repo ('artifacts/pext-tests/' + [guid]::NewGuid().ToString('N').Substring(0,12))
$sample = Join-Path $test 'samples/PlayniteLibraryWidget'
$cache = Join-Path $test 'artifacts/playnite-integration-cache'
$null = New-Item -ItemType Directory -Path $sample,$cache
$builder = Join-Path $sample 'Build-IntegrationPackage.ps1'
$pin = Get-Content "$PSScriptRoot/integration-release.json" -Raw | ConvertFrom-Json
$asset = "$($pin.sha256).wrwidget"

# Exercise the real build in an isolated source tree, including the shared source
# linked from outside integrations/Playnite. Never mutate the developer's cache.
foreach ($item in @('samples/PlayniteLibraryWidget/Build-IntegrationPackage.ps1',
    'samples/PlayniteLibraryWidget/integration-release.json','eng/WidgetRailRelease.props',
    'src/Shared/CaptureProcessKey.cs') + @($pin.buildInputs.PSObject.Properties.Name) +
    @(git -C $repo ls-files integrations/Playnite)) {
    $path = Join-Path $repo $item
    if (!(Test-Path -LiteralPath $path)) { continue }
    $copy = Join-Path $test $item
    $null = New-Item -ItemType Directory -Path (Split-Path $copy) -Force
    Copy-Item -LiteralPath $path -Destination $copy
}
$prior = Join-Path $repo "artifacts/playnite-integration-cache/$asset"
if (Test-Path -LiteralPath $prior) { Copy-Item -LiteralPath $prior -Destination $cache }

function Assert-Rejected([scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        return
    }
    throw "Expected rejection containing '$Expected'."
}

$out = Join-Path $test 'first'
& $builder -OutputDirectory $out
if (!(Test-Path "$out/reuse-provenance.json")) {
    throw 'Expected a reviewed integration pin for the current sources. Refresh it after an intentional integration release.'
}
$original = (Get-FileHash "$out/WidgetRail.Playnite.pext").Hash
$second = Join-Path $test 'second'
Set-Content "$sample/widget-only.cs" '// Independent widget edit.'
& $builder -OutputDirectory $second
if ((Get-FileHash "$second/WidgetRail.Playnite.pext").Hash -ne $original -or
    !(Test-Path "$second/reuse-provenance.json")) { throw 'Widget edit changed the integration.' }

[IO.File]::AppendAllText("$cache/$asset", 'tamper')
Assert-Rejected { & $builder -OutputDirectory "$test/invalid" } 'release checksum mismatch'
& $builder -OutputDirectory "$test/explicit" -ReuseBundleDirectory $out
[IO.File]::AppendAllText("$second/WidgetRail.Playnite.pext", 'tamper')
Assert-Rejected { & $builder -OutputDirectory "$test/invalid" -ReuseBundleDirectory $second } 'archive checksum mismatch'
Assert-Rejected { & $builder -OutputDirectory "$test/invalid" -ReuseBundleDirectory $out -RebuildIntegration } 'either'

# A true build must work without consulting even a broken cached package.
& $builder -OutputDirectory $second -RebuildIntegration
if (Test-Path "$second/reuse-provenance.json") { throw 'Stale provenance after forced build.' }
[IO.File]::AppendAllText("$test/Directory.Build.props", "<!-- build input changed -->")
& $builder -OutputDirectory "$test/props"
if (Test-Path "$test/props/reuse-provenance.json") { throw 'Shared build change reused an old integration.' }
Copy-Item "$repo/Directory.Build.props" "$test/Directory.Build.props" -Force
Add-Content "$test/src/Shared/CaptureProcessKey.cs" '// Changed integration source.'
Assert-Rejected { & $builder -OutputDirectory "$test/invalid" -ReuseBundleDirectory $out } 'current integration sources'
& $builder -OutputDirectory "$test/changed"
$metadata = Get-Content "$test/changed/integration-package.json" -Raw | ConvertFrom-Json
if ($metadata.sourceDigest -eq $pin.sourceDigest -or (Test-Path "$test/changed/reuse-provenance.json")) {
    throw 'Changed integration source was not rebuilt.'
}
'PASS Playnite integration reuse, invalid inputs, explicit override and fresh builds.'
