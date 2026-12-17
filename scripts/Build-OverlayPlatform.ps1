<#
.SYNOPSIS
Builds only the native Windows platform boundary used by the WinUI frontend.
.DESCRIPTION
Does not build Taffy, OverlayHost, managed workers, or packages, and never loads
or initializes the resulting DLL unless a focused test switch is supplied.
Process-lifecycle tests load only the ownership exports; they never initialize
controller hardware. Restore uses the existing native dependency
manifest. GameInput's static loader uses the separately installed runtime; its
redistributable is copied but never installed by this script.
TestPolicy runs synthetic controller policies, injected driver adapters and the
production DLL's pre-initialization ABI. Actual hardware reads are opt-in through
TestHardwareInput and are never included in TestPolicy. BuildControllerOutputProbe
only builds the manual Xbox comparison executable for a VIIPER validation directory.
Run that test separately with approval and no attached controller.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateSet('x64')]
    [string]$Architecture = 'x64',
    [string]$OutputDirectory,
    [switch]$NoRestore,
    [switch]$TestPolicy,
    [switch]$ViiperValidation,
    [switch]$BuildControllerOutputProbe,
    [switch]$TestHardwareInput,
    [switch]$TestForeground,
    [switch]$TestProcessLifecycle
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($BuildControllerOutputProbe -and !$ViiperValidation) {
    throw 'The manual output comparison needs a VIIPER validation build.'
}
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$platformDirectory = Join-Path $repositoryRoot 'src\OverlayPlatformInterop'
$platformTestDirectory = Join-Path $repositoryRoot 'tests\OverlayPlatformInterop.Tests'
$viGEmDirectory = Join-Path $repositoryRoot 'third_party\ViGEmClient'
$dependencyProject = Join-Path $platformDirectory 'NativeDependencies.csproj'
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = if ($ViiperValidation) {
        Join-Path $repositoryRoot "artifacts\viiper-validation\platform\$Configuration"
    } else {
        Join-Path $repositoryRoot "artifacts\winui-platform\$Configuration"
    }
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$objectDirectory = Join-Path $OutputDirectory 'obj'
$logDirectory = Join-Path $OutputDirectory 'logs'
New-Item -ItemType Directory -Force -Path $OutputDirectory, $objectDirectory, $logDirectory | Out-Null

[xml]$dependencies = Get-Content -LiteralPath $dependencyProject -Raw
$gameInputReference = @($dependencies.Project.ItemGroup.PackageReference | Where-Object Include -EQ 'Microsoft.GameInput')
if ($gameInputReference.Count -ne 1) { throw 'Expected exactly one Microsoft.GameInput dependency in NativeDependencies.csproj.' }
$gameInputVersion = [string]$gameInputReference[0].Version
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$gameInputDirectory = Join-Path $nugetRoot "microsoft.gameinput\$gameInputVersion"
$webViewReference = @($dependencies.Project.ItemGroup.PackageReference | Where-Object Include -EQ 'Microsoft.Web.WebView2')
if ($webViewReference.Count -ne 1) { throw 'Expected one WebView2 native header dependency.' }
$webViewDirectory = Join-Path $nugetRoot ("microsoft.web.webview2\" + [string]$webViewReference[0].Version)
if (-not $NoRestore) {
    $restoreLog = Join-Path $logDirectory ("restore-" + [guid]::NewGuid().ToString('N') + '.binlog')
    & dotnet restore $dependencyProject --nologo "-bl:$restoreLog"
    if ($LASTEXITCODE -ne 0) { throw "Native dependency restore failed with exit code $LASTEXITCODE. See $restoreLog." }
}
foreach ($relative in @('native\include\GameInput.h', "native\lib\$Architecture\GameInput.lib", 'redist\GameInputRedist.msi')) {
    if (-not (Test-Path -LiteralPath (Join-Path $gameInputDirectory $relative))) {
        throw "Missing Microsoft.GameInput $gameInputVersion asset: $relative. Restore dependencies before using -NoRestore."
    }
}

$vsWhere = @(
    (Join-Path ${env:ProgramFiles} 'Microsoft Visual Studio\Installer\vswhere.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $vsWhere) { throw 'Visual Studio Installer vswhere.exe was not found.' }
$vsRoot = & $vsWhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsRoot) { throw 'Visual Studio Desktop development with C++ tools were not found.' }
$vcTools = Get-ChildItem -LiteralPath (Join-Path $vsRoot 'VC\Tools\MSVC') -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $vcTools) { throw 'No MSVC toolset was found.' }
$compilerDirectory = Join-Path $vcTools.FullName "bin\Host$Architecture\$Architecture"
$compiler = Join-Path $compilerDirectory 'cl.exe'
$dumpbin = Join-Path $compilerDirectory 'dumpbin.exe'
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdk = Get-ChildItem -LiteralPath (Join-Path $sdkRoot 'Include') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'um\Windows.h') } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdk) { throw 'Windows SDK headers were not found.' }
$sdkBin = Join-Path $sdkRoot "bin\$($sdk.Name)\$Architecture"
foreach ($tool in @($compiler, $dumpbin, (Join-Path $sdkBin 'mt.exe'))) {
    if (-not (Test-Path -LiteralPath $tool)) { throw "Required native build tool is missing: $tool" }
}

$includeArguments = @(
    "/I$gameInputDirectory\native\include", "/I$viGEmDirectory\include",
    "/I$($vcTools.FullName)\include",
    "/I$sdkRoot\Include\$($sdk.Name)\ucrt", "/I$sdkRoot\Include\$($sdk.Name)\shared",
    "/I$sdkRoot\Include\$($sdk.Name)\um", "/I$sdkRoot\Include\$($sdk.Name)\winrt",
    "/I$sdkRoot\Include\$($sdk.Name)\cppwinrt"
)
$libraryArguments = @(
    "/LIBPATH:$gameInputDirectory\native\lib\$Architecture",
    "/LIBPATH:$($vcTools.FullName)\lib\$Architecture",
    "/LIBPATH:$sdkRoot\Lib\$($sdk.Name)\ucrt\$Architecture",
    "/LIBPATH:$sdkRoot\Lib\$($sdk.Name)\um\$Architecture"
)
# Canonical production native boundary; no original-renderer source is consumed.
$sources = @(
    'OverlayPlatformInterop.cpp', 'ControllerIsolationCore.cpp', 'ControllerIsolationReader.cpp',
    'ControllerIsolationRoutingSession.cpp', 'GameInputSelectedControllerReader.cpp',
    'DualSenseHidReader.cpp', 'ControllerIsolationHostSession.cpp', 'LocalControllerPolicy.cpp', 'ControllerWatchdog.cpp',
    'HidHideConfigurationAdapter.cpp', 'ViGEmOutputAdapter.cpp', 'OverlayPlatformPolicy.cpp',
    'OverlayPlatformPlacement.cpp', 'OverlayPlatformTargeting.cpp', 'OverlayProcessInterop.cpp',
    'GuideInputCompatibility.cpp', 'OverlayProcessOwner.cpp', 'ControllerOpenShortcut.cpp', 'NativeBrowserDialogAutomation.cpp', 'ControllerCursorWindow.cpp'
) | ForEach-Object { Join-Path $platformDirectory $_ }
$sources += (Join-Path $viGEmDirectory 'src\ViGEmClient.cpp')
$sources += (Join-Path $platformDirectory 'BrowserNotifications.cpp')
$includeArguments += @("/I$webViewDirectory\build\native\include", "/I$webViewDirectory\build\native\include-winrt")
$optimization = if ($Configuration -eq 'Release') { @('/O2', '/DNDEBUG') } else { @('/Od', '/Zi') }
# Explicit static CRT matches the legacy build's cl default and avoids adding a
# redistributable DLL dependency solely for the WinUI platform boundary.
$arguments = @('/nologo', '/MP2', '/FS', '/MT', '/std:c++20', '/utf-8', '/EHsc', '/W4', '/permissive-',
    '/DUSING_GAMEINPUT', '/DUNICODE', '/D_UNICODE', '/DWIN32_LEAN_AND_MEAN', '/DNOMINMAX',
    '/DWRAIL_OVERLAY_PLATFORM_EXPORTS', '/DWRAIL_VIGEM_NATIVE_BACKEND', '/DWRAIL_GAMEINPUT_ISOLATION_READER',
    '/LD', "/Fd:$objectDirectory\platform-compile.pdb") + $optimization + $includeArguments + $sources + @(
    "/Fo:$objectDirectory\", "/Fe:$OutputDirectory\OverlayPlatformInterop.dll", '/link',
    "/IMPLIB:$OutputDirectory\OverlayPlatformInterop.lib", "/PDB:$OutputDirectory\OverlayPlatformInterop.pdb",
    '/SUBSYSTEM:WINDOWS'
) + $libraryArguments + @('gameinput.lib', 'user32.lib', 'gdi32.lib', 'hid.lib', 'xinput9_1_0.lib', 'bcrypt.lib',
    'advapi32.lib', 'shell32.lib', 'setupapi.lib', 'cfgmgr32.lib', 'ole32.lib', 'oleaut32.lib',
    'ntdll.lib', 'userenv.lib', 'ws2_32.lib')
function Write-ViiperImageHash([string]$Image, [string]$Directory) {
    $bytes = [Convert]::FromHexString((Get-FileHash -LiteralPath $Image -Algorithm SHA256).Hash)
    Set-Content -LiteralPath (Join-Path $Directory 'ViiperValidationHash.h') -Value (
        'constexpr std::array<unsigned char,32> ViiperValidationHash{' + ($bytes -join ',') + '};') -Encoding ascii
}
if ($ViiperValidation) {
    $helper = Join-Path $repositoryRoot 'artifacts/viiper-validation/WidgetRail.Viiper.exe'
    if (-not (Test-Path -LiteralPath $helper)) { throw "Run scripts/viiper/Build-Helper.ps1 first." }
    Copy-Item -LiteralPath $helper -Destination $OutputDirectory -Force
    Write-ViiperImageHash -Image $helper -Directory $objectDirectory
    $arguments = @('/DWRAIL_VIIPER_VALIDATION', "/I$objectDirectory", (Join-Path $platformDirectory 'ViiperOutput.cpp')) + $arguments
}
$originalPath = $env:PATH
function Invoke-PlatformContractTest {
    param([string]$Name, [string[]]$Sources = @(), [string[]]$Definitions = @(),
        [string[]]$Libraries = @(), [string[]]$TestArguments = @(), [string]$TestDirectory = $OutputDirectory)
    $testObjects = Join-Path $objectDirectory $Name
    New-Item -ItemType Directory -Path $testObjects -Force | Out-Null
    $testSources = @((Join-Path $platformTestDirectory ($Name + '.cpp'))) +
        @($Sources | ForEach-Object { Join-Path $platformDirectory $_ })
    $testCompilerArguments = @('/nologo','/MT','/std:c++20','/utf-8','/EHsc','/W4','/permissive-',
        '/DUSING_GAMEINPUT','/DUNICODE','/D_UNICODE','/DWIN32_LEAN_AND_MEAN','/DNOMINMAX') +
        $Definitions + $includeArguments + @("/I$platformDirectory") + $testSources + @(
            "/Fo:$testObjects\", "/Fe:$TestDirectory\$Name.exe", '/link', '/SUBSYSTEM:CONSOLE') +
        $libraryArguments + $Libraries
    & $compiler @testCompilerArguments *> (Join-Path $logDirectory "$Name-build.txt")
    if ($LASTEXITCODE -ne 0) { throw "$Name compile failed; see $logDirectory/$Name-build.txt" }
    Invoke-PlatformTestProcess $Name $TestDirectory $TestArguments
}
function Invoke-PlatformTestProcess {
    param([string]$Name, [string]$TestDirectory, [string[]]$TestArguments, [string]$LogName = $Name)
    $stdout = Join-Path $logDirectory "$LogName-tests.txt"
    $stderr = Join-Path $logDirectory "$LogName-errors.txt"
    $start = @{ FilePath=(Join-Path $TestDirectory "$Name.exe"); WindowStyle='Hidden'; PassThru=$true;
        RedirectStandardOutput=$stdout; RedirectStandardError=$stderr }
    if ($TestArguments.Count) { $start.ArgumentList = $TestArguments }
    $process = Start-Process @start
    if (!$process.WaitForExit(30000)) { $process.Kill(); throw "$LogName exceeded its 30 second fixture bound." }
    Get-Content -LiteralPath $stdout,$stderr
    if ($process.ExitCode -ne 0) { throw "$LogName failed with exit code $($process.ExitCode)." }
}
try {
    $env:PATH = "$sdkBin;$compilerDirectory;$originalPath"
    & $compiler @arguments
    if ($LASTEXITCODE -ne 0) { throw "OverlayPlatformInterop build failed with exit code $LASTEXITCODE." }
    # Link the recovery helper to the exact journal parser and policy code in this build.
    $recoveryObjects = @('ControllerWatchdog','LocalControllerPolicy','ControllerIsolationCore','HidHideConfigurationAdapter') |
        ForEach-Object { Join-Path $objectDirectory "$_.obj" }
    $recoveryArguments = @('/nologo','/MT','/std:c++20','/utf-8','/EHsc','/W4','/permissive-',
        '/DUNICODE','/D_UNICODE','/DWIN32_LEAN_AND_MEAN','/DNOMINMAX') +
        $optimization + $includeArguments + @((Join-Path $platformDirectory 'ControllerWatchdogMain.cpp'),
            "/Fo:$objectDirectory\ControllerWatchdogMain.obj", "/Fe:$OutputDirectory\WidgetRail.ControllerRecovery.exe") +
        $recoveryObjects + @('/link','/SUBSYSTEM:CONSOLE') + $libraryArguments + @('shell32.lib','ole32.lib','advapi32.lib')
    & $compiler @recoveryArguments
    if ($LASTEXITCODE) { throw "Controller recovery helper build failed ($LASTEXITCODE)." }
    $exports = & $dumpbin /nologo /exports (Join-Path $OutputDirectory 'OverlayPlatformInterop.dll')
    if ($LASTEXITCODE -ne 0) { throw 'Export inspection failed.' }
    $exports | Set-Content -LiteralPath (Join-Path $logDirectory 'exports.txt') -Encoding utf8
    $imports = & $dumpbin /nologo /dependents (Join-Path $OutputDirectory 'OverlayPlatformInterop.dll')
    if ($LASTEXITCODE -ne 0) { throw 'Dependency inspection failed.' }
    $imports | Set-Content -LiteralPath (Join-Path $logDirectory 'dependencies.txt') -Encoding utf8
    if ($BuildControllerOutputProbe) {
        # Link the exact two adapters compiled into this validation platform.
        # No execution here or in contract tests. This requires real drivers.
        $probeObjects = @('ViGEmOutputAdapter','ViGEmClient','ViiperOutput','ControllerIsolationReader',
            'ControllerIsolationCore','GameInputSelectedControllerReader','DualSenseHidReader') |
            ForEach-Object { Join-Path $objectDirectory "$_.obj" }
        $probeArguments = @('/nologo','/MT','/std:c++20','/utf-8','/EHsc','/W4','/permissive-',
            '/DUNICODE','/D_UNICODE','/DWIN32_LEAN_AND_MEAN','/DNOMINMAX',
            '/DWRAIL_VIGEM_NATIVE_BACKEND','/DWRAIL_GAMEINPUT_ISOLATION_READER') +
            $optimization + $includeArguments + @("/I$platformDirectory",
                (Join-Path $platformTestDirectory 'ControllerOutputRoundTrip.cpp'),
                "/Fo:$objectDirectory\ControllerOutputRoundTrip.obj",
                "/Fe:$OutputDirectory\ControllerOutputRoundTrip.exe") + $probeObjects +
            @('/link','/SUBSYSTEM:CONSOLE') + $libraryArguments + @('xinput.lib','gameinput.lib','windowsapp.lib',
                'cfgmgr32.lib','user32.lib','setupapi.lib','bcrypt.lib','advapi32.lib','ole32.lib','hid.lib')
        & $compiler @probeArguments
        if ($LASTEXITCODE) { throw "Controller output probe build failed with exit code $LASTEXITCODE." }
    }
    if ($TestPolicy) {
        if ($ViiperValidation) {
            # Keep the peer and hash separate from the live helper. This test
            # must never connect to a driver or enumerate real devices.
            $peer = Join-Path $repositoryRoot 'artifacts/viiper-validation/WidgetRail.ViiperFixture.exe'
            $testDir = Join-Path $objectDirectory 'ViiperTransportTests'
            New-Item -ItemType Directory -Path $testDir -Force | Out-Null
            Copy-Item -LiteralPath $peer -Destination (Join-Path $testDir 'WidgetRail.Viiper.exe') -Force
            Write-ViiperImageHash -Image $peer -Directory $testDir
            Invoke-PlatformContractTest 'ViiperTransportTests' @('ViiperOutput.cpp','ControllerIsolationReader.cpp') -TestDirectory $testDir -Definitions @('/DWRAIL_GAMEINPUT_ISOLATION_READER', '/DWRAIL_VIIPER_STUB_DEVNODE', "/I$testDir") -Libraries @('bcrypt.lib','cfgmgr32.lib')
        }
        Invoke-PlatformContractTest 'ControllerInputOwnershipTests'
        Invoke-PlatformContractTest 'ControllerOpenShortcutTests' @('ControllerOpenShortcut.cpp') -Libraries @('gameinput.lib','xinput9_1_0.lib')
        Invoke-PlatformContractTest 'GuideInputCompatibilityTests' @('GuideInputCompatibility.cpp') -Libraries @('user32.lib')
        Invoke-PlatformContractTest 'OverlayProcessOwnerTests' @('OverlayProcessOwner.cpp') -Definitions @('/DWRAIL_OVERLAY_PROCESS_OWNER_TESTING') -Libraries @('user32.lib','advapi32.lib')
        Invoke-PlatformContractTest 'DualSenseReportTests'
        Invoke-PlatformContractTest 'ControllerIsolationCoreTests' @('ControllerIsolationCore.cpp')
        Invoke-PlatformContractTest 'ControllerIsolationReaderTests' @('ControllerIsolationReader.cpp') -Definitions @('/DWRAIL_CONTROLLER_ISOLATION_READER_TESTING')
        Invoke-PlatformContractTest 'ControllerIsolationRoutingSessionTests' @('ControllerIsolationRoutingSession.cpp','ControllerIsolationReader.cpp','ControllerIsolationCore.cpp') -Definitions @('/DWRAIL_CONTROLLER_ISOLATION_READER_TESTING')
        Invoke-PlatformContractTest 'ViGEmOutputAdapterTests' @('ViGEmOutputAdapter.cpp','ControllerIsolationReader.cpp')
        Invoke-PlatformContractTest 'X360FeedbackReaderTests'
        Invoke-PlatformContractTest 'HidHideConfigurationAdapterTests' @('HidHideConfigurationAdapter.cpp')
        Invoke-PlatformContractTest 'ControllerWatchdogTests' @('ControllerWatchdog.cpp','LocalControllerPolicy.cpp','ControllerIsolationCore.cpp','HidHideConfigurationAdapter.cpp') -Definitions @('/DWRAIL_LOCAL_CONTROLLER_TESTING','/DWRAIL_WATCHDOG_TESTING') -Libraries @('shell32.lib','ole32.lib','advapi32.lib')
        # Keep each batch within the same 30-second bound on coarse Windows timers.
        Invoke-PlatformContractTest 'LocalControllerOwnerTests' @('ControllerIsolationHostSession.cpp','ControllerWatchdog.cpp','LocalControllerPolicy.cpp','ControllerIsolationCore.cpp','ControllerIsolationReader.cpp','ControllerIsolationRoutingSession.cpp','ViGEmOutputAdapter.cpp','HidHideConfigurationAdapter.cpp') -Definitions @('/DWRAIL_LOCAL_CONTROLLER_TESTING','/DWRAIL_GAMEINPUT_ISOLATION_READER','/DWRAIL_CONTROLLER_ISOLATION_READER_TESTING') -Libraries @('shell32.lib','ole32.lib','advapi32.lib') -TestArguments @('--lifecycle')
        Invoke-PlatformTestProcess 'LocalControllerOwnerTests' $OutputDirectory @('--mapping') 'LocalControllerMappingTests'
        Invoke-PlatformContractTest 'OverlayPlatformInteropTests' @('OverlayPlatformPolicy.cpp') -Definitions @('/DWRAIL_OVERLAY_PLATFORM_IMPORTS') -Libraries @((Join-Path $OutputDirectory 'OverlayPlatformInterop.lib'),'user32.lib')
    }
    if ($TestHardwareInput) {
        Invoke-PlatformContractTest 'GameInputQueryRuntimeTests' -Libraries @('gameinput.lib')
        Invoke-PlatformContractTest 'OverlayPlatformInteropTests' @('OverlayPlatformPolicy.cpp') -Definitions @('/DWRAIL_OVERLAY_PLATFORM_IMPORTS') -Libraries @((Join-Path $OutputDirectory 'OverlayPlatformInterop.lib'),'user32.lib') -TestArguments @('--hardware')
    }
    if ($TestProcessLifecycle) {
        $testArguments = @('/nologo', '/MT', '/std:c++20', '/utf-8', '/EHsc', '/W4', '/permissive-',
            '/DUNICODE', '/D_UNICODE', '/DWIN32_LEAN_AND_MEAN', '/DNOMINMAX') + $includeArguments + @(
            (Join-Path $repositoryRoot 'tests\OverlayPlatformInterop.Tests\ProcessLifecycleTests.cpp'),
            (Join-Path $platformDirectory 'OverlayProcessOwner.cpp'),
            "/Fo:$objectDirectory\", "/Fe:$OutputDirectory\ProcessLifecycleTests.exe", '/link', "/LIBPATH:$OutputDirectory"
        ) + $libraryArguments + @('OverlayPlatformInterop.lib', 'user32.lib', 'advapi32.lib')
        & $compiler @testArguments
        if ($LASTEXITCODE -ne 0) { throw "Process lifecycle test build failed with exit code $LASTEXITCODE." }
        $testOutput = Join-Path $logDirectory "process-lifecycle-$([Guid]::NewGuid()).out.log"
        $testErrors = Join-Path $logDirectory "process-lifecycle-$([Guid]::NewGuid()).err.log"
        $test = Start-Process -FilePath (Join-Path $OutputDirectory 'ProcessLifecycleTests.exe') -WindowStyle Hidden -PassThru -RedirectStandardOutput $testOutput -RedirectStandardError $testErrors
        if (!$test.WaitForExit(20000)) { $test.Kill(); throw 'Process lifecycle test exceeded 20 seconds.' }
        Get-Content -LiteralPath $testOutput, $testErrors
        if ($test.ExitCode -ne 0) { throw "Process lifecycle test failed with exit code $($test.ExitCode)." }
    }
    if ($TestForeground) {
        $testArguments = @('/nologo', '/MT', '/std:c++20', '/utf-8', '/EHsc', '/W4', '/permissive-',
            '/DUNICODE', '/D_UNICODE', '/DWIN32_LEAN_AND_MEAN', '/DNOMINMAX') + $includeArguments + @(
            (Join-Path $repositoryRoot 'tests\OverlayPlatformInterop.Tests\ForegroundAcquisitionTests.cpp'),
            "/Fo:$objectDirectory\ForegroundAcquisitionTests.obj", "/Fe:$OutputDirectory\ForegroundAcquisitionTests.exe",
            '/link', "/LIBPATH:$OutputDirectory"
        ) + $libraryArguments + @('OverlayPlatformInterop.lib', 'user32.lib')
        & $compiler @testArguments
        if ($LASTEXITCODE -ne 0) { throw "Foreground boundary test build failed with exit code $LASTEXITCODE." }
        & (Join-Path $OutputDirectory 'ForegroundAcquisitionTests.exe')
        if ($LASTEXITCODE -ne 0) { throw "Foreground boundary test failed with exit code $LASTEXITCODE." }
    }
} finally {
    $env:PATH = $originalPath
}

# The pinned GameInput package supplies a static loader and an MSI, not an
# app-local runtime DLL. Preserve that deployment model; never copy System32 DLLs.
$redistDirectory = Join-Path $OutputDirectory 'redist'
New-Item -ItemType Directory -Force -Path $redistDirectory | Out-Null
Copy-Item -LiteralPath (Join-Path $gameInputDirectory 'redist\GameInputRedist.msi') -Destination $redistDirectory -Force
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'THIRD_PARTY_NOTICES.md') -Destination $OutputDirectory -Force
Write-Output "Built platform-only DLL: $(Join-Path $OutputDirectory 'OverlayPlatformInterop.dll')"
Write-Output "Export and dependency inspection: $logDirectory"
if (!$TestHardwareInput) { Write-Output 'No controller hardware initialization, exclusive-driver mutation, host build/launch, or driver installation was performed.' }
