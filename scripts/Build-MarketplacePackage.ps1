[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Discord','DiscordWebApp','GameHelp','DisplayProfiles','Twitch','MapGenie','Browser',
        'AudioMixer','CaptureLibrary','PerformanceMonitor','MediaSessions','GamesApps','NetworkControls','Power','ControllerMapper')][string]$Widget,
    [string]$ProductionRoot,
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$OutputDirectory,
    [switch]$Managed
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$firstParty = Test-Path -LiteralPath (Join-Path $repository "src/FirstPartyWidgets/${Widget}Widget/manifest.json")
$source = Join-Path $repository $(if ($Widget -eq 'Discord') { 'samples/DiscordWebViewWidget' }
    elseif ($Widget -eq 'DiscordWebApp') { 'samples/DiscordWidget' }
    elseif ($firstParty) { "src/FirstPartyWidgets/${Widget}Widget" } else { "samples/${Widget}Widget" })
$manifest = Get-Content -LiteralPath (Join-Path $source 'manifest.json') -Raw | ConvertFrom-Json
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repository "artifacts/catalogue-addons/$Widget" }
function Complete-Package([string]$archive) {
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($archive))" | Set-Content -LiteralPath ($archive + '.sha256') -Encoding utf8NoBOM
    Get-ChildItem -LiteralPath $output -File -Filter '*.wrwidget' | Sort-Object Name | ForEach-Object {
        "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
    } | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8NoBOM
    Write-Output "Catalogue package: $archive"
    Write-Output 'No installation, enabling, permission grant, or publication was performed.'
}

# Each invocation owns a fresh staging directory; never erase a caller's output tree.
$work = Join-Path $output ([guid]::NewGuid().ToString('N'))
$stage = Join-Path $work $(if ($Widget -eq 'Discord') { 'discord/package' } else { 'package-root' })
$published = Join-Path $work 'published'
$logs = Join-Path $work 'logs'
New-Item -ItemType Directory -Path $logs -Force | Out-Null
if ($Widget -eq 'ControllerMapper') {
    # The private mapper capability is bound to the release's content digest.
    # A second compilation could produce a different package for the same version.
    if (!$ProductionRoot) {
        $version = ([xml](Get-Content "$repository/eng/WidgetRailRelease.props" -Raw)).Project.PropertyGroup.WidgetRailReleaseVersion
        $ProductionRoot = "$repository/artifacts/releases/$version/WidgetRail-$version-win-x64"
    }
    $index = Get-Content -LiteralPath (Join-Path $ProductionRoot 'initial-widgets.json') -Raw | ConvertFrom-Json
    $seed = @($index.widgets | Where-Object id -CEQ $manifest.id)
    $relative = "initial-widgets/$($manifest.id).wrwidget"
    $package = Join-Path $ProductionRoot $relative
    if ($seed.Count -ne 1 -or $seed[0].package -cne $relative -or
        (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ine $seed[0].sha256) {
        throw 'Controller Mapper requires the verified Production seed from Build-Release.ps1.'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
        try { $built = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($built.id -cne $manifest.id -or $built.version -cne $manifest.version) { throw 'Wrong Controller Mapper release.' }
    } finally { $zip.Dispose() }
    $archive = Join-Path $output "$($built.id)-$($built.version).wrwidget"
    [IO.File]::Copy($package, $archive, $false)
    Complete-Package $archive
    return
}
$nativeIds = @(Get-Content (Join-Path $repository 'eng/native-workers.json') -Raw | ConvertFrom-Json)
if ($manifest.id -cin $nativeIds) {
    $project = Join-Path $source ([IO.Path]::GetFileNameWithoutExtension($manifest.entrypoint.assembly) + '.csproj')
    & dotnet run --project (Join-Path $repository 'tools/WrailCli') -c $Configuration -- publish-native $project --output $stage *> "$logs/native.log"
    if ($LASTEXITCODE) { throw "Native publication failed for $Widget. See $logs/native.log" }
} elseif ($Widget -eq 'Discord') {
    # This package composes a pinned, minified web backend in addition to application
    # publication. Reuse its source builder, then the common review/pack path.
    & (Join-Path $source 'Build-Package.ps1') -Configuration $Configuration -OutputDirectory (Join-Path $work 'discord') -ExperimentalEncodedSource -Managed:$Managed
    if ($LASTEXITCODE -ne 0) { throw 'Discord package preparation failed.' }
} else {
    New-Item -ItemType Directory -Path "$stage/payload" -Force | Out-Null
    $application = $manifest.entrypoint.runtime -eq 'full-trust-application-v1'
    $entry = if ($application) { $manifest.entrypoint.executable } else { $manifest.entrypoint.assembly }
    $assembly = [IO.Path]::GetFileNameWithoutExtension($entry)
    $project = if ($application) { Join-Path $source "Application/$assembly.csproj" } else { Join-Path $source "$assembly.csproj" }
    $native = $Widget -eq 'GameHelp' -and $Configuration -eq 'Release' -and !$Managed
    [string[]]$runtimeArguments = if ($native) { @('-r','win-x64','--self-contained','true','-p:WidgetRailNativeApplication=true') } else { @('--no-self-contained') }
    & dotnet publish $project -c $Configuration @runtimeArguments -o $published "-bl:$logs/publish.binlog" -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "$Widget publication failed." }
    foreach ($file in Get-ChildItem -LiteralPath $published -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($published, $file.FullName)
        if ((!$application -and $file.Name -in @('WidgetSdk.dll','WidgetProtocol.dll')) -or $file.Extension -in @('.pdb','.xml') -or $relative -match '^(assets|styles)[\\/]' -or $relative -eq 'manifest.json') { continue }
        $target = Join-Path "$stage/payload" $relative
        New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
    Copy-Item -LiteralPath (Join-Path $source 'manifest.json') -Destination $stage
    foreach ($directory in @('styles','assets')) {
        $path = Join-Path $source $directory
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $stage -Recurse }
    }
}
$cliProject = Join-Path $repository 'tools/WrailCli/WrailCli.csproj'
& dotnet publish $cliProject -c $Configuration --no-self-contained -o "$work/cli" "-bl:$logs/cli.binlog" -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'CLI publication failed.' }
$cli = Join-Path $work 'cli/wrail.exe'
& $cli validate $stage
if ($LASTEXITCODE -ne 0) { throw 'Package validation failed.' }
$archive = Join-Path $output "$($manifest.id)-$($manifest.version).wrwidget"
if (Test-Path -LiteralPath $archive) { throw "Package already exists: $archive. Use a fresh output directory or bump the package version." }
& $cli pack $stage --output $archive
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $archive)) { throw 'Package creation failed.' }
Complete-Package $archive
