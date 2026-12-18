Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-ReleasePath {
    param([Parameter(Mandatory)][string]$Path, [string]$Within)
    $full = [IO.Path]::GetFullPath($Path)
    if ($Within) {
        $parent = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Within))
        if (!$full.StartsWith($parent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Release path escapes its root: $full"
        }
    }
    $current = $full
    while ($current) {
        if ((Test-Path -LiteralPath $current) -and
            (([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw "Release paths cannot use reparse points: $current"
        }
        $current = [IO.Path]::GetDirectoryName($current)
    }
    return $full
}

function Get-ReleaseFiles {
    param([Parameter(Mandatory)][string]$Root)
    $resolved = Assert-ReleasePath $Root
    if (!(Test-Path -LiteralPath $resolved -PathType Container)) { throw "Missing release input directory: $resolved" }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($resolved)
    $result = [Collections.Generic.List[string]]::new()
    while ($pending.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Release input contains a reparse point: $($item.FullName)"
            }
            if ($item.PSIsContainer) { $pending.Push($item.FullName) }
            else { $result.Add([IO.Path]::GetRelativePath($resolved, $item.FullName).Replace('\', '/')) }
        }
    }
    $paths = $result.ToArray()
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    return $paths
}

function Write-ReleaseJson {
    param([string]$Path, $Value)
    [IO.File]::WriteAllText($Path, (ConvertTo-Json -InputObject $Value -Depth 60) + "`n", [Text.UTF8Encoding]::new($false))
}

function Copy-ReleaseFile {
    param([string]$Source, [string]$Destination, [string]$Root)
    $sourcePath = Assert-ReleasePath $Source
    $destinationPath = Assert-ReleasePath $Destination -Within $Root
    if (!(Test-Path -LiteralPath $sourcePath -PathType Leaf)) { throw "Missing release input: $Source" }
    if (Test-Path -LiteralPath $destinationPath) { throw "Duplicate release destination: $Destination" }
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($destinationPath)) -Force | Out-Null
    Copy-Item -LiteralPath $sourcePath -Destination $destinationPath
    if ((Get-FileHash -LiteralPath $sourcePath).Hash -cne (Get-FileHash -LiteralPath $destinationPath).Hash) {
        throw "Release input changed while being copied: $sourcePath"
    }
}

function Copy-ReleaseTree {
    param([string]$Source, [string]$Destination, [string]$Root, [switch]$SealedPackage)
    foreach ($relative in Get-ReleaseFiles $Source) {
        $extension = [IO.Path]::GetExtension($relative)
        if ($extension -eq '.pdb') {
            if ($SealedPackage) { throw "Sealed package contains development output: $relative" }
            continue
        }
        if ($relative -match '(^|/)(bin|obj|logs|TestResults|\.git)(/|$)' -or
            $extension -in @('.log', '.binlog', '.obj', '.ilk', '.exp', '.lib', '.tmp', '.env') -or
            $relative -match '(^|/)[^/]*Tests?\.(exe|dll)$') {
            throw "Unexpected development/runtime-state file in release input: $relative"
        }
        Copy-ReleaseFile (Join-Path $Source $relative) (Join-Path $Destination $relative) $Root
    }
}

function Get-ReleaseInventory {
    param([string]$Root)
    return @(foreach ($relative in Get-ReleaseFiles $Root) {
        if ($relative -eq 'release.json') { continue }
        $file = Join-Path $Root $relative
        [ordered]@{ path = $relative; bytes = (Get-Item -LiteralPath $file).Length; sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
}

function Test-ReleaseInventory {
    param([Parameter(Mandatory)][string]$Root)
    $manifestPath = Assert-ReleasePath (Join-Path $Root 'release.json') -Within $Root
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $actual = @(Get-ReleaseInventory $Root)
    if ($manifest.files.Count -ne $actual.Count) { throw 'Release inventory file count differs.' }
    for ($i = 0; $i -lt $actual.Count; $i++) {
        if ($manifest.files[$i].path -cne $actual[$i].path -or
            $manifest.files[$i].bytes -ne $actual[$i].bytes -or
            $manifest.files[$i].sha256 -cne $actual[$i].sha256) {
            throw "Release inventory differs at $($actual[$i].path)."
        }
    }
    if ($manifest.packaging -cne 'winui-unpackaged') { throw 'Release is not an unpackaged WinUI payload.' }
    foreach ($file in @('OverlayFrontend.WinUI.exe', 'OverlayFrontend.WinUI.dll', 'OverlayFrontend.WinUI.runtimeconfig.json',
        'OverlayPlatformInterop.dll', 'WidgetRail.ControllerRecovery.exe', 'WinUiWindowPreviewNative.dll', 'OverlayFrontend.WinUI.pri',
        'coreclr.dll', 'Microsoft.ui.xaml.dll', 'Microsoft.WindowsAppRuntime.dll')) {
        if (!(Test-Path -LiteralPath (Assert-ReleasePath (Join-Path $Root $file) -Within $Root) -PathType Leaf)) { throw "Required WinUI release file missing: $file" }
    }
    foreach ($desktop in @($manifest.requirements | Where-Object name -CEQ '.NET Desktop')) {
        foreach ($file in @('System.Windows.Forms.dll', 'PresentationFramework.dll', 'Microsoft.WindowsDesktop.App.deps.json')) {
            $path = Assert-ReleasePath (Join-Path $Root "dotnet/shared/Microsoft.WindowsDesktop.App/$($desktop.version)/$file") -Within $Root
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Release is missing the declared Desktop runtime: $file" }
        }
    }
    if ($manifest.edition -cnotin @('production','bare')) { throw 'Unsupported release bundle.' }
    $initial = Get-Content -LiteralPath (Join-Path $Root 'initial-widgets.json') -Raw | ConvertFrom-Json
    if ($initial.schemaVersion -ne 1 -or @($initial.widgets).Count -gt 64 -or
        ($manifest.edition -ceq 'bare' -and @($initial.widgets).Count -ne 0)) { throw 'Invalid initial widget inventory.' }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($widget in $initial.widgets) {
        if ($widget.id -cnotmatch '^[a-z0-9]+(?:[.-][a-z0-9]+)*$' -or !$ids.Add($widget.id) -or
            $widget.package -cne "initial-widgets/$($widget.id).wrwidget" -or $widget.sha256 -cnotmatch '^[0-9a-f]{64}$') {
            throw 'Invalid initial widget identity or path.'
        }
        $archive = Assert-ReleasePath (Join-Path $Root $widget.package) -Within $Root
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $widget.sha256) { throw 'Initial widget hash mismatch.' }
    }
    $catalog = Get-Content -LiteralPath (Join-Path $Root 'widget-catalog.json') -Raw | ConvertFrom-Json
    foreach ($path in @($catalog.genericWorkerExecutable) + @($catalog.widgets | ForEach-Object workerExecutable)) {
        if ([IO.Path]::IsPathRooted($path)) { throw 'Catalog runtime path must be relative.' }
        $target = Assert-ReleasePath (Join-Path $Root $path) -Within $Root
        if (!(Test-Path -LiteralPath $target -PathType Leaf)) { throw "Catalog runtime missing: $path" }
    }
    foreach ($widget in $catalog.bundledWidgets) {
        $package = Assert-ReleasePath (Join-Path $Root $widget.packageRoot) -Within $Root
        foreach ($required in @('manifest.json', 'styles/default.wrss', '.wrail-integrity.json')) {
            if (!(Test-Path -LiteralPath (Join-Path $package $required) -PathType Leaf)) { throw "Bundled package missing $required" }
        }
        $packageManifest = Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw | ConvertFrom-Json
        $entryPath = if ($packageManifest.entrypoint.runtime -cin @('full-trust-application-v1','native-worker-v1')) { $packageManifest.entrypoint.executable } else { $packageManifest.entrypoint.assembly }
        $entry = Assert-ReleasePath (Join-Path $package $entryPath) -Within $package
        if ($packageManifest.id -cne $widget.packageId -or !(Test-Path -LiteralPath $entry -PathType Leaf)) {
            throw "Bundled package identity or entrypoint differs: $($widget.id)"
        }
    }
}

# Export sealed build payloads as ordinary packages. Host-only integrity metadata is
# regenerated by the normal installer and must never appear inside an archive.
function Export-InitialWidgetPackage {
    param([string]$Source, [string]$Destination, [string]$Root)
    $target = Assert-ReleasePath $Destination -Within $Root
    if (Test-Path -LiteralPath $target) { throw "Duplicate initial widget package: $target" }
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
    $archive = [IO.Compression.ZipFile]::Open($target, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($relative in Get-ReleaseFiles $Source) {
            if ($relative -ceq '.wrail-integrity.json') {
                $seal = Get-Content -LiteralPath (Join-Path $Source $relative) -Raw | ConvertFrom-Json
                if ($seal.schemaVersion -eq 2) {
                    $signature = [Convert]::FromBase64String($seal.signature)
                    if ($signature.Length -ne 155) { throw 'Invalid widget signature envelope.' }
                    $sig = $archive.CreateEntry('.wrail-signature', [IO.Compression.CompressionLevel]::NoCompression)
                    $sig.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
                    $sig.ExternalAttributes = -2119958528
                    $output = $sig.Open()
                    try { $output.Write($signature,0,$signature.Length) } finally { $output.Dispose() }
                } elseif ($seal.schemaVersion -ne 1 -or $env:WidgetRailReleaseKey) {
                    throw 'The initial widget does not have the required release signature.'
                }
                continue
            }
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $entry.ExternalAttributes = -2119958528 # regular Unix file 0644; same as wrail pack
            $input = [IO.File]::OpenRead((Join-Path $Source $relative))
            $output = $entry.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
        }
    } finally { $archive.Dispose() }
    return (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Copy-WidgetRailEditionRuntime {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$BuildRoot, [Parameter(Mandatory)][string]$SupplementalRoot,
        [Parameter(Mandatory)][string]$RepositoryRoot, [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)]$Content, [ValidateSet('production','bare')][string]$Edition)
    if ($Content.schemaVersion -ne 3 -or $Content.architecture -ne 'x64') { throw 'Unsupported release content schema.' }
    if (@($Content.bareWidgets).Count -ne 1 -or $Content.bareWidgets[0] -cne 'marketplace' -or
        @($Content.productionWidgets | Where-Object { $_ -ceq 'marketplace' }).Count -ne 1 -or
        @($Content.productionWidgets | Select-Object -Unique).Count -ne @($Content.productionWidgets).Count) {
        throw 'Bare must contain Catalogue; Production must contain Catalogue and unique optional widgets.'
    }
    $build=Assert-ReleasePath $BuildRoot; $supplemental=Assert-ReleasePath $SupplementalRoot
    $root=Assert-ReleasePath $Destination
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    $baseCatalog = Get-Content -LiteralPath (Join-Path $build 'widget-catalog.json') -Raw | ConvertFrom-Json
    $extraCatalog = Get-Content -LiteralPath (Join-Path $supplemental 'supplemental-widgets.json') -Raw | ConvertFrom-Json
    if (@($baseCatalog.widgets).Count -ne 1 -or $baseCatalog.widgets[0].id -ne 'settings') {
        throw 'Release requires exactly the trusted Settings widget.'
    }
    # Publication location is independent of edition membership.
    $all = @($baseCatalog.bundledWidgets) + @($extraCatalog)
    $requested = @($Content.productionWidgets) + @($Content.bareWidgets) | Select-Object -Unique
    foreach ($id in $requested) {
        if (@($all | Where-Object id -CEQ $id).Count -ne 1) { throw "Missing or duplicate configured widget: $id" }
    }
    if (@($extraCatalog).Count -ne @($Content.supplementalWidgets).Count) { throw 'Supplemental widget count differs.' }
    foreach ($spec in $Content.supplementalWidgets) {
        if (@($extraCatalog | Where-Object id -CEQ $spec.id).Count -ne 1) { throw "Missing supplemental widget: $($spec.id)" }
    }
        Copy-ReleaseFile (Join-Path $RepositoryRoot 'LICENSE') (Join-Path $root 'LICENSE') $root
        Copy-ReleaseFile (Join-Path $RepositoryRoot 'THIRD_PARTY_NOTICES.md') (Join-Path $root 'THIRD_PARTY_NOTICES.md') $root
        foreach ($license in @('third_party/ViGEmClient/LICENSE', 'third_party/public_suffix_list/LICENSE')) {
            Copy-ReleaseFile (Join-Path $RepositoryRoot $license) (Join-Path $root $license) $root
        }
        Copy-ReleaseTree (Join-Path $supplemental 'licenses') (Join-Path $root 'licenses') $root
        Copy-ReleaseTree (Join-Path $supplemental 'dotnet') (Join-Path $root 'dotnet') $root
        foreach ($name in $Content.hostRuntimeDirectories) {
            Copy-ReleaseTree (Join-Path $build "runtime/$name") (Join-Path $root "runtime/$name") $root
        }
        $ids = if ($Edition -eq 'bare') { @($Content.bareWidgets) } else { @($Content.productionWidgets) }
        $selected = @($ids | ForEach-Object { $id = $_; $all | Where-Object id -CEQ $id })
        $initial = @()
        foreach ($widget in $selected) {
            $sourceRoot = if ($widget.id -cin @($extraCatalog.id)) { $supplemental } else { $build }
            $source = Assert-ReleasePath (Join-Path $sourceRoot $widget.packageRoot) -Within $sourceRoot
            if ($widget.id -ceq 'marketplace') {
                Copy-ReleaseTree $source (Join-Path $root $widget.packageRoot) $root -SealedPackage
            } else {
                $relative = "initial-widgets/$($widget.packageId).wrwidget"
                $hash = Export-InitialWidgetPackage $source (Join-Path $root $relative) $root
                $initial += [ordered]@{ id=$widget.packageId; package=$relative; sha256=$hash }
            }
        }
        Write-ReleaseJson (Join-Path $root 'initial-widgets.json') ([ordered]@{ schemaVersion=1; widgets=@($initial) })
        Copy-ReleaseTree (Join-Path $supplemental 'tools/wrail') (Join-Path $root 'tools/wrail') $root
        [IO.File]::WriteAllText((Join-Path $root 'wrail.cmd'), '@echo off' + "`r`n" + '"%~dp0dotnet\dotnet.exe" "%~dp0tools\wrail\wrail.dll" %*' + "`r`n")
        # Both editions can install the same optional mapper. Pin its sealed
        # file tree in the host, independently of the user-writable catalogue.
        $mapper = @($baseCatalog.bundledWidgets | Where-Object id -CEQ 'controller-mapper')
        if ($mapper.Count -ne 1) { throw 'Expected one Controller Mapper package.' }
        $seal = Assert-ReleasePath (Join-Path $build "$($mapper[0].packageRoot)/.wrail-integrity.json") -Within $build
        $integrity = Get-Content -LiteralPath $seal -Raw | ConvertFrom-Json
        if ($integrity.schemaVersion -notin @(1,2) -or ($env:WidgetRailReleaseKey -and $integrity.schemaVersion -ne 2) -or $integrity.algorithm -cne 'sha256-content-tree-v1' -or
            $integrity.contentDigest -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid Controller Mapper seal.' }
        $catalog = [ordered]@{
            controllerMapperContentDigest = $integrity.contentDigest
            catalogVersion = $baseCatalog.catalogVersion
            genericWorkerExecutable = $baseCatalog.genericWorkerExecutable
            widgets = @($baseCatalog.widgets)
            bundledWidgets = @($selected | Where-Object id -CEQ 'marketplace')
        }
        Write-ReleaseJson (Join-Path $root 'widget-catalog.json') $catalog
    return [pscustomobject]$catalog
}

function New-WidgetRailReleaseFolders {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$BuildRoot,
        [Parameter(Mandatory)][string]$SupplementalRoot,
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$OutputRoot,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$SourceCommit,
        [Parameter(Mandatory)][string]$SdkVersion,
        [Parameter(Mandatory)]$Content,
        [scriptblock]$VerifyCatalog,
        [scriptblock]$BeforePublish,
        [string]$PackagingCommit
    )
    if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $SourceCommit -notmatch '^[0-9a-f]{40}$') {
        throw 'Release version or source commit is invalid.'
    }
    if ($Content.schemaVersion -ne 3 -or $Content.architecture -ne 'x64') { throw 'Unsupported release content schema.' }
    $build = Assert-ReleasePath $BuildRoot
    $supplemental = Assert-ReleasePath $SupplementalRoot
    $output = Assert-ReleasePath $OutputRoot
    $final = Assert-ReleasePath (Join-Path $output $Version) -Within $output
    if (Test-Path -LiteralPath $final) { throw "Release version already exists: $final" }
    $stage = Assert-ReleasePath (Join-Path $output ('.staging-' + [guid]::NewGuid().ToString('N'))) -Within $output
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    foreach ($edition in @('production', 'bare')) {
        $folderName = if ($edition -eq 'production') { "WidgetRail-$Version-win-x64" } else { "WidgetRail-Bare-$Version-win-x64" }
        $root = Join-Path $stage $folderName
        New-Item -ItemType Directory -Path $root | Out-Null
        $frontend = Assert-ReleasePath (Join-Path $build $Content.frontendDirectory) -Within $build
        foreach ($file in $Content.rootFiles) {
            $source = Assert-ReleasePath (Join-Path $frontend $file) -Within $frontend
            if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing frontend publication: $file" }
        }
        Copy-ReleaseTree $frontend $root $root
        $catalog = Copy-WidgetRailEditionRuntime -BuildRoot $build -SupplementalRoot $supplemental -RepositoryRoot $RepositoryRoot -Destination $root -Content $Content -Edition $edition
        foreach ($name in $Content.sharedRuntimeDirectories | Where-Object { $_ -ne 'dotnet' }) {
            Copy-ReleaseTree (Join-Path $supplemental $name) (Join-Path $root $name) $root
        }
        $packages = @(foreach ($widget in @($catalog.widgets) + @($catalog.bundledWidgets)) {
            $packageRoot = if ($widget.id -eq 'settings') { 'runtime/Settings' } else { $widget.packageRoot }
            $metadata = Get-Content -LiteralPath (Join-Path $root "$packageRoot/manifest.json") -Raw | ConvertFrom-Json
            [ordered]@{ id = $metadata.id; version = $metadata.version; path = $packageRoot }
        })
        $readme = @(
            "WidgetRail $Version - $edition edition"
            ''
            'Install with WidgetRail setup, then launch WidgetRail. Keep this complete folder together.'
            'View + Menu toggles the overlay by default. Optional F1 keyboard opening is off by default; enable it in Settings > Controllers.'
            'Review widget permissions in Settings before using Windows controls.'
            ''
            'The WinUI frontend includes its own .NET and Windows App SDK runtimes; widget services use the private dotnet folder.'
            'Launch OverlayFrontend.WinUI.exe directly or use the Start menu shortcut created by setup.'
            'Use setup to install missing GameInput and WebView2 dependencies.'
            'Embedded web media requires the Microsoft Edge WebView2 runtime.'
            'Settings and user data remain under %LOCALAPPDATA%\WidgetRail.'
            'Setup offers startup registration. Controller driver installation and automatic updates are not performed.'
        )
        $readme += @('', 'Command-line tools: wrail.cmd help',
            'Create an independent widget with wrail new widget <Name> --output <new-directory>.',
            'Building widgets requires a compatible .NET SDK; the application folder does not include an SDK.')
        [IO.File]::WriteAllText((Join-Path $root 'START-HERE.txt'), ($readme -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
        Write-ReleaseJson (Join-Path $root 'release.json') ([ordered]@{
            schemaVersion = 1; product = 'WidgetRail'; version = $Version; edition = $edition
            architecture = 'x64'; sourceCommit = $SourceCommit; sdkVersion = $SdkVersion
            packaging = 'winui-unpackaged'; signed = $false
            widgetPublisherFingerprint = $env:WidgetRailReleaseKey
            packagingCommit = $(if ($PackagingCommit) { $PackagingCommit } else { $SourceCommit })
            requirements = @($Content.runtimeRequirements); widgets = $packages
            files = @(Get-ReleaseInventory $root)
        })
        Test-ReleaseInventory $root
        if ($VerifyCatalog) { & $VerifyCatalog $root | Out-Host }
    }
    $checksums = @(foreach ($folder in Get-ChildItem -LiteralPath $stage -Directory | Sort-Object Name) {
        ((Get-FileHash -LiteralPath (Join-Path $folder.FullName 'release.json')).Hash.ToLowerInvariant()) + '  ' + $folder.Name + '/release.json'
    })
    [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), ($checksums -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    # The parent rename exposes both validated editions together, never a partial release.
    $null = Assert-ReleasePath $stage -Within $output
    $null = Assert-ReleasePath $final -Within $output
    if ($BeforePublish) { & $BeforePublish | Out-Host }
    [IO.Directory]::Move($stage, $final)
    return $final
}

Export-ModuleMember -Function Assert-ReleasePath, Get-ReleaseFiles, Copy-ReleaseTree, Write-ReleaseJson, Copy-WidgetRailEditionRuntime, New-WidgetRailReleaseFolders, Test-ReleaseInventory
