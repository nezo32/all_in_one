#Requires -Version 7.3
[CmdletBinding()]
param(
    [string] $PackagePath,
    [string] $LoaderZip,
    [string] $ArtifactsPath = "$PSScriptRoot/../artifacts",
    [string[]] $PreviousPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetDirectoryName($PSScriptRoot)
$artifacts = [IO.Path]::GetFullPath($ArtifactsPath, $PWD.ProviderPath)
if ($LoaderZip) { $LoaderZip = (Resolve-Path -LiteralPath $LoaderZip).ProviderPath }
$buildRoot = if ($PackagePath) { 'verification' } else { 'build' }
foreach ($previous in $PreviousPath) {
    $source = (Resolve-Path -LiteralPath $previous).ProviderPath
    foreach ($output in $buildRoot, 'tests', 'missing-game') {
        if ($source.StartsWith("$(Join-Path $artifacts $output)\", [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Previous binaries would be at risk of replacement. Choose a separate -ArtifactsPath.'
        }
    }
}
if ($PackagePath) {
    $package = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
    $verify = Join-Path $artifacts 'verification'
    if ($package.StartsWith("$verify\", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The candidate must be outside the verification build directory.'
    }
    $result = & "$PSScriptRoot/package.ps1" -OutputDirectory $verify
    if ($result.SHA256 -ne (Get-FileHash -LiteralPath $package).Hash) {
        throw 'The candidate differs from a fresh package build.'
    }
    Write-Host 'PASS independent rebuild matches candidate'
}
else {
    $result = & "$PSScriptRoot/package.ps1" -OutputDirectory $artifacts
    $package = $result.Package
}

function Invoke-ManagedTest([string] $Project, [switch] $MissingGame) {
    $output = Join-Path $artifacts 'tests'
    if ($MissingGame) { $output = Join-Path $artifacts 'missing-game' }
    Write-Host "Testing $Project (MissingGame=$MissingGame)"
    dotnet run --project "$repo/tests/$Project" -c Release --artifacts-path $output -p:RestoreLockedMode=true "-p:MissingGame=$MissingGame"
    if ($LASTEXITCODE) { throw "$Project failed ($LASTEXITCODE)." }
    if ($Project -eq 'LimitBindings') {
        foreach ($dll in 'AllInOne.Core.dll', 'AllInOne.Mod.dll') {
            $tested = Join-Path $output "bin/LimitBindings/release_win-x64/$dll"
            if ((Get-FileHash -LiteralPath $tested).Hash -ne (Get-FileHash -LiteralPath "$($result.Release)/$dll").Hash) {
                throw "Tested binary differs from Release: $dll"
            }
        }
        Write-Host 'PASS LimitBindings used both Release binaries'
    }
}

foreach ($project in 'Buying', 'CheckoutRpc', 'Delivery', 'Employees', 'Hiring', 'LimitBindings', 'Logistics', 'Network',
                     'Persistence', 'Picking', 'Racks', 'Runtime', 'SaveBinding', 'Session', 'Staff', 'UI',
                     'XlCatalog', 'XlModel', 'XlPersistence', 'XlRuntime') {
    Invoke-ManagedTest $project
}
Invoke-ManagedTest LimitBindings -MissingGame
python -B -X utf8 -m unittest discover -s "$repo/tests" -p 'test_*.py'
if ($LASTEXITCODE) { throw "Python tests failed ($LASTEXITCODE)." }
& "$repo/tests/Packaging/Run.ps1" -PackagePath $package -ReleasePath $result.Release -LoaderZip $LoaderZip -PreviousPath $PreviousPath
Write-Host "PASS All In One $($result.SHA256)"
