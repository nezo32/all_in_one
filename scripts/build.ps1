[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/AllInOne.Mod/AllInOne.Mod.csproj'

dotnet build $project --configuration $Configuration -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$output = Join-Path (Split-Path $project) "bin/$Configuration/net6.0"
foreach ($name in 'AllInOne.Mod.dll', 'AllInOne.Core.dll') {
    Get-FileHash -LiteralPath (Join-Path $output $name) -Algorithm SHA256
}
