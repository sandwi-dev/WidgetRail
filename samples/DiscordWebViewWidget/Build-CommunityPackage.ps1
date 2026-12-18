param([ValidateSet('Debug','Release')][string]$Configuration='Release', [string]$OutputDirectory, [switch]$Managed)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/../../scripts/Build-MarketplacePackage.ps1" -Widget Discord -Configuration $Configuration -OutputDirectory $OutputDirectory -Managed:$Managed
