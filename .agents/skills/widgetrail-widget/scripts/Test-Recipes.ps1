[CmdletBinding()]
param([Parameter(Mandatory)][string]$Cli, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$cliFile = (Resolve-Path -LiteralPath $Cli).Path
if (Test-Path -LiteralPath $Destination) { throw 'Choose an unused destination.' }
$root = (New-Item -Path $Destination -ItemType Directory).FullName
foreach ($template in 'basic','multipage','data') {
    $name = "Example$template"
    $project = Join-Path $root $name
    & $cliFile new widget $name --id "dev.example.$template" --publisher dev.example --template $template --output $project
    if ($LASTEXITCODE) { throw "Could not create $template" }
    if ($template -eq 'multipage') {
        foreach ($example in 'Library','Level','Checks','ReadingList','ReadingListChecks') {
            $folder = if ($example.EndsWith('Checks')) { 'tests' } else { 'src' }
            Copy-Item -LiteralPath "$PSScriptRoot/../examples/$example.cs.txt" -Destination "$project/$folder/$example.cs"
        }
    }
    dotnet run --project "$project/tests/$name.Tests.csproj" -c Release
    if ($LASTEXITCODE) { throw "Check the $template project and its resolved SDK" }
}
