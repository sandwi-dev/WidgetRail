# Requires a Windows x64 WinUI validation build and the WidgetBridge.Tests output folder.
# -PrepareOnly stages three disposable profiles without opening the overlay.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ValidationExecutable,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('WidgetRail-spacing-' + [guid]::NewGuid().ToString('N'))),
    [switch]$PrepareOnly
)
$ErrorActionPreference = 'Stop'
$frontend = (Get-Item -LiteralPath $ValidationExecutable).FullName
$fixture = (Get-Item -LiteralPath $FixtureDirectory).FullName
$run = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $run) { throw 'Use a fresh output directory.' }
if ($run.StartsWith($fixture.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Keep the run outside the compiled fixture directory.'
}
if ([IO.Path]::GetFileName($frontend) -ne 'OverlayFrontend.WinUI.exe' -or
    ![Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes([IO.Path]::ChangeExtension($frontend, '.dll'))).Contains('CheckMonthSpacing')) {
    throw 'Select a WinUI validation build with --capture-month-spacing support.'
}
foreach ($file in 'WidgetBridge.Tests.exe', 'WidgetBridge.Tests.dll', 'fixture/capture-replay.wrss', 'fixture/capture/manifest.json') {
    if (!(Test-Path -LiteralPath (Join-Path $fixture $file) -PathType Leaf)) { throw "Missing fixture file $file" }
}
$image = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '../assets/branding/widgetrail.png')).FullName
$installation = Join-Path $run 'installation'
$bridge = Join-Path $installation 'runtime/Bridge'
New-Item -ItemType Directory -Path $bridge | Out-Null
Write-Host "Capture month spacing artifacts: $run"
foreach ($entry in Get-ChildItem -LiteralPath $fixture) {
    Copy-Item -LiteralPath $entry.FullName -Destination $bridge -Recurse -Force
}
$tests = Join-Path $bridge 'WidgetBridge.Tests.exe'
Copy-Item -LiteralPath $tests -Destination (Join-Path $bridge 'WidgetBridge.exe') -Force
[IO.File]::WriteAllText((Join-Path $bridge 'replay-ui-fixture.marker'), 'isolated')
[IO.File]::WriteAllText((Join-Path $installation 'widget-catalog.json'), '{"version":1,"widgets":[]}')

# Use the test broker to create real saved-capture metadata and media. Its extra
# linked capture, source grant and database stay in the disposable seed folder.
$seed = Join-Path $run 'seed'
$seedProcess = Start-Process -FilePath $tests -WorkingDirectory $bridge -WindowStyle Hidden -PassThru `
    -ArgumentList @('--seed-batch-gallery', ('"' + $seed + '"'), ('"' + $image + '"')) `
    -RedirectStandardOutput (Join-Path $run 'seed.log') -RedirectStandardError (Join-Path $run 'seed.err')
# Windows PowerShell requires retaining the process handle to read ExitCode after a timed wait.
$null = $seedProcess.Handle
if (!$seedProcess.WaitForExit(120000)) {
    $seedProcess.Kill()
    throw "Synthetic gallery setup timed out. See $run\seed.err"
}
if ($seedProcess.ExitCode -ne 0) { throw "Could not seed the synthetic gallery. See $run\seed.err" }

$captures = foreach ($file in Get-ChildItem -LiteralPath (Join-Path $seed 'library') -Filter '*.json' -File | Sort-Object Name) {
    $document = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json
    if ($null -ne $document.Item.SourceId) { continue }
    if ($document.Item.Id -ne $file.BaseName -or $document.FileName -ne [IO.Path]::GetFileName($document.FileName) -or
        $document.Item.Media.ContentType -ne 'image/png') { throw "Invalid test capture $($file.Name)" }
    $document
}
if ($captures.Count -ne 90) { throw "Expected 90 synthetic screenshots, found $($captures.Count)." }

function New-SpacingProfile([string]$Name, [double]$TextScale) {
    $dir = Join-Path $run $Name
    $profile = Join-Path $dir 'profile'
    $library = Join-Path $profile 'library'
    $media = Join-Path $profile 'captures'
    $catalog = Join-Path $dir 'catalog'
    New-Item -ItemType Directory -Path $library, $media, $catalog | Out-Null
    $newest = [DateTimeOffset]::new(2026, 12, 15, 12, 0, 0, [TimeSpan]::Zero)
    for ($i = 0; $i -lt $captures.Count; $i++) {
        $record = $captures[$i]
        # Six screenshots per month. Mid-month timestamps avoid time zone boundaries.
        $timestamp = $newest.AddMonths(-[math]::Floor($i / 6)).AddMinutes($i % 6)
        $record.Item.SavedAtUnixMilliseconds = $timestamp.ToUnixTimeMilliseconds()
        $path = Join-Path $library ($record.Item.Id + '.json')
        [IO.File]::WriteAllText($path, ($record | ConvertTo-Json -Depth 16 -Compress))
        Copy-Item -LiteralPath (Join-Path $seed ('captures/' + $record.FileName)) -Destination $media
    }
    $settings = @{
        schemaVersion = 3
        appearance = @{
            themeId = 'widgetrail.builtin.velvet-dusk'; themeVersion = '1.0.0'
            interfaceScale = 1; textScale = $TextScale; boldText = $true
            backdropOpacity = 0.64; motion = 'system'
        }
        controllers = @{ exclusiveControl = $false }
    }
    if ($Name -ne 'off') {
        # The synthetic replay owner has no approved applications.
        $settings.replayCapture = @{
            settings = @{ enabled = $true; autoStart = ($Name -eq 'waiting') }
            ownerPackageId = 'example.capture-replay-fixture'
            ownerPublisherId = 'example.fixture'
            ownerInstanceId = 'capture-replay.instance'
        }
    }
    if ($Name -eq 'recording') {
        # The test bridge consumes the start work itself before accepting any host connection.
        [IO.File]::WriteAllText((Join-Path $profile 'month-spacing-recording.marker'), 'synthetic')
    }
    [IO.File]::WriteAllText((Join-Path $profile 'platform-settings.json'), ($settings | ConvertTo-Json -Depth 8))
    [IO.File]::WriteAllText((Join-Path $profile 'automatic-app-updates.txt'), 'disabled')
    [IO.File]::WriteAllText((Join-Path $profile 'introduction-progress.json'), '{"Version":1,"Step":"complete","Paused":false}')
    $options = @{
        InstallationRoot = $installation; SettingsRoot = $profile; InstalledCatalogRoot = $catalog
        InitialWidgetId = 'capture-replay-fixture'; LayoutDiagnosticsPath = Join-Path $dir 'layout.json'
    }
    [IO.File]::WriteAllText((Join-Path $dir 'config.json'), ($options | ConvertTo-Json))
    Write-Host "$Name prepared with 90 screenshots in 15 months, text scale $TextScale."
}

New-SpacingProfile -Name 'off' -TextScale 1
New-SpacingProfile -Name 'waiting' -TextScale 1.25
New-SpacingProfile -Name 'recording' -TextScale 1
if ($PrepareOnly) { return }

foreach ($case in 'off', 'waiting', 'recording') {
    $dir = Join-Path $run $case
    $config = Join-Path $dir 'config.json'
    $result = Join-Path $dir 'spacing.json'
    $launch = @{
        FilePath = $frontend
        WorkingDirectory = Split-Path $frontend
        PassThru = $true
        ArgumentList = @('--show', '--shell-no-controller', '--validation-platform-activation', '--capture-month-spacing',
            ('--shell-config="' + $config + '"'), ('--validate-capture-gallery="' + $result + '"'))
        RedirectStandardOutput = Join-Path $dir 'frontend.log'
        RedirectStandardError = Join-Path $dir 'frontend.err'
    }
    $process = Start-Process @launch
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(150)
        $report = $null
        do {
            if (Test-Path -LiteralPath $result) {
                try { $report = [IO.File]::ReadAllText($result) | ConvertFrom-Json } catch { }
                if ($null -ne $report) { break }
            }
            if ($process.HasExited) { throw "$case validation exited before writing $result." }
            if ([DateTime]::UtcNow -gt $deadline) { throw "Timed out waiting for $result." }
            Start-Sleep -Milliseconds 150
        } while ($true)
        if (!$report.passed) { throw "$case validation failed. $($report.error) See $result." }
        $expected = switch ($case) {
            'off' { 'Replay off' }
            'waiting' { 'Waiting for a single approved application' }
            'recording' { "Recording $([char]0x00B7) Fixture game" }
        }
        if ($report.checks -notcontains $expected) { throw "Expected '$expected' in $result." }
        foreach ($variant in 'grid', 'details', 'selection', 'filtered') {
            if (!(Test-Path -LiteralPath "$result.$variant.png" -PathType Leaf)) { throw "Missing $variant screenshot for $case." }
        }
        Write-Host "$case passed. See $result."
        $report.checks
    }
    finally {
        if (!$process.HasExited) {
            & (Join-Path $PSScriptRoot 'Close-WinUiTestShell.ps1') -AppPid $process.Id
            if (!$process.WaitForExit(30000)) { throw "Validation shell $($process.Id) did not close." }
        }
    }
}
