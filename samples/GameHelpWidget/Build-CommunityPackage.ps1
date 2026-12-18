param([ValidateSet('Debug','Release')][string]$Configuration='Release', [string]$OutputDirectory, [switch]$Managed)
& "$PSScriptRoot/../../scripts/Build-MarketplacePackage.ps1" -Widget GameHelp -Configuration $Configuration -OutputDirectory $OutputDirectory -Managed:$Managed
