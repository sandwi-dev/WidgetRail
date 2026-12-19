Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot 'ReleasePackaging.psm1') -DisableNameChecking

# Publish the unpackaged WinUI application and the private services used by Inno Setup.
function New-WinUiPublishedPayload {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$OutputDirectory, [switch]$PrepareSigning, [string]$SigningInputs)
    $repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $output=Assert-ReleasePath $OutputDirectory
    if(Test-Path -LiteralPath $output){throw 'Choose a fresh publication directory.'}
$properties=[xml](Get-Content -LiteralPath (Join-Path $repository 'eng/WidgetRailRelease.props') -Raw)
$version=[string]$properties.Project.PropertyGroup.WidgetRailReleaseVersion
$fileVersion=[string]$properties.Project.PropertyGroup.WidgetRailFileVersion
$content=Get-Content -LiteralPath (Join-Path $repository 'eng/release-content.json') -Raw | ConvertFrom-Json
$catalog=Get-Content -LiteralPath (Join-Path $repository 'eng/widget-catalog.json') -Raw | ConvertFrom-Json
# Source-only samples are not prerequisites of a shipping application payload.
$catalog.bundledWidgets=@($catalog.bundledWidgets | Where-Object { $_.id -cin @($content.productionWidgets) })
$build=Join-Path $output 'build';$supplemental=Join-Path $output 'supplemental';$logs=Join-Path $output 'logs'
New-Item -ItemType Directory -Path $build,$supplemental,$logs -Force | Out-Null
$sourceCommit=(& git -C $repository rev-parse HEAD).Trim()
$dirty=@(& git -C $repository status --porcelain --untracked-files=normal).Count -ne 0
Write-ReleaseJson (Join-Path $output 'provenance.json') @{schemaVersion=1;sourceCommit=$sourceCommit;dirty=$dirty;version=$version;registered=$false;launched=$false;trustStoreChanged=$false}
function Publish([string]$Project,[string]$Destination,[string]$Name,[string[]]$Additional=@(),[switch]$SelfContained) {
    $arguments=@('publish',(Join-Path $repository $Project),'-c','Release','-r','win-x64','--self-contained',$(if($SelfContained){'true'}else{'false'}),'-o',$Destination,
        '-m:1','-p:BuildInParallel=false','-nr:false','-p:ContinuousIntegrationBuild=true','-p:CopyOutputSymbolsToPublishDirectory=false',"-bl:$logs/$Name.binlog",'-v:quiet')+$Additional
    # -o isolates only the final copy. A parallel dev build can otherwise
    # replace a project-reference DLL between compilation and publication.
    # The frontend sets Platform=x64. The service build uses AnyCPU for
    # shared libraries. SDK artifact names omit Platform, so separate them.
    $graph = Join-Path $output $(if ($Name -eq 'frontend') { 'frontend-graph' } else { 'graph' })
    # The compiler records the PDB path even if the PDB is not distributed.
    # Map the per-run directory first so its random name cannot change DLL bytes.
    $arguments += @('--artifacts-path', $graph, "-p:WidgetRailReleaseKey=$env:WidgetRailReleaseKey",
        "-p:PathMap=$graph\=/_/graph/%2C$repository\=/_/")
    & dotnet @arguments *> (Join-Path $logs "$Name.txt")
    if($LASTEXITCODE -ne 0){throw "Publication failed: $Name. See $logs/$Name.txt"}
}
function Copy-Publication([string]$Source,[string]$Destination,[switch]$Widget,[switch]$SkipAssets) {
    foreach($relative in Get-ReleaseFiles $Source){
        if([IO.Path]::GetExtension($relative) -eq '.pdb'){continue}
        if($Widget -and $relative -in @('WidgetSdk.dll','WidgetProtocol.dll')){continue}
        if(($Widget -or $SkipAssets) -and ($relative -eq 'manifest.json' -or $relative -match '^(styles|assets)/')){continue}
        $to=Assert-ReleasePath (Join-Path $Destination $relative) -Within $output
        New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $Source $relative) -Destination $to
    }
}
function Copy-Assets([string]$Source,[string]$Destination,[switch]$NoticesOnly) {
    if (!$NoticesOnly) {
        foreach($name in @('manifest.json','styles')){
            $path=Join-Path $Source $name
            if(Test-Path -LiteralPath $path){
                $null=Assert-ReleasePath $path -Within $repository
                if(Test-Path -LiteralPath $path -PathType Container){$null=Get-ReleaseFiles $path}
                Copy-Item -LiteralPath $path -Destination $Destination -Recurse
            }
        }
        # Encoded artwork compiled into a widget assembly is not a loose package
        # asset. Copy only declared icon resources, matching the package contract.
        $manifest=Get-Content -LiteralPath (Join-Path $Source 'manifest.json') -Raw | ConvertFrom-Json
        if($manifest.PSObject.Properties.Name -contains 'iconAssets'){
            foreach($icon in $manifest.iconAssets.PSObject.Properties){
                $from=Assert-ReleasePath (Join-Path $Source $icon.Value.path) -Within $Source
                $to=Assert-ReleasePath (Join-Path $Destination $icon.Value.path) -Within $Destination
                New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
                Copy-Item -LiteralPath $from -Destination $to
            }
        }
    }
    # Redistribution notices accompany the declared artwork even though they
    # are not renderable icon assets and therefore have no manifest icon ID.
    $assets=Join-Path $Source 'assets'
    if(Test-Path -LiteralPath $assets){
        foreach($relative in Get-ReleaseFiles $assets){
            if($relative -notmatch '(?i)(^|/)[^/]*(license|notice)[^/]*\.txt$'){continue}
            $from=Assert-ReleasePath (Join-Path $assets $relative) -Within $Source
            $to=Assert-ReleasePath (Join-Path $Destination "assets/$relative") -Within $Destination
            New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
            Copy-Item -LiteralPath $from -Destination $to
        }
    }
}
$sources=@{}
foreach($manifest in Get-ChildItem -LiteralPath (Join-Path $repository 'src/FirstPartyWidgets') -Filter manifest.json -Recurse -File){
    if($manifest.FullName -match '[\\/](bin|obj)[\\/]'){continue}
    $definition=Get-Content -LiteralPath $manifest.FullName -Raw | ConvertFrom-Json
    $sources[$definition.id]=$manifest.DirectoryName
}
$sources['widgetrail.samples.embedded-media']=Join-Path $repository 'samples/EmbeddedMediaWidget'
$nativeIds = @(Get-Content (Join-Path $repository 'eng/native-workers.json') -Raw | ConvertFrom-Json)
if ($SigningInputs) {
    $SigningInputs = Assert-ReleasePath $SigningInputs
    $proof = Assert-ReleasePath (Join-Path (Split-Path $SigningInputs) 'provenance.json')
    $previous = Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json
    if ($previous.dirty -or $previous.sourceCommit -cne $sourceCommit -or $previous.version -cne $version) {
        throw 'Native signing inputs must come from the same clean release commit.'
    }
}
function Package([string]$Source,[string]$Root,[string]$Relative,[string]$Name){
    $manifest=Get-Content -LiteralPath (Join-Path $Source 'manifest.json') -Raw | ConvertFrom-Json
    $application=$manifest.entrypoint.runtime -eq 'full-trust-application-v1'
    $entry=if($application){$manifest.entrypoint.executable}else{$manifest.entrypoint.assembly}
    $assembly=[IO.Path]::GetFileNameWithoutExtension($entry)
    $project=if($application){Join-Path $Source "Application/$assembly.csproj"}else{Join-Path $Source "$assembly.csproj"}
    $published=Join-Path $output "published/$Name";$package=Assert-ReleasePath (Join-Path $Root $Relative) -Within $Root
    if ($manifest.id -cin $nativeIds) {
        if ($SigningInputs -and $Name -ne 'marketplace') {
            # A second link can produce different PE bytes. Reuse the exact
            # signing tree. Seal below still verifies the signature over it.
            $prepared = Assert-ReleasePath (Join-Path $SigningInputs $manifest.id) -Within $SigningInputs
            Copy-ReleaseTree $prepared $package $Root -SealedPackage
        } else {
            if ($env:WidgetRailReleaseKey -and !$PrepareSigning -and $Name -ne 'marketplace') {
                throw 'The original native signing inputs are required.'
            }
            $compiler = Join-Path $output 'native-compiler'
            if (!(Test-Path (Join-Path $compiler 'wrail.exe'))) {
                Publish 'tools/WrailCli/WrailCli.csproj' $compiler 'native-compiler'
            }
            & (Join-Path $compiler 'wrail.exe') publish-native $project --output $package *> (Join-Path $logs "$Name-native.txt")
            if ($LASTEXITCODE) { throw "Native publication failed: $Name. See $logs/$Name-native.txt" }
            # Include attribution files governed by the normal release filter.
            Copy-Assets $Source $package -NoticesOnly
        }
        $built = Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw | ConvertFrom-Json
        if ($built.id -cne $manifest.id -or $built.version -cne $manifest.version -or
            $built.entrypoint.runtime -cne 'native-worker-v1') { throw "Wrong native signing input for $Name." }
        if (!$PrepareSigning) { Seal $Root $package $Name }
        return $built
    }
    Publish ([IO.Path]::GetRelativePath($repository,$project)) $published $Name
    New-Item -ItemType Directory -Path (Join-Path $package 'payload') -Force | Out-Null
    Copy-Publication $published (Join-Path $package 'payload') -Widget:(!$application) -SkipAssets
    Copy-Assets $Source $package
    if (!$PrepareSigning) { Seal $Root $package $Name }
    return $manifest
}
if ($PrepareSigning) {
    if (!$env:WidgetRailReleaseKey -or $dirty) {throw 'Staging requires the signed release entry point and a clean checkout.'}
    # Use the exact publication and content filters used by the real sealer.
    $stage=Join-Path $output 'signing-inputs'
    foreach ($widget in $catalog.bundledWidgets) {
        if ($widget.id -eq 'marketplace') {continue}
        $null=Package $sources[$widget.packageId] $stage $widget.packageId $widget.id
    }
    foreach ($widget in $content.supplementalWidgets) {
        $source=Join-Path $repository $widget.project
        $id=(Get-Content (Join-Path $source 'manifest.json') -Raw | ConvertFrom-Json).id
        $null=Package $source $stage $id $widget.id
    }
    return $stage
}
$platform=Join-Path $output 'native/platform';$preview=Join-Path $output 'native/preview'
$webCapture=Join-Path $output 'native/web-capture'
& (Join-Path $PSScriptRoot 'Build-OverlayPlatform.ps1') -Configuration Release -OutputDirectory $platform *> (Join-Path $logs 'native-platform.txt')
if($LASTEXITCODE -ne 0){throw 'Native platform build failed.'}
& (Join-Path $PSScriptRoot 'Build-WinUiWindowPreview.ps1') -Configuration Release -OutputDirectory $preview *> (Join-Path $logs 'native-preview.txt')
if($LASTEXITCODE -ne 0){throw 'Native preview build failed.'}
& (Join-Path $PSScriptRoot 'Build-WebCapture.ps1') -OutputDirectory $webCapture -NoRestore *> (Join-Path $logs 'native-web-capture.txt')
$frontend=Join-Path $output 'frontend-published'
# Release owns trimming/ReadyToRun in the frontend project. A global override
# propagates trim analysis into unrelated service-library project references.
$frontendProperties=@('-p:Platform=x64','-p:EnableWidgetValidation=false',
    '-p:WindowsPackageType=None','-p:WindowsAppSDKSelfContained=true','-p:EnableMsixTooling=true',
    '-p:GenerateAppxPackageOnBuild=false','-p:EnableWinAppRunSupport=false',
    "-p:OverlayPlatformInteropPath=$platform/OverlayPlatformInterop.dll","-p:WindowPreviewNativePath=$preview/WinUiWindowPreviewNative.dll","-p:WebCaptureNativeDirectory=$webCapture")
$analyzers=Join-Path $env:USERPROFILE '.codex/skills/winui-dev-workflow/analyzer/Microsoft.WindowsAppSDK.Analyzers.targets'
if(Test-Path -LiteralPath $analyzers){$frontendProperties+="-p:CustomAfterMicrosoftCommonTargets=$analyzers"}
Publish 'src/OverlayFrontend.WinUI/OverlayFrontend.WinUI.csproj' $frontend 'frontend' $frontendProperties -SelfContained
foreach($binary in @('OverlayFrontend.WinUI.exe','OverlayFrontend.WinUI.dll')){
    $metadata=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $frontend $binary))
    if($metadata.FileVersion -cne $fileVersion -or !$metadata.ProductVersion.StartsWith($version,[StringComparison]::Ordinal)){throw "Frontend canonical version mismatch: $binary"}
}
foreach($native in @(@('OverlayPlatformInterop.dll',$platform),@('WidgetRail.ControllerRecovery.exe',$platform),@('WinUiWindowPreviewNative.dll',$preview),@('WebRtcCaptureWorker.exe',$webCapture),@('CaptureWorkerHost.dll',$webCapture),@('WebRtcCapturePrototype.dll',$webCapture))){
    if((Get-FileHash -LiteralPath (Join-Path $frontend $native[0])).Hash -cne (Get-FileHash -LiteralPath (Join-Path $native[1] $native[0])).Hash){throw "Published native boundary differs: $($native[0])"}
}
$frontendRuntime=Get-Content -LiteralPath (Join-Path $frontend 'OverlayFrontend.WinUI.runtimeconfig.json') -Raw | ConvertFrom-Json
if(!($frontendRuntime.runtimeOptions.includedFrameworks | Where-Object {$_.name -ceq 'Microsoft.NETCore.App' -and $_.version -like '10.*'}) -or
   !(Test-Path -LiteralPath (Join-Path $frontend 'coreclr.dll'))){throw 'Frontend must include its self-contained .NET 10 runtime.'}
foreach($runtimeFile in @('Microsoft.ui.xaml.dll','Microsoft.WindowsAppRuntime.dll','OverlayFrontend.WinUI.pri')){
    if(!(Test-Path -LiteralPath (Join-Path $frontend $runtimeFile) -PathType Leaf)){throw "Frontend must include its self-contained Windows App SDK runtime: $runtimeFile"}
}
foreach($entry in @(@('WidgetBridge','Bridge'),@('WidgetWorkerHost','WidgetWorkerHost'))){
    Publish "src/$($entry[0])/$($entry[0]).csproj" (Join-Path $build "runtime/$($entry[1])") $entry[1]
}
$performance=Join-Path $build 'runtime/Performance'
Publish 'src/PerformanceCollector/PerformanceCollector.csproj' $performance 'performance-collector' -SelfContained
$collectorFiles=@(Get-ReleaseFiles $performance | Where-Object { $_ -notlike '*.pdb' })
if ($collectorFiles.Count -ne 1 -or $collectorFiles[0] -cne 'PerformanceCollector.exe') {
    throw 'FPS collector publication must produce a standalone Native AOT executable.'
}
$presentMon=& (Join-Path $PSScriptRoot 'Get-PresentMon.ps1') -Destination (Join-Path $repository 'artifacts/tools/presentmon-2.6.0/PresentMon.exe')
Copy-Item -LiteralPath $presentMon -Destination (Join-Path $performance 'PresentMon.exe')
Copy-Item -LiteralPath (Join-Path $repository 'third_party/PresentMon/LICENSE.txt') -Destination (Join-Path $performance 'PresentMon-LICENSE.txt')
Publish 'tools/BundledWidgetPackageSeal/BundledWidgetPackageSeal.csproj' (Join-Path $output 'seal') 'seal'
Publish 'tools/ReleaseVerifier/ReleaseVerifier.csproj' (Join-Path $output 'verify') 'verify'
if ($env:WidgetRailReleaseKey) {
    & (Join-Path $output 'verify/ReleaseVerifier.exe') --publisher-policy $env:WidgetRailReleaseKey `
        $frontend "$build/runtime/Bridge" "$build/runtime/WidgetWorkerHost" "$output/seal" *> "$logs/publisher-policy.txt"
    if ($LASTEXITCODE) { throw "Published host or tool has the wrong widget publisher policy. See $logs/publisher-policy.txt" }
}
& (Join-Path $output 'verify/ReleaseVerifier.exe') --frontend $frontend *> (Join-Path $logs 'frontend-cleanup-verification.txt')
if($LASTEXITCODE -ne 0){throw "Published frontend cleanup verification failed. See $logs/frontend-cleanup-verification.txt"}
$seal=Join-Path $output 'seal/BundledWidgetPackageSeal.exe'
function Seal([string]$Root,[string]$Package,[string]$Name){
    $signature = @()
    if ($env:WidgetRailReleaseKey -and $Name -notin @('settings','marketplace')) {
        $id = (Get-Content -LiteralPath (Join-Path $Package 'manifest.json') -Raw | ConvertFrom-Json).id
        if (!$env:WidgetRailSignedPackages) { throw 'Supply the offline signed archives in WidgetRailSignedPackages.' }
        $signature = @(Assert-ReleasePath (Join-Path $env:WidgetRailSignedPackages "$id.wrwidget") -Within $env:WidgetRailSignedPackages)
    }
    & $seal $Root $Package @signature *> (Join-Path $logs "$Name-seal.txt")
    if($LASTEXITCODE -ne 0){throw "Package sealing failed: $Name"}
}
$settings=Join-Path $build 'runtime/Settings'
Publish 'src/FirstPartyWidgets/SettingsWidget.Worker/SettingsWidget.Worker.csproj' (Join-Path $output 'settings-published') 'settings'
Copy-Publication (Join-Path $output 'settings-published') $settings -SkipAssets
Copy-Assets (Join-Path $repository 'src/FirstPartyWidgets/SettingsWidget') $settings
New-Item -ItemType Directory -Path (Join-Path $settings 'payload') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $settings 'SettingsWidget.dll') -Destination (Join-Path $settings 'payload/SettingsWidget.dll')
Seal $build $settings 'settings'
foreach($relative in @('Bridge/WidgetBridge.dll','WidgetWorkerHost/WidgetWorkerHost.dll','Settings/SettingsWidget.Worker.dll')){
    $metadata=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $build "runtime/$relative"))
    if($metadata.FileVersion -cne $fileVersion -or !$metadata.ProductVersion.StartsWith($version,[StringComparison]::Ordinal)){throw "Managed service canonical version mismatch: $relative"}
}
foreach($widget in $catalog.bundledWidgets){
    if(!$sources.ContainsKey($widget.packageId)){throw "No source for bundled widget $($widget.id)"}
    $null=Package $sources[$widget.packageId] $build $widget.packageRoot $widget.id
}
Write-ReleaseJson (Join-Path $build 'widget-catalog.json') $catalog
& (Join-Path $PSScriptRoot 'Test-WinUiCandidateCatalog.ps1') -InstallationRoot $build *> (Join-Path $logs 'catalog-discovery-verification.txt')
$extras=@(foreach($widget in $content.supplementalWidgets){
    $manifest=Package (Join-Path $repository $widget.project) $supplemental "runtime/$($widget.runtime)" $widget.id
    [ordered]@{id=$widget.id;packageId=$manifest.id;instanceId="$($widget.id).default";packageRoot="runtime/$($widget.runtime)";icon=$manifest.presentation.icon;quickActions=@()}
})
Write-ReleaseJson (Join-Path $supplemental 'supplemental-widgets.json') $extras
Publish 'tools/WrailCli/WrailCli.csproj' (Join-Path $supplemental 'tools/wrail') 'cli'
& (Join-Path $PSScriptRoot 'Get-ReleaseRuntimes.ps1') -Destination $supplemental *> (Join-Path $logs 'runtimes.txt')
if($LASTEXITCODE -ne 0){throw 'Runtime preparation failed.'}
$nuget=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget/packages'}
$sdkProject=[xml](Get-Content -LiteralPath (Join-Path $repository 'src/OverlayFrontend.WinUI/OverlayFrontend.WinUI.csproj') -Raw)
$sdkVersion=[string]$sdkProject.SelectSingleNode('//PackageReference[@Include="Microsoft.WindowsAppSDK"]').Version
$licenses=Join-Path $supplemental 'licenses';New-Item -ItemType Directory -Path $licenses -Force | Out-Null
$runtimeLock=Get-Content -LiteralPath (Join-Path $repository 'eng/runtime-dependencies.json') -Raw | ConvertFrom-Json
foreach($name in @('LICENSE.txt','NOTICE.txt')){Copy-Item -LiteralPath (Join-Path $nuget "microsoft.gameinput/$($runtimeLock.gameInput.version)/$name") -Destination (Join-Path $licenses "Microsoft.GameInput-$name")}
foreach($name in @('license.txt','NOTICE.txt')){Copy-Item -LiteralPath (Join-Path $nuget "microsoft.windowsappsdk/$sdkVersion/$name") -Destination (Join-Path $licenses "Microsoft.WindowsAppSDK-$name")}
Copy-Publication $frontend (Join-Path $build 'frontend')
$publication=[ordered]@{schemaVersion=1;buildRoot=$build;supplementalRoot=$supplemental;frontendDirectory=$frontend;sourceCommit=$sourceCommit;dirty=$dirty;version=$version;fileVersion=$fileVersion;verifier=(Join-Path $output 'verify/ReleaseVerifier.exe');packaging='winui-unpackaged';registered=$false;launched=$false}
Write-ReleaseJson (Join-Path $output 'publication.json') $publication
return [pscustomobject]$publication
}
Export-ModuleMember -Function New-WinUiPublishedPayload
